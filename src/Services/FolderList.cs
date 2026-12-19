// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EnjoypcMovies.Services;

/// <summary>
/// 左の「動画のフォルダー」に出すフォルダーの一覧を作る。
/// 出すのは、登録したフォルダー（AddedFolders）と監視フォルダーを合わせたもの。
/// </summary>
public static class FolderList
{
    /// <summary>登録したフォルダーと監視フォルダーを合わせ、同じものを 1 つにして、名前の順に並べる（大文字小文字・終わりの \ は見ない）。</summary>
    public static List<string> Merge(IEnumerable<string>? added, IEnumerable<string>? watched)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var list = new List<string>();
        foreach (string f in (added ?? Enumerable.Empty<string>()).Concat(watched ?? Enumerable.Empty<string>()))
        {
            string? n = Clean(f);
            if (n != null && seen.Add(n)) list.Add(n);
        }
        list.Sort(StringComparer.OrdinalIgnoreCase);
        return list;
    }

    /// <summary>
    /// 1.1.0 より前の設定のために、登録したフォルダーを作り直す。
    /// 監視フォルダーと、一覧の動画が入っているフォルダーのうち、ほかのどれの中にも入っていない、いちばん上のものだけを残す。
    /// （例：C:\V\A と C:\V\A\B があれば C:\V\A だけ。登録したのが C:\V でも、動画が A・B にしかなければ A・B が出る）
    /// </summary>
    public static List<string> TopFolders(IEnumerable<string>? watched, IEnumerable<string> videoFilePaths)
    {
        var candidates = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string w in watched ?? Enumerable.Empty<string>())
        {
            string? n = Clean(w);
            if (n != null) candidates.Add(n);
        }
        foreach (string file in videoFilePaths)
        {
            string? dir;
            try { dir = Path.GetDirectoryName(file); }
            catch (Exception) { continue; }
            string? n = Clean(dir);
            if (n != null) candidates.Add(n);
        }

        var kept = new List<string>();
        foreach (string c in candidates.OrderBy(x => x.Length).ThenBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            if (!kept.Any(k => PreviousDataMover.Contains(k, c))) kept.Add(c);
        }
        kept.Sort(StringComparer.OrdinalIgnoreCase);
        return kept;
    }

    /// <summary>フォルダーの名前をそろえる（フルパス・終わりの \ を取る。ドライブのいちばん上は C:\ のまま）。読めない名前は null。</summary>
    public static string? Clean(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            string full = Path.GetFullPath(folder);
            string? root = Path.GetPathRoot(full);
            string trimmed = full.TrimEnd('\\', '/');
            return root != null && trimmed.Length < root.TrimEnd('\\', '/').Length + 1 ? root : trimmed;
        }
        catch (Exception) { return null; }
    }

    public static bool Same(string a, string b) =>
        string.Equals(Clean(a), Clean(b), StringComparison.OrdinalIgnoreCase);
}
