// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.IO;

namespace EnjoypcMovies.Services;

/// <summary>
/// データ（DB・場面の画像・バックアップ・設定・ログ）の置き場所。
/// 標準はアプリの exe のとなりの data フォルダ。そこに書けないとき（Program Files など）だけ、
/// %LOCALAPPDATA%\ENJOYPC MOVIES\data を使う。決めるのは起動のとき1回だけ。
/// </summary>
public static class AppPaths
{
    private static string? _dataDir;

    public static string DataDir => _dataDir ??= Resolve(AppDomain.CurrentDomain.BaseDirectory);

    public static string DatabasePath => Path.Combine(DataDir, "library.db");
    public static string ThumbnailRoot => Path.Combine(DataDir, "thumbnails");
    public static string BackupDirectory => Path.Combine(DataDir, "backups");
    /// <summary>mpv が組み立てたシェーダーを残す場所。2 回目からの最初の絵を速くする（消しても作り直すだけ）。</summary>
    public static string MpvCacheDir => MpvCacheDirFor(DataDir);

    public static string MpvCacheDirFor(string dataDir) => Path.Combine(dataDir, "cache", "mpv");

    public static string Resolve(string baseDirectory)
    {
        string beside = Path.Combine(baseDirectory, "data");
        if (CanWrite(beside)) return beside;
        string fallback = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ENJOYPC MOVIES", "data");
        Directory.CreateDirectory(fallback);
        return fallback;
    }

    /// <summary>そのフォルダーを作れて、中にファイルを書けるか（試しに書いて消す）。</summary>
    public static bool CanWrite(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, $".write-test-{Environment.ProcessId}");
            File.WriteAllText(probe, "x");
            File.Delete(probe);
            return true;
        }
        catch { return false; }
    }
}

/// <summary>
/// data\error.log に1件ずつ足す（スキャンで登録できなかった動画・思わぬエラーなど）。
/// いくつもの裏の処理から同時に呼ばれるので、1つずつ書く。1MB を超えたら error.old.log に回す。
/// 書けなくてもアプリは止めない。
/// </summary>
public static class AppLog
{
    private const long MaxBytes = 1024 * 1024;
    private static readonly object Sync = new();

    public static string LogPath => Path.Combine(AppPaths.DataDir, "error.log");

    public static void Write(string message)
    {
        try
        {
            lock (Sync)
            {
                string path = LogPath;
                var info = new FileInfo(path);
                if (info.Exists && info.Length > MaxBytes)
                    File.Move(path, Path.Combine(AppPaths.DataDir, "error.old.log"), overwrite: true);
                File.AppendAllText(path, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
        {
            System.Diagnostics.Debug.WriteLine($"Could not write error.log: {ex.Message}");
        }
    }
}
