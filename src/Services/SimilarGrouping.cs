// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading;

namespace EnjoypcMovies.Services
{
    /// <summary>似た動画を探すための、動画 1 本ぶんの材料（真ん中の場面の dHash つき）。</summary>
    public sealed record SimilarEntry(long Id, string FileName, double DurationSec, int Width, int Height, long FileSize, ulong Hash);

    /// <summary>似た動画のまとまり。Best が「残す」もの（いちばん良いもの）。Members は Best が先頭で、良い順。</summary>
    public sealed record SimilarGroup(IReadOnlyList<SimilarEntry> Members)
    {
        public SimilarEntry Best => Members[0];
    }

    /// <summary>
    /// 似た動画のまとめ方（画面を持たない。テストできる形）。
    /// 比べ方は今までの重複さがしと同じ（真ん中の場面の dHash、ちがい 6 以下）に、長さの差が 2 秒か 2% 以内、を足したもの。
    /// 長さで並べ、近いものだけ比べる（数万本でも、全部の組を比べない）。
    /// </summary>
    public static class SimilarGrouping
    {
        public const int MaxDistance = 6;
        public const double DurationSlackSec = 2.0;
        public const double DurationSlackRatio = 0.02;

        /// <summary>長さの差が「2 秒か 2% 以内」か。</summary>
        public static bool DurationClose(double a, double b)
        {
            double d = Math.Abs(a - b);
            return d <= DurationSlackSec || d <= DurationSlackRatio * Math.Max(a, b);
        }

        public static int Distance(ulong a, ulong b) => BitOperations.PopCount(a ^ b);

        /// <summary>いちばん良い順の並べ方：解像度（幅×高さ）が大きい → 大きさが大きい → id の小さい順（同じなら決まった順に）。</summary>
        public static IOrderedEnumerable<SimilarEntry> BestFirst(IEnumerable<SimilarEntry> entries)
            => entries.OrderByDescending(e => (long)e.Width * e.Height).ThenByDescending(e => e.FileSize).ThenBy(e => e.Id);

        public static SimilarEntry PickBest(IEnumerable<SimilarEntry> entries) => BestFirst(entries).First();

        /// <summary>
        /// まとまりを作る。ハッシュが 0 の動画は入れない。2 本以上のまとまりだけ返す（多い順、同じなら名前順）。
        /// progress には（済んだ数、全部の数）を返す。cancel されたら OperationCanceledException。
        /// </summary>
        public static List<SimilarGroup> Group(IEnumerable<SimilarEntry> entries, int maxDistance = MaxDistance,
            IProgress<(int Done, int Total)>? progress = null, CancellationToken ct = default)
        {
            var sorted = entries.Where(e => e.Hash != 0).OrderBy(e => e.DurationSec).ThenBy(e => e.Id).ToArray();
            int n = sorted.Length;
            var used = new bool[n];
            var groups = new List<SimilarGroup>();
            for (int i = 0; i < n; i++)
            {
                if ((i & 255) == 0) { ct.ThrowIfCancellationRequested(); progress?.Report((i, n)); }
                if (used[i]) continue;
                List<SimilarEntry>? members = null;
                for (int j = i + 1; j < n; j++)
                {
                    // 長さで並べてあるので、差が開いたら、それより後ろはもう近くない。
                    double gap = sorted[j].DurationSec - sorted[i].DurationSec;
                    if (gap > DurationSlackSec && gap > DurationSlackRatio * sorted[j].DurationSec) break;
                    if (used[j]) continue;
                    if (Distance(sorted[i].Hash, sorted[j].Hash) > maxDistance) continue;
                    members ??= new List<SimilarEntry> { sorted[i] };
                    members.Add(sorted[j]);
                    used[j] = true;
                }
                if (members == null) continue;
                used[i] = true;
                groups.Add(new SimilarGroup(BestFirst(members).ToList()));
            }
            progress?.Report((n, n));
            return groups.OrderByDescending(g => g.Members.Count).ThenBy(g => g.Best.FileName, StringComparer.CurrentCultureIgnoreCase).ToList();
        }
    }
}
