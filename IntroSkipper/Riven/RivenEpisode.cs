// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// A STRM episode as the Riven path sees it.
/// </summary>
/// <param name="Id">The episode's item id.</param>
/// <param name="Name">Display name for the log, such as <c>The Office S05E08</c>.</param>
/// <param name="SeasonId">The season the reference is stored under.</param>
/// <param name="SeriesId">The series.</param>
/// <param name="SeriesName">The series name, for the per-series credits switch.</param>
/// <param name="Path">The .strm file.</param>
/// <param name="ShortcutPath">Jellyfin's stored shortcut target, the fallback when the file cannot be read.</param>
/// <param name="PreviousSeasonId">The season before, whose reference may be tried while this one has none.</param>
internal sealed record RivenEpisode(
    Guid Id,
    string Name,
    Guid SeasonId,
    Guid SeriesId,
    string SeriesName,
    string Path,
    string? ShortcutPath,
    Guid? PreviousSeasonId);
