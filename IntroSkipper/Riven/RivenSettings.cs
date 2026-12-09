// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Configuration;

namespace IntroSkipper.Riven;

/// <summary>
/// The settings the Riven path reads, taken from the plugin configuration once per analysis.
/// </summary>
/// <param name="MaximumReadSeconds">The cap on seconds read for an intro.</param>
/// <param name="ReferenceWindowSeconds">The window read from an episode that has no reference to match.</param>
/// <param name="MatchThreshold">The share of reference points that counts as found.</param>
/// <param name="MaximumBitDifferences">Bits two points may differ in and still match.</param>
/// <param name="StopBufferSeconds">Seconds read past the end of a match before stopping.</param>
/// <param name="CheckIntervalSeconds">Seconds of new audio between two progressive checks.</param>
/// <param name="CreditsSeries">Series names or ids whose credits are analyzed.</param>
internal sealed record RivenSettings(
    double MaximumReadSeconds,
    double ReferenceWindowSeconds,
    double MatchThreshold,
    int MaximumBitDifferences,
    double StopBufferSeconds,
    double CheckIntervalSeconds,
    IReadOnlySet<string> CreditsSeries)
{
    /// <summary>
    /// Reads the settings from the plugin configuration, clamped to sane ranges.
    /// </summary>
    /// <param name="config">The configuration.</param>
    /// <returns>The settings.</returns>
    internal static RivenSettings From(PluginConfiguration config) => new(
        Math.Clamp(config.RivenMaximumReadSeconds, 30, 1200),
        Math.Clamp(config.RivenReferenceWindowSeconds, 60, 1200),
        Math.Clamp(config.RivenMatchThreshold, 0.2, 0.95),
        Math.Clamp(config.RivenMaximumBitDifferences, 0, 16),
        Math.Clamp(config.RivenStopBufferSeconds, 0, 60),
        5,
        config.RivenCreditsSeries
            .Split([',', '\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase));

    /// <summary>
    /// Whether credits are analyzed for a series.
    /// </summary>
    /// <param name="episode">An episode of the series.</param>
    /// <returns><see langword="true"/> when the series is listed by name or id.</returns>
    internal bool CreditsEnabled(RivenEpisode episode)
        => CreditsSeries.Contains(episode.SeriesName) || CreditsSeries.Contains(episode.SeriesId.ToString("N")) || CreditsSeries.Contains(episode.SeriesId.ToString());
}
