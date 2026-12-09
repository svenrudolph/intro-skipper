// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// A failure reading a STRM target. The message is masked (<see cref="RivenSecrets"/>), so it
/// can be logged as is.
/// </summary>
public sealed class RivenStreamException : Exception
{
    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamException"/> class.
    /// </summary>
    /// <param name="kind">The failure class.</param>
    /// <param name="message">A message; masked before it is stored.</param>
    public RivenStreamException(RivenFailureKind kind, string message)
        : base(RivenSecrets.MaskText(message))
    {
        Kind = kind;
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamException"/> class.
    /// </summary>
    public RivenStreamException()
        : this(RivenFailureKind.Network, "STRM target could not be read")
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamException"/> class.
    /// </summary>
    /// <param name="message">A message; masked before it is stored.</param>
    public RivenStreamException(string message)
        : this(RivenFailureKind.Network, message)
    {
    }

    /// <summary>
    /// Initializes a new instance of the <see cref="RivenStreamException"/> class. The inner
    /// exception is not kept, because its message may hold the unmasked address.
    /// </summary>
    /// <param name="message">A message; masked before it is stored.</param>
    /// <param name="innerException">Ignored apart from its type name, which is appended.</param>
    public RivenStreamException(string message, Exception innerException)
        : this(RivenFailureKind.Network, message + " (" + innerException?.GetType().Name + ")")
    {
    }

    /// <summary>
    /// Gets the failure class.
    /// </summary>
    public RivenFailureKind Kind { get; }

    /// <summary>
    /// Gets a value indicating whether the episode should be tried again later.
    /// </summary>
    public bool IsTransient => Kind != RivenFailureKind.Unsupported;
}
