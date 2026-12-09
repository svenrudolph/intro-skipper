// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Analyzers;
using IntroSkipper.Configuration;
using IntroSkipper.Data;
using IntroSkipper.Db;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Analyzes one STRM episode just in time: resolves the Riven address once, probes the duration
/// Jellyfin does not know yet, and finds the intro by reading only as far as needed.
/// </summary>
/// <remarks>
/// <para>With a season reference (the theme's fingerprint), the audio is fingerprinted from the
/// start while it downloads and ffmpeg stops as soon as the whole theme and a few seconds after it
/// have matched, or at the cap, which records "no intro". Without one, the season's previous
/// reference is tried the same way; failing that, the opening window is read and compared with
/// another episode of the season the regular way (<see cref="ChromaprintAnalyzer.CompareEpisodes"/>).
/// The theme found there becomes the season's reference, and both episodes get their intro.</para>
/// <para>A transient failure (Riven 404, network, timeout, a broken or empty read) records nothing,
/// so the episode is tried again; only a completely read window records "no intro".</para>
/// </remarks>
internal sealed partial class RivenEpisodeAnalyzer(
    ILogger<RivenEpisodeAnalyzer> logger,
    IRivenStreamResolver resolver,
    IRivenMediaReader reader,
    RivenStateStore store,
    IntroSkipperDatabase database,
    Func<ChromaprintAnalyzer> chromaprintFactory,
    Func<QueuedEpisode, CancellationToken, Task<Segment?>>? detectCredits,
    TimeProvider timeProvider)
{
    /// <summary>
    /// The configuration hash the Riven path writes its segments under. Regular passes never
    /// analyze STRM episodes, so nothing compares it with theirs.
    /// </summary>
    internal const string ConfigHash = "riven|v1";

    // Seconds the stream may end short of the window or the file and still count as read completely.
    private const double CompletenessToleranceSeconds = 5;

    private readonly ILogger<RivenEpisodeAnalyzer> _logger = logger;

    /// <summary>
    /// Analyzes one episode.
    /// </summary>
    /// <param name="episode">The episode.</param>
    /// <param name="settings">The settings.</param>
    /// <param name="force">Analyze even when the identity is unchanged.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>What happened; never throws for stream failures.</returns>
    internal async Task<RivenAnalysisResult> AnalyzeAsync(RivenEpisode episode, RivenSettings settings, bool force, CancellationToken cancellationToken)
    {
        try
        {
            return await AnalyzeCoreAsync(episode, settings, force, cancellationToken).ConfigureAwait(false);
        }
        catch (RivenStreamException ex) when (!ex.IsTransient)
        {
            return new RivenAnalysisResult(RivenResultKind.Unsupported, ex.Message, Failure: ex.Kind);
        }
        catch (RivenStreamException ex)
        {
            return new RivenAnalysisResult(RivenResultKind.Retry, ex.Message, Failure: ex.Kind);
        }
    }

    private async Task<RivenAnalysisResult> AnalyzeCoreAsync(RivenEpisode episode, RivenSettings settings, bool force, CancellationToken cancellationToken)
    {
        var strmAddress = await StrmTarget.ReadAsync(episode.Path, episode.ShortcutPath, cancellationToken).ConfigureAwait(false);
        var resolved = await resolver.ResolveAsync(strmAddress, cancellationToken).ConfigureAwait(false);
        var previous = store.GetEpisode(episode.Id);

        // With a size from the CDN the identity is known before probing, so an unchanged episode
        // costs one redirect and no ffprobe.
        if (!force && resolved.Size is not null)
        {
            var known = RivenIdentity.Of(strmAddress, resolved.Size, 0);
            if (previous?.Identity == known)
            {
                return new RivenAnalysisResult(RivenResultKind.Unchanged, "identity unchanged");
            }

            if (store.GetPending(episode.SeasonId).Any(pending => pending.Entry.EpisodeId == episode.Id && pending.Entry.Identity == known))
            {
                return new RivenAnalysisResult(RivenResultKind.WaitingForPartner, "fingerprint already waits for a second episode");
            }
        }

        var probe = await reader.ProbeAsync(resolved.Address, cancellationToken).ConfigureAwait(false);
        var identity = RivenIdentity.Of(strmAddress, resolved.Size, probe.Duration);
        if (!force && previous?.Identity == identity)
        {
            return new RivenAnalysisResult(RivenResultKind.Unchanged, "identity unchanged");
        }

        if (!force && store.GetPending(episode.SeasonId).Any(pending => pending.Entry.EpisodeId == episode.Id && pending.Entry.Identity == identity))
        {
            return new RivenAnalysisResult(RivenResultKind.WaitingForPartner, "fingerprint already waits for a second episode", Duration: probe.Duration);
        }

        if (previous is not null && previous.Identity != identity)
        {
            LogIdentityChanged(_logger, episode.Name, previous.Identity, identity);
        }

        var result = await AnalyzeIntroAsync(episode, settings, resolved, probe, identity, cancellationToken).ConfigureAwait(false);

        if (detectCredits is not null && settings.CreditsEnabled(episode) && result.Kind is RivenResultKind.Intro or RivenResultKind.NoIntro or RivenResultKind.WaitingForPartner)
        {
            await AnalyzeCreditsAsync(episode, resolved, probe, cancellationToken).ConfigureAwait(false);
        }

        return result;
    }

    private async Task<RivenAnalysisResult> AnalyzeIntroAsync(
        RivenEpisode episode,
        RivenSettings settings,
        ResolvedStream resolved,
        StreamProbe probe,
        string identity,
        CancellationToken cancellationToken)
    {
        var bufferPoints = IntroMatcher.ToPoint(settings.StopBufferSeconds);
        var reference = store.GetReference(episode.SeasonId);
        var fromPreviousSeason = false;
        if (reference is null && episode.PreviousSeasonId is { } previousSeason && store.GetReference(previousSeason) is { Provisional: false } previous)
        {
            reference = previous;
            fromPreviousSeason = true;
        }

        ProgressiveRead? read = null;
        if (reference is { Provisional: false, Points: var referencePoints })
        {
            var cap = Math.Min(settings.MaximumReadSeconds, probe.Duration);
            read = await reader.ReadAsync(
                resolved.Address,
                0,
                cap,
                settings.CheckIntervalSeconds,
                points => IntroMatcher.FoundComplete(referencePoints, points, settings.MaximumBitDifferences, settings.MatchThreshold, bufferPoints) is not null,
                cancellationToken).ConfigureAwait(false);
            EnsureComplete(read, cap, probe.Duration, resolved);

            var match = IntroMatcher.FindBest(referencePoints, read.Points, settings.MaximumBitDifferences);
            if (match is { } m && m.Fraction >= settings.MatchThreshold)
            {
                if (fromPreviousSeason)
                {
                    // The theme as this season plays it becomes the season's own reference.
                    store.SetReference(episode.SeasonId, episode.Id, read.Points.AsSpan(m.Offset, m.Length), timeProvider.GetUtcNow().UtcDateTime);
                    store.ClearPending(episode.SeasonId);
                }

                await WriteIntroAsync(episode.Id, identity, probe.Duration, m, read.SecondsRead, EstimateBytes(read.SecondsRead, probe), cancellationToken).ConfigureAwait(false);
                return Result(RivenResultKind.Intro, $"intro {m.Start:0.0}-{m.End:0.0} s, match {m.Fraction:0.00}{(fromPreviousSeason ? ", previous season's reference" : string.Empty)}", read, probe);
            }

            if (!fromPreviousSeason)
            {
                await WriteNoIntroAsync(episode.Id, identity, probe.Duration, match?.Fraction, read.SecondsRead, EstimateBytes(read.SecondsRead, probe), cancellationToken).ConfigureAwait(false);
                return Result(RivenResultKind.NoIntro, $"no intro within {read.SecondsRead:0} s (best match {match?.Fraction ?? 0:0.00})", read, probe);
            }
        }

        // No confirmed reference for the season: read the opening window (or reuse the one just
        // read) and compare it with the other episodes read for the season, the regular way.
        var window = Math.Min(settings.ReferenceWindowSeconds, probe.Duration);
        if (read is null || read.SecondsRead + CompletenessToleranceSeconds < window)
        {
            read = await reader.ReadAsync(resolved.Address, 0, window, settings.CheckIntervalSeconds, null, cancellationToken).ConfigureAwait(false);
            EnsureComplete(read, window, probe.Duration, resolved);
        }

        // An older result of another release no longer describes the file: drop its intro.
        if (store.GetEpisode(episode.Id) is not null)
        {
            await database.ReplaceAutoSegmentsAsync(episode.Id, AnalysisMode.Introduction, [], SegmentSource.Chromaprint, ConfigHash, cancellationToken).ConfigureAwait(false);
            store.RemoveEpisode(episode.Id);
        }

        store.AddPending(episode.SeasonId, episode.Id, identity, probe.Duration, read.Points, timeProvider.GetUtcNow().UtcDateTime);
        var pending = store.GetPending(episode.SeasonId);
        if (BestPair(pending) is not { } theme)
        {
            return Result(RivenResultKind.WaitingForPartner, "no season reference yet, fingerprint kept for the next episode", read, probe);
        }

        // Two episodes give a provisional reference; a third confirms it. Until then each new
        // episode is compared with all kept ones and the pair sharing the longest theme wins, so
        // one episode with a recut theme cannot fix a short reference for the whole season.
        var confirmed = pending.Count >= 3;
        store.SetReference(episode.SeasonId, theme.SourceEpisodeId, theme.Points, timeProvider.GetUtcNow().UtcDateTime, provisional: !confirmed);
        LogReferenceBuilt(_logger, episode.SeasonId, theme.Points.Length * ChromaprintConstants.SampleDuration, pending.Count, confirmed);

        RivenAnalysisResult? result = null;
        foreach (var (entry, points) in pending)
        {
            var current = entry.EpisodeId == episode.Id;
            var secondsRead = current ? read.SecondsRead : points.Length * ChromaprintConstants.SampleDuration;
            var bytes = current ? EstimateBytes(read.SecondsRead, probe) : store.GetEpisode(entry.EpisodeId)?.BytesRead;
            var match = IntroMatcher.FindBest(theme.Points, points, settings.MaximumBitDifferences);
            if (match is { } m && m.Fraction >= settings.MatchThreshold)
            {
                await WriteIntroAsync(entry.EpisodeId, entry.Identity, entry.Duration, m, secondsRead, bytes, cancellationToken).ConfigureAwait(false);
                if (current)
                {
                    result = Result(RivenResultKind.Intro, $"intro {m.Start:0.0}-{m.End:0.0} s, match {m.Fraction:0.00}, {(confirmed ? "confirmed" : "provisional")} season reference from {pending.Count} episodes", read, probe);
                }
            }
            else
            {
                await WriteNoIntroAsync(entry.EpisodeId, entry.Identity, entry.Duration, match?.Fraction, secondsRead, bytes, cancellationToken).ConfigureAwait(false);
                if (current)
                {
                    result = Result(RivenResultKind.NoIntro, $"no intro within {read.SecondsRead:0} s (best match {match?.Fraction ?? 0:0.00})", read, probe);
                }
            }
        }

        if (confirmed)
        {
            store.ClearPending(episode.SeasonId);
        }

        return result!;
    }

    // Compares every pair of kept fingerprints with the regular pairwise comparison and returns
    // the theme of the pair whose shared intro is longest, cut from the pair's later episode.
    private (uint[] Points, Guid SourceEpisodeId)? BestPair(IReadOnlyList<(RivenPendingFingerprint Entry, uint[] Points)> pending)
    {
        if (pending.Count < 2)
        {
            return null;
        }

        var analyzer = chromaprintFactory();
        (uint[] Points, Guid SourceEpisodeId)? best = null;
        var bestLength = 0.0;
        for (var i = 0; i < pending.Count; i++)
        {
            for (var j = i + 1; j < pending.Count; j++)
            {
                var (lhs, rhs) = analyzer.CompareEpisodes(pending[i].Entry.EpisodeId, pending[i].Points, pending[j].Entry.EpisodeId, pending[j].Points);
                if (!lhs.Valid || !rhs.Valid)
                {
                    continue;
                }

                var length = Math.Min(lhs.Duration, rhs.Duration);
                if (length <= bestLength)
                {
                    continue;
                }

                var points = pending[j].Points;
                var start = IntroMatcher.ToPoint(rhs.Start);
                var end = Math.Min(points.Length, IntroMatcher.ToPoint(rhs.End));
                if (end - start < 1)
                {
                    continue;
                }

                best = (points[start..end], pending[j].Entry.EpisodeId);
                bestLength = length;
            }
        }

        return best;
    }

    private static RivenAnalysisResult Result(RivenResultKind kind, string detail, ProgressiveRead read, StreamProbe probe)
        => new(kind, detail, read.SecondsRead, EstimateBytes(read.SecondsRead, probe), probe.Duration);

    private static long? EstimateBytes(double seconds, StreamProbe probe)
        => probe.BitRate is { } rate ? (long)(seconds * rate / 8) : null;

    // A read that ended on its own before the window and before the file's end broke off: a
    // dropped connection, not a short episode. It must not count as "no intro".
    private static void EnsureComplete(ProgressiveRead read, double window, double duration, ResolvedStream resolved)
    {
        if (read.ReachedEnd
            && read.SecondsRead + CompletenessToleranceSeconds < window
            && read.SecondsRead + CompletenessToleranceSeconds < duration)
        {
            throw new RivenStreamException(RivenFailureKind.IncompleteRead, $"stream of {RivenSecrets.DescribeHost(resolved.Address)} ended after {read.SecondsRead:0.#} of {window:0.#} s");
        }
    }

    private async Task WriteIntroAsync(Guid episodeId, string identity, double duration, ReferenceMatch match, double secondsRead, long? bytesRead, CancellationToken cancellationToken)
    {
        var segment = new Segment(episodeId, new TimeRange(match.Start, match.End));
        await database.ReplaceAutoSegmentsAsync(episodeId, AnalysisMode.Introduction, [segment], SegmentSource.Chromaprint, ConfigHash, cancellationToken).ConfigureAwait(false);
        store.SetEpisode(episodeId, new RivenEpisodeRecord
        {
            Identity = identity,
            Outcome = RivenOutcomes.Intro,
            IntroStart = Math.Round(match.Start, 2),
            IntroEnd = Math.Round(match.End, 2),
            Confidence = Math.Round(match.Fraction, 3),
            Duration = duration,
            SecondsRead = Math.Round(secondsRead, 1),
            BytesRead = bytesRead,
            AnalyzedUtc = timeProvider.GetUtcNow().UtcDateTime,
        });
    }

    private async Task WriteNoIntroAsync(Guid episodeId, string identity, double duration, double? confidence, double secondsRead, long? bytesRead, CancellationToken cancellationToken)
    {
        await database.ReplaceAutoSegmentsAsync(episodeId, AnalysisMode.Introduction, [], SegmentSource.Chromaprint, ConfigHash, cancellationToken).ConfigureAwait(false);
        store.SetEpisode(episodeId, new RivenEpisodeRecord
        {
            Identity = identity,
            Outcome = RivenOutcomes.NoIntro,
            Confidence = confidence is { } c ? Math.Round(c, 3) : null,
            Duration = duration,
            SecondsRead = Math.Round(secondsRead, 1),
            BytesRead = bytesRead,
            AnalyzedUtc = timeProvider.GetUtcNow().UtcDateTime,
        });
    }

    // Credits read only the end of the file (ffmpeg seeks there by HTTP range). A failure is
    // logged and leaves the intro result standing.
    private async Task AnalyzeCreditsAsync(RivenEpisode episode, ResolvedStream resolved, StreamProbe probe, CancellationToken cancellationToken)
    {
        var config = Plugin.Instance?.Configuration ?? new PluginConfiguration();
        var queued = new QueuedEpisode
        {
            EpisodeId = episode.Id,
            SeasonId = episode.SeasonId,
            SeriesId = episode.SeriesId,
            SeriesName = episode.SeriesName,
            Name = episode.Name,
            Path = resolved.Address.AbsoluteUri,
            Duration = probe.Duration,
            CreditsFingerprintStart = Math.Max(0, probe.Duration - config.MaximumCreditsDuration),
            CreditsFingerprintEnd = probe.Duration,
        };

        try
        {
            // Nothing found is not written: a stream that broke off mid-scan also finds nothing,
            // and an earlier result must not be cleared by it.
            var credits = await detectCredits!(queued, cancellationToken).ConfigureAwait(false);
            if (credits is { Valid: true })
            {
                await database.ReplaceAutoSegmentsAsync(episode.Id, AnalysisMode.Credits, [credits], SegmentSource.BlackFrame, ConfigHash, cancellationToken).ConfigureAwait(false);
            }

            LogCredits(_logger, episode.Name, credits?.Start ?? 0, credits?.End ?? 0, credits?.Valid ?? false);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or InvalidDataException or System.ComponentModel.Win32Exception)
        {
            LogCreditsFailed(_logger, episode.Name, RivenSecrets.MaskAddresses(ex.Message));
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: {Episode} identity changed from {Old} to {New}, analyzing again")]
    private static partial void LogIdentityChanged(ILogger logger, string episode, string old, string @new);

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: season {Season} reference: {Length:0.0} s theme from {Episodes} episodes (confirmed: {Confirmed})")]
    private static partial void LogReferenceBuilt(ILogger logger, Guid season, double length, int episodes, bool confirmed);

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: credits of {Episode}: {Start:0.0}-{End:0.0} s (found: {Found})")]
    private static partial void LogCredits(ILogger logger, string episode, double start, double end, bool found);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Riven: credits of {Episode} could not be analyzed: {Error}")]
    private static partial void LogCreditsFailed(ILogger logger, string episode, string error);
}
