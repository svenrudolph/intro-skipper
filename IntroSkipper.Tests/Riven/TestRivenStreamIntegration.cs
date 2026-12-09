// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using IntroSkipper.Analyzers;
using IntroSkipper.Configuration;
using IntroSkipper.Data;
using IntroSkipper.FFmpeg;
using IntroSkipper.Riven;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Xunit;
using Xunit.Abstractions;

namespace IntroSkipper.Tests;

/// <summary>
/// The whole Riven path against a local server that behaves like Riven and the CDN: the STRM
/// address answers 302, the target serves byte ranges and counts what it sends. Episodes are
/// 150 s files with a 25 s theme between different melodies and a video track that carries most bytes.
/// </summary>
public sealed class TestRivenStreamIntegration : IDisposable
{
    private const double EpisodeSeconds = 150;
    private const double IntroSeconds = 25;

    private readonly TempDirectory _directory = new();
    private readonly TempSegmentDb _segments = new();
    private readonly RangeServer _server;
    private readonly ITestOutputHelper _output;

    public TestRivenStreamIntegration(ITestOutputHelper output)
    {
        _output = output;
        _server = new RangeServer(_directory.Info.FullName);
    }

    public void Dispose()
    {
        _server.Dispose();
        _segments.Dispose();
        _directory.Dispose();
    }

    [FactSkipFFmpegTests]
    public async Task AnalyzesThroughTheRedirect_AndStopsReadingSoonAfterTheTheme()
    {
        await Task.WhenAll(
            MakeEpisodeAsync("e1.mkv", introAt: 20, seed: 1),
            MakeEpisodeAsync("e2.mkv", introAt: 45, seed: 2),
            MakeEpisodeAsync("e3.mkv", introAt: 10, seed: 3),
            MakeEpisodeAsync("e4.mkv", introAt: 30, seed: 4));

        var store = new RivenStateStore(null);
        var season = Guid.NewGuid();
        using var resolver = new RivenStreamResolver(new HttpClientHandlerFactory().Create(), TimeSpan.FromSeconds(10));
        var analyzer = new RivenEpisodeAnalyzer(
            NullLogger<RivenEpisodeAnalyzer>.Instance,
            resolver,
            new RivenFfmpeg(NullLogger<RivenFfmpeg>.Instance, "ffmpeg", _directory.Info.FullName),
            store,
            _segments.Database,
            () => new ChromaprintAnalyzer(NullLogger<ChromaprintAnalyzer>.Instance, new StubFFmpegService(), DatabaseTestHelpers.CreateTempCacheService(), _segments.Database, new PluginConfiguration()),
            null,
            new FakeTimeProvider());
        var settings = new RivenSettings(120, 120, 0.5, 10, 5, 5, new HashSet<string>());

        // The first three episodes build the season reference; each is read for the whole window.
        var first = Episode("e1", season);
        var second = Episode("e2", season);
        var third = Episode("e3", season);
        Assert.Equal(RivenResultKind.WaitingForPartner, (await analyzer.AnalyzeAsync(first, settings, false, CancellationToken.None)).Kind);
        Assert.Equal(RivenResultKind.Intro, (await analyzer.AnalyzeAsync(second, settings, false, CancellationToken.None)).Kind);
        Assert.Equal(RivenResultKind.Intro, (await analyzer.AnalyzeAsync(third, settings, false, CancellationToken.None)).Kind);
        Assert.False(store.GetReference(season)!.Value.Provisional);
        await AssertIntroAsync(first.Id, 20);
        await AssertIntroAsync(second.Id, 45);
        await AssertIntroAsync(third.Id, 10);
        Assert.True(_server.Redirects >= 3);

        // The fourth matches the reference and stops a few seconds after the theme ends. Bytes run
        // ahead of the seconds read by what the sockets buffer (about 18 % of this small file).
        _server.ResetCount("e4.mkv");
        var fourth = Episode("e4", season);
        var result = await analyzer.AnalyzeAsync(fourth, settings, false, CancellationToken.None);

        Assert.Equal(RivenResultKind.Intro, result.Kind);
        await AssertIntroAsync(fourth.Id, 30);
        Assert.InRange(result.SecondsRead, 30 + IntroSeconds, 30 + IntroSeconds + 15);

        var size = new FileInfo(_directory.Join("e4.mkv")).Length;
        var served = _server.BytesServed("e4.mkv");
        _output.WriteLine(FormattableString.Invariant($"read {result.SecondsRead:0.0} s of {EpisodeSeconds} s, served {served} of {size} bytes ({100.0 * served / size:0.0} %)"));
        Assert.True(served < size * 0.75, FormattableString.Invariant($"served {served} of {size} bytes"));
        Assert.True(served > size * 0.25, FormattableString.Invariant($"served {served} of {size} bytes"));

        // Nothing changed: the second look costs one 1-byte request and no ffmpeg run.
        _server.ResetCount("e4.mkv");
        Assert.Equal(RivenResultKind.Unchanged, (await analyzer.AnalyzeAsync(fourth, settings, false, CancellationToken.None)).Kind);
        Assert.Equal(1, _server.BytesServed("e4.mkv"));
    }

    [FactSkipFFmpegTests]
    public async Task AMissingFile_IsACacheMiss_ToRetry()
    {
        var store = new RivenStateStore(null);
        using var resolver = new RivenStreamResolver(new HttpClientHandlerFactory().Create(), TimeSpan.FromSeconds(10));
        var analyzer = new RivenEpisodeAnalyzer(
            NullLogger<RivenEpisodeAnalyzer>.Instance,
            resolver,
            new RivenFfmpeg(NullLogger<RivenFfmpeg>.Instance, "ffmpeg", _directory.Info.FullName),
            store,
            _segments.Database,
            () => throw new InvalidOperationException("no comparison expected"),
            null,
            new FakeTimeProvider());

        var result = await analyzer.AnalyzeAsync(Episode("gone", Guid.NewGuid()), new RivenSettings(120, 120, 0.5, 10, 5, 5, new HashSet<string>()), false, CancellationToken.None);

        Assert.Equal(RivenResultKind.Retry, result.Kind);
        Assert.Equal(RivenFailureKind.CacheMiss, result.Failure);
        Assert.Null(store.GetEpisode(Guid.Empty));
    }

    private async Task AssertIntroAsync(Guid id, double introAt)
    {
        var intro = Assert.Single(await _segments.Database.GetSegmentsAsync(id), s => s.Type == AnalysisMode.Introduction);
        Assert.InRange(TickConversions.ToSeconds(intro.StartTicks), introAt - 2, introAt + 2);
        Assert.InRange(TickConversions.ToSeconds(intro.EndTicks), introAt + IntroSeconds - 2, introAt + IntroSeconds + 2);
    }

    private RivenEpisode Episode(string name, Guid season)
    {
        var strm = _directory.Join(name + ".strm");
        File.WriteAllText(strm, _server.Address + "play/" + name + "?api_key=TEST-SECRET");
        return new RivenEpisode(Guid.NewGuid(), name, season, Guid.NewGuid(), "Show", strm, null, null);
    }

    // A melody, the 25 s theme at introAt, another melody; a busy video track carries most bytes.
    private async Task MakeEpisodeAsync(string name, double introAt, int seed)
    {
        var intro = Path.GetFullPath("../../../audio/big_buck_bunny_intro.mp3");
        var before = introAt.ToString(CultureInfo.InvariantCulture);
        var after = (EpisodeSeconds - introAt - IntroSeconds).ToString(CultureInfo.InvariantCulture);
        var runner = new FFmpegProcessRunner(NullLogger.Instance);
        var filter = string.Create(
            CultureInfo.InvariantCulture,
            $"{Melody(seed, before)}[n1];{Melody(seed + 100, after)}[n2];[1:a]aresample=44100,aformat=channel_layouts=mono[i];[n1][i][n2]concat=n=3:v=0:a=1[a]");
        await runner.RunAsync(
            "ffmpeg",
            [
                "-y", "-v", "error",
                "-f", "lavfi", "-i", string.Create(CultureInfo.InvariantCulture, $"testsrc2=s=320x180:r=25:d={EpisodeSeconds}"),
                "-i", intro,
                "-filter_complex", filter,
                "-map", "0:v", "-map", "[a]",
                "-c:v", "mpeg4", "-b:v", "1500k", "-c:a", "aac", "-b:a", "96k",
                _directory.Join(name),
            ]);
    }

    // A tone that jumps between pitches three times a second in a seed-dependent order: audio
    // that never repeats across episodes the way noise or silence would.
    private static string Melody(int seed, string seconds)
        => string.Create(
            CultureInfo.InvariantCulture,
            $"aevalsrc='0.3*sin(2*PI*t*220*pow(2,mod(floor(t*3)*{(seed * 7) + 3}+floor(t*0.7)*{seed + 1},24)/12))':s=44100:d={seconds}");

    private sealed class HttpClientHandlerFactory
    {
        public System.Net.Http.HttpMessageHandler Create() => new System.Net.Http.SocketsHttpHandler { AllowAutoRedirect = false };
    }

    /// <summary>
    /// /play/NAME answers 302 to /file/NAME.mkv; /file/ serves byte ranges and counts bytes per file.
    /// </summary>
    private sealed class RangeServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private readonly string _root;
        private readonly ConcurrentDictionary<string, long> _served = new();
        private readonly CancellationTokenSource _stop = new();
        private int _redirects;

        public RangeServer(string root)
        {
            _root = root;
            var port = FreePort();
            Address = string.Create(CultureInfo.InvariantCulture, $"http://127.0.0.1:{port}/");
            _listener.Prefixes.Add(Address);
            _listener.Start();
            _ = Task.Run(AcceptAsync);
        }

        public string Address { get; }

        public int Redirects => Volatile.Read(ref _redirects);

        public long BytesServed(string file) => _served.GetValueOrDefault(file);

        public void ResetCount(string file) => _served[file] = 0;

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Close();
            _stop.Dispose();
        }

        private static int FreePort()
        {
            using var socket = new TcpListener(IPAddress.Loopback, 0);
            socket.Start();
            return ((IPEndPoint)socket.LocalEndpoint).Port;
        }

        private async Task AcceptAsync()
        {
            while (!_stop.IsCancellationRequested)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync().ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is HttpListenerException or ObjectDisposedException or InvalidOperationException)
                {
                    return;
                }

                _ = Task.Run(() => ServeAsync(context));
            }
        }

        private async Task ServeAsync(HttpListenerContext context)
        {
            var response = context.Response;
            try
            {
                var path = context.Request.Url!.AbsolutePath;
                if (path.StartsWith("/play/", StringComparison.Ordinal))
                {
                    Interlocked.Increment(ref _redirects);
                    response.StatusCode = 302;
                    response.RedirectLocation = Address + "file/" + path["/play/".Length..] + ".mkv";
                    return;
                }

                var name = path["/file/".Length..];
                var file = Path.Join(_root, name);
                if (!path.StartsWith("/file/", StringComparison.Ordinal) || !File.Exists(file))
                {
                    response.StatusCode = 404;
                    return;
                }

                await using var stream = File.OpenRead(file);
                var length = stream.Length;
                long start = 0, end = length - 1;
                var range = context.Request.Headers["Range"];
                if (range is not null && range.StartsWith("bytes=", StringComparison.Ordinal))
                {
                    var parts = range["bytes=".Length..].Split('-');
                    start = long.Parse(parts[0], CultureInfo.InvariantCulture);
                    if (parts[1].Length > 0)
                    {
                        end = Math.Min(end, long.Parse(parts[1], CultureInfo.InvariantCulture));
                    }

                    response.StatusCode = 206;
                    response.AddHeader("Content-Range", string.Create(CultureInfo.InvariantCulture, $"bytes {start}-{end}/{length}"));
                }

                response.AddHeader("Accept-Ranges", "bytes");
                response.ContentLength64 = end - start + 1;
                stream.Seek(start, SeekOrigin.Begin);
                var buffer = new byte[16 * 1024];
                var remaining = end - start + 1;
                while (remaining > 0)
                {
                    var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, remaining))).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }

                    await response.OutputStream.WriteAsync(buffer.AsMemory(0, read)).ConfigureAwait(false);
                    _served.AddOrUpdate(name, read, (_, total) => total + read);
                    remaining -= read;
                }
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
            {
                // The client hung up: ffmpeg was stopped early.
            }
            finally
            {
                try
                {
                    response.Close();
                }
                catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException or InvalidOperationException)
                {
                    // Already gone.
                }
            }
        }
    }
}
