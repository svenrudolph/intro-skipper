// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using IntroSkipper.Riven;
using Xunit;

namespace IntroSkipper.Tests;

public class TestRivenSecrets
{
    private const string RivenAddress = "http://riven:8080/api/v1/premiumize-stream/play/468?api_key=s3cr3t-Key_123";

    [Fact]
    public void MaskText_HidesTheApiKey_AndKeepsThePath()
    {
        var masked = RivenSecrets.MaskText("ffmpeg failed for " + RivenAddress + " with 404");

        Assert.DoesNotContain("s3cr3t", masked, StringComparison.Ordinal);
        Assert.Contains("/play/468?api_key=***", masked, StringComparison.Ordinal);
        Assert.EndsWith("with 404", masked, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("https://cdn.example.com/dl/abc?token=XYZ&x=1", "XYZ")]
    [InlineData("https://cdn.example.com/dl/abc?apikey=XYZ", "XYZ")]
    [InlineData("https://user:XYZ@cdn.example.com/file.mkv", "XYZ")]
    [InlineData("http://host/a?X-Plex-Token=XYZ", "XYZ")]
    public void MaskText_HidesEveryCredentialForm(string address, string secret)
        => Assert.DoesNotContain(secret, RivenSecrets.MaskText(address), StringComparison.Ordinal);

    [Fact]
    public void MaskText_LeavesWordsThatOnlyEndInKeyAlone()
        => Assert.Equal("monkey=1", RivenSecrets.MaskText("monkey=1"));

    [Fact]
    public void MaskAddresses_ReducesACdnAddressToItsHost()
    {
        var masked = RivenSecrets.MaskAddresses("-i https://3-cdn2-ovh-fra.energycdn.com/dl/TOKEN123/S05E08.mkv -vn");

        Assert.Equal("-i https://3-cdn2-ovh-fra.energycdn.com/*** -vn", masked);
    }

    [Fact]
    public void MaskAddresses_HidesUserInfoToo()
        => Assert.DoesNotContain("pw", RivenSecrets.MaskAddresses("https://u:pw@host/x"), StringComparison.Ordinal);

    [Fact]
    public void MaskedPath_ShowsFilesAsIs_AndStreamsAsTheirHost()
    {
        Assert.Equal("/media/x/S01E01.mkv", new MaskedPath("/media/x/S01E01.mkv").ToString());
        Assert.Equal("https://cdn.example.com/***", new MaskedPath("https://cdn.example.com/dl/TOKEN/x.mkv").ToString());
    }

    [Fact]
    public void FairUseAnswer_WithAnOddStatus_IsAnError_NotAnException()
    {
        Assert.Null(FairUseGuard.ParseLimitUsed("""{"status":1,"limit_used":0.1}""", out var error));
        Assert.NotEmpty(error);
        Assert.Null(FairUseGuard.ParseLimitUsed("[]", out _));
    }

    [Fact]
    public void StreamException_MasksItsMessage()
    {
        var exception = new RivenStreamException(RivenFailureKind.CacheMiss, RivenAddress + " answered 404");

        Assert.DoesNotContain("s3cr3t", exception.Message, StringComparison.Ordinal);
        Assert.True(exception.IsTransient);
        Assert.False(new RivenStreamException(RivenFailureKind.Unsupported, "x").IsTransient);
    }

    [Theory]
    [InlineData(RivenAddress + "\n")]
    [InlineData("﻿" + RivenAddress)]
    [InlineData("# Riven\n\n  " + RivenAddress + "  \r\n")]
    public void Parse_ReadsTheFirstAddressLine(string content)
        => Assert.Equal(new Uri(RivenAddress), StrmTarget.Parse(content));

    [Theory]
    [InlineData("")]
    [InlineData("/media/file.mkv")]
    [InlineData("rtsp://camera/stream")]
    public void Parse_RejectsContentWithoutAnHttpAddress(string content)
    {
        var exception = Assert.Throws<RivenStreamException>(() => StrmTarget.Parse(content));
        Assert.Equal(RivenFailureKind.Unsupported, exception.Kind);
    }

    [Fact]
    public async Task ReadAsync_PrefersTheFile_AndFallsBackToTheShortcutPath()
    {
        using var directory = new TempDirectory();
        var strm = directory.Join("S05E08.strm");
        await File.WriteAllTextAsync(strm, RivenAddress);

        Assert.Equal(new Uri(RivenAddress), await StrmTarget.ReadAsync(strm, "http://other/x", CancellationToken.None));
        Assert.Equal(new Uri("http://other/x"), await StrmTarget.ReadAsync(directory.Join("missing.strm"), "http://other/x", CancellationToken.None));

        var unreadable = await Assert.ThrowsAsync<RivenStreamException>(() => StrmTarget.ReadAsync(directory.Join("missing.strm"), null, CancellationToken.None));
        Assert.Equal(RivenFailureKind.Network, unreadable.Kind);
    }

    [Theory]
    [InlineData("/strm-library/shows/x/S01E01.strm", true)]
    [InlineData("/strm-library/shows/x/S01E01.STRM", true)]
    [InlineData("/media/x/S01E01.mkv", false)]
    [InlineData(null, false)]
    public void IsStrmPath_MatchesTheExtension(string? path, bool expected)
        => Assert.Equal(expected, StrmTarget.IsStrmPath(path));

    [Fact]
    public void Identity_HoldsNoSecret_AndChangesWithTheSize()
    {
        var address = new Uri(RivenAddress);
        var identity = RivenIdentity.Of(address, 734_003_200, 1326);

        Assert.DoesNotContain("s3cr3t", identity, StringComparison.Ordinal);
        Assert.EndsWith(":size=734003200", identity, StringComparison.Ordinal);
        Assert.Equal(identity, RivenIdentity.Of(new Uri(RivenAddress.Replace("s3cr3t-Key_123", "rotated", StringComparison.Ordinal)), 734_003_200, 1));
        Assert.NotEqual(identity, RivenIdentity.Of(address, 734_003_201, 1326));
        Assert.EndsWith(":duration=1326.0", RivenIdentity.Of(address, null, 1326), StringComparison.Ordinal);
    }
}
