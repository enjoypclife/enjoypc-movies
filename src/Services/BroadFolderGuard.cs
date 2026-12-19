// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace EnjoypcMovies.Services;

/// <summary>
/// 登録しようとしたフォルダーが、「とても大きな場所」かを決める。
/// ドライブのいちばん上（C:\ など）・Windows のフォルダー・Program Files（x86 も）・ユーザーのフォルダーそのもの。
/// そこを登録すると、中まで全部を調べるので時間がかかる（元の動画は変えない）。決めるのは名前だけで、中身は見ない。
/// </summary>
public static class BroadFolderGuard
{
    /// <summary>この PC の「大きな場所」の一覧（Windows・Program Files・Program Files (x86)・ユーザーのフォルダー）。</summary>
    public static IReadOnlyList<string> SpecialFolders()
    {
        var list = new List<string>();
        foreach (var f in new[]
        {
            Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.UserProfile,
        })
        {
            string p = Environment.GetFolderPath(f);
            if (!string.IsNullOrWhiteSpace(p)) list.Add(p);
        }
        return list;
    }

    public static bool IsBroad(string folder) => IsBroad(folder, SpecialFolders());

    /// <summary>special の中のどれかと同じフォルダーか、ドライブ・共有のいちばん上なら true（大文字小文字・終わりの \ は見ない）。</summary>
    public static bool IsBroad(string folder, IEnumerable<string> special)
    {
        if (string.IsNullOrWhiteSpace(folder)) return false;
        string full;
        try { full = Path.GetFullPath(folder); }
        catch (Exception) { return false; }

        string? root = Path.GetPathRoot(full);
        if (!string.IsNullOrEmpty(root) && Same(full, root)) return true;

        foreach (string s in special)
        {
            if (string.IsNullOrWhiteSpace(s)) continue;
            try { if (Same(full, Path.GetFullPath(s))) return true; }
            catch (Exception) { /* 読めない名前は飛ばす */ }
        }
        return false;
    }

    private static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\', '/'), b.TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
}
