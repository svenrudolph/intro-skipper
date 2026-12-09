// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Net;
using System.Net.Http.Headers;

namespace IntroSkipper.Riven;

/// <summary>
/// Follows the redirect of a STRM address once per episode, so every ffmpeg call of the episode
/// reads the CDN address directly instead of asking Riven (and so Premiumize) again, and learns the
/// file size, which is part of the analysis identity. The request asks for one byte only.
/// </summary>
/// <remarks>
/// Uses its own <see cref="HttpClient"/> without logging handlers, so no request line with the
/// <c>api_key</c> reaches Jellyfin's log.
/// </remarks>
internal sealed class RivenStreamResolver : IRivenStreamResolver, IDisposable
{
    private const int MaximumRedirects = 5;

    private readonly HttpClient _client;
    private readonly bool _ownsClient;

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamResolver"/> class with its own
    /// connection pool.
    /// </summary>
    public RivenStreamResolver()
        : this(new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) }, TimeSpan.FromSeconds(30))
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamResolver"/> class over a handler.
    /// The handler must not follow redirects itself.
    /// </summary>
    /// <param name="handler">The message handler; disposed with the resolver.</param>
    /// <param name="timeout">Timeout of each request.</param>
    internal RivenStreamResolver(HttpMessageHandler handler, TimeSpan timeout)
    {
        _client = new HttpClient(handler, disposeHandler: true) { Timeout = timeout };
        _client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("IntroSkipper", "riven"));
        _ownsClient = true;
    }

    /// <summary>
    /// Resolves a STRM address to the file it serves.
    /// </summary>
    /// <param name="address">The address from the .strm file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The final address and the file size.</returns>
    /// <exception cref="RivenStreamException">Riven answered 404 (<see cref="RivenFailureKind.CacheMiss"/>), the network failed, or a request timed out. Never the unmasked address.</exception>
    public async Task<ResolvedStream> ResolveAsync(Uri address, CancellationToken cancellationToken)
    {
        var current = address;
        for (var redirects = 0; redirects <= MaximumRedirects; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, current);
            request.Headers.Range = new RangeHeaderValue(0, 0);
            HttpResponseMessage response;
            try
            {
                response = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new RivenStreamException(RivenFailureKind.Timeout, $"Request to {Describe(current, redirects)} timed out");
            }
            catch (HttpRequestException ex)
            {
                throw new RivenStreamException(RivenFailureKind.Network, $"Request to {Describe(current, redirects)} failed: {ex.HttpRequestError}");
            }

            using (response)
            {
                var status = (int)response.StatusCode;
                if (status is >= 300 and < 400 && response.Headers.Location is { } location)
                {
                    current = location.IsAbsoluteUri ? location : new Uri(current, location);
                    continue;
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    // Riven's cache_miss_action: skip. Not an analysis failure: try again later.
                    throw new RivenStreamException(RivenFailureKind.CacheMiss, $"{Describe(current, redirects)} answered 404");
                }

                if (!response.IsSuccessStatusCode)
                {
                    throw new RivenStreamException(RivenFailureKind.Network, $"{Describe(current, redirects)} answered {status}");
                }

                return new ResolvedStream(current, SizeOf(response), redirects);
            }
        }

        throw new RivenStreamException(RivenFailureKind.Network, $"More than {MaximumRedirects} redirects from {RivenSecrets.MaskText(address.GetLeftPart(UriPartial.Path))}");
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }

    private static long? SizeOf(HttpResponseMessage response)
    {
        if (response.Content.Headers.ContentRange is { Length: { } total })
        {
            return total;
        }

        // A server that ignores Range answers 200 with the whole file's length.
        return response.StatusCode == HttpStatusCode.OK ? response.Content.Headers.ContentLength : null;
    }

    // The first hop is Riven (its path is useful and the query is masked), later hops are the CDN
    // (host only: the path is the token).
    private static string Describe(Uri address, int redirects)
        => redirects == 0 ? RivenSecrets.MaskText(address.ToString()) : RivenSecrets.DescribeHost(address);
}
