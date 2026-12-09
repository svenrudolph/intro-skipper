// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using IntroSkipper.Analyzers;
using IntroSkipper.Configuration;
using IntroSkipper.Data;
using IntroSkipper.Db;
using IntroSkipper.Riven;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace IntroSkipper.Tests;

/// <summary>
/// The Riven analyzer's decisions over a scripted resolver and reader: no network, no ffmpeg.
/// Episodes are synthetic fingerprints of five minutes (2400 points) with a 200-point theme.
/// </summary>
public sealed class TestRivenEpisodeAnalyzer : IDisposable
{
    private const int ThemeLength = 200;
    private static readonly RivenSettings _settings = new(300, 300, 0.5, 10, 5, 5, new HashSet<string>());

    private readonly TempDirectory _directory = new();
    private readonly TempSegmentDb _segments = new();
    private readonly RivenStateStore _store = new(null);
    private readonly FakeResolver _resolver = new();
    private readonly FakeReader _reader = new();
    private readonly Guid _season = Guid.NewGuid();
    private readonly Guid _series = Guid.NewGuid();
    private readonly uint[] _theme;
    private readonly Random _random = new(42);
    private readonly RivenEpisodeAnalyzer _analyzer;

    public TestRivenEpisodeAnalyzer()
    {
        _theme = TestIntroMatcher.RandomPoints(_random, ThemeLength);
        _analyzer = new RivenEpisodeAnalyzer(
            NullLogger<RivenEpisodeAnalyzer>.Instance,
            _resolver,
            _reader,
            _store,
            _segments.Database,
            () => new ChromaprintAnalyzer(NullLogger<ChromaprintAnalyzer>.Instance, new StubFFmpegService(), DatabaseTestHelpers.CreateTempCacheService(), _segments.Database, new PluginConfiguration()),
            null,
            new FakeTimeProvider());
    }

    public void Dispose()
    {
        _directory.Dispose();
        _segments.Dispose();
    }

    [Fact]
    public async Task TwoEpisodes_GiveAProvisionalReference_AThirdConfirmsIt()
    {
        var first = Episode(1, themeAt: 400);
        var second = Episode(2, themeAt: 800);
        var third = Episode(3, themeAt: 600);

        var waiting = await AnalyzeAsync(first);
        Assert.Equal(RivenResultKind.WaitingForPartner, waiting.Kind);
        Assert.Null(_store.GetReference(_season));
        Assert.Empty(await IntrosAsync(first.Id));

        var paired = await AnalyzeAsync(second);
        Assert.Equal(RivenResultKind.Intro, paired.Kind);
        Assert.True(_store.GetReference(_season)!.Value.Provisional);
        AssertIntroAt(await IntrosAsync(first.Id), 400);
        AssertIntroAt(await IntrosAsync(second.Id), 800);

        // Without a confirmed reference the third reads its whole window, too.
        var confirmed = await AnalyzeAsync(third);
        Assert.Equal(RivenResultKind.Intro, confirmed.Kind);
        Assert.False(_store.GetReference(_season)!.Value.Provisional);
        Assert.Empty(_store.GetPending(_season));
        AssertIntroAt(await IntrosAsync(third.Id), 600);
        Assert.All(_reader.Reads, read => Assert.False(read.StoppedEarly));
    }

    [Fact]
    public async Task AFirstPairWithARecutTheme_DoesNotLeaveTheSeasonAShortReference()
    {
        // The second episode plays only the first 130 points of the theme (16 s), so the first
        // pair shares a short theme. The third plays it whole and pairs with the first for the
        // full length, which becomes the reference; the recut episode keeps an intro at its place.
        var first = Episode(1, themeAt: 400);
        var recut = Episode(2, themeAt: 800, length: 130);
        var third = Episode(3, themeAt: 600);

        await AnalyzeAsync(first);
        await AnalyzeAsync(recut);
        Assert.InRange(_store.GetReference(_season)!.Value.Points.Length, 120, 140);

        await AnalyzeAsync(third);

        var reference = _store.GetReference(_season)!.Value;
        Assert.False(reference.Provisional);
        Assert.InRange(reference.Points.Length, ThemeLength - 5, ThemeLength);
        AssertIntroAt(await IntrosAsync(first.Id), 400);
        AssertIntroAt(await IntrosAsync(third.Id), 600);
        var intro = Assert.Single(await IntrosAsync(recut.Id));
        Assert.Equal(800 * ChromaprintConstants.SampleDuration, TickConversions.ToSeconds(intro.StartTicks), 0);
    }

    [Fact]
    public async Task WithAReference_TheReadStopsSoonAfterTheTheme()
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(3, themeAt: 1000, mixed: true);

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Intro, result.Kind);
        AssertIntroAt(await IntrosAsync(episode.Id), 1000);
        var themeEnd = (1000 + ThemeLength) * ChromaprintConstants.SampleDuration;
        Assert.True(_reader.Reads.Single().StoppedEarly);
        Assert.InRange(result.SecondsRead, themeEnd, themeEnd + 15);
        Assert.Equal(result.SecondsRead, _store.GetEpisode(episode.Id)!.SecondsRead, 1);
    }

    [Fact]
    public async Task WithAReference_NothingWithinTheCap_RecordsNoIntro()
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(4, themeAt: null);

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.NoIntro, result.Kind);
        Assert.InRange(result.SecondsRead, 295, 300);
        Assert.Equal(RivenOutcomes.NoIntro, _store.GetEpisode(episode.Id)!.Outcome);
        Assert.Empty(await IntrosAsync(episode.Id));
    }

    [Fact]
    public async Task ThePreviousSeasonsReference_IsTried_AndAdoptedForTheSeason()
    {
        var previousSeason = Guid.NewGuid();
        _store.SetReference(previousSeason, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(5, themeAt: 600) with { PreviousSeasonId = previousSeason };

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Intro, result.Kind);
        Assert.Equal(_theme, _store.GetReference(_season)!.Value.Points);
    }

    [Theory]
    [InlineData(RivenFailureKind.CacheMiss)]
    [InlineData(RivenFailureKind.Network)]
    [InlineData(RivenFailureKind.Timeout)]
    public async Task AResolveFailure_IsRetried_NotRecordedAsNoIntro(RivenFailureKind kind)
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(6, themeAt: 500);
        _resolver.Failure = new RivenStreamException(kind, "riven answered");

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Retry, result.Kind);
        Assert.Equal(kind, result.Failure);
        Assert.Null(_store.GetEpisode(episode.Id));
        Assert.Empty(_reader.Reads);
    }

    [Theory]
    [InlineData(RivenFailureKind.EmptyFingerprint)]
    [InlineData(RivenFailureKind.IncompleteRead)]
    [InlineData(RivenFailureKind.Timeout)]
    public async Task AReadFailure_IsRetried_AndKeepsTheEarlierResult(RivenFailureKind kind)
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(7, themeAt: 500);
        Assert.Equal(RivenResultKind.Intro, (await AnalyzeAsync(episode)).Kind);

        _resolver.SizeOverride = 1; // a new release, so the episode is analyzed again
        _reader.Failure = new RivenStreamException(kind, "broken");
        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Retry, result.Kind);
        Assert.Equal(RivenOutcomes.Intro, _store.GetEpisode(episode.Id)!.Outcome);
        AssertIntroAt(await IntrosAsync(episode.Id), 500);
    }

    [Fact]
    public async Task AStreamThatEndsEarly_IsRetried_NotRecordedAsNoIntro()
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(8, themeAt: null);
        _reader.EndAfterPoints = 400; // ffmpeg exited 0 after 50 s of a 22-minute episode

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Retry, result.Kind);
        Assert.Equal(RivenFailureKind.IncompleteRead, result.Failure);
        Assert.Null(_store.GetEpisode(episode.Id));
    }

    [Fact]
    public async Task AnUnchangedIdentity_IsSkippedWithoutProbing_AChangedOneIsAnalyzedAgain()
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        var episode = Episode(9, themeAt: 500);
        await AnalyzeAsync(episode);
        var probes = _reader.Probes;

        var unchanged = await AnalyzeAsync(episode);
        Assert.Equal(RivenResultKind.Unchanged, unchanged.Kind);
        Assert.Equal(probes, _reader.Probes);
        Assert.Single(_reader.Reads);

        // Riven now serves another release: other size, theme elsewhere.
        _resolver.SizeOverride = 999;
        _reader.Episodes[Address(9)] = Fingerprint(themeAt: 900, mixed: false);
        var changed = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Intro, changed.Kind);
        AssertIntroAt(await IntrosAsync(episode.Id), 900);
        Assert.EndsWith(":size=999", _store.GetEpisode(episode.Id)!.Identity, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TheDurationComesFromTheProbe_NotFromJellyfin()
    {
        _store.SetReference(_season, Guid.NewGuid(), _theme, DateTime.UtcNow);
        _reader.Duration = 200; // shorter than the cap: the read stops at the file's end
        var episode = Episode(10, themeAt: null);

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.NoIntro, result.Kind);
        Assert.Equal(200, _store.GetEpisode(episode.Id)!.Duration);
        Assert.Equal(200, _reader.Reads.Single().Window);
    }

    [Fact]
    public async Task AShortcutWithoutAnAddress_IsUnsupported()
    {
        var path = _directory.Join("broken.strm");
        await File.WriteAllTextAsync(path, "/not/a/stream.mkv");
        var episode = new RivenEpisode(Guid.NewGuid(), "broken", _season, _series, "Show", path, null, null);

        var result = await AnalyzeAsync(episode);

        Assert.Equal(RivenResultKind.Unsupported, result.Kind);
    }

    private static void AssertIntroAt(IReadOnlyList<DbSegment> intros, int themeAt)
    {
        var intro = Assert.Single(intros);
        Assert.Equal(themeAt * ChromaprintConstants.SampleDuration, TickConversions.ToSeconds(intro.StartTicks), 0);
        Assert.Equal((themeAt + ThemeLength) * ChromaprintConstants.SampleDuration, TickConversions.ToSeconds(intro.EndTicks), 0);
    }

    private static Uri Address(int number) => new($"http://riven:8080/api/v1/premiumize-stream/play/{number}?api_key=SECRET");

    private Task<RivenAnalysisResult> AnalyzeAsync(RivenEpisode episode) => _analyzer.AnalyzeAsync(episode, _settings, force: false, CancellationToken.None);

    private async Task<IReadOnlyList<DbSegment>> IntrosAsync(Guid id)
        => [.. (await _segments.Database.GetSegmentsAsync(id)).Where(segment => segment.Type == AnalysisMode.Introduction)];

    private RivenEpisode Episode(int number, int? themeAt, bool mixed = false, int length = ThemeLength)
    {
        var path = _directory.Join($"S01E{number:00}.strm");
        File.WriteAllText(path, Address(number).AbsoluteUri);
        _reader.Episodes[Address(number)] = Fingerprint(themeAt, mixed, length);
        return new RivenEpisode(Guid.NewGuid(), $"S01E{number:00}", _season, _series, "Show", path, null, null);
    }

    private uint[] Fingerprint(int? themeAt, bool mixed, int length = ThemeLength)
    {
        var points = TestIntroMatcher.RandomPoints(_random, 2400);
        if (themeAt is { } offset)
        {
            for (var i = 0; i < length; i++)
            {
                points[offset + i] = mixed && i % 4 == 0 ? (uint)_random.Next() : _theme[i];
            }
        }

        return points;
    }

    private sealed class FakeResolver : IRivenStreamResolver
    {
        public RivenStreamException? Failure { get; set; }

        public long? SizeOverride { get; set; }

        public Task<ResolvedStream> ResolveAsync(Uri address, CancellationToken cancellationToken)
            => Failure is { } failure
                ? Task.FromException<ResolvedStream>(failure)
                : Task.FromResult(new ResolvedStream(address, SizeOverride ?? 700_000_000, 1));
    }

    private sealed class FakeReader : IRivenMediaReader
    {
        public Dictionary<Uri, uint[]> Episodes { get; } = [];

        public List<(double Window, bool StoppedEarly)> Reads { get; } = [];

        public int Probes { get; private set; }

        public double Duration { get; set; } = 1326;

        public RivenStreamException? Failure { get; set; }

        public int? EndAfterPoints { get; set; }

        public Task<StreamProbe> ProbeAsync(Uri address, CancellationToken cancellationToken)
        {
            Probes++;
            return Task.FromResult(new StreamProbe(Duration, 4_000_000));
        }

        public Task<ProgressiveRead> ReadAsync(Uri address, double start, double maximumSeconds, double checkInterval, Func<uint[], bool>? shouldStop, CancellationToken cancellationToken)
        {
            if (Failure is { } failure)
            {
                return Task.FromException<ProgressiveRead>(failure);
            }

            // Delivers the episode's points the way ffmpeg delivers audio: a check every interval.
            var all = Episodes[address];
            var available = Math.Min(all.Length, EndAfterPoints ?? int.MaxValue);
            var window = Math.Min(available, IntroMatcher.ToPoint(maximumSeconds));
            var step = IntroMatcher.ToPoint(checkInterval);
            for (var length = step; shouldStop is not null && length < window; length += step)
            {
                if (shouldStop(all[..length]))
                {
                    Reads.Add((maximumSeconds, true));
                    return Task.FromResult(new ProgressiveRead(all[..length], length * ChromaprintConstants.SampleDuration, true, false));
                }
            }

            Reads.Add((maximumSeconds, false));
            var endedEarly = EndAfterPoints is not null;
            return Task.FromResult(new ProgressiveRead(all[..window], window * ChromaprintConstants.SampleDuration, false, endedEarly));
        }
    }
}
