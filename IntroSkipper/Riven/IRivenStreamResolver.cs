// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// Resolves a STRM address to the file it serves.
/// </summary>
internal interface IRivenStreamResolver
{
    /// <summary>
    /// Follows the redirects of a STRM address.
    /// </summary>
    /// <param name="address">The address from the .strm file.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>The final address and the file size.</returns>
    /// <exception cref="RivenStreamException">Riven answered 404, the network failed, or a request timed out.</exception>
    Task<ResolvedStream> ResolveAsync(Uri address, CancellationToken cancellationToken);
}
