// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// One recent analysis, for the status endpoint.
/// </summary>
/// <param name="ItemId">The episode.</param>
/// <param name="Name">Its display name.</param>
/// <param name="Result">What happened.</param>
/// <param name="FinishedUtc">When it finished.</param>
/// <param name="Elapsed">Wall time of the analysis.</param>
internal sealed record RivenHistoryEntry(Guid ItemId, string Name, RivenAnalysisResult Result, DateTime FinishedUtc, TimeSpan Elapsed);
