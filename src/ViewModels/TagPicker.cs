// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;

namespace EnjoypcMovies.ViewModels
{
    /// <summary>
    /// サーチの検索欄の下のタグ 1 つ（「よく使う」のボタンと、「すべてのタグ」の一覧のチェックボックスで同じものを使う）。
    /// IsSelected は検索欄の文字から決める（検索欄が正）。
    /// </summary>
    public sealed partial class PickTag : ObservableObject
    {
        public LabelItem Label { get; }
        public PickTag(LabelItem label, int count) { Label = label; _count = count; }
        public string Name => Label.Name;
        public string ColorHex => Label.ColorHex;
        [ObservableProperty] private int _count;
        [ObservableProperty] private bool _isSelected;
        /// <summary>「すべてのタグ」の絞り込みに合っているか。</summary>
        [ObservableProperty] private bool _isVisible = true;
    }

    /// <summary>「すべてのタグ」の一覧のグループ 1 つ。</summary>
    public sealed partial class PickTagGroup : ObservableObject
    {
        public string Name { get; }
        public string ColorHex { get; }
        public ObservableCollection<PickTag> Tags { get; } = new();
        [ObservableProperty] private bool _isVisible = true;
        public PickTagGroup(string name, string colorHex) { Name = name; ColorHex = colorHex; }
    }

    /// <summary>タグの選び方の決まり（画面に関係しない部分。テストで確かめる）。</summary>
    public static class TagPickRules
    {
        /// <summary>「よく使う」に並べる数。</summary>
        public const int FrequentCount = 8;

        /// <summary>
        /// 検索欄の文字が「タグだけを OR でつないだ形」（#a、#a OR #b …）なら、そのタグの名前を返す。空なら空の一覧。
        /// それ以外の書き方（言葉・AND・除く・#親* など）なら null（ボタンの選んだ印は付けない）。
        /// </summary>
        public static IReadOnlyList<string>? ReadOrTags(string? text)
        {
            var parsed = SearchQueryParser.Parse(text);
            if (parsed.Unreadable.Count > 0) return null;
            switch (parsed.Root)
            {
                case null: return Array.Empty<string>();
                case Services.TagNode t: return new[] { t.Name };
                case OrNode o when o.Items.All(i => i is Services.TagNode):
                    return o.Items.Cast<Services.TagNode>().Select(i => i.Name).ToList();
                default: return null;
            }
        }

        /// <summary>
        /// タグを 1 つ押したあとの検索欄の言葉：選んでいなければ足し（added＝true）、選んでいれば外す。
        /// いまの言葉がタグだけを OR でつないだ形でないときは、このタグだけにする。
        /// </summary>
        public static string Toggle(string? text, string tagName, out bool added)
        {
            var names = ReadOrTags(text)?.ToList() ?? new List<string>();
            added = names.RemoveAll(x => SameName(x, tagName)) == 0;
            if (added) names.Add(tagName);
            return ComposeOrTags(names);
        }

        /// <summary>タグの名前を、検索欄の言葉（#a OR #b）にする。同じ名前は 1 つにする。</summary>
        public static string ComposeOrTags(IEnumerable<string> names)
            => string.Join(" OR ", names.Distinct(NameComparer).Select(SearchViewModel.TagToken));

        /// <summary>タグの名前が同じか（大文字・小文字と「/」「／」の違いは同じとみなす。DB の探し方に合わせる）。</summary>
        public static bool SameName(string a, string b) => NameComparer.Equals(a, b);

        public static readonly IEqualityComparer<string> NameComparer = new SlashInsensitiveComparer();

        private sealed class SlashInsensitiveComparer : IEqualityComparer<string>
        {
            private static string Norm(string s) => s.Replace('／', '/');
            public bool Equals(string? x, string? y)
                => x == null || y == null ? x == y : string.Equals(Norm(x), Norm(y), StringComparison.OrdinalIgnoreCase);
            public int GetHashCode(string s) => StringComparer.OrdinalIgnoreCase.GetHashCode(Norm(s));
        }

        /// <summary>
        /// 「よく使う」のタグを選ぶ：サーチで選んだ回数の多い順。記録が少ないうちは、付いた動画の多い順で埋める。
        /// 同じなら名前の順。最大 <paramref name="max"/> 個。
        /// </summary>
        public static List<LabelItem> PickFrequent(IEnumerable<LabelItem> labels, IReadOnlyDictionary<long, int> uses,
            IReadOnlyDictionary<long, int> videoCounts, int max = FrequentCount)
            => labels
                .OrderByDescending(l => uses.TryGetValue(l.Id, out int u) ? u : 0)
                .ThenByDescending(l => videoCounts.TryGetValue(l.Id, out int c) ? c : 0)
                .ThenBy(l => l.Name, StringComparer.CurrentCulture)
                .ThenBy(l => l.Id)
                .Take(max)
                .ToList();

        /// <summary>名前の絞り込み：空なら全部。大文字・小文字と、全角・半角の空白の違いは見ない。</summary>
        public static bool MatchesFilter(string name, string? filter)
        {
            if (string.IsNullOrWhiteSpace(filter)) return true;
            foreach (string part in filter.Split(new[] { ' ', '　' }, StringSplitOptions.RemoveEmptyEntries))
                if (name.IndexOf(part, StringComparison.CurrentCultureIgnoreCase) < 0) return false;
            return true;
        }
    }
}
