// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.Threading;

namespace EnjoypcMovies.Services;

/// <summary>
/// 起動と再生の時間を error.log に1行ずつ残す静かな記録（[time] で始まる）。
/// 起動：プロセスを始めてからの ms。再生：PlayStart からの ms（どのスレッドからでも呼べる）。
/// </summary>
public static class PerfLog
{
    private static readonly DateTime ProcessStart = SafeProcessStart();
    private static long _playT0 = -1;     // Stopwatch.GetTimestamp()
    private static long _lastPlayMark;

    private static DateTime SafeProcessStart()
    {
        try { return Process.GetCurrentProcess().StartTime; }
        catch { return DateTime.Now; }
    }

    private static double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;

    /// <summary>起動の区切り。プロセスを始めてからの ms を残す。</summary>
    public static void Startup(string label)
    {
        double ms = (DateTime.Now - ProcessStart).TotalMilliseconds;
        AppLog.Write($"[time] 起動 {label} proc={ms:F0}ms");
    }

    /// <summary>再生の始まり（再生の合図が入ったところ）。</summary>
    public static void PlayStart(string label)
    {
        long now = Stopwatch.GetTimestamp();
        Interlocked.Exchange(ref _playT0, now);
        Interlocked.Exchange(ref _lastPlayMark, now);
        AppLog.Write($"[time] 再生 {label} +0ms");
    }

    /// <summary>再生の区切り。PlayStart からの ms と、前の区切りからの ms を残す。</summary>
    public static void Play(string label)
    {
        long t0 = Interlocked.Read(ref _playT0);
        if (t0 < 0) return;
        long now = Stopwatch.GetTimestamp();
        long prev = Interlocked.Exchange(ref _lastPlayMark, now);
        AppLog.Write($"[time] 再生 {label} +{Ms(now - t0):F0}ms (区間 {Ms(now - prev):F0}ms)");
    }
}
