// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Text.Json;
using Microsoft.Extensions.Logging;

namespace IntroSkipper.Riven;

/// <summary>
/// Keeps analysis from eating Premiumize's fair-use allowance. Streaming counts against it like
/// playback, including reads of cached releases, so analysis pauses once <c>limit_used</c> from
/// <c>/api/account/info</c> reaches the configured threshold and resumes when it drops below.
/// The value is read at most once per hour; after a failed read the guard asks again after ten
/// minutes and pauses analysis until it has a value (fail closed). The API key is sent in the
/// query string over this guard's own client, which logs no request lines.
/// </summary>
internal sealed partial class FairUseGuard : IDisposable
{
    /// <summary>
    /// How long a read value is reused.
    /// </summary>
    internal static readonly TimeSpan CacheDuration = TimeSpan.FromHours(1);

    /// <summary>
    /// How long to wait after a failed read before asking again.
    /// </summary>
    internal static readonly TimeSpan RetryAfterFailure = TimeSpan.FromMinutes(10);

    private readonly HttpClient _client;
    private readonly Uri _baseAddress;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private double? _limitUsed;
    private DateTimeOffset _readAt = DateTimeOffset.MinValue;
    private DateTimeOffset _failedAt = DateTimeOffset.MinValue;
    private string _keyFingerprint = string.Empty;

    /// <summary>
    /// Initializes a new instance of the <see cref="FairUseGuard"/> class.
    /// </summary>
    /// <param name="logger">Logger.</param>
    /// <param name="timeProvider">Clock.</param>
    /// <param name="handler">Message handler, or <see langword="null"/> for a default one.</param>
    /// <param name="baseAddress">The Premiumize API origin, or <see langword="null"/> for <c>https://www.premiumize.me</c>.</param>
    internal FairUseGuard(ILogger logger, TimeProvider timeProvider, HttpMessageHandler? handler = null, Uri? baseAddress = null)
    {
        _logger = logger;
        _timeProvider = timeProvider;
        _baseAddress = baseAddress ?? new Uri("https://www.premiumize.me");
        _client = new HttpClient(handler ?? new SocketsHttpHandler(), disposeHandler: true) { Timeout = TimeSpan.FromSeconds(20) };
    }

    /// <summary>
    /// Decides whether a new analysis may start.
    /// </summary>
    /// <param name="apiKey">The Premiumize API key; empty disables the guard.</param>
    /// <param name="threshold">The <c>limit_used</c> at which analysis pauses.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The decision.</returns>
    internal async Task<FairUseDecision> CheckAsync(string? apiKey, double threshold, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            return new FairUseDecision(true, null, "no Premiumize API key configured, fair-use guard off");
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var now = _timeProvider.GetUtcNow();
            var keyFingerprint = KeyFingerprint(apiKey);
            if (keyFingerprint != _keyFingerprint)
            {
                // A changed key reads afresh.
                _keyFingerprint = keyFingerprint;
                _limitUsed = null;
                _readAt = DateTimeOffset.MinValue;
                _failedAt = DateTimeOffset.MinValue;
            }

            var stale = _limitUsed is null || now - _readAt >= CacheDuration;
            var mayAsk = now - _failedAt >= RetryAfterFailure;
            if (stale && mayAsk)
            {
                var value = await ReadLimitUsedAsync(apiKey, cancellationToken).ConfigureAwait(false);
                if (value is { } read)
                {
                    _limitUsed = read;
                    _readAt = now;
                    LogLimitUsed(_logger, read);
                }
                else
                {
                    _failedAt = now;
                    if (stale)
                    {
                        _limitUsed = null;
                    }
                }
            }

            return _limitUsed switch
            {
                null => new FairUseDecision(false, null, "limit_used unknown (Premiumize API unreachable), analysis paused"),
                { } used when used >= threshold => new FairUseDecision(false, used, string.Create(CultureInfo.InvariantCulture, $"limit_used {used:0.###} at or above {threshold:0.###}, analysis paused")),
                { } used => new FairUseDecision(true, used, string.Create(CultureInfo.InvariantCulture, $"limit_used {used:0.###} below {threshold:0.###}")),
            };
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _client.Dispose();
        _gate.Dispose();
    }

    private static string KeyFingerprint(string key) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)));

    private async Task<double?> ReadLimitUsedAsync(string apiKey, CancellationToken cancellationToken)
    {
        var address = new Uri(_baseAddress, "/api/account/info?apikey=" + Uri.EscapeDataString(apiKey));
        try
        {
            using var response = await _client.GetAsync(address, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                LogReadFailed(_logger, "HTTP " + ((int)response.StatusCode).ToString(CultureInfo.InvariantCulture));
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            return ParseLimitUsed(json, out var error) ?? LogAndNull(error.Replace(apiKey, RivenSecrets.Mask, StringComparison.Ordinal));
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            LogReadFailed(_logger, "timeout");
            return null;
        }
        catch (HttpRequestException ex)
        {
            LogReadFailed(_logger, ex.HttpRequestError.ToString());
            return null;
        }

        double? LogAndNull(string message)
        {
            LogReadFailed(_logger, message);
            return null;
        }
    }

    /// <summary>
    /// Reads <c>limit_used</c> from an <c>/api/account/info</c> answer.
    /// </summary>
    /// <param name="json">The response body.</param>
    /// <param name="error">Why no value was read; masked.</param>
    /// <returns>The value, or <see langword="null"/>.</returns>
    internal static double? ParseLimitUsed(string json, out string error)
    {
        error = string.Empty;
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                error = "answer is not an object";
                return null;
            }

            if (root.TryGetProperty("status", out var status) && (status.ValueKind != JsonValueKind.String || status.GetString() != "success"))
            {
                var text = status.ValueKind == JsonValueKind.String ? status.GetString() : status.ValueKind.ToString();
                error = "status " + RivenSecrets.MaskText(text) + ": " + RivenSecrets.MaskText(root.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String ? message.GetString() : null);
                return null;
            }

            if (root.TryGetProperty("limit_used", out var limit) && limit.ValueKind == JsonValueKind.Number)
            {
                return limit.GetDouble();
            }

            error = "no limit_used in the answer";
            return null;
        }
        catch (JsonException)
        {
            error = "answer is not JSON";
            return null;
        }
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Riven: Premiumize fair use limit_used = {LimitUsed}")]
    private static partial void LogLimitUsed(ILogger logger, double limitUsed);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Riven: reading Premiumize fair use failed: {Error}")]
    private static partial void LogReadFailed(ILogger logger, string error);
}
