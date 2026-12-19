// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using EnjoypcMovies.Models;
using static EnjoypcMovies.Services.DatabaseService;

namespace EnjoypcMovies.Services
{
    /// <summary>
    /// 動画への印の操作（タグを付ける／外す・♥・あとで・いらない・まとめて付ける）の取り消し。
    /// 記録はメモリーだけ（DB には残さない。アプリを閉じると消える）。新しいほうから 50 回分を持つ。
    /// 1 回の操作 ＝ 1 つの記録。戻すのも 1 つのトランザクション。
    /// 操作は必ずこのクラスの経由で行う。実際に変わる分（もう付いているタグなど）だけを記録するので、
    /// 戻すと、操作の前の値にぴったりもどる。
    /// </summary>
    public sealed class UndoService
    {
        public const int DefaultCapacity = 50;

        private sealed record Entry(string Description, MarkChange Inverse);

        private readonly DatabaseService _db;
        private readonly int _capacity;
        private readonly List<Entry> _entries = new();   // 古い → 新しい
        private readonly SemaphoreSlim _gate = new(1, 1);
        private readonly object _lock = new();

        public UndoService(DatabaseService db, int capacity = DefaultCapacity)
        {
            _db = db;
            _capacity = Math.Max(1, capacity);
        }

        /// <summary>記録が増えた・減ったとき（どのスレッドから来ることもある）。</summary>
        public event Action? Changed;

        public int Count { get { lock (_lock) return _entries.Count; } }
        public bool CanUndo => Count > 0;
        /// <summary>いちばん新しい記録の説明（例：「タグ『旅行』を 300 本に付けた」）。なければ null。</summary>
        public string? LastDescription { get { lock (_lock) return _entries.Count == 0 ? null : _entries[^1].Description; } }

        // ===== 操作 =====

        /// <summary>タグを付ける。実際に付いた本数を返す（もう付いていた本は数えない）。</summary>
        public async Task<int> AddLabelAsync(IEnumerable<long> videoIds, long labelId, string labelName, CancellationToken ct = default)
        {
            var ids = Normalize(videoIds);
            await _gate.WaitAsync(ct);
            try
            {
                var has = await _db.GetVideoIdsWithLabelAsync(ids, labelId, ct);
                var change = new MarkChange();
                var inverse = new MarkChange();
                foreach (long id in ids.Where(id => !has.Contains(id)))
                {
                    change.AddLabels.Add((id, labelId));
                    inverse.RemoveLabels.Add((id, labelId));
                }
                return await RunAsync(change, inverse, L.F("タグ「{0}」を {1}に付けた", labelName, L.Videos(change.AddLabels.Count)), ct);
            }
            finally { _gate.Release(); }
        }

        /// <summary>タグを外す。実際に外れた本数を返す。</summary>
        public async Task<int> RemoveLabelAsync(IEnumerable<long> videoIds, long labelId, string labelName, CancellationToken ct = default)
        {
            var ids = Normalize(videoIds);
            await _gate.WaitAsync(ct);
            try
            {
                var has = await _db.GetVideoIdsWithLabelAsync(ids, labelId, ct);
                var change = new MarkChange();
                var inverse = new MarkChange();
                foreach (long id in ids.Where(has.Contains))
                {
                    change.RemoveLabels.Add((id, labelId));
                    inverse.AddLabels.Add((id, labelId));
                }
                return await RunAsync(change, inverse, L.F("タグ「{0}」を {1}から外した", labelName, L.Videos(change.RemoveLabels.Count)), ct);
            }
            finally { _gate.Release(); }
        }

        /// <summary>
        /// 1〜9 キーの決まり：全部に付いていれば外し、それ以外は（付いていない本に）付ける。
        /// 付けたなら Added が true、外したなら false。Count は実際に変わった本数。
        /// </summary>
        public async Task<(bool Added, int Count)> ToggleLabelAsync(IEnumerable<long> videoIds, long labelId, string labelName, CancellationToken ct = default)
        {
            var ids = Normalize(videoIds);
            if (ids.Count == 0) return (true, 0);
            var has = await _db.GetVideoIdsWithLabelAsync(ids, labelId, ct);
            if (has.Count == ids.Count)
                return (false, await RemoveLabelAsync(ids, labelId, labelName, ct));
            return (true, await AddLabelAsync(ids, labelId, labelName, ct));
        }

        /// <summary>♥ を付ける・外す。実際に変わった本数を返す。</summary>
        public async Task<int> SetFavoriteAsync(IEnumerable<long> videoIds, bool favorite, CancellationToken ct = default)
        {
            var ids = Normalize(videoIds);
            await _gate.WaitAsync(ct);
            try
            {
                var marks = await _db.GetMarksAsync(ids, ct);
                var change = new MarkChange();
                var inverse = new MarkChange();
                foreach (var (id, m) in marks.Where(kv => kv.Value.Favorite != favorite))
                {
                    change.Favorite[id] = favorite;
                    inverse.Favorite[id] = m.Favorite;
                }
                string text = favorite
                    ? L.F("お気に入りを {0}に付けた", L.Videos(change.Favorite.Count))
                    : L.F("お気に入りを {0}から外した", L.Videos(change.Favorite.Count));
                return await RunAsync(change, inverse, text, ct);
            }
            finally { _gate.Release(); }
        }

        /// <summary>状態（ふつう・あとで・いらない）を変える。実際に変わった本数を返す。</summary>
        public async Task<int> SetStatusAsync(IEnumerable<long> videoIds, WatchStatus status, CancellationToken ct = default)
        {
            if (status == WatchStatus.Watched) throw new ArgumentException(L.T("「見た」は手では付けません。"), nameof(status));
            var ids = Normalize(videoIds);
            await _gate.WaitAsync(ct);
            try
            {
                var marks = await _db.GetMarksAsync(ids, ct);
                var change = new MarkChange();
                var inverse = new MarkChange();
                foreach (var (id, m) in marks.Where(kv => kv.Value.Status != status))
                {
                    change.Status[id] = status;
                    inverse.Status[id] = m.Status;
                }
                string text = status switch
                {
                    WatchStatus.PlanToWatch => L.F("{0}を「あとで」にした", L.Videos(change.Status.Count)),
                    WatchStatus.Trash => L.F("{0}を「いらない」にした", L.Videos(change.Status.Count)),
                    _ => L.F("{0}を「ふつう」にもどした", L.Videos(change.Status.Count))
                };
                return await RunAsync(change, inverse, text, ct);
            }
            finally { _gate.Release(); }
        }

        /// <summary>
        /// 候補をまとめて付ける（動画とタグの組を、1 つの記録で）。すでに付いている組は数えない。
        /// 実際に付いた組の数を返す。
        /// </summary>
        public async Task<int> AddLabelsAsync(IEnumerable<(long VideoId, long LabelId)> pairs, string description, CancellationToken ct = default)
        {
            var list = pairs.Where(p => p.VideoId > 0 && p.LabelId > 0).Distinct().ToList();
            await _gate.WaitAsync(ct);
            try
            {
                var change = new MarkChange();
                var inverse = new MarkChange();
                foreach (var byLabel in list.GroupBy(p => p.LabelId))
                {
                    var ids = byLabel.Select(p => p.VideoId).ToList();
                    var has = await _db.GetVideoIdsWithLabelAsync(ids, byLabel.Key, ct);
                    foreach (long id in ids.Where(id => !has.Contains(id)))
                    {
                        change.AddLabels.Add((id, byLabel.Key));
                        inverse.RemoveLabels.Add((id, byLabel.Key));
                    }
                }
                await RunAsync(change, inverse, description, ct);
                return change.AddLabels.Count;
            }
            finally { _gate.Release(); }
        }

        // ===== 取り消し =====

        /// <summary>いちばん新しい記録を 1 つ戻す。戻した記録の説明を返す（なければ null）。</summary>
        public async Task<string?> UndoAsync(CancellationToken ct = default)
            => (await UndoWithChangeAsync(ct))?.Description;

        /// <summary>
        /// 取り消しの結果。Applied は、実際に DB へ書いた変更（画面に出ている動画の表示を直すのに使う）。
        /// </summary>
        public sealed record UndoResult(string Description, MarkChange Applied);

        /// <summary>いちばん新しい記録を 1 つ戻し、説明と、書いた変更を返す（なければ null）。</summary>
        public async Task<UndoResult?> UndoWithChangeAsync(CancellationToken ct = default)
        {
            await _gate.WaitAsync(ct);
            try
            {
                Entry entry;
                lock (_lock)
                {
                    if (_entries.Count == 0) return null;
                    entry = _entries[^1];
                }
                // DB に書けたあとで、記録から外す（書けなかったときは、記録を残して、もう一度試せる）。
                await _db.ApplyMarkChangeAsync(entry.Inverse, ct);
                lock (_lock) _entries.Remove(entry);
                RaiseChanged();
                return new UndoResult(entry.Description, entry.Inverse);
            }
            finally { _gate.Release(); }
        }

        /// <summary>
        /// タグを消した・まとめて消えたとき：そのタグが入っている記録を外す
        /// （戻そうとしても、タグがもうなく、戻せないため）。外した記録の数を返す。
        /// </summary>
        public int RemoveEntriesForLabel(long labelId)
        {
            int removed;
            lock (_lock)
            {
                removed = _entries.RemoveAll(e =>
                    e.Inverse.AddLabels.Any(x => x.LabelId == labelId) ||
                    e.Inverse.RemoveLabels.Any(x => x.LabelId == labelId));
            }
            if (removed > 0) RaiseChanged();
            return removed;
        }

        /// <summary>
        /// 動画をライブラリから消した（「いらない」の一括削除など）：その動画が入っている記録を外す
        /// （戻そうとしても動画がもうなく、「取り消しました」と出ても何も戻らないため）。外した記録の数を返す。
        /// </summary>
        public int RemoveEntriesForVideos(IReadOnlyCollection<long> videoIds)
        {
            if (videoIds.Count == 0) return 0;
            var set = videoIds as IReadOnlySet<long> ?? new HashSet<long>(videoIds);
            int removed;
            lock (_lock)
            {
                removed = _entries.RemoveAll(e =>
                    e.Inverse.AddLabels.Any(x => set.Contains(x.VideoId)) ||
                    e.Inverse.RemoveLabels.Any(x => set.Contains(x.VideoId)) ||
                    e.Inverse.Favorite.Keys.Any(set.Contains) ||
                    e.Inverse.Status.Keys.Any(set.Contains));
            }
            if (removed > 0) RaiseChanged();
            return removed;
        }

        /// <summary>記録をすべて捨てる（ライブラリを切り替えたときなど）。</summary>
        public void Clear()
        {
            lock (_lock) _entries.Clear();
            RaiseChanged();
        }

        // ===== 中 =====

        private static List<long> Normalize(IEnumerable<long> ids) => ids.Where(id => id > 0).Distinct().ToList();

        private async Task<int> RunAsync(MarkChange change, MarkChange inverse, string description, CancellationToken ct)
        {
            if (change.IsEmpty) return 0;
            await _db.ApplyMarkChangeAsync(change, ct);
            lock (_lock)
            {
                _entries.Add(new Entry(description, inverse));
                while (_entries.Count > _capacity) _entries.RemoveAt(0);
            }
            RaiseChanged();
            return change.VideoCount;
        }

        private void RaiseChanged()
        {
            try { Changed?.Invoke(); } catch { /* 画面側の失敗で取り消しを止めない */ }
        }
    }
}
