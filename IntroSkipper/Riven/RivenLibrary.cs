// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using Jellyfin.Data.Enums;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.TV;
using MediaBrowser.Controller.Library;

namespace IntroSkipper.Riven;

/// <summary>
/// Finds the episodes the Riven path analyzes: the ones after the episode that starts playing,
/// across season boundaries, and those of a season or series a manual request names.
/// </summary>
/// <param name="libraryManager">Library manager.</param>
internal sealed class RivenLibrary(ILibraryManager libraryManager)
{
    /// <summary>
    /// The episodes that follow <paramref name="current"/> in series order: season by season,
    /// episode by episode, so the finale of one season is followed by the first episode of the
    /// next. Specials (season 0) and episodes without numbers are not part of the order.
    /// </summary>
    /// <param name="episodes">The series' episodes, in any order.</param>
    /// <param name="current">The episode that starts playing.</param>
    /// <param name="count">How many to return.</param>
    /// <returns>Up to <paramref name="count"/> episodes; none when the current one is not in the order.</returns>
    internal static IReadOnlyList<EpisodePosition> Next(IEnumerable<EpisodePosition> episodes, Guid current, int count)
    {
        var ordered = Order(episodes);
        var index = ordered.FindIndex(episode => episode.Id == current);
        return index < 0 || count <= 0 ? [] : [.. ordered.Skip(index + 1).Take(count)];
    }

    /// <summary>
    /// The season before the episode's season in series order, skipping specials.
    /// </summary>
    /// <param name="episodes">The series' episodes.</param>
    /// <param name="episode">The episode.</param>
    /// <returns>The previous season's id, or <see langword="null"/> for the first season.</returns>
    internal static Guid? PreviousSeason(IEnumerable<EpisodePosition> episodes, EpisodePosition episode)
        => Order(episodes)
            .Where(other => other.Season > 0 && other.Season < episode.Season)
            .Select(other => (Guid?)other.SeasonId)
            .LastOrDefault();

    /// <summary>
    /// Reads a library item.
    /// </summary>
    /// <param name="id">The item id.</param>
    /// <returns>The item, or <see langword="null"/>.</returns>
    internal BaseItem? Get(Guid id) => id == Guid.Empty ? null : libraryManager.GetItemById(id);

    /// <summary>
    /// The real (not virtual) episodes below a series, season or folder.
    /// </summary>
    /// <param name="ancestorId">The series or season.</param>
    /// <returns>The episodes.</returns>
    internal IReadOnlyList<Episode> EpisodesBelow(Guid ancestorId)
        => [.. libraryManager.GetItemList(new InternalItemsQuery
        {
            AncestorIds = [ancestorId],
            IncludeItemTypes = [BaseItemKind.Episode],
            IsVirtualItem = false,
            Recursive = true,
        }).OfType<Episode>()];

    /// <summary>
    /// The .strm episodes that follow <paramref name="current"/>.
    /// </summary>
    /// <param name="current">The episode that starts playing.</param>
    /// <param name="count">How many episodes to look ahead.</param>
    /// <returns>The following episodes that are .strm files, in order.</returns>
    internal IReadOnlyList<Episode> NextStrmEpisodes(Episode current, int count)
    {
        var episodes = EpisodesBelow(current.SeriesId);
        var next = Next(episodes.Select(Position), current.Id, count).Select(position => position.Id).ToHashSet();
        return [.. episodes.Where(episode => next.Contains(episode.Id) && StrmTarget.IsStrm(episode)).OrderBy(episode => episode.ParentIndexNumber).ThenBy(episode => episode.IndexNumber)];
    }

    /// <summary>
    /// Describes an episode for the analyzer.
    /// </summary>
    /// <param name="episode">The episode.</param>
    /// <returns>The description.</returns>
    internal RivenEpisode Describe(Episode episode)
    {
        var siblings = EpisodesBelow(episode.SeriesId).Select(Position).ToList();
        var name = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{episode.SeriesName} S{episode.ParentIndexNumber ?? 0:00}E{episode.IndexNumber ?? 0:00}");
        return new RivenEpisode(
            episode.Id,
            name,
            episode.SeasonId,
            episode.SeriesId,
            episode.SeriesName ?? string.Empty,
            episode.Path,
            episode.ShortcutPath,
            PreviousSeason(siblings, Position(episode)));
    }

    private static EpisodePosition Position(Episode episode)
        => new(episode.Id, episode.SeasonId, episode.ParentIndexNumber ?? -1, episode.IndexNumber ?? -1);

    private static List<EpisodePosition> Order(IEnumerable<EpisodePosition> episodes)
        => [.. episodes.Where(episode => episode.Season > 0 && episode.Number >= 0).OrderBy(episode => episode.Season).ThenBy(episode => episode.Number)];
}
