// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Text.RegularExpressions;

namespace IntroSkipper.Riven;

/// <summary>
/// Masks secrets in stream addresses before they reach a log, an exception message, a cache key
/// or the dashboard. A .strm file holds Riven's address with its <c>api_key</c>, and the CDN address
/// Riven redirects to carries a download token, so neither may appear in clear text.
/// </summary>
internal static partial class RivenSecrets
{
    /// <summary>
    /// The text every masked value is replaced with.
    /// </summary>
    internal const string Mask = "***";

    /// <summary>
    /// Masks the value of every query parameter whose name looks like a credential, and the
    /// user info of any address in <paramref name="text"/>. Text without an address is returned
    /// unchanged, so the method is safe on whole log lines and ffmpeg output.
    /// </summary>
    /// <example><c>http://riven:8080/play/1?api_key=abc</c> becomes <c>http://riven:8080/play/1?api_key=***</c>.</example>
    /// <param name="text">Any text, possibly containing addresses.</param>
    /// <returns>The text with every credential masked.</returns>
    internal static string MaskText(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var masked = SecretParameter().Replace(text, match => match.Groups["name"].Value + "=" + Mask);
        return UserInfo().Replace(masked, match => match.Groups["scheme"].Value + Mask + "@");
    }

    /// <summary>
    /// Shortens every http(s) address in <paramref name="text"/> to its scheme and host, for text
    /// that may hold a CDN address whose path is the token, such as an ffmpeg command line or error.
    /// </summary>
    /// <param name="text">Any text.</param>
    /// <returns>The text with each address reduced to <c>scheme://host/***</c>.</returns>
    internal static string MaskAddresses(string? text)
        => string.IsNullOrEmpty(text) ? string.Empty : Address().Replace(MaskText(text), match => match.Groups["origin"].Value + "/" + Mask);

    /// <summary>
    /// Describes a CDN address for a log: scheme and host only. The path of a debrid download
    /// address is a token itself, so query masking alone is not enough there.
    /// </summary>
    /// <param name="address">The resolved address.</param>
    /// <returns>For example <c>https://cdn.example.com/***</c>.</returns>
    internal static string DescribeHost(Uri address)
        => address.IsAbsoluteUri ? $"{address.Scheme}://{address.Authority}/{Mask}" : Mask;

    // Parameter names seen on debrid, Riven, Plex and Jellyfin addresses. The match ends at the
    // next separator, so the rest of the line stays readable.
    [GeneratedRegex(@"(?<![A-Za-z0-9])(?<name>(?:api[_-]?key|apikey|token|access[_-]?token|auth|key|password|pass|secret|sig|signature|x-plex-token))=(?<value>[^&\s""'#]*)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretParameter();

    [GeneratedRegex(@"(?<origin>https?://(?:[^/\s""'?#]*@)?[^/\s""'?#@]+)(?:[/?#][^\s""']*)?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Address();

    [GeneratedRegex(@"(?<scheme>[a-z][a-z0-9+.-]*://)[^/@\s""']+@", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UserInfo();
}
