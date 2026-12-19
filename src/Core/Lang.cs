// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;

namespace EnjoypcMovies
{
    /// <summary>
    /// 画面の文字の言語（日本語・英語）。コードには日本語のまま書き、L.T("日本語") / L.F("{0} 本", n) で包む。
    /// 英語のときは Core/Strings.En*.cs の表から引く。表にないときは日本語のまま出す（落ちない）。
    /// 文字を足したら、表にも足す（tools\check-english.ps1 で足りないものを探せる）。
    /// </summary>
    public static class L
    {
        /// <summary>今の言語（"ja" か "en"）。</summary>
        public static string Lang { get; private set; } = "ja";
        public static bool En => Lang == "en";

        /// <summary>確かめ用：環境変数 ENJOYPC_LANG（ja・en）があれば、設定より優先する。</summary>
        public static string? Override { get; set; }

        /// <summary>設定（"auto"・"ja"・"en"）から決める。auto は Windows の表示の言語に合わせる（日本語以外は英語）。</summary>
        public static void Init(string? setting)
        {
            Lang = (Override ?? setting) switch
            {
                "ja" => "ja",
                "en" => "en",
                _ => CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ja" ? "ja" : "en",
            };
        }

        /// <summary>設定のファイル（settings.json）から Language だけを先に読む。ファイルが無い・壊れている・古いときは null（auto になる）。</summary>
        public static string? ReadSetting(string settingsPath)
        {
            try
            {
                if (!File.Exists(settingsPath)) return null;
                using var doc = JsonDocument.Parse(File.ReadAllText(settingsPath));
                if (doc.RootElement.ValueKind == JsonValueKind.Object
                    && doc.RootElement.TryGetProperty("Language", out var v) && v.ValueKind == JsonValueKind.String)
                    return v.GetString();
            }
            catch (Exception) { }
            return null;
        }

        /// <summary>確認（テスト）用：言語を直接決める。</summary>
        public static void Set(string lang) => Lang = lang == "en" ? "en" : "ja";

        public static string T(string ja) => En && Strings.En.TryGetValue(ja, out var e) ? e : ja;

        public static string F(string ja, params object?[] args) => string.Format(CultureInfo.CurrentCulture, T(ja), args);

        /// <summary>数と単位（日本語「6 本」・英語「1 video」「6 videos」）。</summary>
        public static string N(long n, string jaUnit, string one, string many)
            => En ? (n == 1 ? $"1 {one}" : string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", n, many))
                  : string.Format(CultureInfo.CurrentCulture, "{0:N0} {1}", n, jaUnit);
        public static string Videos(long n) => N(n, "本", "video", "videos");
        public static string Items(long n) => N(n, "件", "item", "items");
        public static string Folders(long n) => N(n, "フォルダー", "folder", "folders");
        public static string Times(long n) => N(n, "回", "time", "times");

        /// <summary>並べるときの区切り（日本語「、」・英語「, 」）。</summary>
        public static string Comma => En ? ", " : "、";
    }
}
