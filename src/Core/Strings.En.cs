// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Collections.Generic;

namespace EnjoypcMovies
{
    /// <summary>
    /// 英語の表（日本語 → 英語）。L.T と {l:Tr} が引く。画面ごとに Strings.En.1.cs 〜 に分けて書く。
    /// 訳語は docs/english-terms.md にそろえる。足りないものは tools\check-english.ps1 で探せる。
    /// </summary>
    public static partial class Strings
    {
        public static readonly Dictionary<string, string> En = Merge(Part1(), Part2(), Part3(), Part4(), Part5(), Part6(), Part7(), Part8(), Part9());

        private static Dictionary<string, string> Merge(params Dictionary<string, string>[] parts)
        {
            var all = new Dictionary<string, string>();
            foreach (var part in parts)
                foreach (var (ja, en) in part)
                    all.TryAdd(ja, en); // 同じ日本語が2か所にあるときは、先のものを使う
            return all;
        }
    }
}
