// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace EnjoypcMovies.Services;

/// <summary>
/// 新しい版を別のフォルダーに広げたとき、近くにある前の版の data を見つけて、この版へ移す。
/// ZIP の中のフォルダーは版の番号入り（ENJOYPC_MOVIES-1.0.0-win-x64 など）なので、
/// 新しい版は別のフォルダーにでき、データは前の版のフォルダーに残るため。
/// 見るのは、この版の data にまだ library.db も settings.json も無いときだけ（＝新しく広げた版を初めて起動したとき）。
/// 「いいえ」と答えたあとは settings.json ができるので、もう聞かない。
/// 決めるのは AppPaths.DataDir を使う前（App.OnStartup のいちばん初め）。
/// </summary>
public static class PreviousDataMover
{
    public const string ExeName = "ENJOYPC_MOVIES.exe";
    public const string MovedNoteName = "DATA_MOVED.txt";

    /// <summary>見つかった前の版。</summary>
    public sealed record Candidate(string AppDir, string DataDir, Version Version, DateTime DatabaseWriteTimeUtc);

    /// <summary>移した結果。</summary>
    public enum MoveResult { Moved, Failed }

    /// <summary>
    /// 前の版を探す。この版をもう使い始めているとき（HasStarted）は null。
    /// 探す場所：この版のフォルダーの親と、その 1 つ上（それぞれ 2 段まで）。
    /// 「すべて展開」の初めの行き先では ZIP の名前のフォルダーの中にもう 1 段できるので、2 段まで見る。
    /// 選ぶのは、exe があり data\library.db があり、この版より古い版（この版のフォルダーを中に含むフォルダーは除く）。いくつもあれば、版が新しいもの→ DB を最後に書いたものの順。
    /// </summary>
    public static Candidate? FindPrevious(string baseDirectory, Version ownVersion, Func<string, Version?>? readVersion = null)
    {
        readVersion ??= ReadExeVersion;
        string own;
        try { own = Path.GetFullPath(baseDirectory).TrimEnd('\\', '/'); }
        catch { return null; }

        if (HasStarted(Path.Combine(own, "data"))) return null;

        var parent = Directory.GetParent(own);
        if (parent == null) return null;
        var roots = new List<DirectoryInfo> { parent };
        if (parent.Parent != null) roots.Add(parent.Parent);

        string ownRoot = Path.GetPathRoot(own) ?? "";
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { own };
        var found = new List<Candidate>();
        int looked = 0;
        const int MaxLook = 3000; // 大きいフォルダー（ダウンロードなど）の中でも、起動を長く止めない

        foreach (var root in roots)
        {
            foreach (var dir in ChildDirs(root.FullName))
            {
                if (++looked > MaxLook) break;
                Consider(dir);
                foreach (var sub in ChildDirs(dir))
                {
                    if (++looked > MaxLook) break;
                    Consider(sub);
                }
            }
        }

        return found
            .OrderByDescending(c => c.Version)
            .ThenByDescending(c => c.DatabaseWriteTimeUtc)
            .FirstOrDefault();

        void Consider(string dir)
        {
            string full;
            try { full = Path.GetFullPath(dir).TrimEnd('\\', '/'); }
            catch { return; }
            if (!seen.Add(full)) return;
            // この版のフォルダーを中に含むフォルダー（新しい版を前の版の中に広げたとき）は、自分の中へは移せないので候補にしない。
            if (Contains(full, own)) return;
            try
            {
                string exe = Path.Combine(full, ExeName);
                string db = Path.Combine(full, "data", "library.db");
                if (!File.Exists(exe) || !File.Exists(db)) return;
                // ほかのドライブからは一瞬では移せないので、案内しない（手で移してもらう。README）。
                if (!string.Equals(Path.GetPathRoot(full), ownRoot, StringComparison.OrdinalIgnoreCase)) return;
                var ver = readVersion(exe);
                // 同じ版・新しい版は、わざとライブラリを分けているかもしれないので案内しない。
                if (ver == null || ver >= ownVersion) return;
                found.Add(new Candidate(full, Path.Combine(full, "data"), ver, File.GetLastWriteTimeUtc(db)));
            }
            catch { /* 読めないフォルダーは飛ばす */ }
        }
    }

    /// <summary>folder が path と同じか、path を中に含むフォルダー（祖先）か。</summary>
    public static bool Contains(string folder, string path)
    {
        string f = folder.TrimEnd('\\', '/');
        string p = path.TrimEnd('\\', '/');
        return string.Equals(f, p, StringComparison.OrdinalIgnoreCase)
            || p.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>この版をもう使い始めているか（data に一覧の記録か設定がある）。</summary>
    public static bool HasStarted(string dataDir) =>
        File.Exists(Path.Combine(dataDir, "library.db")) || File.Exists(Path.Combine(dataDir, "settings.json"));

    private static IEnumerable<string> ChildDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); }
        catch { return Array.Empty<string>(); }
    }

    /// <summary>exe に入っている版（1.0.0.0 など）。読めなければ null。</summary>
    public static Version? ReadExeVersion(string exePath)
    {
        try
        {
            string? v = FileVersionInfo.GetVersionInfo(exePath).FileVersion;
            return Version.TryParse(v, out var parsed) ? Normalize(parsed) : null;
        }
        catch { return null; }
    }

    /// <summary>1.1.0 と 1.1.0.0 を同じに比べるため、足りない桁を 0 にする。</summary>
    public static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    /// <summary>
    /// 前の版の data を、この版のフォルダーの data へ移す（同じドライブの中の名前の付け替えなので、一瞬で終わる）。
    /// この版の data がもうあるとき（使い始めてはいない。起動の記録などだけ）は、いったん脇へよけ、
    /// 移せたら消し、移せなかったら元に戻す。前の版を開いたままだと、移せずに Failed になる（何も変わらない）。
    /// 移せたら、前の版のフォルダーに、移した先を書いたメモ（DATA_MOVED.txt）を置く。
    /// </summary>
    public static MoveResult Move(Candidate from, string baseDirectory, out string? error)
    {
        error = null;
        string own = Path.GetFullPath(baseDirectory).TrimEnd('\\', '/');
        string target = Path.Combine(own, "data");
        string? aside = null;
        try
        {
            if (Directory.Exists(target))
            {
                if (HasStarted(target))
                {
                    error = L.T("この版を、もう使い始めています（data に一覧の記録か設定があります）。");
                    return MoveResult.Failed;
                }
                aside = Path.Combine(own, $"data-before-move-{DateTime.Now:yyyyMMddHHmmss}");
                Directory.Move(target, aside);
            }

            Directory.Move(from.DataDir, target);
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            error = ex.Message;
            if (aside != null && !Directory.Exists(target))
            {
                try { Directory.Move(aside, target); } catch { /* 戻せなくても、次の起動で data は作り直す */ }
            }
            return MoveResult.Failed;
        }

        if (aside != null)
        {
            try { Directory.Delete(aside, recursive: true); } catch { /* 起動の記録だけなので、残っても困らない */ }
        }

        try
        {
            File.WriteAllText(Path.Combine(from.AppDir, MovedNoteName),
                "ENJOYPC MOVIES\r\n\r\n" +
                L.F("このフォルダーのデータ（data フォルダー）は、新しい版のフォルダーへ移しました。\r\n移した先：{0}\r\n移した日時：{1:yyyy-MM-dd HH:mm}\r\n\r\nこのフォルダーは、もう要りません。消してかまいません。\r\nこのフォルダーの ENJOYPC_MOVIES.exe を開くと、データが無いので、空の一覧で始まります。\r\nタスクバーやスタートにピン留めしているときは、新しい版の ENJOYPC_MOVIES.exe でピン留めし直してください。\r\n", target, DateTime.Now));
        }
        catch { /* メモは無くても困らない */ }

        return MoveResult.Moved;
    }
}
