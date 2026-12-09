// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// Why a STRM episode could not be read. Every kind except <see cref="Unsupported"/> is
/// transient: the episode is tried again later and never recorded as "no intro".
/// </summary>
public enum RivenFailureKind
{
    /// <summary>
    /// Riven answered 404: no cached release right now (<c>cache_miss_action: skip</c>).
    /// </summary>
    CacheMiss,

    /// <summary>
    /// DNS, connection or HTTP failure on the way to Riven or the CDN.
    /// </summary>
    Network,

    /// <summary>
    /// A request or the ffmpeg read did not finish in time.
    /// </summary>
    Timeout,

    /// <summary>
    /// The stream ended before the window was read: a broken download, not a short episode.
    /// </summary>
    IncompleteRead,

    /// <summary>
    /// ffmpeg produced no fingerprint points.
    /// </summary>
    EmptyFingerprint,

    /// <summary>
    /// The .strm file holds no http(s) address. Not retried.
    /// </summary>
    Unsupported,
}
