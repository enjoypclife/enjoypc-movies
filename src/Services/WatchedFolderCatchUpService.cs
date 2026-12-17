// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace EnjoypcMovies.Services;

/// <summary>
/// 起動のときに監視フォルダーを見に行き、アプリを閉じているあいだに増えた動画だけを足す係。
/// ・登録ずみ・一括削除した場所は DB から 1 回でまとめて読み、大文字・小文字を区別せずに比べる。
/// ・登録できなかった動画は、大きさと更新日時が同じなら飛ばす（変わったら、また試す）。空のファイルも数えない。
/// ・消えた動画には何もしない（リンク修復の役目）。見つからないフォルダーは飛ばして error.log に 1 行。
/// ・足すのは少ない並び（1〜2）で、裏のスレッドだけで動く。手の読み込みが動いているあいだは待つ。
/// </summary>
public sealed class WatchedFolderCatchUpService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly VideoScannerService _scanner;
    private readonly Func<bool> _mustWait;
    private readonly object _sync = new();
    private CancellationTokenSource? _cts;
    private Task _task = Task.CompletedTask;
    private volatile bool _adding;

    /// <summary>新しい動画を足し始めた（足す本数）。0 本のときは呼ばない。</summary>
    public event Action<int>? Started;
    /// <summary>1 本足した（動画の場所）。</summary>
    public event Action<string>? Registered;
    /// <summary>足し終えた（足せた本数, 足そうとした本数）。0 本のときは呼ばない。</summary>
    public event Action<int, int>? Finished;

    /// <summary>新しい動画を足しているあいだ true（場面の画像の作り直しは、そのあいだ待つ）。</summary>
    public bool IsAdding => _adding;

    /// <param name="mustWait">true のあいだは次の動画に進まない（手の読み込みが動いているときなど）。</param>
    public WatchedFolderCatchUpService(DatabaseService db, VideoScannerService scanner, Func<bool> mustWait)
    {
        _db = db;
        _scanner = scanner;
        _mustWait = mustWait;
    }

    /// <summary>見に行きを始める（動いていたら止めて、始め直す）。</summary>
    public void Start(IReadOnlyCollection<string> folders, int thumbnailCount, int maxConcurrency)
    {
        var list = folders.Where(f => !string.IsNullOrWhiteSpace(f)).ToList();
        if (list.Count == 0) return;
        maxConcurrency = Math.Clamp(maxConcurrency, 1, 2);
        lock (_sync)
        {
            _cts?.Cancel();
            var previous = _task;
            var cts = new CancellationTokenSource();
            _cts = cts;
            _task = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); } catch { /* 前の回の終わり方は問わない */ }
                await RunAsync(list, thumbnailCount, maxConcurrency, cts.Token).ConfigureAwait(false);
            });
        }
    }

    /// <summary>止める（待たない）。</summary>
    public void Stop()
    {
        lock (_sync) _cts?.Cancel();
    }

    /// <summary>止めて、終わるまで待つ（データベースの復元の前など）。</summary>
    public async Task StopAndWaitAsync()
    {
        Task t;
        lock (_sync) { _cts?.Cancel(); t = _task; }
        try { await t.ConfigureAwait(false); } catch { /* 止めたときの終わり方は問わない */ }
    }

    /// <summary>止めて、少しだけ待つ（アプリを閉じるとき。ffmpeg の子のプロセスを止めてから終わるため）。</summary>
    public void StopAndWait(TimeSpan timeout)
    {
        Task t;
        lock (_sync) { _cts?.Cancel(); t = _task; }
        try { t.Wait(timeout); } catch { /* 止めたときの終わり方は問わない */ }
    }

    private async Task RunAsync(List<string> folders, int thumbnailCount, int maxConcurrency, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var (known, failures) = await _db.GetWatchSkipListsAsync(ct).ConfigureAwait(false);
            double loadMs = sw.Elapsed.TotalMilliseconds;

            var found = FindNewFiles(folders, known, failures, ct);
            double countMs = sw.Elapsed.TotalMilliseconds - loadMs;
            foreach (string missing in found.MissingFolders)
                AppLog.Write($"[watch] 起動のときの見に行き：見つからないフォルダーを飛ばしました: {missing}");
            AppLog.Write($"[watch] 起動のときの見に行き：数えた {found.Counted:N0} 本、新しい {found.NewFiles.Count:N0} 本、" +
                $"前に登録できなかったので飛ばした {found.SkippedFailures:N0} 本、空のファイル {found.SkippedEmpty:N0} 個（フォルダー {folders.Count} 個、登録ずみの読み込み {loadMs:F0}ms、数える {countMs:F0}ms）");
            if (found.NewFiles.Count == 0) return;

            int registered = 0, notAdded = 0;
            _adding = true;
            Started?.Invoke(found.NewFiles.Count);
            try
            {
                await Parallel.ForEachAsync(found.NewFiles,
                    new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = ct },
                    async (file, token) =>
                    {
                        // 手の読み込みが動いているあいだは、同時に足さない（終わるまで待つ）。
                        while (_mustWait()) await Task.Delay(TimeSpan.FromSeconds(1), token).ConfigureAwait(false);
                        try
                        {
                            if (await _scanner.ScanFileAsync(file, thumbnailCount, token).ConfigureAwait(false))
                            {
                                Interlocked.Increment(ref registered);
                                Registered?.Invoke(file);
                            }
                            else Interlocked.Increment(ref notAdded);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Interlocked.Increment(ref notAdded);
                            AppLog.Write($"動画を登録できませんでした: {file}{Environment.NewLine}  理由: {ex.GetType().Name}: {ex.Message}");
                        }
                    }).ConfigureAwait(false);
            }
            finally { _adding = false; }

            AppLog.Write($"[watch] 起動のときの見に行き：足した {registered:N0} 本、足せなかった {notAdded:N0} 本（全部で {sw.Elapsed.TotalMilliseconds:F0}ms）");
            Finished?.Invoke(registered, found.NewFiles.Count);
        }
        catch (OperationCanceledException)
        {
            AppLog.Write($"[watch] 起動のときの見に行きを途中で止めました（{sw.Elapsed.TotalMilliseconds:F0}ms）");
        }
        catch (Exception ex)
        {
            AppLog.Write($"[watch] 起動のときの見に行きが止まりました: {ex.GetType().Name}: {ex.Message}");
        }
    }

    /// <summary>見に行きで数えた結果。</summary>
    public sealed record FindResult(List<string> NewFiles, int Counted, int SkippedFailures, int SkippedEmpty, List<string> MissingFolders);

    /// <summary>
    /// 監視フォルダー（下のフォルダーも）の動画を数え、新しい動画だけを選ぶ。
    /// 重なったフォルダーは 1 回だけ数える。リンク（再解析ポイント）の先には入らない（手の読み込みと同じ）。
    /// </summary>
    public static FindResult FindNewFiles(IEnumerable<string> folders, HashSet<string> known,
        IReadOnlyDictionary<string, DatabaseService.ScanFailureStamp> failures, CancellationToken ct = default)
    {
        var newFiles = new List<string>();
        var missing = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int counted = 0, skippedFailures = 0, skippedEmpty = 0;
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true,
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };
        foreach (string folder in folders)
        {
            ct.ThrowIfCancellationRequested();
            if (!Directory.Exists(folder)) { missing.Add(folder); continue; }
            IEnumerable<string> files;
            try { files = Directory.EnumerateFiles(folder, "*", options); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                missing.Add(folder);
                continue;
            }
            foreach (string raw in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!VideoScannerService.IsSupportedVideo(raw)) continue;
                string path;
                try { path = Path.GetFullPath(raw); }
                catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { continue; }
                if (!seen.Add(path)) continue;
                counted++;
                if (known.Contains(path)) continue;
                // ここで外れるのは、前に登録できなかったまま変わっていない動画だけ
                if (!IsNewCandidate(path, known, failures, StatOf)) { skippedFailures++; continue; }
                // 空のファイルは登録できない（書いている途中かもしれない）。足す数に入れず、次の起動でまた見る。
                if (StatOf(path) is { Size: 0 }) { skippedEmpty++; continue; }
                newFiles.Add(path);
            }
        }
        return new FindResult(newFiles, counted, skippedFailures, skippedEmpty, missing);
    }

    /// <summary>
    /// 足す動画かどうか：登録ずみ・一括削除した場所でなく（大文字・小文字を区別しない）、
    /// 前に登録できなかった動画なら、大きさか更新日時が変わっているとき。
    /// </summary>
    public static bool IsNewCandidate(string path, HashSet<string> known,
        IReadOnlyDictionary<string, DatabaseService.ScanFailureStamp> failures,
        Func<string, DatabaseService.ScanFailureStamp?> stat)
    {
        if (!VideoScannerService.IsSupportedVideo(path)) return false;
        if (known.Contains(path)) return false;
        if (failures.TryGetValue(path, out var failed))
        {
            var now = stat(path);
            if (now == null || now.Value == failed) return false;
        }
        return true;
    }

    private static DatabaseService.ScanFailureStamp? StatOf(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            return fi.Exists ? new DatabaseService.ScanFailureStamp(fi.Length, fi.LastWriteTimeUtc.Ticks) : null;
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { return null; }
    }

    public void Dispose() => Stop();
}
