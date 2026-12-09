// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using IntroSkipper.Riven;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace IntroSkipper.Tests;

public class TestFairUseGuard
{
    private const string Key = "PREMIUMIZE-KEY-123";

    [Fact]
    public async Task BelowTheThreshold_Allows_AboveIt_Pauses()
    {
        var limitUsed = 0.055;
        using var handler = new ScriptedHandler(_ => Json($$"""{"status":"success","limit_used":{{limitUsed.ToString(System.Globalization.CultureInfo.InvariantCulture)}}}"""));
        var clock = new FakeTimeProvider(DateTimeOffset.Parse("2026-12-09T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        using var guard = new FairUseGuard(new CapturingLogger<FairUseGuard>(), clock, handler);

        var allowed = await guard.CheckAsync(Key, 0.5, CancellationToken.None);
        Assert.True(allowed.Allowed);
        Assert.Equal(0.055, allowed.LimitUsed);

        // A low threshold, as the acceptance test configures it, pauses at the same value.
        var paused = await guard.CheckAsync(Key, 0.05, CancellationToken.None);
        Assert.False(paused.Allowed);
    }

    [Fact]
    public async Task TheValueIsReadAtMostOncePerHour()
    {
        using var handler = new ScriptedHandler(_ => Json("""{"status":"success","limit_used":0.6}"""));
        var clock = new FakeTimeProvider();
        using var guard = new FairUseGuard(new CapturingLogger<FairUseGuard>(), clock, handler);

        for (var i = 0; i < 5; i++)
        {
            Assert.False((await guard.CheckAsync(Key, 0.5, CancellationToken.None)).Allowed);
            clock.Advance(TimeSpan.FromMinutes(10));
        }

        Assert.Single(handler.Requests);
        clock.Advance(TimeSpan.FromMinutes(15));
        await guard.CheckAsync(Key, 0.5, CancellationToken.None);
        Assert.Equal(2, handler.Requests.Count);
    }

    [Fact]
    public async Task AnUnreachableApi_PausesAnalysis_AndAsksAgainAfterTenMinutes()
    {
        var fail = true;
        using var handler = new ScriptedHandler(_ => fail
            ? throw new HttpRequestException(HttpRequestError.NameResolutionError)
            : Json("""{"status":"success","limit_used":0.1}"""));
        var clock = new FakeTimeProvider();
        using var guard = new FairUseGuard(new CapturingLogger<FairUseGuard>(), clock, handler);

        Assert.False((await guard.CheckAsync(Key, 0.5, CancellationToken.None)).Allowed);
        fail = false;
        clock.Advance(TimeSpan.FromMinutes(5));
        Assert.False((await guard.CheckAsync(Key, 0.5, CancellationToken.None)).Allowed);
        Assert.Single(handler.Requests);

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.True((await guard.CheckAsync(Key, 0.5, CancellationToken.None)).Allowed);
    }

    [Fact]
    public async Task AnErrorAnswer_IsLoggedWithoutTheKey()
    {
        using var handler = new ScriptedHandler(_ => Json("""{"status":"error","message":"invalid api key PREMIUMIZE-KEY-123?apikey=PREMIUMIZE-KEY-123"}"""));
        var logger = new CapturingLogger<FairUseGuard>();
        using var guard = new FairUseGuard(logger, new FakeTimeProvider(), handler);

        var decision = await guard.CheckAsync(Key, 0.5, CancellationToken.None);

        Assert.False(decision.Allowed);
        Assert.NotEmpty(logger.Entries);
        Assert.All(logger.Entries, entry => Assert.DoesNotContain(Key, entry.Message, StringComparison.Ordinal));
        Assert.Contains("apikey=" + Key, handler.Requests.Single().RequestUri!.Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WithoutAKey_TheGuardIsOff()
    {
        using var handler = new ScriptedHandler(_ => throw new InvalidOperationException("no request expected"));
        using var guard = new FairUseGuard(new CapturingLogger<FairUseGuard>(), new FakeTimeProvider(), handler);

        Assert.True((await guard.CheckAsync(string.Empty, 0.5, CancellationToken.None)).Allowed);
        Assert.Empty(handler.Requests);
    }

    private static HttpResponseMessage Json(string body) => new(HttpStatusCode.OK) { Content = new StringContent(body) };
}
