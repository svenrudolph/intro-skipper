// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// What ffprobe reports for a resolved stream.
/// </summary>
/// <param name="Duration">Container duration in seconds.</param>
/// <param name="BitRate">Overall bit rate in bits per second, or <see langword="null"/> when unknown.</param>
internal sealed record StreamProbe(double Duration, long? BitRate);
