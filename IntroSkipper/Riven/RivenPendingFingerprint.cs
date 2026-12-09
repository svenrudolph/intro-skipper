// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// An episode's opening fingerprint kept until a second episode of its season arrives to be
/// compared with.
/// </summary>
internal sealed class RivenPendingFingerprint
{
    /// <summary>
    /// Gets or sets the episode.
    /// </summary>
    public Guid EpisodeId { get; set; }

    /// <summary>
    /// Gets or sets the identity the fingerprint was read under.
    /// </summary>
    public string Identity { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the probed duration in seconds.
    /// </summary>
    public double Duration { get; set; }

    /// <summary>
    /// Gets or sets the chromaprint points as little-endian base64.
    /// </summary>
    public string Points { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets when it was read.
    /// </summary>
    public DateTime CreatedUtc { get; set; }
}
