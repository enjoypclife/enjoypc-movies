// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    /// <summary>
    /// 一覧の中身（150 本ずつの続き読み）。条件を渡して読み、スクロールが下に近づいたら続きを足す。
    /// サーチの画面と仕分けの画面が使う。
    /// DB を読むのは画面の外（Task.Run）。Microsoft.Data.Sqlite の Async は呼んだスレッドで最後まで走るため、
    /// そのまま await すると、読んでいる間ずっと画面が止まる。カードを作って一覧に足すのは画面のスレッドで行う。
    /// </summary>
    public sealed class VideoPager
    {
        public const int ChunkSize = 150;
        /// <summary>続きを 1 回で読むいちばん多い本数（DB の読み出しの上限と同じ）。</summary>
        public const int MaxChunk = 1000;

        private readonly DatabaseService _db;
        private readonly string _thumbRoot;
        private CancellationTokenSource? _cts;
        private CancellationTokenSource _moreCts = new();
        private int _generation;
        private DatabaseService.VideoCursor? _cursor;
        private Task? _moreTask;
        private int _moreGeneration;
        private readonly Dictionary<long, VideoCardViewModel> _byId = new();

        public VideoPager(DatabaseService db, string thumbRoot)
        {
            _db = db;
            _thumbRoot = thumbRoot;
        }

        public BulkObservableCollection<VideoCardViewModel> Cards { get; } = new();
        public long Total { get; private set; }
        public bool HasMore { get; private set; }
        /// <summary>最初の一部を読んでいる（条件を変えた・読み直し）。</summary>
        public bool IsLoading => _cts != null;
        /// <summary>最初の一部か続きを読んでいる（DB を使っている）。</summary>
        public bool IsBusy => _cts != null || _moreTask is { IsCompleted: false };
        public DatabaseService.VideoQuery? Query { get; private set; }

        /// <summary>数や「まだ続きがあるか」が変わった。</summary>
        public event Action? StateChanged;
        public event Action<string>? Error;

        public VideoCardViewModel? Find(long id) => _byId.TryGetValue(id, out var c) ? c : null;
        public VideoCardViewModel? FindByPath(string path)
            => Cards.FirstOrDefault(v => string.Equals(v.FilePath, path, StringComparison.OrdinalIgnoreCase));

        /// <summary>条件を変えた・読み直し：一覧を空にして、最初の一部を読む。</summary>
        public async Task ReloadAsync(DatabaseService.VideoQuery query)
        {
            // 前の読み込みは止めるだけ（裏でまだ token を使っているかもしれないので Dispose しない。
            // 止めた側は、自分の finally で自分の物が今のものでなければ何もしない）。
            _cts?.Cancel();
            CancelMore();
            var cts = new CancellationTokenSource();
            _cts = cts;
            var token = cts.Token;
            int generation = ++_generation;
            try
            {
                var (total, items, next) = await Task.Run(async () =>
                {
                    long count = await _db.CountVideosAsync(query, token).ConfigureAwait(false);
                    var (list, cursor) = await _db.SearchVideosAsync(query, _thumbRoot, ChunkSize, null, token).ConfigureAwait(false);
                    return (count, list, cursor);
                }, token);
                token.ThrowIfCancellationRequested();
                if (generation != _generation) return;

                Query = query;
                Total = total;
                Cards.Clear();
                _byId.Clear();
                var added = new List<VideoCardViewModel>(items.Count);
                foreach (var item in items)
                {
                    var card = new VideoCardViewModel(item);
                    _byId[card.Id] = card;
                    added.Add(card);
                }
                Cards.AddRange(added);
                _cursor = next;
                HasMore = items.Count == ChunkSize && Cards.Count < total;
                StateChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                // 新しい読み込みが始まったため、古い結果は使わない。
            }
            catch (Exception ex)
            {
                AppLog.Write($"一覧を読めませんでした: {ex}");
                if (generation == _generation) Error?.Invoke(L.F("一覧を読めませんでした: {0}", ex.Message));
            }
            finally
            {
                if (ReferenceEquals(_cts, cts)) { _cts = null; cts.Dispose(); }
            }
        }

        /// <summary>
        /// スクロールが下に近づいたとき：続きを読んで後ろに足す。読んでいる最中なら、その終わりを待てる。
        /// count は読みたい本数（格子の列が多いときは多めに。<see cref="ChunkSize"/>〜<see cref="MaxChunk"/>）。
        /// </summary>
        public Task LoadMoreAsync(int count = ChunkSize)
        {
            // 読み直しの前に始めた続き読みは、結果を捨てるので待たない（新しい条件の続きを読む）。
            if (_moreTask is { IsCompleted: false } running && _moreGeneration == _generation) return running;
            if (!HasMore || _cts != null || Query is not { } query) return Task.CompletedTask;
            _moreGeneration = _generation;
            _moreTask = LoadMoreCoreAsync(query, Math.Clamp(count, ChunkSize, MaxChunk), _generation, _cursor, _moreCts.Token);
            return _moreTask;
        }

        private async Task LoadMoreCoreAsync(DatabaseService.VideoQuery query, int count, int generation,
            DatabaseService.VideoCursor? cursor, CancellationToken token)
        {
            try
            {
                var (items, next) = await Task.Run(
                    () => _db.SearchVideosAsync(query, _thumbRoot, count, cursor, token), token);
                if (generation != _generation || token.IsCancellationRequested) return;
                var added = new List<VideoCardViewModel>(items.Count);
                foreach (var item in items)
                {
                    if (_byId.ContainsKey(item.Id)) continue;
                    var card = new VideoCardViewModel(item);
                    _byId[card.Id] = card;
                    added.Add(card);
                }
                Cards.AddRange(added);
                _cursor = next;
                HasMore = items.Count == count;
                StateChanged?.Invoke();
            }
            catch (OperationCanceledException)
            {
                // 読み直し・止めるで要らなくなった。
            }
            catch (Exception ex)
            {
                AppLog.Write($"一覧の続きを読めませんでした: {ex}");
                if (generation == _generation) Error?.Invoke(L.F("一覧の続きを読めませんでした: {0}", ex.Message));
            }
        }

        /// <summary>再生の窓の「前・次」：いまの動画の前（-1）か次（+1）。終わりまで来て続きがあれば先に読む。</summary>
        public async Task<VideoCardViewModel?> GetNeighborAsync(string currentPath, int delta)
        {
            int index = -1;
            for (int i = 0; i < Cards.Count; i++)
                if (string.Equals(Cards[i].FilePath, currentPath, StringComparison.OrdinalIgnoreCase)) { index = i; break; }
            if (index < 0) return null;
            int target = index + delta;
            if (target < 0) return null;
            while (target >= Cards.Count && HasMore)
            {
                int before = Cards.Count;
                await LoadMoreAsync();
                if (Cards.Count == before) break;
            }
            return target < Cards.Count ? Cards[target] : null;
        }

        private void CancelMore()
        {
            // 前の続き読みがまだ token を使っているかもしれないので、Dispose はしない（タイマーを持たないので漏れない）。
            _moreCts.Cancel();
            _moreCts = new CancellationTokenSource();
        }

        /// <summary>読んでいる最中の読み込み（最初の一部も続きも）を止める。</summary>
        public void Cancel()
        {
            _cts?.Cancel();
            CancelMore();
        }

        /// <summary>止めたあと、DB を使っている読み込みが終わるまで待つ（DB の復元の前に使う）。</summary>
        public async Task WaitIdleAsync()
        {
            while (IsBusy) await Task.Delay(25);
        }
    }
}
