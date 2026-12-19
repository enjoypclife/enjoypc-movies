// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services
{
    public sealed class VideoScannerService
    {
        private readonly DatabaseService _db;
        private readonly string _ffmpegPath;
        private readonly string _ffprobePath;
        private readonly string _thumbnailRootDir;
        private static readonly UTF8Encoding Utf8NoBom = new(false);
        private readonly SemaphoreSlim[] _pathLocks = Enumerable.Range(0, 64).Select(_ => new SemaphoreSlim(1, 1)).ToArray();

        private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".mp4", ".mkv", ".avi", ".wmv", ".mov", ".webm", ".flv", ".m4v", ".ts", ".m2ts", ".mpg", ".mpeg"
        };

        public VideoScannerService(DatabaseService db, string baseDir)
        {
            _db = db;
            _ffmpegPath = Path.Combine(baseDir, "libs", "ffmpeg.exe");
            _ffprobePath = Path.Combine(baseDir, "libs", "ffprobe.exe");
            _thumbnailRootDir = AppPaths.ThumbnailRoot;
            Directory.CreateDirectory(_thumbnailRootDir);
        }

        public async Task ScanDirectoryAsync(
            string targetFolder,
            int thumbnailCount = 6,
            int maxConcurrency = 4,
            IProgress<(int current, int total, string currentFile)>? progress = null,
            CancellationToken ct = default)
        {
            // Compatibility wrapper: enumeration and work are bounded; no all-files Task fan-out.
            var queue = new ScanQueueService(this, _db, Path.GetDirectoryName(_thumbnailRootDir) is string dataDir
                ? Path.GetDirectoryName(dataDir) ?? AppDomain.CurrentDomain.BaseDirectory
                : AppDomain.CurrentDomain.BaseDirectory);
            queue.ProgressChanged += p => progress?.Report((p.Processed, p.Discovered, p.CurrentFile));
            await queue.RunDirectoryAsync(targetFolder, thumbnailCount, maxConcurrency, cancellationToken: ct).ConfigureAwait(false);
        }

        public static bool IsSupportedVideo(string filePath) => SupportedExtensions.Contains(Path.GetExtension(filePath));

        public async Task<bool> ScanFileAsync(string filePath, int thumbnailCount = 6, CancellationToken ct = default)
        {
            if (!SupportedExtensions.Contains(Path.GetExtension(filePath)) || !File.Exists(filePath))
                return false;

            thumbnailCount = NormalizeFrameCount(thumbnailCount);
            string normalizedPath = Path.GetFullPath(filePath);
            int lockIndex = StringComparer.OrdinalIgnoreCase.GetHashCode(normalizedPath) & (_pathLocks.Length - 1);
            var pathLock = _pathLocks[lockIndex];
            await pathLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // Batch import and FileSystemWatcher may encounter the same path concurrently.
                // 一括削除した動画（excluded_files）も足さない。
                if (await _db.IsRegisteredOrExcludedAsync(normalizedPath, ct).ConfigureAwait(false))
                    return false;

                var (videoItem, stripRelativePath) = await ProcessSingleVideoAsync(normalizedPath, thumbnailCount, ct).ConfigureAwait(false);
                if (videoItem == null) return false;
                try
                {
                    await _db.InsertVideoWithSceneStripAsync(videoItem, stripRelativePath).ConfigureAwait(false);
                    if (videoItem.SceneStrip == null)
                    {
                        // 動画は登録できたが場面を1つも取り出せなかった。同じ枚数で何度も試さないよう印を付ける。
                        await _db.MarkSceneStripFailedAsync(videoItem.Id, thumbnailCount).ConfigureAwait(false);
                    }
                    return true;
                }
                catch
                {
                    if (stripRelativePath != null) TryDeleteInsideRoot(stripRelativePath);
                    throw;
                }
            }
            finally { pathLock.Release(); }
        }

        /// <summary>登録できなかった動画を、大きさと更新日時と一緒に覚える。覚えられなくても登録の流れは止めない。</summary>
        private async Task TryRecordFailureAsync(string normalizedPath, string reason)
        {
            try
            {
                var fi = new FileInfo(normalizedPath);
                if (!fi.Exists) return;
                await _db.RecordScanFailureAsync(normalizedPath,
                    new DatabaseService.ScanFailureStamp(fi.Length, fi.LastWriteTimeUtc.Ticks), reason).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Could not record scan failure for {normalizedPath}: {ex.Message}");
            }
        }

        /// <summary>作る枚数は 6（標準）か 12 のどちらか。それ以外の古い設定値は近いほうに丸める。</summary>
        public static int NormalizeFrameCount(int value) => value >= 12 ? 12 : 6;

        private async Task<(VideoItem? Video, string? StripRelativePath)> ProcessSingleVideoAsync(string filePath, int frameCount, CancellationToken ct)
        {
            var fileInfo = new FileInfo(filePath);
            // 空・見つからないファイルは覚えない（書いている途中かもしれない）。
            if (!fileInfo.Exists || fileInfo.Length == 0) return (null, null);

            // 動画として読めなかった（ffprobe の失敗・中身の形が違う・長さが取れない）ときは覚えておき、
            // 起動のときの見に行きで毎回やり直さない。ffprobe が無い・ファイルを開けないなどは覚えない（直れば登録できるため）。
            VideoMetadata? meta;
            try { meta = await GetVideoMetadataAsync(filePath, ct).ConfigureAwait(false); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is JsonException)
            {
                await TryRecordFailureAsync(filePath, $"{ex.GetType().Name}: {ex.Message}").ConfigureAwait(false);
                throw;
            }
            if (meta == null || meta.DurationSec <= 0)
            {
                await TryRecordFailureAsync(filePath, "長さを読めませんでした").ConfigureAwait(false);
                return (null, null);
            }

            string fastHash = ComputeFastPartialHash(fileInfo);
            var video = new VideoItem
            {
                FilePath = fileInfo.FullName,
                FileName = fileInfo.Name,
                FileSize = fileInfo.Length,
                FileHash = fastHash,
                DurationSec = meta.DurationSec,
                Width = meta.Width,
                Height = meta.Height,
                VideoCodec = meta.Codec,
                Fps = meta.Fps
            };

            var built = await CreateSceneStripAsync(fileInfo.FullName, meta.DurationSec, fastHash, frameCount, ct).ConfigureAwait(false);
            if (built == null) return (video, null);
            video.SceneStrip = built.Value.Strip;
            return (video, built.Value.RelativePath);
        }

        /// <summary>
        /// 登録済みの動画の帯を作り直す（6⇔12 の切り替えや、旧形式からの移行）。
        /// 成功したら DB を更新し、そのあとで古い画像を消す。作れなかったら印を付けて false。
        /// </summary>
        public async Task<SceneStripInfo?> RebuildSceneStripAsync(DatabaseService.SceneStripWorkItem work, int frameCount, CancellationToken ct)
        {
            frameCount = NormalizeFrameCount(frameCount);
            string normalizedPath;
            try { normalizedPath = Path.GetFullPath(work.FilePath); }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) { return null; }

            int lockIndex = StringComparer.OrdinalIgnoreCase.GetHashCode(normalizedPath) & (_pathLocks.Length - 1);
            var pathLock = _pathLocks[lockIndex];
            await pathLock.WaitAsync(ct).ConfigureAwait(false);
            try
            {
                // ドライブが外れているなどで今は読めない動画は、印を付けずに飛ばす（次の起動でまた試す）。
                if (!File.Exists(normalizedPath)) return null;

                double duration = work.DurationSec;
                if (!(duration > 0))
                {
                    var meta = await GetVideoMetadataAsync(normalizedPath, ct).ConfigureAwait(false);
                    duration = meta?.DurationSec ?? 0;
                }
                string hash = string.IsNullOrWhiteSpace(work.FileHash) || work.FileHash.Length < 2
                    ? ComputeFastPartialHash(new FileInfo(normalizedPath))
                    : work.FileHash;

                var built = duration > 0
                    ? await CreateSceneStripAsync(normalizedPath, duration, hash, frameCount, ct).ConfigureAwait(false)
                    : null;
                if (built == null)
                {
                    await _db.MarkSceneStripFailedAsync(work.VideoId, frameCount, ct).ConfigureAwait(false);
                    return null;
                }

                List<string> toDelete;
                try
                {
                    toDelete = await _db.SaveSceneStripAsync(work.VideoId, built.Value.Strip, built.Value.RelativePath, ct).ConfigureAwait(false);
                }
                catch
                {
                    TryDeleteInsideRoot(built.Value.RelativePath);
                    throw;
                }
                foreach (string old in toDelete) TryDeleteInsideRoot(old);
                return toDelete.Contains(built.Value.RelativePath, StringComparer.OrdinalIgnoreCase) ? null : built.Value.Strip;
            }
            finally { pathLock.Release(); }
        }

        /// <summary>
        /// 場面を1つずつ 320×180 の生の画素で取り出し（縦横比は保って黒で埋める）、横につないで JPEG 1枚にする。
        /// 位置は 長さ × (0.05 + 0.9 × i / n)。1つも取り出せなければ null。
        /// </summary>
        private async Task<(SceneStripInfo Strip, string RelativePath)?> CreateSceneStripAsync(
            string videoPath, double durationSec, string fastHash, int frameCount, CancellationToken ct)
        {
            const int fw = SceneStripInfo.DefaultFrameWidth;
            const int fh = SceneStripInfo.DefaultFrameHeight;
            const int bpp = 3; // bgr24
            int stripWidth = fw * frameCount;
            byte[] canvas = new byte[stripWidth * fh * bpp];
            var timestamps = new double[frameCount];
            int extracted = 0;

            for (int i = 0; i < frameCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                double at = SceneStripInfo.PositionOf(durationSec, i, frameCount);
                timestamps[i] = Math.Round(at, 2);
                byte[]? frame = await ExtractRawFrameAsync(videoPath, at, fw, fh, ct).ConfigureAwait(false);
                if (frame == null) continue; // 取り出せなかった場面は黒のまま
                for (int y = 0; y < fh; y++)
                    Buffer.BlockCopy(frame, y * fw * bpp, canvas, (y * stripWidth + i * fw) * bpp, fw * bpp);
                extracted++;
            }
            if (extracted == 0) return null;

            string pathKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(videoPath))))[..12].ToLowerInvariant();
            string subDirName = fastHash[..2];
            string relativePath = Path.Combine(subDirName, $"{fastHash}_{pathKey}_strip{frameCount}.jpg");
            string fullPath = Path.Combine(_thumbnailRootDir, relativePath);
            string? directory = Path.GetDirectoryName(fullPath);
            if (string.IsNullOrEmpty(directory)) return null;
            Directory.CreateDirectory(directory);
            if (ContainsReparsePointBetween(_thumbnailRootDir, directory)) return null;

            string tempPath = fullPath + $".{Guid.NewGuid():N}.tmp.jpg";
            try
            {
                var args = new[]
                {
                    "-hide_banner", "-loglevel", "error", "-y",
                    "-f", "rawvideo", "-pix_fmt", "bgr24", "-s", $"{stripWidth}x{fh}", "-i", "pipe:0",
                    // -update 1：保存先のパスに %d などがあっても、連番の型として読み替えずにそのままの名前で書く。
                    "-frames:v", "1", "-update", "1", "-q:v", "4", tempPath
                };
                await RunProcessBinaryAsync(_ffmpegPath, args, canvas, ct).ConfigureAwait(false);
                if (!File.Exists(tempPath) || new FileInfo(tempPath).Length == 0) return null;
                File.Move(tempPath, fullPath, overwrite: true);
            }
            finally { TryDeletePartialThumbnail(tempPath); }

            var strip = new SceneStripInfo
            {
                FrameCount = frameCount,
                FrameWidth = fw,
                FrameHeight = fh,
                Timestamps = timestamps,
                ImagePath = fullPath
            };
            return (strip, relativePath);
        }

        /// <summary>1場面を bgr24 の生の画素（幅×高さ×3 バイト）で取り出す。取り出せなければ null。</summary>
        private async Task<byte[]?> ExtractRawFrameAsync(string videoPath, double timestampSec, int width, int height, CancellationToken ct)
        {
            string tsStr = Math.Max(0, timestampSec).ToString("F2", CultureInfo.InvariantCulture);
            string filter = $"scale={width}:{height}:force_original_aspect_ratio=decrease,pad={width}:{height}:(ow-iw)/2:(oh-ih)/2:black,setsar=1";
            var args = new[]
            {
                "-hide_banner", "-loglevel", "error", "-ss", tsStr, "-i", videoPath,
                "-frames:v", "1", "-vf", filter, "-pix_fmt", "bgr24", "-f", "rawvideo", "pipe:1"
            };
            try
            {
                byte[] data = await RunProcessBinaryAsync(_ffmpegPath, args, null, ct).ConfigureAwait(false);
                return data.Length == width * height * 3 ? data : null;
            }
            catch (InvalidOperationException ex)
            {
                Debug.WriteLine($"Frame extraction failed at {tsStr}s: {ex.Message}");
                return null;
            }
        }

        /// <summary>
        /// 帯の画像のファイルがなくなっている動画の帯を作り直す（設定の「欠損サムネイル再生成」）。
        /// 旧形式のサムネイルは、裏の作り直しで帯に置き換わるので、ここでは扱わない。
        /// </summary>
        public async Task<(int candidates, int repaired, int skipped, int failed)> RegenerateMissingThumbnailsAsync(
            int frameCount, IProgress<string>? progress = null, CancellationToken ct = default)
        {
            var candidates = await _db.GetSceneStripsWithMissingFilesAsync(_thumbnailRootDir, ct).ConfigureAwait(false);
            int repaired = 0, skipped = 0, failed = 0;
            progress?.Report(L.F("画像のない帯 {0} 件を確認しました。", candidates.Count));
            foreach (var work in candidates)
            {
                ct.ThrowIfCancellationRequested();
                if (!File.Exists(work.FilePath)) { skipped++; continue; }
                try
                {
                    var strip = await RebuildSceneStripAsync(work, frameCount, ct).ConfigureAwait(false);
                    if (strip != null)
                    {
                        repaired++;
                        progress?.Report(L.F("作り直し {0}/{1}: {2}", repaired, candidates.Count, Path.GetFileName(work.FilePath)));
                    }
                    else failed++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    progress?.Report(L.F("失敗: {0} - {1}", Path.GetFileName(work.FilePath), ex.Message));
                }
            }
            return (candidates.Count, repaired, skipped, failed);
        }

        /// <summary>サムネイル置き場の中にあるファイルだけを消す（元の動画には触れない）。</summary>
        public void TryDeleteInsideRoot(string relativePath)
        {
            string? full = DatabaseService.ResolveInsideRoot(_thumbnailRootDir, relativePath);
            if (full == null) return;
            TryDeletePartialThumbnail(full);
        }

        private static bool ContainsReparsePointBetween(string root, string directory)
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string current = Path.GetFullPath(directory);
            while (current.StartsWith(fullRoot, StringComparison.OrdinalIgnoreCase))
            {
                if (Directory.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0) return true;
                if (string.Equals(current, fullRoot, StringComparison.OrdinalIgnoreCase)) break;
                current = Path.GetDirectoryName(current) ?? fullRoot;
            }
            return false;
        }

        private async Task<VideoMetadata?> GetVideoMetadataAsync(string filePath, CancellationToken ct)
        {
            var args = new[]
            {
                "-v", "error", "-print_format", "json", "-show_format", "-show_streams",
                "-select_streams", "v:0", filePath
            };
            string output = await RunProcessAsync(_ffprobePath, args, ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(output)) return null;

            using var doc = JsonDocument.Parse(output);
            var root = doc.RootElement;
            double duration = 0;
            if (root.TryGetProperty("format", out var format) && format.TryGetProperty("duration", out var durProp))
                duration = ReadJsonDouble(durProp);

            int width = 0, height = 0;
            string codec = string.Empty;
            double fps = 0;
            if (root.TryGetProperty("streams", out var streams) && streams.ValueKind == JsonValueKind.Array && streams.GetArrayLength() > 0)
            {
                var vStream = streams[0];
                if (vStream.TryGetProperty("width", out var w)) width = ReadJsonInt(w);
                if (vStream.TryGetProperty("height", out var h)) height = ReadJsonInt(h);
                if (vStream.TryGetProperty("codec_name", out var c)) codec = c.GetString() ?? string.Empty;
                if (vStream.TryGetProperty("r_frame_rate", out var rFps))
                {
                    var parts = (rFps.GetString() ?? string.Empty).Split('/');
                    if (parts.Length == 2 &&
                        double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
                        double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var den) && den > 0)
                        fps = Math.Round(num / den, 2);
                }
            }

            return new VideoMetadata(duration, width, height, codec, fps);
        }

        private static void TryDeletePartialThumbnail(string path)
        {
            try { if (File.Exists(path)) File.Delete(path); }
            catch (Exception ex) { Debug.WriteLine($"Could not remove partial thumbnail {path}: {ex.Message}"); }
        }

        private static async Task<string> RunProcessAsync(string exePath, IEnumerable<string> arguments, CancellationToken ct)
        {
            if (!File.Exists(exePath))
                throw new FileNotFoundException(L.F("必要な実行ファイルが見つかりません: {0}", exePath), exePath);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                // ffprobe・ffmpeg は UTF-8 で書く。既定（日本語の Windows では CP932）で読むと、
                // 日本語のフォルダ名のあとの「\」が前の文字とくっついて JSON が壊れる（例：サブ\e_rgb.mp4）。
                StandardOutputEncoding = Utf8NoBom,
                StandardErrorEncoding = Utf8NoBom,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in arguments) psi.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = psi };
            process.Start();

            // stdout/stderrを同時に読み、stderrバッファ満杯によるプロセス停止を防ぐ。
            Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync(ct);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(ct);
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { /* 終了競合は無視 */ }
                throw;
            }

            string stdout = await stdoutTask.ConfigureAwait(false);
            string stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(L.F("{0} が終了コード {1} で失敗しました。{2}{3}", Path.GetFileName(exePath), process.ExitCode, Environment.NewLine, stderr.Trim()));
            return stdout;
        }

        /// <summary>stdin にバイト列を渡し（null なら渡さない）、stdout をバイト列で受け取る。</summary>
        private static async Task<byte[]> RunProcessBinaryAsync(string exePath, IEnumerable<string> arguments, byte[]? stdin, CancellationToken ct)
        {
            if (!File.Exists(exePath))
                throw new FileNotFoundException(L.F("必要な実行ファイルが見つかりません: {0}", exePath), exePath);

            var psi = new ProcessStartInfo
            {
                FileName = exePath,
                WorkingDirectory = Path.GetDirectoryName(exePath) ?? AppDomain.CurrentDomain.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                StandardErrorEncoding = Utf8NoBom,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            foreach (string arg in arguments) psi.ArgumentList.Add(arg);

            using var process = new Process { StartInfo = psi };
            process.Start();

            using var stdout = new MemoryStream();
            Task stdoutTask = process.StandardOutput.BaseStream.CopyToAsync(stdout, ct);
            Task<string> stderrTask = process.StandardError.ReadToEndAsync(ct);
            try
            {
                if (stdin != null)
                {
                    try { await process.StandardInput.BaseStream.WriteAsync(stdin, ct).ConfigureAwait(false); }
                    catch (IOException) { /* ffmpeg が先に終わった。終了コードで判断する */ }
                }
                try { process.StandardInput.Close(); } catch (IOException) { }
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
                await stdoutTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                catch { /* 終了競合は無視 */ }
                throw;
            }

            string stderr = await stderrTask.ConfigureAwait(false);
            if (process.ExitCode != 0)
                throw new InvalidOperationException(L.F("{0} が終了コード {1} で失敗しました。{2}{3}", Path.GetFileName(exePath), process.ExitCode, Environment.NewLine, stderr.Trim()));
            return stdout.ToArray();
        }

        private static double ReadJsonDouble(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number)) return number;
            return value.ValueKind == JsonValueKind.String && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out number) ? number : 0;
        }

        private static int ReadJsonInt(JsonElement value)
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out int number)) return number;
            return value.ValueKind == JsonValueKind.String && int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number) ? number : 0;
        }

        private static string ComputeFastPartialHash(FileInfo fi)
        {
            const int sampleSize = 65536;
            using var sha256 = SHA256.Create();
            using var fs = new FileStream(fi.FullName, FileMode.Open, FileAccess.Read, FileShare.Read);
            byte[] buffer = new byte[sampleSize];
            int headRead = ReadAtMost(fs, buffer, sampleSize);
            sha256.TransformBlock(buffer, 0, headRead, null, 0);

            if (fs.Length > sampleSize)
            {
                fs.Seek(-sampleSize, SeekOrigin.End);
                int tailRead = ReadAtMost(fs, buffer, sampleSize);
                sha256.TransformBlock(buffer, 0, tailRead, null, 0);
            }

            byte[] sizeBytes = BitConverter.GetBytes(fs.Length);
            sha256.TransformFinalBlock(sizeBytes, 0, sizeBytes.Length);
            return Convert.ToHexString(sha256.Hash!).ToLowerInvariant();
        }

        private static int ReadAtMost(Stream stream, byte[] buffer, int count)
        {
            int total = 0;
            while (total < count)
            {
                int read = stream.Read(buffer, total, count - total);
                if (read == 0) break;
                total += read;
            }
            return total;
        }

        private sealed record VideoMetadata(double DurationSec, int Width, int Height, string Codec, double Fps);
    }
}
