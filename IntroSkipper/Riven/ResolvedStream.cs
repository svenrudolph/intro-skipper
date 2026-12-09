// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// A STRM target resolved to the address ffmpeg reads.
/// </summary>
/// <param name="Address">The final address after every redirect (the CDN address for Riven). It carries a token: never log it unmasked.</param>
/// <param name="Size">The size of the file in bytes, from <c>Content-Range</c> or <c>Content-Length</c>; <see langword="null"/> when the server sent neither.</param>
/// <param name="Redirects">How many redirects were followed.</param>
internal sealed record ResolvedStream(Uri Address, long? Size, int Redirects);
