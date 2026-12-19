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
    /// サーチでタグを選んだ回数の記録（版 5）。サーチの検索欄の下の「よく使う」のタグの並びに使う。
    /// ・label_search_uses：タグの番号ごとに、選んだ回数と最後に選んだ日時。
    /// タグの番号で持つので、名前を変えても記録は残る。タグを消すと記録も消える（ON DELETE CASCADE）。
    /// タグをまとめたときは、まとめた先に回数を足す（<see cref="MergeLabelsAsync"/>）。
    /// </summary>
    public partial class DatabaseService
    {
        private const string TagUseTableSql = @"
            CREATE TABLE IF NOT EXISTS label_search_uses (
                label_id INTEGER NOT NULL PRIMARY KEY REFERENCES labels(id) ON DELETE CASCADE,
                use_count INTEGER NOT NULL DEFAULT 0,
                last_used_at DATETIME DEFAULT CURRENT_TIMESTAMP
            );";

        /// <summary>DB を版 4 から 5 にする（表を 1 つ足す）。1 つのトランザクション。何度呼んでも同じ結果。</summary>
        private async Task MigrateToV5Async(SqliteConnection conn)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                await ExecAsync(conn, tx, TagUseTableSql);
                await ExecAsync(conn, tx, "PRAGMA user_version = 5;");
                await tx.CommitAsync();
            }
            catch
            {
                try { await tx.RollbackAsync(); } catch { /* 既に終わっている */ }
                throw;
            }
        }

        /// <summary>サーチでタグを 1 回選んだ、と記録する。もう無いタグなら何もしない。</summary>
        public async Task RecordTagSearchUseAsync(long labelId, CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await ExecAsync(conn, null, @"
                INSERT INTO label_search_uses (label_id, use_count, last_used_at)
                SELECT id, 1, CURRENT_TIMESTAMP FROM labels WHERE id = $id
                ON CONFLICT(label_id) DO UPDATE SET use_count = use_count + 1, last_used_at = CURRENT_TIMESTAMP;", ("$id", labelId));
        }

        /// <summary>タグの番号ごとの、サーチで選んだ回数（今あるタグだけ）。</summary>
        public async Task<Dictionary<long, int>> GetTagSearchUsesAsync(CancellationToken ct = default)
        {
            var d = new Dictionary<long, int>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT u.label_id, u.use_count FROM label_search_uses u
                                INNER JOIN labels l ON l.id = u.label_id WHERE u.use_count > 0;";
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) d[r.GetInt64(0)] = (int)Math.Min(int.MaxValue, r.GetInt64(1));
            return d;
        }
    }
}
