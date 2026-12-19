// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class EnglishTableTests
{
    private static string SrcDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !Directory.Exists(Path.Combine(d.FullName, "src", "Core"))) d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d!.FullName, "src");
    }

    [Fact]
    public void Every_Tr_key_in_xaml_is_in_the_english_table()
    {
        var missing = new List<string>();
        int count = 0;
        foreach (var f in Directory.EnumerateFiles(SrcDir(), "*.xaml", SearchOption.AllDirectories))
        {
            if (f.Contains(@"\obj\") || f.Contains(@"\bin\")) continue;
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{l:Tr '((?:[^'\\]|\\.)*)'\}"))
            {
                count++;
                var key = WebUtility.HtmlDecode(m.Groups[1].Value);
                if (!Strings.En.ContainsKey(key)) missing.Add(Path.GetFileName(f) + ": " + key);
            }
        }
        Assert.True(count > 100, "Tr が見つかりません");
        Assert.True(missing.Count == 0, "英語の表にない文：\n" + string.Join("\n", missing));
    }

    [Fact]
    public void English_values_are_not_empty_and_have_no_japanese_letters()
    {
        var ja = new Regex(@"[\u3040-\u30ff\u4e00-\u9fff]");
        foreach (var (k, v) in Strings.En)
        {
            Assert.False(string.IsNullOrWhiteSpace(v), k);
            Assert.False(ja.IsMatch(v), k + " → " + v);
        }
    }

    [Fact]
    public void T_returns_english_only_in_english_and_falls_back_to_japanese()
    {
        try
        {
            L.Set("en");
            Assert.Equal("Search", L.T("サーチ"));
            Assert.Equal("表にない日本語", L.T("表にない日本語"));
            L.Set("ja");
            Assert.Equal("サーチ", L.T("サーチ"));
        }
        finally { L.Set("ja"); }
    }

    [Fact]
    public void Init_follows_setting_and_old_settings_files_still_load()
    {
        try
        {
            L.Override = null;
            L.Init("en"); Assert.True(L.En);
            L.Init("ja"); Assert.False(L.En);
            Assert.Equal("auto", new AppSettings().Language);
            // Language が無い古い設定ファイルも読める
            var s = JsonSerializer.Deserialize<AppSettings>("{\"ThumbnailCount\":12}")!;
            Assert.Equal("auto", s.Language);
            var path = Path.Combine(Path.GetTempPath(), "lang-" + Guid.NewGuid().ToString("N") + ".json");
            File.WriteAllText(path, "{\"Language\":\"en\"}");
            Assert.Equal("en", L.ReadSetting(path));
            File.WriteAllText(path, "{\"ThumbnailCount\":6}");
            Assert.Null(L.ReadSetting(path));
            File.WriteAllText(path, "こわれた");
            Assert.Null(L.ReadSetting(path));
            File.Delete(path);
            Assert.Null(L.ReadSetting(path));
        }
        finally { L.Set("ja"); }
    }

    [Fact]
    public void Placeholders_match_between_japanese_and_english()
    {
        // L.F は日本語・英語のどちらでも同じ引数を渡す。番号が食い違うと、英語で FormatException になる。
        var ph = new Regex(@"\{(\d+)(?:[:,][^}]*)?\}");
        foreach (var (k, v) in Strings.En)
        {
            var a = ph.Matches(k).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToList();
            var b = ph.Matches(v).Select(m => m.Groups[1].Value).Distinct().OrderBy(x => x).ToList();
            Assert.True(a.SequenceEqual(b), k + " → " + v);
        }
    }

    [Fact]
    public void Counts_read_naturally_in_both_languages()
    {
        try
        {
            L.Set("en");
            Assert.Equal("1 video", L.Videos(1));
            Assert.Equal("0 videos", L.Videos(0));
            Assert.Equal("1,234 videos", L.Videos(1234));
            Assert.Equal("1 item", L.Items(1));
            Assert.Equal("2 folders", L.Folders(2));
            Assert.Equal("1 time", L.Times(1));
            Assert.Equal("Showing 1 video", L.F("表示中 {0}", L.Videos(1)));
            L.Set("ja");
            Assert.Equal("1 本", L.Videos(1));
            Assert.Equal("6 本", L.Videos(6));
            Assert.Equal("2 フォルダー", L.Folders(2));
            Assert.Equal("表示中 6 本", L.F("表示中 {0}", L.Videos(6)));
        }
        finally { L.Set("ja"); }
    }
}
