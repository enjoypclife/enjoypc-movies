// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace EnjoypcMovies.Services
{
    public class MaintenanceAndExportService
    {
        private readonly string _connectionString;
        private readonly string _dbPath;
        private readonly string _backupDirectory;
        private readonly string _baseDir;

        public MaintenanceAndExportService(string dbPath, string baseDir)
        {
            _dbPath = Path.GetFullPath(dbPath);
            _baseDir = Path.GetFullPath(baseDir);
            _backupDirectory = AppPaths.BackupDirectory;
            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                ForeignKeys = true,
                DefaultTimeout = 15
            }.ToString();
        }

        public IReadOnlyList<string> GetBackupFiles()
        {
            if (!Directory.Exists(_backupDirectory)) return Array.Empty<string>();
            return Directory.GetFiles(_backupDirectory, "*.db", SearchOption.TopDirectoryOnly)
                .OrderByDescending(File.GetLastWriteTimeUtc)
                .ToList();
        }

        /// <summary>バックアップ容量を読み取り専用で集計する。ファイルの削除・変更は行わない。</summary>
        public (int Count, long TotalBytes, DateTime? OldestUtc, DateTime? NewestUtc, int ProtectedCount) GetBackupStorageSummary()
        {
            if (!Directory.Exists(_backupDirectory)) return (0, 0, null, null, 0);

            var files = Directory.EnumerateFiles(_backupDirectory, "*.db", SearchOption.TopDirectoryOnly)
                .Select(path => new FileInfo(path))
                .Where(info => info.Exists)
                .ToList();
            if (files.Count == 0) return (0, 0, null, null, 0);

            long totalBytes = 0;
            foreach (var file in files) totalBytes = checked(totalBytes + file.Length);
            var dates = files.Select(f => f.LastWriteTimeUtc).ToList();
            int protectedCount = files.Count(f =>
                f.Name.StartsWith("pre-restore-", StringComparison.OrdinalIgnoreCase) ||
                f.Name.StartsWith("safety-", StringComparison.OrdinalIgnoreCase));
            return (files.Count, totalBytes, dates.Min(), dates.Max(), protectedCount);
        }

        public async Task<string> CreateManualBackupAsync(CancellationToken cancellationToken = default)
        {
            Directory.CreateDirectory(_backupDirectory);
            string path = Path.Combine(_backupDirectory, $"manual-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
            await CreateBackupFileAsync(path, cancellationToken).ConfigureAwait(false);
            var validation = await ValidateDatabaseFileAsync(path, cancellationToken).ConfigureAwait(false);
            if (!validation.IsValid)
            {
                TryDeleteDatabaseFiles(path);
                throw new InvalidDataException(L.F("作成したバックアップの検証に失敗しました: {0}", validation.Message));
            }
            return path;
        }

        public Task<(bool IsValid, string Message)> ValidateCurrentDatabaseAsync(CancellationToken cancellationToken = default)
            => ValidateDatabaseFileAsync(_dbPath, cancellationToken);

        public async Task<(bool IsValid, string Message)> ValidateBackupAsync(string backupPath, CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(backupPath) || !File.Exists(backupPath))
                return (false, L.T("バックアップファイルが見つかりません。"));
            return await ValidateDatabaseFileAsync(Path.GetFullPath(backupPath), cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> RestoreFromBackupAsync(string backupPath, CancellationToken cancellationToken = default)
        {
            string sourcePath = Path.GetFullPath(backupPath);
            if (string.Equals(sourcePath, _dbPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(L.T("現在使用中のデータベース自体は復元元に指定できません。"));

            var validation = await ValidateDatabaseFileAsync(sourcePath, cancellationToken).ConfigureAwait(false);
            if (!validation.IsValid)
                throw new InvalidDataException(L.F("復元元の検証に失敗しました。復元は実行しません。\n{0}", validation.Message));

            Directory.CreateDirectory(_backupDirectory);
            string safetyBackup = Path.Combine(_backupDirectory, $"pre-restore-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
            await CreateBackupFileAsync(safetyBackup, cancellationToken).ConfigureAwait(false);
            var safetyValidation = await ValidateDatabaseFileAsync(safetyBackup, cancellationToken).ConfigureAwait(false);
            if (!safetyValidation.IsValid)
            {
                TryDeleteDatabaseFiles(safetyBackup);
                throw new InvalidDataException(L.F("復元前バックアップを検証できなかったため、復元を中止しました。\n{0}", safetyValidation.Message));
            }

            cancellationToken.ThrowIfCancellationRequested();
            var sourceBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = sourcePath,
                Mode = SqliteOpenMode.ReadOnly,
                Cache = SqliteCacheMode.Private,
                DefaultTimeout = 30
            };
            var destinationBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = _dbPath,
                ForeignKeys = true,
                DefaultTimeout = 30
            };

            await using (var source = new SqliteConnection(sourceBuilder.ToString()))
            await using (var destination = new SqliteConnection(destinationBuilder.ToString()))
            {
                await source.OpenAsync(cancellationToken).ConfigureAwait(false);
                await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
                await Task.Run(() => source.BackupDatabase(destination), cancellationToken).ConfigureAwait(false);
            }

            var restoredValidation = await ValidateDatabaseFileAsync(_dbPath, cancellationToken).ConfigureAwait(false);
            if (!restoredValidation.IsValid)
            {
                // Restore the pre-operation snapshot through SQLite's backup API, not raw file replacement.
                var rollbackSourceBuilder = new SqliteConnectionStringBuilder
                {
                    DataSource = safetyBackup,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Private,
                    DefaultTimeout = 30
                };
                await using var rollbackSource = new SqliteConnection(rollbackSourceBuilder.ToString());
                await using var rollbackDestination = new SqliteConnection(destinationBuilder.ToString());
                await rollbackSource.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                await rollbackDestination.OpenAsync(CancellationToken.None).ConfigureAwait(false);
                await Task.Run(() => rollbackSource.BackupDatabase(rollbackDestination), CancellationToken.None).ConfigureAwait(false);
                throw new InvalidDataException(L.F("復元後の整合性検査に失敗したため、復元前の状態へ戻しました。\n{0}\n{1}", safetyBackup, restoredValidation.Message));
            }

            return safetyBackup;
        }

        private async Task CreateBackupFileAsync(string destinationPath, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(destinationDirectory)) Directory.CreateDirectory(destinationDirectory);
            await using var source = new SqliteConnection(_connectionString);
            var destinationBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = destinationPath,
                Cache = SqliteCacheMode.Private,
                DefaultTimeout = 30
            };
            await using var destination = new SqliteConnection(destinationBuilder.ToString());
            await source.OpenAsync(cancellationToken).ConfigureAwait(false);
            await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
            await Task.Run(() => source.BackupDatabase(destination), cancellationToken).ConfigureAwait(false);
        }

        private static async Task<(bool IsValid, string Message)> ValidateDatabaseFileAsync(string path, CancellationToken cancellationToken)
        {
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                return (false, L.T("ファイルが存在しないか、サイズが0です。"));

            try
            {
                var builder = new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Cache = SqliteCacheMode.Private,
                    ForeignKeys = true,
                    DefaultTimeout = 30
                };
                await using var conn = new SqliteConnection(builder.ToString());
                await conn.OpenAsync(cancellationToken).ConfigureAwait(false);

                await using (var integrity = conn.CreateCommand())
                {
                    integrity.CommandText = "PRAGMA integrity_check;";
                    var result = Convert.ToString(await integrity.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false));
                    if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                        return (false, $"SQLite integrity_check: {result}");
                }

                await using (var foreignKeys = conn.CreateCommand())
                {
                    foreignKeys.CommandText = "PRAGMA foreign_key_check;";
                    await using var reader = await foreignKeys.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        return (false, L.F("外部キー違反を検出しました。table={0}, rowid={1}", reader.GetString(0), reader.IsDBNull(1) ? "NULL" : reader.GetValue(1)));
                }

                var requiredColumns = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
                {
                    ["videos"] = new[] { "id", "file_path", "file_name", "file_size", "file_hash", "duration_sec", "width", "height", "video_codec", "fps", "watch_status", "is_favorite", "rating", "play_count", "last_played_at", "watched_at", "memo", "created_at", "updated_at" },
                    ["thumbnails"] = new[] { "id", "video_id", "seq_index", "timestamp_sec", "image_path", "phash" },
                    ["labels"] = new[] { "id", "name", "color_hex", "parent_id", "sort_order", "group_id", "palette_slot" },
                    ["video_labels"] = new[] { "video_id", "label_id" },
                    ["tag_groups"] = new[] { "id", "name", "color_hex", "sort_order", "created_at" },
                    ["smart_folders"] = new[] { "id", "name", "query", "sort_order", "created_at" }
                };
                foreach (var table in requiredColumns)
                {
                    var actualColumns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    await using var tableInfo = conn.CreateCommand();
                    tableInfo.CommandText = $"PRAGMA table_info(\"{table.Key}\");";
                    await using (var reader = await tableInfo.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                            actualColumns.Add(reader.GetString(1));
                    }
                    if (actualColumns.Count == 0)
                        return (false, L.F("必要なテーブルがありません: {0}", table.Key));
                    string[] missing = table.Value.Where(column => !actualColumns.Contains(column)).ToArray();
                    if (missing.Length > 0)
                        return (false, L.F("テーブル {0} に必要な列がありません: {1}", table.Key, string.Join(", ", missing)));
                }

                return (true, L.T("SQLite integrity_check=ok、外部キー検査=ok、必須テーブル・列=確認済み。"));
            }
            catch (Exception ex) when (ex is SqliteException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return (false, ex.Message);
            }
        }

        private static void TryDeleteDatabaseFiles(string path)
        {
            foreach (string candidate in new[] { path, path + "-wal", path + "-shm" })
            {
                try { if (File.Exists(candidate)) File.Delete(candidate); }
                catch { /* Cleanup is best-effort; never mask the primary failure. */ }
            }
        }

        public async Task<(int databaseEntries, int missingFiles, int orphanFiles, int unsafePaths, string details)> AuditThumbnailIntegrityAsync(
            CancellationToken cancellationToken = default)
        {
            string thumbnailRoot = Path.GetFullPath(AppPaths.ThumbnailRoot);
            string rootPrefix = thumbnailRoot.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                + Path.DirectorySeparatorChar;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var missing = new List<string>();
            var unsafeEntries = new List<string>();
            int entryCount = 0;

            await using (var conn = new SqliteConnection(_connectionString))
            {
                await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
                await using var cmd = conn.CreateCommand();
                // 旧形式（thumbnails）と新形式（scene_strips）の両方の参照を数える。
                cmd.CommandText = "SELECT image_path FROM thumbnails UNION ALL SELECT image_path FROM scene_strips;";
                await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    entryCount++;
                    string stored = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
                    if (string.IsNullOrWhiteSpace(stored) || Path.IsPathRooted(stored))
                    {
                        unsafeEntries.Add(stored);
                        continue;
                    }

                    string full;
                    try { full = Path.GetFullPath(Path.Combine(thumbnailRoot, stored)); }
                    catch { unsafeEntries.Add(stored); continue; }
                    if (!full.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase))
                    {
                        unsafeEntries.Add(stored);
                        continue;
                    }

                    referenced.Add(full);
                    if (!File.Exists(full)) missing.Add(stored);
                }
            }

            var orphanFiles = new List<string>();
            if (Directory.Exists(thumbnailRoot))
            {
                // Do not follow junctions/symlinks: the audit must stay inside the app-managed thumbnail tree.
                var pendingDirectories = new Stack<string>();
                pendingDirectories.Push(thumbnailRoot);
                while (pendingDirectories.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    string current = pendingDirectories.Pop();
                    foreach (string directory in Directory.EnumerateDirectories(current))
                    {
                        var attributes = File.GetAttributes(directory);
                        if ((attributes & FileAttributes.ReparsePoint) == 0) pendingDirectories.Push(directory);
                    }
                    foreach (string file in Directory.EnumerateFiles(current))
                    {
                        var attributes = File.GetAttributes(file);
                        if ((attributes & FileAttributes.ReparsePoint) != 0) continue;
                        string full = Path.GetFullPath(file);
                        if (!referenced.Contains(full)) orphanFiles.Add(Path.GetRelativePath(thumbnailRoot, full));
                    }
                }
            }

            string details = L.F("データベース参照={0}件 / 欠損={1}件 / 孤立ファイル={2}件 / 不正パス={3}件。", entryCount, missing.Count, orphanFiles.Count, unsafeEntries.Count);
            if (missing.Count > 0) details += L.T("\n欠損例: ") + string.Join(", ", missing.Take(10));
            if (unsafeEntries.Count > 0) details += L.T("\n不正パス例: ") + string.Join(", ", unsafeEntries.Take(10));
            if (orphanFiles.Count > 0) details += L.T("\n孤立ファイル例: ") + string.Join(", ", orphanFiles.Take(10));
            details += L.T("\nこの検査は読み取り専用です。ファイルの削除・データベース変更は行っていません。");
            return (entryCount, missing.Count, orphanFiles.Count, unsafeEntries.Count, details);
        }

        public async Task<(int brokenCount, int repairedCount)> RepairBrokenLinksAsync(
            IEnumerable<string> searchFolders,
            IProgress<string>? progress = null)
        {
            var brokenVideos = new List<(long Id, string OldPath, long FileSize, string FileHash)>();

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, file_path, file_size, file_hash FROM videos;";
            await using (var r = await cmd.ExecuteReaderAsync())
            {
                while (await r.ReadAsync())
                {
                    string path = r.GetString(1);
                    if (!File.Exists(path))
                    {
                        brokenVideos.Add((r.GetInt64(0), path, r.GetInt64(2), r.IsDBNull(3) ? "" : r.GetString(3)));
                    }
                }
            }

            if (brokenVideos.Count == 0) return (0, 0);

            progress?.Report(L.F("見つからない動画が {0} 本あります。探し直しています…", brokenVideos.Count));

            var sizeIndex = new Dictionary<long, List<FileInfo>>();
            foreach (var folder in searchFolders.Where(Directory.Exists))
            {
                foreach (var file in Directory.EnumerateFiles(folder, "*.*", SearchOption.AllDirectories))
                {
                    var fi = new FileInfo(file);
                    if (!sizeIndex.TryGetValue(fi.Length, out var list))
                    {
                        list = new List<FileInfo>();
                        sizeIndex[fi.Length] = list;
                    }
                    list.Add(fi);
                }
            }

            int repaired = 0;
            await using var tx = await conn.BeginTransactionAsync();

            foreach (var broken in brokenVideos)
            {
                if (!sizeIndex.TryGetValue(broken.FileSize, out var candidates)) continue;

                foreach (var candidate in candidates)
                {
                    string candidateHash = ComputeFastPartialHash(candidate);
                    if (string.Equals(candidateHash, broken.FileHash, StringComparison.OrdinalIgnoreCase))
                    {
                        var upCmd = conn.CreateCommand();
                        upCmd.Transaction = (SqliteTransaction)tx;
                        upCmd.CommandText = @"
                            UPDATE videos
                            SET file_path = $newPath, file_name = $newName, updated_at = CURRENT_TIMESTAMP
                            WHERE id = $id;
                        ";
                        upCmd.Parameters.AddWithValue("$newPath", candidate.FullName);
                        upCmd.Parameters.AddWithValue("$newName", candidate.Name);
                        upCmd.Parameters.AddWithValue("$id", broken.Id);
                        await upCmd.ExecuteNonQueryAsync();

                        repaired++;
                        progress?.Report(L.F("修復完了: {0}", candidate.Name));
                        break;
                    }
                }
            }

            await tx.CommitAsync();
            return (brokenVideos.Count, repaired);
        }

        /// <summary>
        /// 「いらない」の動画をライブラリから消す。消した動画の id を返す（取り消しの記録から外すため）。
        /// 消した動画の場所は excluded_files に残し、読み込み直しなどで戻ってこないようにする。
        /// </summary>
        public async Task<IReadOnlyList<long>> PurgeTrashVideosAsync(string thumbRootDir, bool deletePhysicalFile = false)
        {
            // 元動画の物理削除は初期リリースでは提供しない。呼び出し側の誤設定も fail-closed にする。
            if (deletePhysicalFile)
                throw new InvalidOperationException(L.T("安全性確認のため、元動画ファイルの一括削除は無効です。動画ファイルは保持されます。"));

            string safeThumbRoot = Path.GetFullPath(thumbRootDir);
            var thumbnailPaths = new List<string>();
            var deletedIds = new List<long>();

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            // DB側の削除を先に一括コミットする。ファイル削除中の例外でDBが半端な状態にならない。
            await using (var tx = await conn.BeginTransactionAsync())
            {
                var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = @"
                    SELECT t.image_path
                    FROM thumbnails t
                    INNER JOIN videos v ON v.id = t.video_id
                    WHERE v.watch_status = 9
                    UNION ALL
                    SELECT s.image_path
                    FROM scene_strips s
                    INNER JOIN videos v ON v.id = s.video_id
                    WHERE v.watch_status = 9;";
                await using (var reader = await cmd.ExecuteReaderAsync())
                {
                    while (await reader.ReadAsync())
                    {
                        string storedPath = reader.GetString(0);
                        string candidatePath = Path.GetFullPath(Path.Combine(safeThumbRoot, storedPath));
                        string relative = Path.GetRelativePath(safeThumbRoot, candidatePath);
                        if (relative != ".." &&
                            !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal) &&
                            !Path.IsPathRooted(relative))
                        {
                            thumbnailPaths.Add(candidatePath);
                        }
                    }
                }

                var idCmd = conn.CreateCommand();
                idCmd.Transaction = (SqliteTransaction)tx;
                idCmd.CommandText = "SELECT id FROM videos WHERE watch_status = 9;";
                await using (var idReader = await idCmd.ExecuteReaderAsync())
                {
                    while (await idReader.ReadAsync()) deletedIds.Add(idReader.GetInt64(0));
                }

                // 消す動画の場所を覚える。読み込み直し・起動のときの見に行き・監視で、また登録しないため
                // （設定の「一括削除した動画の記録を消す」で戻せる）。
                var excludeCmd = conn.CreateCommand();
                excludeCmd.Transaction = (SqliteTransaction)tx;
                excludeCmd.CommandText = @"
                    INSERT OR REPLACE INTO excluded_files (file_path, excluded_at)
                    SELECT file_path, CURRENT_TIMESTAMP FROM videos WHERE watch_status = 9;";
                await excludeCmd.ExecuteNonQueryAsync();

                var deleteCmd = conn.CreateCommand();
                deleteCmd.Transaction = (SqliteTransaction)tx;
                deleteCmd.CommandText = "DELETE FROM videos WHERE watch_status = 9;";
                await deleteCmd.ExecuteNonQueryAsync();
                await tx.CommitAsync();
            }

            // DBコミット後にアプリ管理下のサムネイルキャッシュだけを削除する。
            // ファイル削除に失敗しても元動画とDBの整合性を優先し、残存キャッシュは後日清掃可能。
            foreach (string imagePath in thumbnailPaths.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    if (File.Exists(imagePath)) File.Delete(imagePath);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine($"Thumbnail cleanup deferred: {imagePath}: {ex.Message}");
                }
            }

            return deletedIds;
        }

        public void OpenWithExternalPlayer(string videoPath, string externalPlayerExePath)
        {
            if (!File.Exists(videoPath)) return;

            if (File.Exists(externalPlayerExePath))
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = externalPlayerExePath,
                    Arguments = $"\"{videoPath}\"",
                    UseShellExecute = true
                });
            }
            else
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = videoPath,
                    UseShellExecute = true
                });
            }
        }

        private static string ComputeFastPartialHash(FileInfo fi)
        {
            const int sampleSize = 65536;
            using var sha256 = SHA256.Create();
            using var fs = fi.OpenRead();

            byte[] buffer = new byte[sampleSize];
            int headRead = fs.Read(buffer, 0, sampleSize);
            sha256.TransformBlock(buffer, 0, headRead, null, 0);

            if (fi.Length > sampleSize)
            {
                fs.Seek(-sampleSize, SeekOrigin.End);
                int tailRead = fs.Read(buffer, 0, sampleSize);
                sha256.TransformBlock(buffer, 0, tailRead, null, 0);
            }

            byte[] sizeBytes = BitConverter.GetBytes(fi.Length);
            sha256.TransformFinalBlock(sizeBytes, 0, sizeBytes.Length);
            return Convert.ToHexString(sha256.Hash!).ToLowerInvariant();
        }
    }
}
