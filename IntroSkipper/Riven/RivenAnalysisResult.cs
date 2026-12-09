// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// The outcome of one analysis.
/// </summary>
/// <param name="Kind">What happened.</param>
/// <param name="Detail">A masked description for the log.</param>
/// <param name="SecondsRead">Seconds of audio read for the intro.</param>
/// <param name="BytesRead">Estimated bytes downloaded for the intro, from the seconds read and the bit rate.</param>
/// <param name="Duration">The episode's probed duration, or 0 when it was not probed.</param>
/// <param name="Failure">The failure class of a retry.</param>
internal sealed record RivenAnalysisResult(
    RivenResultKind Kind,
    string Detail,
    double SecondsRead = 0,
    long? BytesRead = null,
    double Duration = 0,
    RivenFailureKind? Failure = null);
