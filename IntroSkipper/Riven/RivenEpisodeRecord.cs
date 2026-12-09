// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// The result the Riven path recorded for one episode.
/// </summary>
public sealed class RivenEpisodeRecord
{
    /// <summary>
    /// Gets or sets the analysis identity (<see cref="RivenIdentity"/>) the result belongs to.
    /// </summary>
    public string Identity { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the outcome: <c>Intro</c> or <c>NoIntro</c>.
    /// </summary>
    public string Outcome { get; set; } = string.Empty;

    /// <summary>
    /// Gets or sets the intro start in seconds, when found.
    /// </summary>
    public double? IntroStart { get; set; }

    /// <summary>
    /// Gets or sets the intro end in seconds, when found.
    /// </summary>
    public double? IntroEnd { get; set; }

    /// <summary>
    /// Gets or sets the share of reference points that matched.
    /// </summary>
    public double? Confidence { get; set; }

    /// <summary>
    /// Gets or sets the probed duration in seconds.
    /// </summary>
    public double Duration { get; set; }

    /// <summary>
    /// Gets or sets the seconds of audio read for the intro.
    /// </summary>
    public double SecondsRead { get; set; }

    /// <summary>
    /// Gets or sets the estimated bytes downloaded for the intro (seconds read times bit rate).
    /// </summary>
    public long? BytesRead { get; set; }

    /// <summary>
    /// Gets or sets when the result was recorded.
    /// </summary>
    public DateTime AnalyzedUtc { get; set; }
}
