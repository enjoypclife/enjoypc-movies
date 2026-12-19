// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Diagnostics;

namespace EnjoypcMovies.Services
{
    /// <summary>
    /// アプリから開く外のページの住所（ここ 1 か所にまとめる）。
    /// 開くのは既定のブラウザで、アプリ自身は通信しない。
    /// </summary>
    public static class AppLinks
    {
        /// <summary>支援のページ（ENJOYPC WIDGETS と同じ）。</summary>
        public const string SupportUrl = "https://enjoypclife.net/tools/support/";

        /// <summary>ヘルプ：サイトの MOVIES のページ。仮の住所。公開の前に、サイトにこのページを作る。</summary>
        public const string HelpUrl = "https://enjoypclife.net/tools/movies/";

        /// <summary>既定のブラウザで開く。開けなかったら false。</summary>
        public static bool OpenInBrowser(string url)
        {
            try
            {
                Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }
    }
}
