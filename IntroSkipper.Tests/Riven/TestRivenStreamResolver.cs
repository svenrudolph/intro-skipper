// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using IntroSkipper.Riven;
using Xunit;

namespace IntroSkipper.Tests;

public class TestRivenStreamResolver
{
    private static readonly Uri _riven = new("http://riven:8080/api/v1/premiumize-stream/play/468?api_key=SECRET");
    private static readonly Uri _cdn = new("https://cdn.example.com/dl/TOKEN/S05E08.mkv");

    [Fact]
    public async Task Resolve_FollowsTheRedirect_AndReadsTheSizeFromContentRange()
    {
        using var handler = new ScriptedHandler(request => request.RequestUri == _riven
            ? Redirect(_cdn)
            : Partial(734_003_200));
        using var resolver = new RivenStreamResolver(handler, TimeSpan.FromSeconds(5));

        var resolved = await resolver.ResolveAsync(_riven, CancellationToken.None);

        Assert.Equal(_cdn, resolved.Address);
        Assert.Equal(734_003_200, resolved.Size);
        Assert.Equal(1, resolved.Redirects);

        // One byte is asked for on every hop, so resolving downloads nothing.
        Assert.All(handler.Requests, request => Assert.Equal("bytes=0-0", request.Headers.Range?.ToString()));
    }

    [Fact]
    public async Task Resolve_404_IsACacheMiss_NotAFailure()
    {
        using var handler = new ScriptedHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound));
        using var resolver = new RivenStreamResolver(handler, TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<RivenStreamException>(() => resolver.ResolveAsync(_riven, CancellationToken.None));

        Assert.Equal(RivenFailureKind.CacheMiss, exception.Kind);
        Assert.True(exception.IsTransient);
        Assert.DoesNotContain("SECRET", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_DnsFailure_IsANetworkFailure_WithoutTheAddress()
    {
        using var handler = new ScriptedHandler(_ => throw new HttpRequestException(HttpRequestError.NameResolutionError, "No such host: riven:8080/api?api_key=SECRET"));
        using var resolver = new RivenStreamResolver(handler, TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<RivenStreamException>(() => resolver.ResolveAsync(_riven, CancellationToken.None));

        Assert.Equal(RivenFailureKind.Network, exception.Kind);
        Assert.DoesNotContain("SECRET", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resolve_SlowServer_IsATimeout()
    {
        using var handler = new ScriptedHandler(_ => throw new TaskCanceledException("timed out"));
        using var resolver = new RivenStreamResolver(handler, TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<RivenStreamException>(() => resolver.ResolveAsync(_riven, CancellationToken.None));

        Assert.Equal(RivenFailureKind.Timeout, exception.Kind);
    }

    [Fact]
    public async Task Resolve_CdnPathNeverReachesTheMessage()
    {
        using var handler = new ScriptedHandler(request => request.RequestUri == _riven
            ? Redirect(_cdn)
            : new HttpResponseMessage(HttpStatusCode.Forbidden));
        using var resolver = new RivenStreamResolver(handler, TimeSpan.FromSeconds(5));

        var exception = await Assert.ThrowsAsync<RivenStreamException>(() => resolver.ResolveAsync(_riven, CancellationToken.None));

        Assert.Equal(RivenFailureKind.Network, exception.Kind);
        Assert.DoesNotContain("TOKEN", exception.Message, StringComparison.Ordinal);
        Assert.Contains("cdn.example.com", exception.Message, StringComparison.Ordinal);
    }

    private static HttpResponseMessage Redirect(Uri location)
    {
        var response = new HttpResponseMessage(HttpStatusCode.Found);
        response.Headers.Location = location;
        return response;
    }

    private static HttpResponseMessage Partial(long total)
    {
        var response = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent([0]) };
        response.Content.Headers.ContentRange = new ContentRangeHeaderValue(0, 0, total);
        return response;
    }
}

/// <summary>
/// Answers each request from a script and records it.
/// </summary>
internal sealed class ScriptedHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
{
    public List<HttpRequestMessage> Requests { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        return Task.FromResult(respond(request));
    }
}
