// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;

namespace EnjoypcMovies.Services
{
    /// <summary>
    /// 監視フォルダーの見に行き・読み込みのための記録（版 4）。
    /// ・excluded_files：「いらないを一括削除」で消した動画の場所。読み込み直し・見に行き・監視で、また登録しない。
    /// ・scan_failures：登録できなかった動画（壊れた動画など）。大きさと更新日時が同じなら、起動のときの見に行きで飛ばす。
    /// どちらの場所も、大文字・小文字を区別しない（COLLATE NOCASE）。
    /// </summary>
    public partial class DatabaseService
    {
        /// <summary>登録できなかった動画の記録（大きさと更新日時。どちらかが変わったら、また試す）。</summary>
        public readonly record struct ScanFailureStamp(long Size, long LastWriteUtcTicks);

        private const string WatchTablesSql = @"
            CREATE TABLE IF NOT EXISTS excluded_files (
                file_path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                excluded_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );
            CREATE TABLE IF NOT EXISTS scan_failures (
                file_path TEXT NOT NULL PRIMARY KEY COLLATE NOCASE,
                file_size INTEGER NOT NULL,
                last_write_utc_ticks INTEGER NOT NULL,
                reason TEXT,
                failed_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );";

        /// <summary>DB を版 3 から 4 にする（表を 2 つ足す）。1 つのトランザクション。何度呼んでも同じ結果。</summary>
        private async Task MigrateToV4Async(SqliteConnection conn)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                await ExecAsync(conn, tx, WatchTablesSql);
                await ExecAsync(conn, tx, "PRAGMA user_version = 4;");
                await tx.CommitAsync();
            }
            catch
            {
                try { await tx.RollbackAsync(); } catch { /* 既に終わっている */ }
                throw;
            }
        }

        /// <summary>
        /// 登録ずみの動画か、一括削除した動画なら true（どちらも足さない）。
        /// 登録ずみは今までどおり同じ文字の場所で探す（索引が使える）。一括削除した場所は大文字・小文字を区別しない。
        /// </summary>
        public async Task<bool> IsRegisteredOrExcludedAsync(string filePath, CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT EXISTS(SELECT 1 FROM videos WHERE file_path = $path)
                    OR EXISTS(SELECT 1 FROM excluded_files WHERE file_path = $path);";
            cmd.Parameters.AddWithValue("$path", filePath);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false)) != 0;
        }

        /// <summary>
        /// 起動のときの見に行き用：登録ずみと一括削除した動画の場所を 1 回でまとめて読む（大文字・小文字を区別しない集まり）。
        /// あわせて、登録できなかった動画の記録も読む。
        /// </summary>
        public async Task<(HashSet<string> Known, Dictionary<string, ScanFailureStamp> Failures)> GetWatchSkipListsAsync(CancellationToken ct = default)
        {
            var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var failures = new Dictionary<string, ScanFailureStamp>(StringComparer.OrdinalIgnoreCase);
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT file_path FROM videos UNION ALL SELECT file_path FROM excluded_files;";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    if (!r.IsDBNull(0)) known.Add(r.GetString(0));
            }
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = "SELECT file_path, file_size, last_write_utc_ticks FROM scan_failures;";
                await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                while (await r.ReadAsync(ct).ConfigureAwait(false))
                    failures[r.GetString(0)] = new ScanFailureStamp(r.GetInt64(1), r.GetInt64(2));
            }
            return (known, failures);
        }

        /// <summary>登録できなかった動画を覚える（同じ場所なら上書き）。</summary>
        public async Task RecordScanFailureAsync(string filePath, ScanFailureStamp stamp, string reason, CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT OR REPLACE INTO scan_failures (file_path, file_size, last_write_utc_ticks, reason, failed_at)
                VALUES ($path, $size, $ticks, $reason, CURRENT_TIMESTAMP);";
            cmd.Parameters.AddWithValue("$path", filePath);
            cmd.Parameters.AddWithValue("$size", stamp.Size);
            cmd.Parameters.AddWithValue("$ticks", stamp.LastWriteUtcTicks);
            cmd.Parameters.AddWithValue("$reason", reason.Length > 500 ? reason[..500] : reason);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        /// <summary>一括削除した動画の記録の数。</summary>
        public async Task<long> CountExcludedFilesAsync()
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync().ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM excluded_files;";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync().ConfigureAwait(false));
        }

        /// <summary>一括削除した動画の記録を全部消す（次の読み込みで、また登録される）。消した数を返す。</summary>
        public async Task<int> ClearExcludedFilesAsync()
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync().ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM excluded_files;";
            return await cmd.ExecuteNonQueryAsync().ConfigureAwait(false);
        }
    }
}
