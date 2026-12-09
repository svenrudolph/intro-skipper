// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// Reads resolved STRM streams with ffmpeg. Separated from the analyzer so its decisions can be
/// tested without a network.
/// </summary>
internal interface IRivenMediaReader
{
    /// <summary>
    /// Probes the container duration and bit rate.
    /// </summary>
    /// <param name="address">The resolved address.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Duration and bit rate.</returns>
    /// <exception cref="RivenStreamException">The probe failed or reported no duration.</exception>
    Task<StreamProbe> ProbeAsync(Uri address, CancellationToken cancellationToken);

    /// <summary>
    /// Decodes audio from <paramref name="start"/> for at most <paramref name="maximumSeconds"/>,
    /// fingerprinting what has arrived every <paramref name="checkInterval"/> seconds and stopping
    /// ffmpeg, and so the download, as soon as <paramref name="shouldStop"/> returns true.
    /// </summary>
    /// <param name="address">The resolved address.</param>
    /// <param name="start">Where to start, in seconds; read with <c>-ss</c>, which seeks by HTTP range.</param>
    /// <param name="maximumSeconds">The cap on seconds read.</param>
    /// <param name="checkInterval">Seconds of new audio between two checks.</param>
    /// <param name="shouldStop">Given the fingerprint so far, whether to stop; <see langword="null"/> reads the whole window.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The fingerprint of what was read.</returns>
    /// <exception cref="RivenStreamException">The read broke off, timed out or produced no fingerprint.</exception>
    Task<ProgressiveRead> ReadAsync(
        Uri address,
        double start,
        double maximumSeconds,
        double checkInterval,
        Func<uint[], bool>? shouldStop,
        CancellationToken cancellationToken);
}
