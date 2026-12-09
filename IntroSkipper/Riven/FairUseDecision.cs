// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// The guard's answer for one analysis.
/// </summary>
/// <param name="Allowed">Whether a new analysis may start.</param>
/// <param name="LimitUsed">Premiumize's <c>limit_used</c> (0 to 1), or <see langword="null"/> when unknown.</param>
/// <param name="Reason">Why, for the log.</param>
internal sealed record FairUseDecision(bool Allowed, double? LimitUsed, string Reason);
