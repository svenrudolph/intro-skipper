// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using MediaBrowser.Controller.Entities;

namespace IntroSkipper.Riven;

/// <summary>
/// Reads the stream address a .strm file points to. Jellyfin stores the text of the file as the
/// item's <see cref="BaseItem.ShortcutPath"/>, but only after a refresh, so the file itself is the
/// source of truth and the shortcut path is the fallback when it cannot be read.
/// </summary>
internal static class StrmTarget
{
    // A .strm file is one line; anything much larger is not one.
    private const int MaximumFileBytes = 64 * 1024;

    /// <summary>
    /// Whether a library item is a .strm shortcut, which the regular passes cannot read and the
    /// Riven path analyzes instead.
    /// </summary>
    /// <param name="item">A library item.</param>
    /// <returns><see langword="true"/> for a .strm episode or movie.</returns>
    internal static bool IsStrm(BaseItem? item)
        => item is not null && (IsStrmPath(item.Path) || (item.IsShortcut && !string.IsNullOrEmpty(item.ShortcutPath)));

    /// <summary>
    /// Whether a path names a .strm file.
    /// </summary>
    /// <param name="path">A file path.</param>
    /// <returns><see langword="true"/> when the extension is <c>.strm</c>, ignoring case.</returns>
    internal static bool IsStrmPath(string? path)
        => !string.IsNullOrEmpty(path) && path.EndsWith(".strm", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Parses the content of a .strm file: the first line that is not blank or a comment.
    /// </summary>
    /// <param name="content">The file's text.</param>
    /// <returns>The absolute http(s) address.</returns>
    /// <exception cref="RivenStreamException">The content holds no http(s) address (<see cref="RivenFailureKind.Unsupported"/>).</exception>
    internal static Uri Parse(string content)
    {
        foreach (var raw in content.Split('\n'))
        {
            var line = raw.Trim().TrimStart('﻿');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            if (Uri.TryCreate(line, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
            {
                return uri;
            }

            break;
        }

        throw new RivenStreamException(RivenFailureKind.Unsupported, "The .strm file holds no http(s) address");
    }

    /// <summary>
    /// Reads the address of a .strm item from its file, or from Jellyfin's shortcut path when the
    /// file cannot be read.
    /// </summary>
    /// <param name="strmPath">The .strm file path.</param>
    /// <param name="shortcutPath">Jellyfin's stored shortcut target, or <see langword="null"/>.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The stream address.</returns>
    /// <exception cref="RivenStreamException">Neither source holds an address. Unsupported when the file was read; Network when it could not be.</exception>
    internal static async Task<Uri> ReadAsync(string strmPath, string? shortcutPath, CancellationToken cancellationToken)
    {
        string content;
        try
        {
            var info = new FileInfo(strmPath);
            if (info.Length > MaximumFileBytes)
            {
                throw new RivenStreamException(RivenFailureKind.Unsupported, "The .strm file is too large to be a shortcut");
            }

            content = await File.ReadAllTextAsync(strmPath, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!string.IsNullOrWhiteSpace(shortcutPath))
            {
                return Parse(shortcutPath);
            }

            throw new RivenStreamException(RivenFailureKind.Network, "The .strm file could not be read (" + ex.GetType().Name + ")");
        }

        return Parse(content);
    }
}
