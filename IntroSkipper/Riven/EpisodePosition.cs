// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// An episode's place in its series.
/// </summary>
/// <param name="Id">The episode.</param>
/// <param name="SeasonId">Its season.</param>
/// <param name="Season">The season number.</param>
/// <param name="Number">The episode number.</param>
internal readonly record struct EpisodePosition(Guid Id, Guid SeasonId, int Season, int Number);
