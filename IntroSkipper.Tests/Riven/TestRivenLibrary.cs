// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Linq;
using IntroSkipper.Riven;
using Xunit;

namespace IntroSkipper.Tests;

public class TestRivenLibrary
{
    private static readonly Guid _season1 = Guid.NewGuid();
    private static readonly Guid _season2 = Guid.NewGuid();
    private static readonly Guid _specials = Guid.NewGuid();

    // Season 1 has three episodes, season 2 two, and a special sits in season 0. Listed out of order.
    private static readonly List<EpisodePosition> _series =
    [
        new(Guid.NewGuid(), _season2, 2, 2),
        new(Guid.NewGuid(), _season1, 1, 3),
        new(Guid.NewGuid(), _specials, 0, 1),
        new(Guid.NewGuid(), _season1, 1, 1),
        new(Guid.NewGuid(), _season2, 2, 1),
        new(Guid.NewGuid(), _season1, 1, 2),
    ];

    [Fact]
    public void Next_ReturnsTheFollowingTwoEpisodes()
    {
        var next = RivenLibrary.Next(_series, Find(1, 1).Id, 2);

        Assert.Equal([Find(1, 2), Find(1, 3)], next);
    }

    [Fact]
    public void Next_CrossesIntoTheNextSeason_AndSkipsSpecials()
    {
        Assert.Equal([Find(1, 3), Find(2, 1)], RivenLibrary.Next(_series, Find(1, 2).Id, 2));
        Assert.Equal([Find(2, 1), Find(2, 2)], RivenLibrary.Next(_series, Find(1, 3).Id, 2));
    }

    [Fact]
    public void Next_StopsAtTheLastEpisode()
    {
        Assert.Equal([Find(2, 2)], RivenLibrary.Next(_series, Find(2, 1).Id, 2));
        Assert.Empty(RivenLibrary.Next(_series, Find(2, 2).Id, 2));
    }

    [Fact]
    public void Next_FromASpecial_QueuesNothing()
        => Assert.Empty(RivenLibrary.Next(_series, Find(0, 1).Id, 2));

    [Fact]
    public void PreviousSeason_IsTheSeasonBefore_NeverSpecials()
    {
        Assert.Equal(_season1, RivenLibrary.PreviousSeason(_series, Find(2, 1)));
        Assert.Null(RivenLibrary.PreviousSeason(_series, Find(1, 2)));
    }

    private static EpisodePosition Find(int season, int number) => _series.Single(e => e.Season == season && e.Number == number);
}
