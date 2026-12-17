// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
namespace EnjoypcMovies.Services
{
    /// <summary>ファイルの大きさを、人が読みやすい文字にする（小さい動画が「0 MB」「1 MB」にならないように）。</summary>
    public static class SizeText
    {
        public static string Format(long bytes)
        {
            if (bytes < 0) bytes = 0;
            const double KB = 1024.0, MB = KB * 1024, GB = MB * 1024;
            if (bytes >= GB) return $"{bytes / GB:F1} GB";
            if (bytes >= 10 * MB) return $"{bytes / MB:F0} MB";
            if (bytes >= MB) return $"{bytes / MB:F1} MB";
            if (bytes >= KB) return $"{bytes / KB:F0} KB";
            return $"{bytes} B";
        }
    }
}
