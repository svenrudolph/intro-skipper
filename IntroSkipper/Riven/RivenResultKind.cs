// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// What one analysis did.
/// </summary>
internal enum RivenResultKind
{
    /// <summary>
    /// An intro was found and written.
    /// </summary>
    Intro,

    /// <summary>
    /// The window was read completely against a reference and held no intro.
    /// </summary>
    NoIntro,

    /// <summary>
    /// The season has no reference yet; the fingerprint waits for a second episode.
    /// </summary>
    WaitingForPartner,

    /// <summary>
    /// The episode was analyzed before under the same identity.
    /// </summary>
    Unchanged,

    /// <summary>
    /// A transient failure; try again later.
    /// </summary>
    Retry,

    /// <summary>
    /// The .strm file holds no stream address; not retried.
    /// </summary>
    Unsupported,
}
