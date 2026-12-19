// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services
{
    public enum SuggestionKind { Folder, NewFolder, Resolution }

    /// <summary>仕分けのパレットに出す「タグの候補」1 つ。LabelId が null なら、まだないタグ（「新しいタグ：○○」）。</summary>
    public sealed record TagSuggestion(string Name, long? LabelId, SuggestionKind Kind)
    {
        public bool IsNew => LabelId == null;
        public string Text => IsNew ? L.F("新しいタグ：{0}", Name) : Name;
    }

    /// <summary>候補を選ぶための、動画 1 本ぶんの材料。</summary>
    public sealed record SuggestVideo(string FilePath, int Height, double DurationSec, IReadOnlySet<long> LabelIds);

    /// <summary>「フォルダ名から付ける」の計画。付ける組（動画・タグ）と、数。</summary>
    public sealed record FolderTagPlan(IReadOnlyList<(long VideoId, long LabelId)> Pairs, int VideoCount, int TagCount, IReadOnlyList<string> TagNames)
    {
        public bool IsEmpty => Pairs.Count == 0;
    }

    /// <summary>
    /// タグの候補の選び方（画面を持たない。テストできる形）。
    /// タグを勝手に作らない：今あるタグと同じ名前のものだけを候補にし、ないフォルダ名は「新しいタグ」として 1 つまで出す。
    /// </summary>
    public static class TagSuggester
    {
        /// <summary>解像度・長さの名前と、同じ意味で使われやすい別の書き方。先頭が基本の名前。</summary>
        private static readonly string[][] ClassNames =
        {
            new[] { "4K", "2160p", "UHD" },
            new[] { "フルHD", "FHD", "1080p", "フルＨＤ", "Full HD", "FullHD" },
            new[] { "HD", "720p" },
            new[] { "SD" },
            new[] { "短い", "Short" },
            new[] { "長い", "Long" },
        };

        /// <summary>この動画が当てはまる、解像度・長さの基本の名前。</summary>
        public static IReadOnlyList<string> ClassesOf(int height, double durationSec)
        {
            var list = new List<string>(2);
            if (height >= 2160) list.Add("4K");
            else if (height >= 1080) list.Add("フルHD");
            else if (height >= 720) list.Add("HD");
            else if (height > 0) list.Add("SD");
            if (durationSec > 0 && durationSec < 300) list.Add("短い");
            else if (durationSec >= 3600) list.Add("長い");
            return list;
        }

        /// <summary>
        /// 登録元から動画のあるフォルダまでの、フォルダの名前（外側から内側へ）。
        /// 登録元そのものの名前は含めない。どの登録元の中にもなければ空。
        /// </summary>
        public static IReadOnlyList<string> FolderNames(string filePath, IEnumerable<string> roots)
        {
            try
            {
                string? dir = Path.GetDirectoryName(filePath);
                if (string.IsNullOrEmpty(dir)) return Array.Empty<string>();
                string best = "";
                foreach (string r in roots)
                {
                    if (string.IsNullOrWhiteSpace(r)) continue;
                    string root = r.TrimEnd('\\', '/');
                    bool inside = dir.Equals(root, StringComparison.OrdinalIgnoreCase)
                        || dir.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase)
                        || dir.StartsWith(root + "/", StringComparison.OrdinalIgnoreCase);
                    if (inside && root.Length > best.Length) best = root;
                }
                if (best.Length == 0 || dir.Length <= best.Length) return Array.Empty<string>();
                return dir.Substring(best.Length).Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
            }
            catch (ArgumentException) { return Array.Empty<string>(); }
        }

        private static Dictionary<string, LabelItem> ByName(IEnumerable<LabelItem> labels)
        {
            var d = new Dictionary<string, LabelItem>(StringComparer.OrdinalIgnoreCase);
            foreach (var l in labels) d.TryAdd(l.Name, l);
            return d;
        }

        /// <summary>
        /// 選んでいる動画（全部）に共通する候補。
        /// 1) 共通のフォルダ名のうち、今あるタグと同じ名前のもの　2) 解像度・長さのタグ（自分で作ってあるときだけ）
        /// 3) 今あるタグにない共通のフォルダ名のうち、いちばん内側の 1 つを「新しいタグ」として。
        /// すでに全部に付いているタグは出さない。
        /// </summary>
        public static List<TagSuggestion> Suggest(IReadOnlyList<SuggestVideo> videos, IEnumerable<string> roots, IReadOnlyList<LabelItem> labels)
        {
            var result = new List<TagSuggestion>();
            if (videos.Count == 0) return result;
            var rootList = roots.ToList();
            var byName = ByName(labels);
            bool Applied(long labelId) => videos.All(v => v.LabelIds.Contains(labelId));

            // フォルダ名：全部の動画に共通するもの
            var perVideo = videos.Select(v => FolderNames(v.FilePath, rootList)).ToList();
            var common = perVideo[0].Where(n => perVideo.All(p => p.Contains(n, StringComparer.OrdinalIgnoreCase)))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var seen = new HashSet<long>();
            foreach (string name in common)
                if (byName.TryGetValue(name, out var l) && !Applied(l.Id) && seen.Add(l.Id))
                    result.Add(new TagSuggestion(l.Name, l.Id, SuggestionKind.Folder));

            // 解像度・長さ：自分で作ってあるタグだけ
            var classes = videos.Select(v => ClassesOf(v.Height, v.DurationSec)).ToList();
            foreach (var names in ClassNames)
            {
                if (!classes.All(c => c.Contains(names[0]))) continue;
                LabelItem? found = names.Select(n => byName.GetValueOrDefault(n)).FirstOrDefault(x => x != null);
                if (found != null && !Applied(found.Id) && seen.Add(found.Id))
                    result.Add(new TagSuggestion(found.Name, found.Id, SuggestionKind.Resolution));
            }

            // まだないフォルダ名：いちばん内側の 1 つだけ
            string? fresh = common.LastOrDefault(n => !byName.ContainsKey(n));
            if (fresh != null) result.Add(new TagSuggestion(fresh, null, SuggestionKind.NewFolder));
            return result;
        }

        /// <summary>
        /// 「フォルダ名から付ける」：動画ごとに、フォルダ名のうち今あるタグと同じ名前のものを付ける組を作る。
        /// すでに付いている組は入れない。タグは作らない。
        /// </summary>
        public static FolderTagPlan PlanFolderTags(IEnumerable<(long Id, string Path, IReadOnlySet<long> LabelIds)> videos, IEnumerable<string> roots, IReadOnlyList<LabelItem> labels)
        {
            var rootList = roots.ToList();
            var byName = ByName(labels);
            var pairs = new List<(long, long)>();
            var vids = new HashSet<long>();
            var tags = new Dictionary<long, string>();
            foreach (var (id, path, has) in videos)
            {
                foreach (string name in FolderNames(path, rootList).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!byName.TryGetValue(name, out var l) || has.Contains(l.Id)) continue;
                    pairs.Add((id, l.Id));
                    vids.Add(id);
                    tags[l.Id] = l.Name;
                }
            }
            return new FolderTagPlan(pairs, vids.Count, tags.Count, tags.Values.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase).ToList());
        }
    }
}
