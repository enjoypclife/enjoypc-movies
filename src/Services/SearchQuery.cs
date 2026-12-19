// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace EnjoypcMovies.Services
{
    // 検索欄の書き方（docs/SORT_REWORK_SPEC.md の 3 章）を、木の形に読む。
    // 読めない部分は止めずに「言葉」として探し、Unreadable に残す。
    // 木から SQL の条件を作るのは SearchSqlBuilder。文字はすべてパラメーターで渡す。

    /// <summary>検索の木の 1 つの節。</summary>
    public abstract record SearchNode;

    public sealed record AndNode(IReadOnlyList<SearchNode> Items) : SearchNode;
    public sealed record OrNode(IReadOnlyList<SearchNode> Items) : SearchNode;
    public sealed record NotNode(SearchNode Item) : SearchNode;
    /// <summary>ふつうの言葉：ファイル名・メモ・タグの名前のどれかに含む。</summary>
    public sealed record TermNode(string Text) : SearchNode;
    /// <summary>#タグ：名前がぴったり同じタグが付いている。</summary>
    public sealed record TagNode(string Name) : SearchNode;
    /// <summary>#親／*：名前がその文字で始まるタグが付いている。</summary>
    public sealed record TagPrefixNode(string Prefix) : SearchNode;
    public sealed record FavoriteNode : SearchNode;
    public enum SearchState { Later, Watched, Unwatched, Unsorted, Trash }
    public sealed record StateNode(SearchState State) : SearchNode;
    public enum CompareOp { Greater, GreaterOrEqual, Less, LessOrEqual, Equal }
    public sealed record DurationNode(CompareOp Op, double Seconds) : SearchNode;
    /// <summary>解像度:… ＝ 高さが Height 以上。</summary>
    public sealed record ResolutionNode(int Height) : SearchNode;
    public sealed record PlaceNode(string Text) : SearchNode;

    public sealed record ParsedSearch(
        SearchNode? Root,
        IReadOnlyList<string> Unreadable,
        bool IncludesTrash)
    {
        public bool IsEmpty => Root == null;
    }

    public static class SearchQueryParser
    {
        private sealed record Token(string Text, bool Quoted);

        public static ParsedSearch Parse(string? input)
        {
            var unreadable = new List<string>();
            var tokens = Tokenize(input ?? "");
            var operands = new List<SearchNode>();
            bool pendingOr = false;
            string pendingOrText = "";

            int i = 0;
            while (i < tokens.Count)
            {
                var t = tokens[i];
                if (!t.Quoted && IsOr(t.Text))
                {
                    if (operands.Count == 0 || pendingOr)
                    {
                        // 先頭の OR・続けた OR：言葉として探す
                        unreadable.Add(t.Text);
                        operands.Add(new TermNode(t.Text));
                        pendingOr = false;
                    }
                    else { pendingOr = true; pendingOrText = t.Text; }
                    i++;
                    continue;
                }

                var atom = ParseAtom(tokens, ref i, unreadable);
                if (pendingOr)
                {
                    var last = operands[^1];
                    if (last is OrNode on) operands[^1] = new OrNode(on.Items.Append(atom).ToList());
                    else operands[^1] = new OrNode(new[] { last, atom });
                    // 「a OR b OR c」を 1 つにまとめるため、OR のあとでも続けられるようにする
                    pendingOr = false;
                }
                else operands.Add(atom);
            }
            if (pendingOr)
            {
                // 終わりの OR：言葉として探す
                unreadable.Add(pendingOrText);
                operands.Add(new TermNode(pendingOrText));
            }

            SearchNode? root = operands.Count switch { 0 => null, 1 => operands[0], _ => new AndNode(operands) };
            bool includesTrash = operands.Any(n => n is StateNode { State: SearchState.Trash });
            return new ParsedSearch(root, unreadable, includesTrash);
        }

        private static bool IsOr(string s) => s == "|" || string.Equals(s, "OR", StringComparison.Ordinal);
        private static bool IsNot(string s) => string.Equals(s, "NOT", StringComparison.Ordinal);

        /// <summary>空白で区切る。"…" の中の空白は区切らない。「|」は、引用の外にあれば OR の印として分ける。</summary>
        private static List<Token> Tokenize(string input)
        {
            var tokens = new List<Token>();
            var sb = new StringBuilder();
            bool inQuote = false, firstQuoted = false, any = false;
            void Flush()
            {
                if (any) tokens.Add(new Token(sb.ToString(), firstQuoted));
                sb.Clear(); any = false; firstQuoted = false;
            }
            for (int idx = 0; idx < input.Length; idx++)
            {
                char c = input[idx];
                // \" は、引用符そのものの文字（名前に " を含むタグを #"名前" と書けるように）。
                if (c == '\\' && idx + 1 < input.Length && input[idx + 1] == '"')
                {
                    if (!any) firstQuoted = false;
                    any = true;
                    sb.Append('"');
                    idx++;
                    continue;
                }
                if (c == '"' || c == '“' || c == '”')
                {
                    if (!any) firstQuoted = true;
                    any = true;
                    inQuote = !inQuote;
                    continue;
                }
                if (!inQuote && (char.IsWhiteSpace(c) || c == '　'))
                {
                    Flush();
                    continue;
                }
                if (!inQuote && c == '|')
                {
                    Flush();
                    tokens.Add(new Token("|", false));
                    continue;
                }
                if (!any) firstQuoted = false;
                any = true;
                sb.Append(c);
            }
            Flush();
            // 空の引用（""）は捨てる
            tokens.RemoveAll(t => t.Text.Length == 0);
            return tokens;
        }

        private static SearchNode ParseAtom(List<Token> tokens, ref int i, List<string> unreadable)
        {
            var t = tokens[i++];
            if (t.Quoted) return new TermNode(t.Text);

            if (IsNot(t.Text))
            {
                if (i < tokens.Count && !(!tokens[i].Quoted && IsOr(tokens[i].Text)))
                    return new NotNode(ParseAtom(tokens, ref i, unreadable));
                unreadable.Add(t.Text);
                return new TermNode(t.Text);
            }

            string s = t.Text;
            if (s[0] == '-' || s[0] == '－' || s[0] == '−')
            {
                string rest = s[1..];
                if (rest.Length == 0) { unreadable.Add(s); return new TermNode(s); }
                return new NotNode(ParseWord(rest, unreadable));
            }
            return ParseWord(s, unreadable);
        }

        private static SearchNode ParseWord(string s, List<string> unreadable)
        {
            if (s == "♥" || s == "❤" || s == "♡") return new FavoriteNode();

            if (s[0] == '#' || s[0] == '＃')
            {
                string name = s[1..].Trim();
                if (name.Length == 0) { unreadable.Add(s); return new TermNode(s); }
                if (name.EndsWith('*') || name.EndsWith('＊'))
                {
                    string prefix = name[..^1];
                    if (prefix.Length == 0) { unreadable.Add(s); return new TermNode(s); }
                    return new TagPrefixNode(prefix);
                }
                return new TagNode(name);
            }

            int colon = IndexOfColon(s);
            if (colon > 0)
            {
                string key = CanonicalKey(s[..colon].Trim());
                string value = s[(colon + 1)..].Trim();
                SearchNode? node = key switch
                {
                    "状態" => ParseState(value),
                    "長さ" => ParseDuration(value),
                    "解像度" => ParseResolution(value),
                    "場所" => value.Length > 0 ? new PlaceNode(value) : null,
                    _ => null
                };
                if (node != null) return node;
                if (key is "状態" or "長さ" or "解像度" or "場所") unreadable.Add(s);
            }
            return new TermNode(s);
        }

        /// <summary>
        /// 書き方の言葉（日本語・英語のどちらでも）を、日本語の基本の言葉にそろえる。
        /// 英語：status（state）・length（duration・len）・resolution（res）・place（path・folder）。大文字小文字は気にしない。
        /// 日本語の言葉は、アプリの言語に関係なく、いつでも使える。
        /// </summary>
        private static string CanonicalKey(string key) => key.ToLowerInvariant() switch
        {
            "status" or "state" => "状態",
            "length" or "duration" or "len" => "長さ",
            "resolution" or "res" => "解像度",
            "place" or "path" or "folder" => "場所",
            _ => key
        };

        private static int IndexOfColon(string s)
        {
            int a = s.IndexOf(':'), b = s.IndexOf('：');
            if (a < 0) return b;
            if (b < 0) return a;
            return Math.Min(a, b);
        }

        private static SearchNode? ParseState(string v) => (v.ToLowerInvariant() switch
        {
            "later" => "あとで",
            "watched" => "見た",
            "unwatched" or "new" => "未見",
            "unsorted" => "未仕分け",
            "unwanted" or "trash" => "いらない",
            _ => v
        }) switch
        {
            "あとで" => new StateNode(SearchState.Later),
            "見た" => new StateNode(SearchState.Watched),
            "未見" => new StateNode(SearchState.Unwatched),
            "未仕分け" => new StateNode(SearchState.Unsorted),
            "いらない" => new StateNode(SearchState.Trash),
            _ => null
        };

        private static SearchNode? ParseDuration(string v)
        {
            if (v.Length == 0) return null;
            CompareOp op;
            int skip;
            if (v.StartsWith(">=") || v.StartsWith("≧")) { op = CompareOp.GreaterOrEqual; skip = v[0] == '≧' ? 1 : 2; }
            else if (v.StartsWith("<=") || v.StartsWith("≦")) { op = CompareOp.LessOrEqual; skip = v[0] == '≦' ? 1 : 2; }
            else if (v[0] == '>' || v[0] == '＞') { op = CompareOp.Greater; skip = 1; }
            else if (v[0] == '<' || v[0] == '＜') { op = CompareOp.Less; skip = 1; }
            else if (v[0] == '=' || v[0] == '＝') { op = CompareOp.Equal; skip = 1; }
            else return null; // 演算子がない書き方は読めない

            string rest = ToHalfWidth(v[skip..].Trim());
            int n = 0;
            while (n < rest.Length && (char.IsDigit(rest[n]) || rest[n] == '.')) n++;
            if (n == 0 || !double.TryParse(rest[..n], NumberStyles.Float, CultureInfo.InvariantCulture, out double num) || num < 0) return null;
            string unit = rest[n..].Trim().ToLowerInvariant();
            double factor = unit switch
            {
                "" or "分" or "m" or "min" or "mins" or "minute" or "minutes" => 60,
                "秒" or "s" or "sec" or "secs" => 1,
                "時間" or "h" or "hr" or "hour" or "hours" => 3600,
                _ => -1
            };
            if (factor < 0) return null;
            return new DurationNode(op, num * factor);
        }

        private static SearchNode? ParseResolution(string v)
        {
            string s = ToHalfWidth(v).Trim().ToLowerInvariant();
            if (s.EndsWith('p')) s = s[..^1];
            int h = s switch { "8k" => 4320, "4k" => 2160, "2k" => 1440, _ => 0 };
            if (h == 0 && !(int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out h) && h > 0)) return null;
            return new ResolutionNode(h);
        }

        private static string ToHalfWidth(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s) sb.Append(c is >= '０' and <= '９' ? (char)(c - '０' + '0') : c == '．' ? '.' : c);
            return sb.ToString();
        }
    }

    /// <summary>SQL の条件（videos を v という名前で使う）。値はすべてパラメーター。</summary>
    public sealed record SearchCondition(string Sql, IReadOnlyList<KeyValuePair<string, object>> Parameters);

    public static class SearchSqlBuilder
    {
        public static SearchCondition Build(ParsedSearch parsed)
        {
            if (parsed.Root == null) return new SearchCondition("", Array.Empty<KeyValuePair<string, object>>());
            var ps = new List<KeyValuePair<string, object>>();
            string sql = Emit(parsed.Root, ps);
            return new SearchCondition(sql, ps);
        }

        private static string P(List<KeyValuePair<string, object>> ps, object value)
        {
            string name = "$s" + ps.Count;
            ps.Add(new(name, value));
            return name;
        }

        /// <summary>% と _ と \ は「何でもよい」ではなく、そのままの文字として探す。</summary>
        public static string EscapeLike(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");

        // 「／」と「/」はどちらでも同じに探す（旧フォルダのタグは「親／子」）。
        private static IEnumerable<string> SlashVariants(string s)
            => new[] { s, s.Replace('/', '／'), s.Replace('／', '/') }.Distinct();

        private static string Emit(SearchNode node, List<KeyValuePair<string, object>> ps)
        {
            switch (node)
            {
                case AndNode a: return "(" + string.Join(" AND ", a.Items.Select(n => Emit(n, ps))) + ")";
                case OrNode o: return "(" + string.Join(" OR ", o.Items.Select(n => Emit(n, ps))) + ")";
                case NotNode n: return "NOT " + Emit(n.Item, ps);
                case TermNode t:
                {
                    string p = P(ps, "%" + EscapeLike(t.Text) + "%");
                    return $"(v.file_name LIKE {p} ESCAPE '\\' OR COALESCE(v.memo, '') LIKE {p} ESCAPE '\\' OR EXISTS (SELECT 1 FROM video_labels vl INNER JOIN labels l ON l.id = vl.label_id WHERE vl.video_id = v.id AND l.name LIKE {p} ESCAPE '\\'))";
                }
                case TagNode tag:
                {
                    var conds = SlashVariants(tag.Name).Select(x => $"l.name = {P(ps, x)} COLLATE NOCASE");
                    return $"EXISTS (SELECT 1 FROM video_labels vl INNER JOIN labels l ON l.id = vl.label_id WHERE vl.video_id = v.id AND ({string.Join(" OR ", conds)}))";
                }
                case TagPrefixNode tp:
                {
                    var conds = SlashVariants(tp.Prefix).Select(x => $"l.name LIKE {P(ps, EscapeLike(x) + "%")} ESCAPE '\\'");
                    return $"EXISTS (SELECT 1 FROM video_labels vl INNER JOIN labels l ON l.id = vl.label_id WHERE vl.video_id = v.id AND ({string.Join(" OR ", conds)}))";
                }
                case FavoriteNode: return "COALESCE(v.is_favorite, 0) = 1";
                case StateNode s:
                    return s.State switch
                    {
                        SearchState.Later => "v.watch_status = 2",
                        SearchState.Watched => "v.watched_at IS NOT NULL",
                        SearchState.Unwatched => "v.watched_at IS NULL",
                        SearchState.Unsorted => "(v.watch_status != 9 AND NOT EXISTS (SELECT 1 FROM video_labels vlu WHERE vlu.video_id = v.id))",
                        _ => "v.watch_status = 9"
                    };
                case DurationNode d:
                {
                    string op = d.Op switch
                    {
                        CompareOp.Greater => ">", CompareOp.GreaterOrEqual => ">=",
                        CompareOp.Less => "<", CompareOp.LessOrEqual => "<=", _ => "="
                    };
                    return $"v.duration_sec {op} {P(ps, d.Seconds)}";
                }
                case ResolutionNode r: return $"COALESCE(v.height, 0) >= {P(ps, (long)r.Height)}";
                case PlaceNode pl:
                {
                    string text = pl.Text.Replace('/', '\\');
                    return $"v.file_path LIKE {P(ps, "%" + EscapeLike(text) + "%")} ESCAPE '\\'";
                }
                default: throw new InvalidOperationException("未知の検索の節です。");
            }
        }
    }
}
