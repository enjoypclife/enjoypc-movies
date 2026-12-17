// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;

namespace EnjoypcMovies.Services;

/// <summary>再生の決まりごと（画面に依らないので、テストで確かめる）。</summary>
public static class PlaybackRules
{
    /// <summary>閉じた再生の窓を、隠したまま待たせておく長さ。これより長く使わなければ本当に閉じる。</summary>
    public static readonly TimeSpan ParkedPlayerLifetime = TimeSpan.FromMinutes(10);

    /// <summary>
    /// 続きから始めるか。前の位置が 5 秒以上で、終わりの 30 秒より前のときだけ（それより前・後は最初から）。
    /// 長さが分からない（0 以下）ときは続きにしない。
    /// </summary>
    public static bool ShouldResume(double resumePositionSec, double durationSec)
        => double.IsFinite(resumePositionSec) && double.IsFinite(durationSec) &&
           resumePositionSec >= 5 && durationSec > resumePositionSec + 30;

    /// <summary>再生を始める位置。(位置, 続きからか)。startSec が 0 より大きいとき（場面から）は、その位置のまま。</summary>
    public static (double StartSec, bool Resumed) StartPosition(double requestedStartSec, bool allowResume, double resumePositionSec, double durationSec)
    {
        if (requestedStartSec > 0 || !allowResume) return (Math.Max(0, requestedStartSec), false);
        return ShouldResume(resumePositionSec, durationSec) ? (resumePositionSec, true) : (0, false);
    }
}
