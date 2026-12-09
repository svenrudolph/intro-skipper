// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Manager;
using Jellyfin.Database.Implementations.Enums;
using MediaBrowser.Controller.Library;
using MediaBrowser.Controller.MediaSegments;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Leaves one intro per episode. Jellyfin keeps every provider's segments side by side, so an
/// episode TheIntroDB already covered would show two Intro segments, often at different times
/// when Riven serves another cut. Once Intro Skipper's own Intro segment for the episode is in
/// Jellyfin, this removes the other providers' Intro segments of that episode. Other segment types
/// and episodes without an Intro Skipper intro are left alone, so TheIntroDB stays the fallback for
/// episodes not analyzed yet.
/// </summary>
/// <remarks>
/// A provider can add its segments again on a later media segment scan, so the Riven path calls this
/// after each analysis and again when the episode or one before it starts playing.
/// </remarks>
/// <param name="segmentManager">Jellyfin's media segment manager.</param>
/// <param name="libraryManager">Library manager.</param>
/// <param name="segmentStore">Intro Skipper's own rows in Jellyfin's table.</param>
/// <param name="logger">Logger.</param>
internal sealed partial class ForeignIntroSuppressor(
    IMediaSegmentManager segmentManager,
    ILibraryManager libraryManager,
    IJellyfinSegmentStore segmentStore,
    ILogger<ForeignIntroSuppressor> logger)
{
    /// <summary>
    /// Removes other providers' Intro segments of an item when Intro Skipper's own Intro segment
    /// is in Jellyfin.
    /// </summary>
    /// <param name="itemId">The episode.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The number of segments removed, or -1 when Intro Skipper's own intro is not in Jellyfin (yet).</returns>
    internal async Task<int> RemoveForeignIntrosAsync(Guid itemId, CancellationToken cancellationToken)
    {
        var item = libraryManager.GetItemById(itemId);
        if (item is null)
        {
            return 0;
        }

        var own = await segmentStore.GetOwnSegmentsAsync(itemId, cancellationToken).ConfigureAwait(false);
        if (!own.Any(segment => segment.Type == MediaSegmentType.Intro))
        {
            return -1;
        }

        var ownIds = own.Select(segment => segment.Id).ToHashSet();
        var all = await segmentManager.GetSegmentsAsync(item, [MediaSegmentType.Intro], libraryManager.GetLibraryOptions(item), filterByProvider: false).ConfigureAwait(false);
        var removed = 0;
        foreach (var segment in all.Where(segment => !ownIds.Contains(segment.Id)))
        {
            await segmentManager.DeleteSegmentAsync(segment.Id).ConfigureAwait(false);
            removed++;
        }

        if (removed > 0)
        {
            LogRemoved(logger, removed, itemId);
        }

        return removed;
    }

    /// <summary>
    /// Like <see cref="RemoveForeignIntrosAsync"/>, but waits for the projection worker to push
    /// a just-written intro to Jellyfin, checking a few times.
    /// </summary>
    /// <param name="itemId">The episode.</param>
    /// <param name="delay">The wait between two checks.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>A task that completes when done or given up.</returns>
    internal async Task RemoveWhenMirroredAsync(Guid itemId, TimeSpan delay, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 6; attempt++)
        {
            if (await RemoveForeignIntrosAsync(itemId, cancellationToken).ConfigureAwait(false) >= 0)
            {
                return;
            }

            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: removed {Count} Intro segment(s) of other providers from {ItemId}")]
    private static partial void LogRemoved(ILogger logger, int count, Guid itemId);
}
