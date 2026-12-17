// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services;

/// <summary>
/// 帯の画像を裏で少しずつ作る係。
/// ・旧形式（1場面＝1ファイル）の動画を帯に移す。
/// ・作る枚数を 6⇔12 に変えたとき、全部の動画の帯を作り直す。
/// 1本ずつ DB に書くので、途中でアプリを閉じても次の起動で続きから進む。
/// 作り直しが終わるまでは、古い画像がそのまま表示に使われる。
/// </summary>
public sealed class SceneStripBuilderService : IDisposable
{
    private readonly DatabaseService _db;
    private readonly VideoScannerService _scanner;
    private readonly Func<bool> _isScanBusy;
    private readonly object _sync = new();
    private CancellationTokenSource? _runCts;
    private Task _runTask = Task.CompletedTask;

    /// <summary>(済んだ数, 全体の数, 作っている枚数)。全体が 0 なら仕事なし。</summary>
    public event Action<int, int, int>? ProgressChanged;
    /// <summary>1本の帯ができた（一覧の行を差し替えるため）。</summary>
    public event Action<long, SceneStripInfo>? StripUpdated;

    public SceneStripBuilderService(DatabaseService db, VideoScannerService scanner, Func<bool> isScanBusy)
    {
        _db = db;
        _scanner = scanner;
        _isScanBusy = isScanBusy;
    }

    /// <summary>指定の枚数で作り直しを始める（動いていたら止めて、新しい枚数でやり直す）。</summary>
    public void Restart(int frameCount, int maxConcurrency)
    {
        frameCount = VideoScannerService.NormalizeFrameCount(frameCount);
        maxConcurrency = Math.Clamp(maxConcurrency, 1, 4);
        lock (_sync)
        {
            _runCts?.Cancel();
            var previous = _runTask;
            var cts = new CancellationTokenSource();
            _runCts = cts;
            _runTask = Task.Run(async () =>
            {
                try { await previous.ConfigureAwait(false); } catch { /* 前の回の終わり方は問わない */ }
                await RunAsync(frameCount, maxConcurrency, cts.Token).ConfigureAwait(false);
            });
        }
    }

    public void Stop()
    {
        lock (_sync) _runCts?.Cancel();
    }

    private async Task RunAsync(int frameCount, int maxConcurrency, CancellationToken ct)
    {
        try
        {
            // 起動の直後は一覧の表示を先にしたいので、少し待ってから始める。
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
            int total = (int)Math.Min(int.MaxValue, await _db.CountSceneStripWorkAsync(frameCount, ct).ConfigureAwait(false));
            int done = 0;
            ProgressChanged?.Invoke(0, total, frameCount);
            if (total == 0) return;

            long afterId = 0;
            while (!ct.IsCancellationRequested)
            {
                // スキャン（新しい動画の登録）の間は、そちらを先にする。
                while (_isScanBusy()) await Task.Delay(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);

                var batch = await _db.GetSceneStripWorkAsync(frameCount, afterId, 32, ct).ConfigureAwait(false);
                if (batch.Count == 0) break;
                afterId = batch[^1].VideoId;

                await Parallel.ForEachAsync(batch,
                    new ParallelOptions { MaxDegreeOfParallelism = maxConcurrency, CancellationToken = ct },
                    async (work, token) =>
                    {
                        try
                        {
                            var strip = await _scanner.RebuildSceneStripAsync(work, frameCount, token).ConfigureAwait(false);
                            if (strip != null) StripUpdated?.Invoke(work.VideoId, strip);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch (Exception ex)
                        {
                            Debug.WriteLine($"Scene strip rebuild failed: {work.FilePath}: {ex}");
                            AppLog.Write($"場面の画像を作り直せませんでした: {work.FilePath}{Environment.NewLine}  理由: {ex.GetType().Name}: {ex.Message}");
                        }
                        finally
                        {
                            int now = Interlocked.Increment(ref done);
                            ProgressChanged?.Invoke(Math.Min(now, total), total, frameCount);
                        }
                    }).ConfigureAwait(false);
            }
            ProgressChanged?.Invoke(total, total, frameCount);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Debug.WriteLine($"Scene strip builder stopped: {ex}");
        }
    }

    public void Dispose() => Stop();
}
