// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

using IntroSkipper.Data;

namespace IntroSkipper.Riven;

/// <summary>
/// Where a season reference sits in an episode's fingerprint.
/// </summary>
/// <param name="Offset">Index of the first fingerprint point the reference aligns with.</param>
/// <param name="Length">Number of points in the reference.</param>
/// <param name="Fraction">Share of the reference's points that match within the bit tolerance.</param>
internal readonly record struct ReferenceMatch(int Offset, int Length, double Fraction)
{
    /// <summary>
    /// Gets the intro start in seconds from the fingerprint's start.
    /// </summary>
    public double Start => Offset * ChromaprintConstants.SampleDuration;

    /// <summary>
    /// Gets the intro end in seconds from the fingerprint's start.
    /// </summary>
    public double End => (Offset + Length) * ChromaprintConstants.SampleDuration;
}
