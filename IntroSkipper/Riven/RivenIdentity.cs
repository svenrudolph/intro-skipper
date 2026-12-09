// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace IntroSkipper.Riven;

/// <summary>
/// The identity an analysis result is tied to. The address in the .strm file stays the same when
/// Riven switches to another release, and the CDN address changes on every request, so neither
/// alone says whether the analyzed file is still the one served. The identity is the masked
/// .strm address plus the size of the file it resolves to, or its duration when the CDN sends no
/// size. A different release has a different size, so its identity differs and it is analyzed again.
/// </summary>
internal static class RivenIdentity
{
    /// <summary>
    /// Builds the identity of a resolved STRM target. Holds no secret: the address is masked and hashed.
    /// </summary>
    /// <param name="strmAddress">The address from the .strm file.</param>
    /// <param name="size">The resolved file's size in bytes, if known.</param>
    /// <param name="duration">The probed duration in seconds, used when the size is unknown.</param>
    /// <returns>For example <c>3f2a9c01d4e5:size=734003200</c>.</returns>
    internal static string Of(Uri strmAddress, long? size, double duration)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(RivenSecrets.MaskText(strmAddress.AbsoluteUri)));
        var target = Convert.ToHexStringLower(hash, 0, 6);
        return size is { } bytes
            ? string.Create(CultureInfo.InvariantCulture, $"{target}:size={bytes}")
            : string.Create(CultureInfo.InvariantCulture, $"{target}:duration={duration:0.0}");
    }
}
