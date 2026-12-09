// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// A media path as logs show it. A Riven stream address carries its token in the path, so an
/// http(s) address is shown as its host only; a file path is shown as is. The mask is applied
/// when the message is formatted, so a disabled log level costs nothing.
/// </summary>
/// <param name="Value">The path or address.</param>
internal readonly record struct MaskedPath(string Value)
{
    /// <summary>
    /// Wraps a path for logging.
    /// </summary>
    /// <param name="value">The path or address.</param>
    public static implicit operator MaskedPath(string value) => new(value);

    /// <inheritdoc />
    public override string ToString() => RivenSecrets.MaskAddresses(Value);
}
