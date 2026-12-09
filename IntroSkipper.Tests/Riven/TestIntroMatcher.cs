// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Linq;
using IntroSkipper.Data;
using IntroSkipper.Riven;
using Xunit;

namespace IntroSkipper.Tests;

public class TestIntroMatcher
{
    [Fact]
    public void FindBest_FindsAThemeWithADifferentMix()
    {
        var random = new Random(7);
        var theme = RandomPoints(random, 180);
        var episode = RandomPoints(random, 2400);

        // A quarter of the theme's points are replaced, the rest carry up to 3 flipped bits:
        // what a different mix of the same theme looks like (match about 0.75).
        for (var i = 0; i < theme.Length; i++)
        {
            episode[1000 + i] = i % 4 == 0 ? (uint)random.Next() : FlipBits(random, theme[i], 3);
        }

        var match = IntroMatcher.FindBest(theme, episode, 10);

        Assert.NotNull(match);
        Assert.Equal(1000, match.Value.Offset);
        Assert.InRange(match.Value.Fraction, 0.74, 0.8);
        Assert.Equal(1000 * ChromaprintConstants.SampleDuration, match.Value.Start, 6);
        Assert.Equal(1180 * ChromaprintConstants.SampleDuration, match.Value.End, 6);
    }

    [Fact]
    public void FindBest_UnrelatedAudioScoresLow()
    {
        var random = new Random(11);
        var match = IntroMatcher.FindBest(RandomPoints(random, 180), RandomPoints(random, 2400), 10);

        Assert.NotNull(match);
        Assert.True(match.Value.Fraction < 0.1, $"fraction {match.Value.Fraction}");
    }

    [Fact]
    public void FoundComplete_WaitsUntilTheWholeThemeAndTheBufferHaveArrived()
    {
        var random = new Random(3);
        var theme = RandomPoints(random, 180);
        var episode = RandomPoints(random, 2400);
        theme.CopyTo(episode, 500);
        var buffer = IntroMatcher.ToPoint(5);

        // The theme has begun but not ended: no stop, even though the start matches.
        Assert.Null(IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 600), 10, 0.5, buffer));

        // The theme has ended but the buffer has not arrived.
        Assert.Null(IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 680 + buffer - 1), 10, 0.5, buffer));

        var match = IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 680 + buffer), 10, 0.5, buffer);
        Assert.Equal(500, match?.Offset);
    }

    [Fact]
    public void ARepeatedPhrase_ThePlacingThatMatchesTheThemesEndWins_AndTheReadWaitsForIt()
    {
        // A longer cut of the theme: its first 150 points at 1000, then the theme again from
        // point 50 at 1150. Aligned at 1000 the reference matches its first 150 points, at 1100
        // its last 150: the same share, but only the second ends where the theme ends.
        var random = new Random(5);
        var theme = RandomPoints(random, 200);
        var episode = RandomPoints(random, 2000);
        theme.AsSpan(0, 150).CopyTo(episode.AsSpan(1000));
        theme.AsSpan(50).CopyTo(episode.AsSpan(1150));
        var buffer = IntroMatcher.ToPoint(5);

        var match = IntroMatcher.FindBest(theme, episode, 10);
        Assert.Equal(1100, match?.Offset);
        Assert.InRange(match!.Value.Fraction, 0.75, 0.78);

        // The early placing is complete with its buffer, but the late one can still score as well.
        Assert.Null(IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 1200 + buffer), 10, 0.5, buffer));

        // With a share of 0.75 the read goes on until no overlapping placing could still reach
        // 0.70: about 0.3 of the theme past the match, 7 s here.
        Assert.Null(IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 1300 + buffer), 10, 0.5, buffer));
        Assert.Equal(1100, IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 1300 + 70), 10, 0.5, buffer)?.Offset);
    }

    [Fact]
    public void AClearMatch_StopsRightAfterTheBuffer()
    {
        var random = new Random(9);
        var theme = RandomPoints(random, 180);
        var episode = RandomPoints(random, 2400);
        theme.CopyTo(episode, 300);
        var buffer = IntroMatcher.ToPoint(5);

        Assert.Equal(300, IntroMatcher.FoundComplete(theme, episode.AsSpan(0, 480 + buffer), 10, 0.5, buffer)?.Offset);
    }

    [Fact]
    public void FindBest_NeedsRoomForTheWholeReference()
    {
        Assert.Null(IntroMatcher.FindBest(new uint[10], new uint[9], 10));
        Assert.Null(IntroMatcher.FindBest([], new uint[9], 10));
    }

    internal static uint[] RandomPoints(Random random, int count)
        => [.. Enumerable.Range(0, count).Select(_ => (uint)random.NextInt64(0, uint.MaxValue))];

    private static uint FlipBits(Random random, uint value, int bits)
    {
        for (var i = 0; i < bits; i++)
        {
            value ^= 1u << random.Next(32);
        }

        return value;
    }
}
