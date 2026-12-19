// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Threading;
using Microsoft.Data.Sqlite;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services
{
    public class SimilarVideoService
    {
        private readonly string _connectionString;
        private readonly string _thumbRootDir;

        public SimilarVideoService(string dbPath, string thumbRootDir)
        {
            // 共有キャッシュは使わない（DatabaseService と同じ。ハッシュを書いている間も一覧を読めるように）。
            _connectionString = new SqliteConnectionStringBuilder { DataSource = dbPath }.ToString();
            _thumbRootDir = thumbRootDir;
        }

        public static ulong ComputeDHash(string imagePath)
        {
            if (!File.Exists(imagePath)) return 0;

            // DecodePixelWidth／Height を決めているので、大きい画像でも小さく読む。
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(imagePath, UriKind.Absolute);
            bitmap.DecodePixelWidth = 9;
            bitmap.DecodePixelHeight = 8;
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.EndInit();
            bitmap.Freeze();

            var grayBitmap = new FormatConvertedBitmap(bitmap, PixelFormats.Gray8, null, 0);
            byte[] pixels = new byte[9 * 8];
            grayBitmap.CopyPixels(pixels, 9, 0);

            ulong hash = 0;
            int bitIndex = 0;
            for (int y = 0; y < 8; y++)
            {
                for (int x = 0; x < 8; x++)
                {
                    byte left = pixels[y * 9 + x];
                    byte right = pixels[y * 9 + (x + 1)];
                    if (left > right)
                    {
                        hash |= (1UL << bitIndex);
                    }
                    bitIndex++;
                }
            }
            return hash;
        }

        /// <summary>
        /// 画像を全部の大きさで読むときの上限（画素の数）。ふつうの帯（320×180 の 12 枚＝約 70 万画素）よりずっと大きい。
        /// これを超える画像（壊れた・入れかえられた画像など）は、高さを縮めて読む（メモリーを使い切らないように）。
        /// </summary>
        public const long MaxFullDecodePixels = 16L * 1024 * 1024;
        private const int ReducedDecodeHeight = 720;

        /// <summary>画像の大きさ（画素）を、中身を読まずにファイルの頭だけで調べる。読めなければ (0, 0)。</summary>
        public static (int Width, int Height) PeekPixelSize(string path)
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None);
            if (decoder.Frames.Count == 0) return (0, 0);
            return (decoder.Frames[0].PixelWidth, decoder.Frames[0].PixelHeight);
        }

        /// <summary>とても大きい画像なら、縮めて読むための高さ（それ以外は 0＝縮めない）。</summary>
        public static int ReducedHeightFor(int width, int height)
            => (long)width * height > MaxFullDecodePixels && height > ReducedDecodeHeight ? ReducedDecodeHeight : 0;

        /// <summary>
        /// dHash を作るときに起きうる失敗（壊れた画像・読めない形式など）。1 枚が失敗しても、ほかは続ける。
        /// 止めた（OperationCanceledException）ときと、メモリーが足りないときは含めない。
        /// </summary>
        public static bool IsImageFailure(Exception ex)
            => ex is not OperationCanceledException && ex is not OutOfMemoryException;

        /// <summary>帯の画像の中の1場面（index 番目）から dHash を作る。</summary>
        public static ulong ComputeDHashFromStrip(string stripPath, int frameIndex, int frameCount, int frameWidth, int frameHeight)
        {
            if (!File.Exists(stripPath) || frameCount <= 0) return 0;
            var (pw, ph) = PeekPixelSize(stripPath);
            if (pw <= 0 || ph <= 0) return 0;
            int reduced = ReducedHeightFor(pw, ph);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.UriSource = new Uri(stripPath, UriKind.Absolute);
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.IgnoreImageCache;
            if (reduced > 0) bitmap.DecodePixelHeight = reduced;
            bitmap.EndInit();
            bitmap.Freeze();
            // 縮めて読んだときは、1 場面の大きさも同じ割合で縮める。
            double scale = reduced > 0 ? (double)bitmap.PixelHeight / ph : 1.0;
            int fw = Math.Min((int)(frameWidth * scale), bitmap.PixelWidth / frameCount);
            int fh = Math.Min((int)(frameHeight * scale), bitmap.PixelHeight);
            if (fw <= 0 || fh <= 0) return 0;
            var cropped = new CroppedBitmap(bitmap, new System.Windows.Int32Rect(Math.Clamp(frameIndex, 0, frameCount - 1) * fw, 0, fw, fh));
            var small = new TransformedBitmap(cropped, new ScaleTransform(9.0 / fw, 8.0 / fh));
            var gray = new FormatConvertedBitmap(small, PixelFormats.Gray8, null, 0);
            if (gray.PixelWidth < 9 || gray.PixelHeight < 8) return 0;
            byte[] pixels = new byte[gray.PixelWidth * gray.PixelHeight];
            gray.CopyPixels(pixels, gray.PixelWidth, 0);
            ulong hash = 0;
            int bit = 0;
            for (int y = 0; y < 8; y++)
                for (int x = 0; x < 8; x++, bit++)
                    if (pixels[y * gray.PixelWidth + x] > pixels[y * gray.PixelWidth + x + 1]) hash |= 1UL << bit;
            return hash;
        }

        /// <summary>進み具合。Fraction は 0〜1。</summary>
        public sealed record Progress(string Text, double Fraction);

        private sealed record Row(SimilarEntryInfo Info, string? Saved, string? Path, long Key, bool IsStrip, int FrameCount, int FrameWidth, int FrameHeight);
        private sealed record SimilarEntryInfo(long Id, string FileName, double DurationSec, int Width, int Height, long FileSize);

        /// <summary>
        /// 似た動画のまとまりを探す。画面を止めないよう、読み・ハッシュ作り・比べを裏の作業で行う。
        /// 作ったハッシュは DB に残すので、2 回目からは速い。cancel されても、ここまでに作ったハッシュは残す。
        /// </summary>
        public Task<List<SimilarGroup>> FindAsync(IProgress<Progress>? progress, CancellationToken ct)
            => Task.Run(() => FindCoreAsync(progress, ct), CancellationToken.None);

        private async Task<List<SimilarGroup>> FindCoreAsync(IProgress<Progress>? progress, CancellationToken ct)
        {
            progress?.Report(new Progress(L.T("動画の一覧を読んでいます…"), 0));
            var rows = new List<Row>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);

            // 帯の画像があれば、その真ん中（長さの 50% の位置。6枚でも12枚でも同じ位置）の場面で比べる。
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT v.id, v.file_name, v.duration_sec, v.width, v.height, v.file_size,
                           s.image_path, s.phash, s.frame_count, s.frame_width, s.frame_height
                    FROM videos v INNER JOIN scene_strips s ON v.id = s.video_id
                    WHERE v.watch_status != 9;";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    string? full = DatabaseService.ResolveInsideRoot(_thumbRootDir, r.GetString(6));
                    if (full == null) continue;
                    rows.Add(new Row(ReadInfo(r), r.IsDBNull(7) ? null : r.GetString(7), full, r.GetInt64(0), true,
                        r.GetInt32(8), r.GetInt32(9), r.GetInt32(10)));
                }
            }
            // まだ帯のない動画は、旧形式の3枚目で比べる（移行が終わるまでの間だけ）。
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"
                    SELECT v.id, v.file_name, v.duration_sec, v.width, v.height, v.file_size,
                           t.image_path, t.phash, 0, 0, 0, t.id
                    FROM videos v INNER JOIN thumbnails t ON v.id = t.video_id
                    WHERE v.watch_status != 9 AND t.seq_index = 2
                      AND NOT EXISTS (SELECT 1 FROM scene_strips s WHERE s.video_id = v.id);";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                {
                    string? full = DatabaseService.ResolveInsideRoot(_thumbRootDir, r.GetString(6));
                    if (full == null) continue;
                    rows.Add(new Row(ReadInfo(r), r.IsDBNull(7) ? null : r.GetString(7), full, r.GetInt64(11), false, 0, 0, 0));
                }
            }

            // ハッシュ：保存してあればそれを使い、なければ画像から作る（並べて作る。止められる）。
            var hashes = new ulong[rows.Count];
            var fresh = new System.Collections.Concurrent.ConcurrentBag<(Row Row, ulong Hash)>();
            var todo = new List<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                if (!string.IsNullOrEmpty(rows[i].Saved) && ulong.TryParse(rows[i].Saved, System.Globalization.NumberStyles.HexNumber, null, out var parsed)) hashes[i] = parsed;
                else todo.Add(i);
            }
            int done = 0;
            try
            {
                if (todo.Count > 0)
                {
                    var opt = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) };
                    await Parallel.ForEachAsync(todo, opt, (i, token) =>
                    {
                        var row = rows[i];
                        ulong h = 0;
                        try
                        {
                            h = row.IsStrip
                                ? ComputeDHashFromStrip(row.Path!, row.FrameCount / 2, row.FrameCount, row.FrameWidth, row.FrameHeight)
                                : ComputeDHash(row.Path!);
                        }
                        // 壊れた画像（FileFormatException・COMException など）は、その 1 本だけ比べない。
                        catch (Exception ex) when (IsImageFailure(ex)) { h = 0; }
                        hashes[i] = h;
                        if (h != 0) fresh.Add((row, h));
                        int d = Interlocked.Increment(ref done);
                        if ((d & 31) == 0) progress?.Report(new Progress(L.F("場面を調べています（{0:N0} / {1:N0}）", d, todo.Count), 0.7 * d / todo.Count));
                        return ValueTask.CompletedTask;
                    }).ConfigureAwait(false);
                }
            }
            finally
            {
                // 途中で止めても、作ったハッシュは残す（次は速い）。
                if (!fresh.IsEmpty) await SaveHashesAsync(conn, fresh).ConfigureAwait(false);
            }

            progress?.Report(new Progress(L.T("似た動画を比べています…"), 0.7));
            var entries = new List<SimilarEntry>(rows.Count);
            var seen = new HashSet<long>();
            for (int i = 0; i < rows.Count; i++)
            {
                var info = rows[i].Info;
                if (hashes[i] == 0 || !seen.Add(info.Id)) continue;
                entries.Add(new SimilarEntry(info.Id, info.FileName, info.DurationSec, info.Width, info.Height, info.FileSize, hashes[i]));
            }
            var cmp = new System.Progress<(int Done, int Total)>(p =>
                progress?.Report(new Progress(L.F("似た動画を比べています（{0:N0} / {1:N0}）", p.Done, p.Total), 0.7 + 0.3 * (p.Total == 0 ? 1 : (double)p.Done / p.Total))));
            var groups = SimilarGrouping.Group(entries, SimilarGrouping.MaxDistance, cmp, ct);
            progress?.Report(new Progress(L.T("できました"), 1));
            return groups;
        }

        private static SimilarEntryInfo ReadInfo(SqliteDataReader r) => new(
            r.GetInt64(0), r.GetString(1), r.GetDouble(2),
            r.IsDBNull(3) ? 0 : r.GetInt32(3), r.IsDBNull(4) ? 0 : r.GetInt32(4), r.GetInt64(5));

        private static async Task SaveHashesAsync(SqliteConnection conn, IEnumerable<(Row Row, ulong Hash)> fresh)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync().ConfigureAwait(false);
            await using var up = conn.CreateCommand();
            up.Transaction = tx;
            var h = up.Parameters.Add("$h", SqliteType.Text);
            var k = up.Parameters.Add("$k", SqliteType.Integer);
            foreach (var group in fresh.GroupBy(x => x.Row.IsStrip))
            {
                up.CommandText = group.Key
                    ? "UPDATE scene_strips SET phash = $h WHERE video_id = $k;"
                    : "UPDATE thumbnails SET phash = $h WHERE id = $k;";
                foreach (var (row, hash) in group) { h.Value = hash.ToString("x16"); k.Value = row.Key; await up.ExecuteNonQueryAsync().ConfigureAwait(false); }
            }
            await tx.CommitAsync().ConfigureAwait(false);
        }
    }
}
