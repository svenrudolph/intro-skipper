// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// A season's theme fingerprint.
/// </summary>
internal sealed class RivenSeasonReference
{
    /// <summary>
    /// Gets or sets the episode the theme was cut from.
    /// </summary>
    public Guid SourceEpisodeId { get; set; }

    /// <summary>
    /// Gets or sets the theme's chromaprint points as little-endian base64.
    /// </summary>
    public string Points { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets when the reference was built.
    /// </summary>
    public DateTime CreatedUtc { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the reference comes from only two episodes. A
    /// variant of the theme in one of them (a recut, a repeated phrase) can leave it short, so
    /// the next episode is still compared with both and the best pair wins.
    /// </summary>
    public bool Provisional { get; set; }
}
