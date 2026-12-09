// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Numerics;
using IntroSkipper.Data;

namespace IntroSkipper.Riven;

/// <summary>
/// Slides a season's theme fingerprint over an episode's fingerprint. Unlike the pairwise
/// comparison, which needs exact point matches to seed its search, the slide scores every
/// alignment by the share of points within a few bits of the reference, so an episode whose theme
/// has a different mix (around 75 % of points matching in the measurements) is still found.
/// </summary>
internal static class IntroMatcher
{
    /// <summary>
    /// How far below the best share another alignment may score and still be chosen for matching
    /// the end of the theme better.
    /// </summary>
    internal const double EndPreferenceMargin = 0.05;

    /// <summary>
    /// Finds the alignment of <paramref name="reference"/> inside <paramref name="target"/> where
    /// the most points match. Only alignments where the whole reference fits are scored, so a theme
    /// that has only begun in a growing prefix is never reported early.
    /// </summary>
    /// <remarks>
    /// Some episodes play a longer cut of the theme with one phrase twice (The Office S05E08,
    /// S05E10, S05E12: an 11 s block repeats). Then two alignments, one phrase apart, score about
    /// the same: the early one matches the start of the reference, the late one its end. Of
    /// alignments that overlap the best one and score within <see cref="EndPreferenceMargin"/>
    /// of it, the one matching the last quarter of the reference best wins, because the skip has
    /// to land where the theme ends.
    /// </remarks>
    /// <param name="reference">The season's theme fingerprint.</param>
    /// <param name="target">The episode's fingerprint.</param>
    /// <param name="maximumBitDifferences">Bits two points may differ in and still match.</param>
    /// <returns>The best alignment, or <see langword="null"/> when the reference does not fit yet.</returns>
    internal static ReferenceMatch? FindBest(ReadOnlySpan<uint> reference, ReadOnlySpan<uint> target, int maximumBitDifferences)
    {
        if (reference.Length == 0 || target.Length < reference.Length)
        {
            return null;
        }

        var offsets = target.Length - reference.Length + 1;
        var counts = new int[offsets];
        var endCounts = new int[offsets];
        var endStart = reference.Length - Math.Max(1, reference.Length / 4);
        var bestOffset = 0;
        for (var offset = 0; offset < offsets; offset++)
        {
            var window = target.Slice(offset, reference.Length);
            for (var i = 0; i < reference.Length; i++)
            {
                if (BitOperations.PopCount(reference[i] ^ window[i]) <= maximumBitDifferences)
                {
                    counts[offset]++;
                    if (i >= endStart)
                    {
                        endCounts[offset]++;
                    }
                }
            }

            if (counts[offset] > counts[bestOffset])
            {
                bestOffset = offset;
            }
        }

        var floor = counts[bestOffset] - (EndPreferenceMargin * reference.Length);
        var chosen = bestOffset;
        var first = Math.Max(0, bestOffset - reference.Length + 1);
        var last = Math.Min(offsets - 1, bestOffset + reference.Length - 1);
        for (var offset = first; offset <= last; offset++)
        {
            if (counts[offset] >= floor
                && (endCounts[offset] > endCounts[chosen] || (endCounts[offset] == endCounts[chosen] && counts[offset] > counts[chosen])))
            {
                chosen = offset;
            }
        }

        return new ReferenceMatch(chosen, reference.Length, (double)counts[chosen] / reference.Length);
    }

    /// <summary>
    /// Decides whether a progressive read may stop: the reference is found with at least
    /// <paramref name="threshold"/> of its points matching, <paramref name="bufferPoints"/> more
    /// points have arrived after it, and no later alignment that overlaps it can still reach the
    /// best share less <see cref="EndPreferenceMargin"/>, so neither a better alignment nor one
    /// <see cref="FindBest"/> would prefer for matching the theme's end is still coming.
    /// </summary>
    /// <param name="reference">The season's theme fingerprint.</param>
    /// <param name="prefix">The fingerprint read so far.</param>
    /// <param name="maximumBitDifferences">Bits two points may differ in and still match.</param>
    /// <param name="threshold">The share of matching points that counts as found.</param>
    /// <param name="bufferPoints">Points that must follow the match.</param>
    /// <returns>The match when the read may stop; otherwise <see langword="null"/>.</returns>
    internal static ReferenceMatch? FoundComplete(ReadOnlySpan<uint> reference, ReadOnlySpan<uint> prefix, int maximumBitDifferences, double threshold, int bufferPoints)
    {
        if (FindBest(reference, prefix, maximumBitDifferences) is not { } match
            || match.Fraction < threshold
            || prefix.Length < match.Offset + match.Length + bufferPoints)
        {
            return null;
        }

        // An alignment that does not fit yet scores at most its matches so far plus every point
        // still to come. Only alignments overlapping the match compete; one past its end is a
        // different place in the episode.
        var floor = (FindBestShare(reference, prefix, maximumBitDifferences) - EndPreferenceMargin) * reference.Length;
        var last = Math.Min(match.Offset + reference.Length - 1, prefix.Length - 1);
        for (var offset = prefix.Length - reference.Length + 1; offset <= last; offset++)
        {
            var available = prefix.Length - offset;
            var count = 0;
            for (var i = 0; i < available; i++)
            {
                if (BitOperations.PopCount(reference[i] ^ prefix[offset + i]) <= maximumBitDifferences)
                {
                    count++;
                }
            }

            if (count + (reference.Length - available) >= floor)
            {
                return null;
            }
        }

        return match;
    }

    // The highest share of any complete alignment, before the end preference.
    private static double FindBestShare(ReadOnlySpan<uint> reference, ReadOnlySpan<uint> target, int maximumBitDifferences)
    {
        var best = 0;
        for (var offset = 0; offset + reference.Length <= target.Length; offset++)
        {
            var count = 0;
            for (var i = 0; i < reference.Length; i++)
            {
                if (BitOperations.PopCount(reference[i] ^ target[offset + i]) <= maximumBitDifferences)
                {
                    count++;
                }
            }

            best = Math.Max(best, count);
        }

        return (double)best / reference.Length;
    }

    /// <summary>
    /// Converts seconds to the index of the fingerprint point that covers them.
    /// </summary>
    /// <param name="seconds">Seconds from the fingerprint's start.</param>
    /// <returns>The point index.</returns>
    internal static int ToPoint(double seconds) => (int)Math.Round(seconds / ChromaprintConstants.SampleDuration);
}
