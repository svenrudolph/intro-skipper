// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// The outcomes a <see cref="RivenEpisodeRecord"/> holds.
/// </summary>
internal static class RivenOutcomes
{
    /// <summary>
    /// An intro was found and written.
    /// </summary>
    internal const string Intro = "Intro";

    /// <summary>
    /// The window was read completely and held no intro.
    /// </summary>
    internal const string NoIntro = "NoIntro";
}
