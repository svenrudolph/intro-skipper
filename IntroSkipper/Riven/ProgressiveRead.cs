// SPDX-FileCopyrightText: 2026 Sven Rudolph
// SPDX-License-Identifier: GPL-3.0-only

namespace IntroSkipper.Riven;

/// <summary>
/// The outcome of one progressive audio read.
/// </summary>
/// <param name="Points">Chromaprint points of everything read, from the read's start.</param>
/// <param name="SecondsRead">Seconds of audio decoded.</param>
/// <param name="StoppedEarly">Whether the read was stopped because the caller's condition held.</param>
/// <param name="ReachedEnd">Whether the stream ended on its own before the window did.</param>
internal sealed record ProgressiveRead(uint[] Points, double SecondsRead, bool StoppedEarly, bool ReachedEnd);
