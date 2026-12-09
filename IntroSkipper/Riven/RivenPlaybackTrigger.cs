// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Configuration;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.Session;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Starts the Riven path's analyses when an episode starts playing: the next
/// <see cref="PluginConfiguration.RivenLookahead"/> episodes of the series that are .strm files,
/// across season boundaries. They are analyzed long before they play, and nothing else in the
/// library is touched. Also re-applies the one-intro rule (<see cref="ForeignIntroSuppressor"/>)
/// to the episode that starts and the ones after it.
/// </summary>
/// <param name="sessionManager">Session manager whose playback events are watched.</param>
/// <param name="library">Episode lookup.</param>
/// <param name="queue">The analysis queue.</param>
/// <param name="suppressor">Removes other providers' intros.</param>
/// <param name="store">The Riven results, to see whether the started episode is analyzed.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class RivenPlaybackTrigger(
    ISessionManager sessionManager,
    RivenLibrary library,
    RivenAnalysisQueue queue,
    ForeignIntroSuppressor suppressor,
    RivenStateStore store,
    ILogger<RivenPlaybackTrigger> logger) : IHostedService
{
    private static PluginConfiguration Config => Plugin.Instance?.Configuration ?? new PluginConfiguration();

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        sessionManager.PlaybackStart += OnPlaybackStart;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        sessionManager.PlaybackStart -= OnPlaybackStart;
        return Task.CompletedTask;
    }

    /// <summary>
    /// Queues the episodes after <paramref name="episode"/>. Runs the library query, so callers
    /// keep it off Jellyfin's event thread.
    /// </summary>
    /// <remarks>
    /// While the season has no confirmed reference, the started episode itself goes first when it
    /// is not analyzed yet: the reference needs three episodes, and with the started one the
    /// following two already have their final intros (the started one, too, if its theme comes
    /// late enough).
    /// </remarks>
    /// <param name="episode">The episode that started.</param>
    /// <param name="config">The configuration.</param>
    /// <returns>The episodes queued.</returns>
    internal IReadOnlyList<Guid> QueueFollowing(Episode episode, PluginConfiguration config)
    {
        List<Episode> next = [];
        if (StrmTarget.IsStrm(episode)
            && store.GetEpisode(episode.Id) is null
            && store.GetReference(episode.SeasonId) is not { Provisional: false })
        {
            next.Add(episode);
        }

        next.AddRange(library.NextStrmEpisodes(episode, Math.Clamp(config.RivenLookahead, 0, 10)));
        List<Guid> queued = [];
        foreach (var following in next)
        {
            if (queue.Enqueue(following.Id, force: false, reason: "playback of " + episode.Id.ToString("N")))
            {
                queued.Add(following.Id);
            }
        }

        return queued;
    }

    private void OnPlaybackStart(object? sender, PlaybackProgressEventArgs e)
    {
        var config = Config;
        if (!config.RivenEnabled || e.Item is not Episode episode)
        {
            return;
        }

        // Off Jellyfin's event thread: the library queries and the segment cleanup can take a while.
        _ = Task.Run(async () =>
        {
            try
            {
                var queued = QueueFollowing(episode, config);
                LogTriggered(logger, episode.Id, queued.Count);
                if (config.RivenRemoveOtherIntroSegments)
                {
                    // Only .strm episodes: regular files keep whatever their segments are.
                    if (StrmTarget.IsStrm(episode))
                    {
                        await suppressor.RemoveForeignIntrosAsync(episode.Id, CancellationToken.None).ConfigureAwait(false);
                    }

                    foreach (var following in library.NextStrmEpisodes(episode, Math.Clamp(config.RivenLookahead, 0, 10)))
                    {
                        await suppressor.RemoveForeignIntrosAsync(following.Id, CancellationToken.None).ConfigureAwait(false);
                    }
                }
            }
#pragma warning disable CA1031 // A playback event handler must never throw into Jellyfin's session manager.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                LogFailed(logger, episode.Id, ex.GetType().Name, RivenSecrets.MaskAddresses(ex.Message));
            }
        });
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: playback of {ItemId} started, {Count} episode(s) queued")]
    private static partial void LogTriggered(ILogger logger, Guid itemId, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Riven: handling playback of {ItemId} failed: {Type}: {Message}")]
    private static partial void LogFailed(ILogger logger, Guid itemId, string type, string message);
}
