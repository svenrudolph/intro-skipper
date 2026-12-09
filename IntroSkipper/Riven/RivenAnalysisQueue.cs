// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using IntroSkipper.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Runs the Riven path's analyses one at a time, in the order they were requested. Requests come
/// from playback (the episodes after the one that starts) and from the manual endpoint. A request
/// for an episode that is already waiting is dropped. Before each analysis the fair-use guard is
/// asked; a paused guard drops the request, and the next playback asks again.
/// </summary>
/// <remarks>
/// A transient failure (Riven 404, network, timeout, broken read) is not retried at once: the
/// episode waits <see cref="PluginConfiguration.RivenRetryMinutes"/>, doubled after each failure,
/// before it is queued again, at most three times; a later playback trigger within the wait is
/// dropped. A manual request ignores the wait.
/// </remarks>
internal sealed partial class RivenAnalysisQueue : IHostedService, IDisposable
{
    private const int MaximumAttempts = 3;
    private const int HistorySize = 50;

    private readonly Channel<Request> _channel = Channel.CreateUnbounded<Request>(new UnboundedChannelOptions { SingleReader = true });
    private readonly ConcurrentDictionary<Guid, byte> _queued = new();
    private readonly ConcurrentDictionary<Guid, (int Failures, DateTimeOffset NotBefore)> _backoff = new();
    private readonly ConcurrentQueue<RivenHistoryEntry> _history = new();
    private readonly CancellationTokenSource _stopping = new();
    private readonly RivenLibrary _library;
    private readonly RivenEpisodeAnalyzer _analyzer;
    private readonly FairUseGuard _fairUse;
    private readonly ForeignIntroSuppressor? _suppressor;
    private readonly ILibraryManager? _libraryManager;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly Func<PluginConfiguration> _config;
    private Task? _worker;

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenAnalysisQueue"/> class.
    /// </summary>
    /// <param name="library">Episode lookup.</param>
    /// <param name="analyzer">The analyzer.</param>
    /// <param name="fairUse">The fair-use guard.</param>
    /// <param name="suppressor">Removes other providers' intros, or <see langword="null"/>.</param>
    /// <param name="libraryManager">Library manager for the runtime write-back, or <see langword="null"/>.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="config">Reads the live configuration.</param>
    internal RivenAnalysisQueue(
        RivenLibrary library,
        RivenEpisodeAnalyzer analyzer,
        FairUseGuard fairUse,
        ForeignIntroSuppressor? suppressor,
        ILibraryManager? libraryManager,
        TimeProvider timeProvider,
        ILogger logger,
        Func<PluginConfiguration> config)
    {
        _library = library;
        _analyzer = analyzer;
        _fairUse = fairUse;
        _suppressor = suppressor;
        _libraryManager = libraryManager;
        _timeProvider = timeProvider;
        _logger = logger;
        _config = config;
    }

    /// <summary>
    /// Gets the number of episodes waiting.
    /// </summary>
    internal int Pending => _queued.Count;

    /// <summary>
    /// Gets the most recent analyses, newest last.
    /// </summary>
    internal IReadOnlyList<RivenHistoryEntry> History => [.. _history];

    /// <summary>
    /// Gets the fair-use guard's last decision.
    /// </summary>
    internal FairUseDecision? LastFairUse { get; private set; }

    /// <summary>
    /// Queues an episode.
    /// </summary>
    /// <param name="itemId">The episode.</param>
    /// <param name="force">Analyze even if its identity is unchanged, and ignore a retry wait.</param>
    /// <param name="reason">Why, for the log.</param>
    /// <returns><see langword="true"/> when queued; <see langword="false"/> when it already waits or must wait after a failure.</returns>
    internal bool Enqueue(Guid itemId, bool force, string reason)
    {
        if (!force && _backoff.TryGetValue(itemId, out var backoff) && backoff.NotBefore > _timeProvider.GetUtcNow())
        {
            LogBackingOff(_logger, itemId, backoff.NotBefore);
            return false;
        }

        if (!_queued.TryAdd(itemId, 0))
        {
            return false;
        }

        LogQueued(_logger, itemId, reason);
        return _channel.Writer.TryWrite(new Request(itemId, force));
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _worker = Task.Run(() => RunAsync(_stopping.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        _channel.Writer.TryComplete();
        await _stopping.CancelAsync().ConfigureAwait(false);
        if (_worker is not null)
        {
            await _worker.WaitAsync(cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _stopping.Dispose();
        _fairUse.Dispose();
    }

    /// <summary>
    /// Runs one request now, on the caller's task. The worker uses it; tests call it directly.
    /// </summary>
    /// <param name="itemId">The episode.</param>
    /// <param name="force">Analyze even if unchanged.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The result, or <see langword="null"/> when nothing ran.</returns>
    internal async Task<RivenAnalysisResult?> ProcessAsync(Guid itemId, bool force, CancellationToken cancellationToken)
    {
        var config = _config();
        if (!config.RivenEnabled)
        {
            LogDisabled(_logger, itemId);
            return null;
        }

        if (_library.Get(itemId) is not Episode episode || !StrmTarget.IsStrm(episode))
        {
            return null;
        }

        var fairUse = await _fairUse.CheckAsync(config.RivenPremiumizeApiKey, config.RivenFairUseThreshold, cancellationToken).ConfigureAwait(false);
        LastFairUse = fairUse;
        if (!fairUse.Allowed)
        {
            LogFairUsePaused(_logger, episode.Id, fairUse.Reason);
            return null;
        }

        var described = _library.Describe(episode);
        var watch = Stopwatch.StartNew();
        var result = await _analyzer.AnalyzeAsync(described, RivenSettings.From(config), force, cancellationToken).ConfigureAwait(false);
        watch.Stop();
        Record(described, result, watch.Elapsed);

        if (result.Kind == RivenResultKind.Retry)
        {
            ScheduleRetry(episode.Id, config);
        }
        else
        {
            _backoff.TryRemove(episode.Id, out _);
        }

        if (result.Kind == RivenResultKind.Intro && config.RivenRemoveOtherIntroSegments && _suppressor is not null)
        {
            _ = _suppressor.RemoveWhenMirroredAsync(episode.Id, TimeSpan.FromSeconds(10), _stopping.Token);
        }

        if (config.RivenWriteRuntime && result.Duration > 0 && episode.RunTimeTicks is not > 0 && _libraryManager is not null)
        {
            episode.RunTimeTicks = TimeSpan.FromSeconds(result.Duration).Ticks;
            await _libraryManager.UpdateItemAsync(episode, episode.GetParent(), MediaBrowser.Controller.Library.ItemUpdateType.MetadataEdit, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await foreach (var request in _channel.Reader.ReadAllAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    await ProcessAsync(request.ItemId, request.Force, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    // One episode's unexpected failure must not stop the worker.
                    LogUnexpected(_logger, request.ItemId, ex.GetType().Name, RivenSecrets.MaskAddresses(ex.Message));
                    ScheduleRetry(request.ItemId, _config());
                }
                finally
                {
                    _queued.TryRemove(request.ItemId, out _);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Shutdown.
        }
    }

    private void ScheduleRetry(Guid itemId, PluginConfiguration config)
    {
        var failures = _backoff.TryGetValue(itemId, out var previous) ? previous.Failures + 1 : 1;
        var wait = TimeSpan.FromMinutes(Math.Max(1, config.RivenRetryMinutes) * Math.Pow(2, failures - 1));
        _backoff[itemId] = (failures, _timeProvider.GetUtcNow() + wait);
        if (failures > MaximumAttempts)
        {
            LogGivingUp(_logger, itemId, failures);
            return;
        }

        LogRetryScheduled(_logger, itemId, wait.TotalMinutes);
        _ = RequeueLaterAsync(itemId, wait);
    }

    private async Task RequeueLaterAsync(Guid itemId, TimeSpan wait)
    {
        try
        {
            await Task.Delay(wait, _timeProvider, _stopping.Token).ConfigureAwait(false);
            // Already queued again (a manual request during the wait): one run is enough.
            if (_queued.TryAdd(itemId, 0))
            {
                _channel.Writer.TryWrite(new Request(itemId, false));
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown.
        }
    }

    private void Record(RivenEpisode episode, RivenAnalysisResult result, TimeSpan elapsed)
    {
        _history.Enqueue(new RivenHistoryEntry(episode.Id, episode.Name, result, _timeProvider.GetUtcNow().UtcDateTime, elapsed));
        while (_history.Count > HistorySize && _history.TryDequeue(out _))
        {
        }

        var share = result.Duration > 0 ? 100 * result.SecondsRead / result.Duration : 0;
        var megabytes = result.BytesRead is { } bytes ? bytes / 1_000_000.0 : -1;
        LogResult(_logger, episode.Name, result.Kind, result.Detail, result.SecondsRead, share, megabytes, elapsed.TotalSeconds);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: {Episode}: {Kind} ({Detail}); read {Seconds:0.0} s of audio ({Share:0.0} % of the episode, ~{Megabytes:0.0} MB) in {Elapsed:0.0} s")]
    private static partial void LogResult(ILogger logger, string episode, RivenResultKind kind, string detail, double seconds, double share, double megabytes, double elapsed);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Riven: queued {ItemId} ({Reason})")]
    private static partial void LogQueued(ILogger logger, Guid itemId, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Riven: {ItemId} failed recently, next try not before {NotBefore}")]
    private static partial void LogBackingOff(ILogger logger, Guid itemId, DateTimeOffset notBefore);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Riven: analysis is disabled, skipping {ItemId}")]
    private static partial void LogDisabled(ILogger logger, Guid itemId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: not analyzing {ItemId}: {Reason}")]
    private static partial void LogFairUsePaused(ILogger logger, Guid itemId, string reason);

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: {ItemId} will be tried again in {Minutes:0} minutes")]
    private static partial void LogRetryScheduled(ILogger logger, Guid itemId, double minutes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Riven: {ItemId} failed {Failures} times, waiting for the next playback or a manual request")]
    private static partial void LogGivingUp(ILogger logger, Guid itemId, int failures);

    [LoggerMessage(Level = LogLevel.Error, Message = "Riven: analysis of {ItemId} failed unexpectedly: {Type}: {Message}")]
    private static partial void LogUnexpected(ILogger logger, Guid itemId, string type, string message);

    private sealed record Request(Guid ItemId, bool Force);
}
