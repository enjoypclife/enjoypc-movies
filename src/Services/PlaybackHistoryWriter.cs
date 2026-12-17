// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;

namespace EnjoypcMovies.Services;

/// <summary>
/// 再生の記録（再生回数・最終再生・続きの位置）を、1本の列に並べて順番に DB へ書く係。
/// 以前は再生の窓から来るたびに async void で書いていたため、書き込みが重なって
/// 古い位置があとから書かれることがあった。ここでは必ず来た順に1つずつ書く。
/// </summary>
public sealed class PlaybackHistoryWriter
{
    private abstract record Entry(string FilePath);
    private sealed record Started(string FilePath, double PositionSec) : Entry(FilePath);
    private sealed record Position(string FilePath, double PositionSec, double DurationSec) : Entry(FilePath);

    private readonly DatabaseService _db;
    private readonly Channel<Entry> _queue = Channel.CreateUnbounded<Entry>(new UnboundedChannelOptions
    {
        SingleReader = true,
        SingleWriter = false
    });
    private readonly Task _worker;

    public PlaybackHistoryWriter(DatabaseService db)
    {
        _db = db;
        _worker = Task.Run(ProcessAsync);
    }

    public void ReportStarted(string filePath, double positionSec)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _queue.Writer.TryWrite(new Started(filePath, positionSec));
    }

    public void ReportPosition(string filePath, double positionSec, double durationSec)
    {
        if (string.IsNullOrWhiteSpace(filePath)) return;
        _queue.Writer.TryWrite(new Position(filePath, positionSec, durationSec));
    }

    private async Task ProcessAsync()
    {
        await foreach (var entry in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                switch (entry)
                {
                    case Started s:
                        await _db.RecordPlaybackStartedAsync(s.FilePath, s.PositionSec).ConfigureAwait(false);
                        break;
                    case Position p:
                        await _db.SavePlaybackPositionAsync(p.FilePath, p.PositionSec, p.DurationSec).ConfigureAwait(false);
                        break;
                }
            }
            catch (Exception ex)
            {
                // 1件の失敗で列を止めない（次の記録は書く）。
                Debug.WriteLine($"Playback history write failed: {ex}");
            }
        }
    }

    /// <summary>アプリを閉じるとき：受け付けを閉じ、残りを書き終えるまで待つ（最大 timeout）。</summary>
    public bool Complete(TimeSpan timeout)
    {
        _queue.Writer.TryComplete();
        try { return _worker.Wait(timeout); }
        catch (AggregateException) { return true; }
    }
}
