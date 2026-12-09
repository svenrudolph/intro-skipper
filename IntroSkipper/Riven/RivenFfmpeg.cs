// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using IntroSkipper.FFmpeg;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Reads resolved STRM streams with jellyfin-ffmpeg. A progressive read decodes the audio to
/// 11025 Hz mono PCM on ffmpeg's standard output, which only the bytes it needs are downloaded
/// for, and fingerprints the PCM received so far with a second, local ffmpeg run. Fingerprinting
/// the whole prefix every time gives the same points one chromaprint run over the prefix would,
/// with no seam where two windows meet. The download stops when the caller's condition holds.
/// </summary>
/// <param name="logger">Logger.</param>
/// <param name="ffmpegPath">ffmpeg executable; <see langword="null"/> reads Jellyfin's encoder path.</param>
/// <param name="tempDirectory">Directory for the PCM spool; <see langword="null"/> uses the system temp directory.</param>
internal sealed partial class RivenFfmpeg(ILogger<RivenFfmpeg> logger, string? ffmpegPath = null, string? tempDirectory = null) : IRivenMediaReader
{
    private const int SampleRate = 11025;
    private const int BytesPerSecond = SampleRate * 2;
    private const int StderrCapBytes = 16 * 1024;

    // ffmpeg's network read timeout, in microseconds: a stalled CDN fails the read instead of
    // hanging until the process timeout.
    private const string ReadTimeoutMicroseconds = "30000000";

    private readonly ILogger<RivenFfmpeg> _logger = logger;
    private readonly FFmpegProcessRunner _runner = new(logger);

    private string FfmpegPath => ffmpegPath ?? Plugin.Instance?.FFmpegPath ?? "ffmpeg";

    /// <inheritdoc />
    public async Task<StreamProbe> ProbeAsync(Uri address, CancellationToken cancellationToken)
    {
        string[] args =
        [
            "-v", "error",
            "-rw_timeout", ReadTimeoutMicroseconds,
            "-show_entries", "format=duration,bit_rate",
            "-of", "default=noprint_wrappers=1",
            address.AbsoluteUri,
        ];

        ProcessCapture capture;
        try
        {
            capture = await _runner.RunCapturedAsync(FfprobePath(FfmpegPath), args, 64 * 1024, 1024, 60 * 1000, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            throw new RivenStreamException(RivenFailureKind.Timeout, $"ffprobe of {RivenSecrets.DescribeHost(address)} timed out");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new RivenStreamException(RivenFailureKind.Network, $"ffprobe of {RivenSecrets.DescribeHost(address)} could not run ({ex.GetType().Name})");
        }

        var probe = ParseProbe(Encoding.UTF8.GetString(capture.Stdout.Span));
        if (probe is null)
        {
            throw new RivenStreamException(RivenFailureKind.Network, $"ffprobe of {RivenSecrets.DescribeHost(address)} reported no duration (exit {capture.ExitCode}): {Tail(capture.Stderr)}");
        }

        return probe;
    }

    /// <inheritdoc />
    public async Task<ProgressiveRead> ReadAsync(
        Uri address,
        double start,
        double maximumSeconds,
        double checkInterval,
        Func<uint[], bool>? shouldStop,
        CancellationToken cancellationToken)
    {
        var spool = Path.Join(tempDirectory ?? Path.GetTempPath(), "introskipper-riven-" + Guid.NewGuid().ToString("N") + ".pcm");
        List<string> args =
        [
            "-hide_banner", "-nostdin", "-loglevel", "error",
            "-rw_timeout", ReadTimeoutMicroseconds,
        ];
        if (start > 0)
        {
            args.AddRange(["-ss", start.ToString("0.###", CultureInfo.InvariantCulture)]);
        }

        args.AddRange(
        [
            "-i", address.AbsoluteUri,

            // The first audio stream, not ffmpeg's pick by channel count, so every release of a
            // season is read the same way (in multi-language releases usually the original).
            "-map", "0:a:0",
            "-vn", "-sn", "-dn",
            "-t", maximumSeconds.ToString("0.###", CultureInfo.InvariantCulture),
            "-ac", "1", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture),
            "-f", "s16le", "pipe:1",
        ]);

        // Wide enough for a slow CDN; a stalled one fails earlier through -rw_timeout.
        var timeout = (int)Math.Min(int.MaxValue, ((maximumSeconds * 4) + 120) * 1000);
        try
        {
            var ((bytes, stopped, stderr), exitCode) = await _runner.RunStreamingAsync(
                FfmpegPath,
                args,
                (stdout, stderrStream, kill) => SpoolAsync(stdout, stderrStream, kill, spool, checkInterval, shouldStop, cancellationToken),
                timeout,
                cancellationToken).ConfigureAwait(false);

            var seconds = (double)bytes / BytesPerSecond;
            var complete = seconds >= maximumSeconds - 1;
            if (!stopped && exitCode != 0 && !complete)
            {
                throw new RivenStreamException(RivenFailureKind.IncompleteRead, $"ffmpeg stopped after {seconds:0.#} s of {RivenSecrets.DescribeHost(address)} (exit {exitCode}): {Tail(stderr)}");
            }

            var points = bytes > 0 ? await FingerprintSpoolAsync(spool, cancellationToken).ConfigureAwait(false) : [];
            if (points.Length == 0)
            {
                throw new RivenStreamException(RivenFailureKind.EmptyFingerprint, $"No fingerprint from {seconds:0.#} s of {RivenSecrets.DescribeHost(address)}: {Tail(stderr)}");
            }

            return new ProgressiveRead(points, seconds, stopped, !stopped && !complete);
        }
        catch (TimeoutException)
        {
            throw new RivenStreamException(RivenFailureKind.Timeout, $"Reading {RivenSecrets.DescribeHost(address)} timed out");
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            throw new RivenStreamException(RivenFailureKind.Network, $"Reading {RivenSecrets.DescribeHost(address)} failed ({ex.GetType().Name})");
        }
        finally
        {
            TryDelete(spool);
        }
    }

    /// <summary>
    /// Parses ffprobe's <c>key=value</c> lines.
    /// </summary>
    /// <param name="output">ffprobe's standard output.</param>
    /// <returns>The probe, or <see langword="null"/> without a positive duration.</returns>
    internal static StreamProbe? ParseProbe(string output)
    {
        double? duration = null;
        long? bitRate = null;
        foreach (var line in output.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = line.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                continue;
            }

            var value = line[(separator + 1)..];
            switch (line[..separator])
            {
                case "duration" when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) && seconds > 0:
                    duration = seconds;
                    break;
                case "bit_rate" when long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var rate) && rate > 0:
                    bitRate = rate;
                    break;
            }
        }

        return duration is { } d ? new StreamProbe(d, bitRate) : null;
    }

    private static string FfprobePath(string ffmpeg)
    {
        var extension = Path.GetExtension(ffmpeg);
        var candidate = Path.ChangeExtension(ffmpeg, null) + "probe" + extension;
        if (File.Exists(candidate))
        {
            return candidate;
        }

        var directory = Path.GetDirectoryName(ffmpeg);
        return string.IsNullOrEmpty(directory) ? "ffprobe" + extension : Path.Join(directory, "ffprobe" + extension);
    }

    // The last line ffmpeg logged, masked: enough to tell a 404 from a DNS failure.
    private static string Tail(string stderr)
    {
        var lines = stderr.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return lines.Length == 0 ? "no output" : RivenSecrets.MaskAddresses(lines[^1]);
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Left for Jellyfin's temp cleanup.
        }
    }

    private async Task<(long Bytes, bool Stopped, string Stderr)> SpoolAsync(
        Stream stdout,
        Stream stderr,
        Action kill,
        string spool,
        double checkInterval,
        Func<uint[], bool>? shouldStop,
        CancellationToken cancellationToken)
    {
        var stderrTask = ReadCappedAsync(stderr);
        long bytes = 0;
        var stopped = false;
        var nextCheck = (long)(checkInterval * BytesPerSecond);
        var file = new FileStream(spool, FileMode.Create, FileAccess.Write, FileShare.Read, 64 * 1024, useAsync: true);
        await using (file.ConfigureAwait(false))
        {
            var buffer = new byte[64 * 1024];
            int read;
            while ((read = await stdout.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
            {
                if (stopped)
                {
                    continue;
                }

                try
                {
                    await file.WriteAsync(buffer.AsMemory(0, read), CancellationToken.None).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    // A full or broken temp disk: stop ffmpeg, or it blocks on the pipe until the timeout.
                    kill();
                    throw;
                }

                bytes += read;
                if (shouldStop is null || bytes < nextCheck)
                {
                    continue;
                }

                nextCheck = bytes + (long)(checkInterval * BytesPerSecond);
                try
                {
                    await file.FlushAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (IOException)
                {
                    kill();
                    throw;
                }

                uint[] points;
                try
                {
                    points = await FingerprintSpoolAsync(spool, cancellationToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
                {
                    // A failed check only delays the decision to the next one or the end.
                    LogCheckFailed(_logger, ex);
                    continue;
                }

                if (points.Length > 0 && shouldStop(points))
                {
                    stopped = true;
                    kill();
                }
            }
        }

        return (bytes, stopped, await stderrTask.ConfigureAwait(false));
    }

    private static async Task<string> ReadCappedAsync(Stream stream)
    {
        using var sink = new MemoryStream();
        var buffer = new byte[4096];
        int read;
        while ((read = await stream.ReadAsync(buffer, CancellationToken.None).ConfigureAwait(false)) > 0)
        {
            if (sink.Length < StderrCapBytes)
            {
                await sink.WriteAsync(buffer.AsMemory(0, Math.Min(read, StderrCapBytes - (int)sink.Length))).ConfigureAwait(false);
            }
        }

        return Encoding.UTF8.GetString(sink.GetBuffer(), 0, (int)sink.Length);
    }

    // Fingerprints the PCM spooled so far. Local and fast: five minutes of audio take well under
    // a second. A trailing odd byte from a partial write is left out by the sample count.
    private async Task<uint[]> FingerprintSpoolAsync(string spool, CancellationToken cancellationToken)
    {
        var length = new FileInfo(spool).Length & ~1L;
        var seconds = (double)length / BytesPerSecond;
        string[] args =
        [
            "-hide_banner", "-loglevel", "error",
            "-f", "s16le", "-ar", SampleRate.ToString(CultureInfo.InvariantCulture), "-ac", "1",
            "-t", seconds.ToString("0.######", CultureInfo.InvariantCulture),
            "-i", spool,
            "-f", "chromaprint", "-fp_format", "raw", "-",
        ];

        var raw = await _runner.RunAsync(FfmpegPath, args, 60 * 1000, cancellationToken).ConfigureAwait(false);
        return raw.Length % 4 == 0 ? MemoryMarshal.Cast<byte, uint>(raw).ToArray() : [];
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Riven: a progressive fingerprint check failed; continuing")]
    private static partial void LogCheckFailed(ILogger logger, Exception exception);
}
