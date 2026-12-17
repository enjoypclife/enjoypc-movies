// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;

namespace EnjoypcMovies.Models
{
    /// <summary>
    /// 状態（DB の watch_status）。版 3 から：0＝ふつう、2＝あとで、9＝いらない。
    /// 1（見た）は使わない。見たかどうかは <see cref="VideoItem.WatchedAt"/> で表す。
    /// </summary>
    public enum WatchStatus
    {
        /// <summary>ふつう（前の「未視聴」）。</summary>
        Unwatched = 0,
        /// <summary>使わない（版 2 までの「見た」。移すときに watched_at へ写して 0 にする）。</summary>
        Watched = 1,
        /// <summary>あとで（前の「見る予定」）。</summary>
        PlanToWatch = 2,
        /// <summary>いらない（一覧から隠す）。</summary>
        Trash = 9
    }

    public class VideoItem
    {
        public long Id { get; set; }
        public string FilePath { get; set; } = string.Empty;
        public string FileName { get; set; } = string.Empty;
        public long FileSize { get; set; }
        public string FileHash { get; set; } = string.Empty;
        public double DurationSec { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public string VideoCodec { get; set; } = string.Empty;
        public double Fps { get; set; }

        public WatchStatus Status { get; set; } = WatchStatus.Unwatched;
        public bool IsFavorite { get; set; }
        /// <summary>見た日時（UTC）。null＝まだ見ていない。</summary>
        public DateTime? WatchedAt { get; set; }
        public int PlayCount { get; set; }
        public DateTime? LastPlayedAt { get; set; }
        public double ResumePositionSec { get; set; }
        public string Memo { get; set; } = string.Empty;

        /// <summary>旧形式（1場面＝1ファイル）のサムネイル。帯の画像ができるまでの表示用。</summary>
        public List<ThumbnailItem> Thumbnails { get; set; } = new();
        /// <summary>新形式（1本＝1枚の帯の画像）。まだ作っていなければ null。</summary>
        public SceneStripInfo? SceneStrip { get; set; }
        public List<LabelItem> Labels { get; set; } = new();
        public DateTime? CreatedAt { get; set; }
    }

    /// <summary>
    /// 1本の動画の場面を横につないだ帯の画像（1場面 320×180 の JPEG）。
    /// 場面 i の位置は 長さ × (0.05 + 0.9 × i / n)。
    /// </summary>
    public sealed class SceneStripInfo
    {
        public const int DefaultFrameWidth = 320;
        public const int DefaultFrameHeight = 180;

        /// <summary>表示用のフルパス（DB には data/thumbnails からの相対パスで入る）。</summary>
        public string ImagePath { get; set; } = string.Empty;
        public int FrameCount { get; set; }
        public int FrameWidth { get; set; } = DefaultFrameWidth;
        public int FrameHeight { get; set; } = DefaultFrameHeight;
        public double[] Timestamps { get; set; } = Array.Empty<double>();

        public static double PositionOf(double durationSec, int index, int frameCount)
            => durationSec * (0.05 + 0.9 * index / Math.Max(1, frameCount));

        public static string FormatTimestamps(IEnumerable<double> values)
            => string.Join(";", values.Select(v => v.ToString("F2", System.Globalization.CultureInfo.InvariantCulture)));

        public static double[] ParseTimestamps(string? text)
        {
            if (string.IsNullOrWhiteSpace(text)) return Array.Empty<double>();
            var list = new List<double>();
            foreach (string part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                if (double.TryParse(part, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double v))
                    list.Add(v);
            }
            return list.ToArray();
        }
    }

    public class ThumbnailItem
    {
        public long Id { get; set; }
        public long VideoId { get; set; }
        public int SeqIndex { get; set; }
        public double TimestampSec { get; set; }
        public string ImagePath { get; set; } = string.Empty;
    }

    public class LabelItem
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        /// <summary>点の色。タグごとではなく、グループの色（グループなしは灰色）。</summary>
        public string ColorHex { get; set; } = TagGroupItem.NoGroupColor;
        public long? ParentId { get; set; }
        /// <summary>入っているタググループ。null＝グループなし。</summary>
        public long? GroupId { get; set; }
        /// <summary>パレットの枠（1〜9）。null＝枠なし。</summary>
        public int? PaletteSlot { get; set; }
    }

    /// <summary>タグのグループ（仕分けのパレットのタブ）。</summary>
    public sealed class TagGroupItem
    {
        public const string NoGroupColor = "#8A8F98";
        public const int PaletteSize = 9;
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string ColorHex { get; set; } = NoGroupColor;
        public int SortOrder { get; set; }
    }

    /// <summary>保存した検索（スマートフォルダ）。</summary>
    public sealed class SmartFolderItem
    {
        public long Id { get; set; }
        public string Name { get; set; } = string.Empty;
        public string Query { get; set; } = string.Empty;
        public int SortOrder { get; set; }
    }
}



namespace EnjoypcMovies.Models
{
    /// <summary>欠損サムネイルの安全な再生成に必要な読み取り専用情報。</summary>
    public sealed class ThumbnailRepairCandidate
    {
        public long ThumbnailId { get; set; }
        public long VideoId { get; set; }
        public string VideoPath { get; set; } = string.Empty;
        public double DurationSec { get; set; }
        public double TimestampSec { get; set; }
        public string ImagePath { get; set; } = string.Empty;
    }
}
