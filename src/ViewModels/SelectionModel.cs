// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;

namespace EnjoypcMovies.ViewModels
{
    /// <summary>
    /// 一覧で選んでいる動画（id の集まり）。Ctrl+A で「今の条件に合うすべて」を選ぶと、
    /// まだ読み込んでいない動画の id も入る。画面に出ている分の色は、一覧の部品が <see cref="Changed"/> を見て直す。
    /// </summary>
    public sealed class SelectionModel
    {
        private readonly HashSet<long> _ids = new();

        public IReadOnlyCollection<long> Ids => _ids;
        public int Count => _ids.Count;
        public bool Contains(long id) => _ids.Contains(id);

        /// <summary>Ctrl+A で「今の条件に合うすべて」を選んだまま、まだ手で変えていない。</summary>
        public bool IsAllMatching { get; private set; }

        /// <summary>範囲選び（Shift）の始まりの動画。</summary>
        public long? AnchorId { get; set; }

        /// <summary>いま「動いている」動画（矢印・Enter・次へ進むの基準）。</summary>
        public long? LeadId { get; set; }

        public event Action? Changed;

        public void Clear()
        {
            if (_ids.Count == 0 && !IsAllMatching) { AnchorId = null; LeadId = null; return; }
            _ids.Clear();
            IsAllMatching = false;
            AnchorId = null;
            LeadId = null;
            Changed?.Invoke();
        }

        public void SetSingle(long id)
        {
            _ids.Clear();
            _ids.Add(id);
            IsAllMatching = false;
            AnchorId = id;
            LeadId = id;
            Changed?.Invoke();
        }

        public void Toggle(long id)
        {
            if (!_ids.Remove(id)) _ids.Add(id);
            IsAllMatching = false;
            AnchorId = id;
            LeadId = id;
            Changed?.Invoke();
        }

        /// <summary>範囲を選ぶ。additive なら今の選びに足し、そうでなければ置きかえる（anchor は変えない）。</summary>
        public void SetRange(IEnumerable<long> ids, long leadId, bool additive)
        {
            if (!additive) _ids.Clear();
            foreach (long id in ids) _ids.Add(id);
            IsAllMatching = false;
            LeadId = leadId;
            Changed?.Invoke();
        }

        /// <summary>今の条件に合うすべてを選ぶ（Ctrl+A）。</summary>
        public void SetAll(IEnumerable<long> ids)
        {
            _ids.Clear();
            foreach (long id in ids) _ids.Add(id);
            IsAllMatching = _ids.Count > 0;
            Changed?.Invoke();
        }
    }
}
