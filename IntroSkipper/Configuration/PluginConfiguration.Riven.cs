// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Configuration;

/// <summary>
/// Settings of the Riven path, which analyzes .strm episodes just in time (<c>docs/riven.md</c>).
/// Kept in their own file so merges from upstream do not touch them. None of them affects the
/// regular passes, which never analyze .strm episodes.
/// </summary>
public partial class PluginConfiguration
{
    /// <summary>
    /// Gets or sets a value indicating whether .strm episodes are analyzed when an earlier episode
    /// of their series starts playing.
    /// </summary>
    public bool RivenEnabled { get; set; }

    /// <summary>
    /// Gets or sets how many episodes after the one that starts playing are analyzed.
    /// </summary>
    public int RivenLookahead { get; set; } = 2;

    /// <summary>
    /// Gets or sets the most seconds read from the start of an episode while looking for its intro.
    /// </summary>
    public int RivenMaximumReadSeconds { get; set; } = 300;

    /// <summary>
    /// Gets or sets the seconds read from an episode whose season has no theme reference yet.
    /// </summary>
    public int RivenReferenceWindowSeconds { get; set; } = 300;

    /// <summary>
    /// Gets or sets the share of theme fingerprint points that must match for an intro.
    /// </summary>
    public double RivenMatchThreshold { get; set; } = 0.5;

    /// <summary>
    /// Gets or sets the bits two fingerprint points may differ in and still match.
    /// </summary>
    public int RivenMaximumBitDifferences { get; set; } = 10;

    /// <summary>
    /// Gets or sets the seconds read past the end of a matched theme before the read stops.
    /// </summary>
    public int RivenStopBufferSeconds { get; set; } = 5;

    /// <summary>
    /// Gets or sets the Premiumize API key the fair-use guard reads <c>limit_used</c> with.
    /// Empty turns the guard off.
    /// </summary>
    public string RivenPremiumizeApiKey { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the Premiumize <c>limit_used</c> (0 to 1) at which analysis pauses.
    /// </summary>
    public double RivenFairUseThreshold { get; set; } = 0.5;

    /// <summary>
    /// Gets or sets the series (names or ids, comma or line separated) whose credits are analyzed
    /// by reading the end of each episode. Empty analyzes no credits.
    /// </summary>
    public string RivenCreditsSeries { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets a value indicating whether other providers' Intro segments are removed from an
    /// episode once the Riven path has written one, so each episode has one intro to skip.
    /// </summary>
    public bool RivenRemoveOtherIntroSegments { get; set; } = true;

    /// <summary>
    /// Gets or sets the minutes before a failed episode is tried again; doubled after each failure.
    /// </summary>
    public int RivenRetryMinutes { get; set; } = 60;

    /// <summary>
    /// Gets or sets a value indicating whether the probed duration is written back to Jellyfin
    /// when the item has none, so other providers can use it.
    /// </summary>
    public bool RivenWriteRuntime { get; set; }
}
