// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services
{
    /// <summary>
    /// 仕分けの見直し（DB 版 3）で足した部分：タググループ・パレットの枠・スマートフォルダ・
    /// 数の集計・「見た」の印・印の変更をまとめて書く道具。2 → 3 の移し方もここ。
    /// </summary>
    public partial class DatabaseService
    {
        /// <summary>「旧フォルダ」グループの名前（仮想フォルダを移した先）。</summary>
        public const string LegacyFolderGroupName = "旧フォルダ";
        /// <summary>仮想フォルダの道すじをつなぐ文字（全角のスラッシュ）。</summary>
        public const string TagPathSeparator = "／";

        // ===== 小さな道具 =====

        private static async Task<long?> ScalarLongAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] ps)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
            var o = await cmd.ExecuteScalarAsync();
            return o == null || o == DBNull.Value ? null : Convert.ToInt64(o);
        }

        private static async Task ExecAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object? Value)[] ps)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v ?? DBNull.Value);
            await cmd.ExecuteNonQueryAsync();
        }

        private static async Task<bool> TableExistsAsync(SqliteConnection conn, SqliteTransaction? tx, string table)
            => (await ScalarLongAsync(conn, tx, "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = $n;", ("$n", table))) > 0;

        private static async Task<bool> ColumnExistsAsync(SqliteConnection conn, SqliteTransaction? tx, string table, string column)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = $"PRAGMA table_info(\"{table}\");";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
                if (string.Equals(r.GetString(1), column, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>そのグループ（null＝グループなし）の、空いているいちばん若い枠（1〜9）。全部うまっていれば null。</summary>
        private static async Task<int?> FindFreeSlotAsync(SqliteConnection conn, SqliteTransaction? tx, long? groupId, int? preferred = null)
        {
            var used = new HashSet<int>();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = "SELECT palette_slot FROM labels WHERE COALESCE(group_id, 0) = COALESCE($g, 0) AND palette_slot IS NOT NULL;";
            cmd.Parameters.AddWithValue("$g", (object?)groupId ?? DBNull.Value);
            await using (var r = await cmd.ExecuteReaderAsync())
                while (await r.ReadAsync()) used.Add(r.GetInt32(0));
            if (preferred is >= 1 and <= TagGroupItem.PaletteSize && !used.Contains(preferred.Value)) return preferred;
            for (int n = 1; n <= TagGroupItem.PaletteSize; n++)
                if (!used.Contains(n)) return n;
            return null;
        }

        private static readonly Regex HexColor = new(@"^#[0-9A-Fa-f]{6}$", RegexOptions.Compiled);

        private static string NormalizeColor(string? colorHex)
        {
            colorHex = (colorHex ?? "").Trim();
            if (!HexColor.IsMatch(colorHex)) throw new ArgumentException(L.T("色は #RRGGBB の形で指定してください。"), nameof(colorHex));
            return colorHex.ToUpperInvariant();
        }

        private static string NormalizeName(string? name, string what, int max = 100)
        {
            string n = (name ?? "").Trim();
            if (n.Length == 0) throw new ArgumentException(what == "グループ" ? L.T("グループの名前を入力してください。") : L.T("スマートフォルダーの名前を入力してください。"), nameof(name));
            if (n.Length > max) throw new ArgumentException(what == "グループ" ? L.F("グループの名前は{0}文字以内にしてください。", max) : L.F("スマートフォルダーの名前は{0}文字以内にしてください。", max), nameof(name));
            return n;
        }

        private async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
        {
            var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            return conn;
        }

        // ===== 2 → 3 の移し方 =====

        /// <summary>
        /// DB を版 2 から 3 にする。全部 1 つのトランザクション（失敗したら全部もどる）。何度呼んでも同じ結果。
        /// 移す前の写しは、呼び出し元（InitializeAsync）が先に作る。
        /// </summary>
        private async Task MigrateToV3Async(SqliteConnection conn)
        {
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                // 1. 新しい表・列・インデックス
                await ExecAsync(conn, tx, @"
                    CREATE TABLE IF NOT EXISTS tag_groups (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        name TEXT NOT NULL,
                        color_hex TEXT NOT NULL DEFAULT '#8A8F98',
                        sort_order INTEGER NOT NULL DEFAULT 0,
                        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
                    );
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_tag_groups_name ON tag_groups(name COLLATE NOCASE);

                    CREATE TABLE IF NOT EXISTS smart_folders (
                        id INTEGER PRIMARY KEY AUTOINCREMENT,
                        name TEXT NOT NULL,
                        query TEXT NOT NULL,
                        sort_order INTEGER NOT NULL DEFAULT 0,
                        created_at DATETIME DEFAULT CURRENT_TIMESTAMP
                    );");
                if (!await ColumnExistsAsync(conn, tx, "labels", "group_id"))
                    await ExecAsync(conn, tx, "ALTER TABLE labels ADD COLUMN group_id INTEGER REFERENCES tag_groups(id) ON DELETE SET NULL;");
                if (!await ColumnExistsAsync(conn, tx, "labels", "palette_slot"))
                    await ExecAsync(conn, tx, "ALTER TABLE labels ADD COLUMN palette_slot INTEGER;");
                if (!await ColumnExistsAsync(conn, tx, "videos", "watched_at"))
                    await ExecAsync(conn, tx, "ALTER TABLE videos ADD COLUMN watched_at DATETIME;");
                // グループなし（group_id が NULL）の中でも枠が重ならないように、NULL を 0 にして一意にする。
                await ExecAsync(conn, tx, @"
                    CREATE UNIQUE INDEX IF NOT EXISTS idx_labels_group_slot
                        ON labels(COALESCE(group_id, 0), palette_slot) WHERE palette_slot IS NOT NULL;
                    CREATE INDEX IF NOT EXISTS idx_labels_group_sort ON labels(group_id, sort_order);
                    CREATE INDEX IF NOT EXISTS idx_videos_watched_at ON videos(watched_at);");

                // 2〜3. 仮想フォルダ → グループ「旧フォルダ」のタグ
                if (await TableExistsAsync(conn, tx, "virtual_folders"))
                {
                    await ConvertVirtualFoldersAsync(conn, tx);
                    await ExecAsync(conn, tx, "DROP TABLE IF EXISTS video_virtual_folders;");
                    await ExecAsync(conn, tx, "DROP TABLE IF EXISTS virtual_folders;");
                }
                else
                {
                    await ExecAsync(conn, tx, "DROP TABLE IF EXISTS video_virtual_folders;");
                }

                // 4. 評価 4〜5 → お気に入り（rating の列は残す。もう読まない・書かない）
                if (await ColumnExistsAsync(conn, tx, "videos", "rating"))
                    await ExecAsync(conn, tx, "UPDATE videos SET is_favorite = 1 WHERE rating >= 4 AND COALESCE(is_favorite, 0) != 1;");

                // 5. 「見た」（1）→ watched_at。「あとで」（2）はそのまま。
                await ExecAsync(conn, tx, @"
                    UPDATE videos
                    SET watched_at = COALESCE(watched_at, last_played_at, updated_at, CURRENT_TIMESTAMP),
                        watch_status = 0
                    WHERE watch_status = 1;");

                // 今あるタグにも、グループごとに若い順で枠（1〜9）を付ける（パレットが空にならないように）
                await AssignInitialSlotsAsync(conn, tx);

                // 7. 版
                await ExecAsync(conn, tx, "PRAGMA user_version = 3;");
                await tx.CommitAsync();
            }
            catch
            {
                try { await tx.RollbackAsync(); } catch { /* 既に終わっている */ }
                throw;
            }
        }

        private static async Task ConvertVirtualFoldersAsync(SqliteConnection conn, SqliteTransaction tx)
        {
            var folders = new Dictionary<long, (string Name, long? Parent, int Sort)>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id, name, parent_id, sort_order FROM virtual_folders;";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    folders[r.GetInt64(0)] = (r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2), r.GetInt32(3));
            }
            if (folders.Count == 0) return;

            // 根から順に（親の下に子）。道すじは「親／子」。
            var ordered = new List<(long Id, string Path)>();
            var visited = new HashSet<long>();
            void Walk(long? parent, string prefix)
            {
                foreach (var f in folders.Where(x => x.Value.Parent == parent && !visited.Contains(x.Key))
                             .OrderBy(x => x.Value.Sort).ThenBy(x => x.Value.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(x => x.Key))
                {
                    if (!visited.Add(f.Key)) continue;
                    string path = prefix.Length == 0 ? f.Value.Name : prefix + TagPathSeparator + f.Value.Name;
                    ordered.Add((f.Key, path));
                    Walk(f.Key, path);
                }
            }
            Walk(null, "");
            // 親が見つからない・輪になっているものも落とさない
            foreach (var f in folders.Where(x => !visited.Contains(x.Key)).OrderBy(x => x.Key))
            {
                if (visited.Add(f.Key)) { ordered.Add((f.Key, f.Value.Name)); Walk(f.Key, f.Value.Name); }
            }

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT name FROM labels;";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync()) usedNames.Add(r.GetString(0));
            }

            await ExecAsync(conn, tx,
                "INSERT INTO tag_groups (name, color_hex, sort_order) VALUES ($n, $c, COALESCE((SELECT MAX(sort_order) + 1 FROM tag_groups), 0));",
                ("$n", LegacyFolderGroupName), ("$c", TagGroupItem.NoGroupColor));
            long groupId = (await ScalarLongAsync(conn, tx, "SELECT id FROM tag_groups WHERE name = $n;", ("$n", LegacyFolderGroupName)))!.Value;
            long sortBase = (await ScalarLongAsync(conn, tx, "SELECT COALESCE(MAX(sort_order), -1) + 1 FROM labels;")) ?? 0;

            foreach (var (folderId, path) in ordered)
            {
                string name = path.Length > 100 ? path[..100] : path;
                while (!usedNames.Add(name)) name += "（フォルダ）";
                await ExecAsync(conn, tx, "INSERT INTO labels (name, color_hex, group_id, sort_order) VALUES ($n, $c, $g, $o);",
                    ("$n", name), ("$c", TagGroupItem.NoGroupColor), ("$g", groupId), ("$o", sortBase++));
                long labelId = (await ScalarLongAsync(conn, tx, "SELECT id FROM labels WHERE name = $n;", ("$n", name)))!.Value;
                await ExecAsync(conn, tx,
                    "INSERT OR IGNORE INTO video_labels (video_id, label_id) SELECT video_id, $l FROM video_virtual_folders WHERE folder_id = $f;",
                    ("$l", labelId), ("$f", folderId));
            }
        }

        private static async Task AssignInitialSlotsAsync(SqliteConnection conn, SqliteTransaction tx)
        {
            var rows = new List<(long Id, long? Group, int? Slot)>();
            await using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = "SELECT id, group_id, palette_slot FROM labels ORDER BY sort_order, name COLLATE NOCASE, id;";
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    rows.Add((r.GetInt64(0), r.IsDBNull(1) ? null : r.GetInt64(1), r.IsDBNull(2) ? null : r.GetInt32(2)));
            }
            foreach (var grp in rows.GroupBy(x => x.Group ?? 0))
            {
                var used = new HashSet<int>(grp.Where(x => x.Slot.HasValue).Select(x => x.Slot!.Value));
                foreach (var row in grp.Where(x => !x.Slot.HasValue))
                {
                    int slot = Enumerable.Range(1, TagGroupItem.PaletteSize).FirstOrDefault(n => !used.Contains(n));
                    if (slot == 0) break;
                    used.Add(slot);
                    await ExecAsync(conn, tx, "UPDATE labels SET palette_slot = $s WHERE id = $id;", ("$s", slot), ("$id", row.Id));
                }
            }
        }

        // ===== タググループ =====

        private static readonly string[] DefaultGroupColors =
        {
            "#4A90E2", "#4AE28A", "#E2B84A", "#A04AE2", "#4AD9E2", "#E24AA6", "#8AE24A"
        };

        public async Task<List<TagGroupItem>> GetTagGroupsAsync(CancellationToken ct = default)
        {
            var list = new List<TagGroupItem>();
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, color_hex, sort_order FROM tag_groups ORDER BY sort_order, id;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                list.Add(new TagGroupItem { Id = r.GetInt64(0), Name = r.GetString(1), ColorHex = r.GetString(2), SortOrder = r.GetInt32(3) });
            return list;
        }

        /// <summary>グループを作る（いちばん下に）。色を省くと、順に決めた色から選ぶ。</summary>
        public async Task<TagGroupItem> CreateTagGroupAsync(string name, string? colorHex = null)
        {
            string n = NormalizeName(name, "グループ", 50);
            await using var conn = await OpenAsync();
            long count = (await ScalarLongAsync(conn, null, "SELECT COUNT(1) FROM tag_groups;")) ?? 0;
            string color = colorHex == null ? DefaultGroupColors[(int)(count % DefaultGroupColors.Length)] : NormalizeColor(colorHex);
            try
            {
                await ExecAsync(conn, null,
                    "INSERT INTO tag_groups (name, color_hex, sort_order) VALUES ($n, $c, COALESCE((SELECT MAX(sort_order) + 1 FROM tag_groups), 0));",
                    ("$n", n), ("$c", color));
            }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new InvalidOperationException(L.F("「{0}」という名前のグループはもうあります。", n), ex);
            }
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, color_hex, sort_order FROM tag_groups WHERE name = $n COLLATE NOCASE;";
            cmd.Parameters.AddWithValue("$n", n);
            await using var r = await cmd.ExecuteReaderAsync();
            await r.ReadAsync();
            return new TagGroupItem { Id = r.GetInt64(0), Name = r.GetString(1), ColorHex = r.GetString(2), SortOrder = r.GetInt32(3) };
        }

        public async Task RenameTagGroupAsync(long groupId, string newName)
        {
            string n = NormalizeName(newName, "グループ", 50);
            await using var conn = await OpenAsync();
            try { await ExecAsync(conn, null, "UPDATE tag_groups SET name = $n WHERE id = $id;", ("$n", n), ("$id", groupId)); }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new InvalidOperationException(L.F("「{0}」という名前のグループはもうあります。", n), ex);
            }
        }

        public async Task SetTagGroupColorAsync(long groupId, string colorHex)
        {
            string c = NormalizeColor(colorHex);
            await using var conn = await OpenAsync();
            await ExecAsync(conn, null, "UPDATE tag_groups SET color_hex = $c WHERE id = $id;", ("$c", c), ("$id", groupId));
        }

        /// <summary>グループを 1 つ上（-1）か下（1）へ動かす。</summary>
        public async Task MoveTagGroupOrderAsync(long groupId, int direction)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException(nameof(direction));
            var ids = (await GetTagGroupsAsync()).Select(g => g.Id).ToList();
            int index = ids.IndexOf(groupId);
            int target = index + direction;
            if (index < 0 || target < 0 || target >= ids.Count) return;
            (ids[index], ids[target]) = (ids[target], ids[index]);
            await ReorderTagGroupsAsync(ids);
        }

        /// <summary>グループの並びを、渡した id の順にする（ドラッグでの並べ替え用）。渡さなかったものは後ろへ。</summary>
        public async Task ReorderTagGroupsAsync(IEnumerable<long> orderedIds)
        {
            await using var conn = await OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                var given = orderedIds.Distinct().ToList();
                var rest = (await ScalarListAsync(conn, tx, "SELECT id FROM tag_groups ORDER BY sort_order, id;")).Where(id => !given.Contains(id));
                int i = 0;
                foreach (long id in given.Concat(rest))
                    await ExecAsync(conn, tx, "UPDATE tag_groups SET sort_order = $o WHERE id = $id;", ("$o", i++), ("$id", id));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        private static async Task<List<long>> ScalarListAsync(SqliteConnection conn, SqliteTransaction? tx, string sql, params (string Name, object Value)[] ps)
        {
            var list = new List<long>();
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = sql;
            foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add(r.GetInt64(0));
            return list;
        }

        /// <summary>グループを消す。中のタグは「グループなし」へ移る（タグも動画の印も消えない）。</summary>
        public async Task DeleteTagGroupAsync(long groupId)
        {
            await using var conn = await OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                var members = await ScalarListAsync(conn, tx,
                    "SELECT id FROM labels WHERE group_id = $g ORDER BY palette_slot IS NULL, palette_slot, sort_order, id;", ("$g", groupId));
                foreach (long labelId in members) await MoveLabelToGroupCoreAsync(conn, tx, labelId, null);
                await ExecAsync(conn, tx, "DELETE FROM tag_groups WHERE id = $id;", ("$id", groupId));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        // ===== タグのグループ・パレットの枠 =====

        private static async Task MoveLabelToGroupCoreAsync(SqliteConnection conn, SqliteTransaction tx, long labelId, long? newGroupId)
        {
            long? oldSlot = await ScalarLongAsync(conn, tx, "SELECT palette_slot FROM labels WHERE id = $id;", ("$id", labelId));
            // 先に枠をはずしてから動かす（動かす先で枠が重ならないように、空きを探してから入れる）
            await ExecAsync(conn, tx, "UPDATE labels SET palette_slot = NULL WHERE id = $id;", ("$id", labelId));
            int? slot = await FindFreeSlotAsync(conn, tx, newGroupId, (int?)oldSlot);
            await ExecAsync(conn, tx, "UPDATE labels SET group_id = $g, palette_slot = $s WHERE id = $id;",
                ("$g", newGroupId), ("$s", slot), ("$id", labelId));
        }

        /// <summary>タグを別のグループ（null＝グループなし）へ移す。枠は、元の枠が空いていればそのまま、なければ空いている若い枠。</summary>
        public async Task SetLabelGroupAsync(long labelId, long? groupId)
        {
            await using var conn = await OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                if (groupId.HasValue && await ScalarLongAsync(conn, tx, "SELECT id FROM tag_groups WHERE id = $id;", ("$id", groupId.Value)) == null)
                    throw new InvalidOperationException(L.T("指定されたグループが見つかりません。"));
                await MoveLabelToGroupCoreAsync(conn, tx, labelId, groupId);
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        /// <summary>
        /// タグをパレットの枠（1〜9。null で枠からはずす）に置く。その枠に別のタグがいれば入れかえる
        /// （そのタグは、いまのタグの元の枠へ。元の枠がなければ枠なしになる）。
        /// </summary>
        public async Task SetLabelPaletteSlotAsync(long labelId, int? slot)
        {
            if (slot is < 1 or > TagGroupItem.PaletteSize) throw new ArgumentOutOfRangeException(nameof(slot));
            await using var conn = await OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                long? groupId, oldSlot;
                await using (var cmd = conn.CreateCommand())
                {
                    cmd.Transaction = tx;
                    cmd.CommandText = "SELECT group_id, palette_slot FROM labels WHERE id = $id;";
                    cmd.Parameters.AddWithValue("$id", labelId);
                    await using var r = await cmd.ExecuteReaderAsync();
                    if (!await r.ReadAsync()) throw new InvalidOperationException(L.T("対象のタグが見つかりません。"));
                    groupId = r.IsDBNull(0) ? null : r.GetInt64(0);
                    oldSlot = r.IsDBNull(1) ? null : r.GetInt64(1);
                }
                if (oldSlot == slot) { await tx.RollbackAsync(); return; }

                long? occupant = null;
                if (slot.HasValue)
                    occupant = await ScalarLongAsync(conn, tx,
                        "SELECT id FROM labels WHERE COALESCE(group_id, 0) = COALESCE($g, 0) AND palette_slot = $s AND id != $id;",
                        ("$g", (object?)groupId ?? DBNull.Value), ("$s", slot.Value), ("$id", labelId));

                await ExecAsync(conn, tx, "UPDATE labels SET palette_slot = NULL WHERE id = $id;", ("$id", labelId));
                if (occupant.HasValue)
                    await ExecAsync(conn, tx, "UPDATE labels SET palette_slot = $s WHERE id = $id;", ("$s", oldSlot), ("$id", occupant.Value));
                if (slot.HasValue)
                    await ExecAsync(conn, tx, "UPDATE labels SET palette_slot = $s WHERE id = $id;", ("$s", slot.Value), ("$id", labelId));
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        /// <summary>そのグループ（null＝グループなし）のパレット。長さ 9 の配列で、[0] が枠 1。空の枠は null。</summary>
        public async Task<LabelItem?[]> GetPaletteAsync(long? groupId, CancellationToken ct = default)
        {
            var palette = new LabelItem?[TagGroupItem.PaletteSize];
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = LabelSelect + "WHERE COALESCE(l.group_id, 0) = COALESCE($g, 0) AND l.palette_slot IS NOT NULL;";
            cmd.Parameters.AddWithValue("$g", (object?)groupId ?? DBNull.Value);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                var item = ReadLabelRow(r);
                if (item.PaletteSlot is >= 1 and <= TagGroupItem.PaletteSize) palette[item.PaletteSlot.Value - 1] = item;
            }
            return palette;
        }

        // ===== 数の集計（1 回の GROUP BY / NOT EXISTS） =====

        public sealed record SortCounts(
            Dictionary<long, int> PerLabel, long Unsorted, long Later, long Favorites, long Trash, long Total);

        /// <summary>
        /// タグごとの本数と、未仕分け（タグ 0 個で「いらない」でない）・あとで・お気に入り・いらない・全体の本数。
        /// 「いらない」の動画は、タグごとの本数・未仕分け・あとで・お気に入りには入れない。
        /// </summary>
        public async Task<SortCounts> GetSortCountsAsync(CancellationToken ct = default)
        {
            var perLabel = new Dictionary<long, int>();
            await using var conn = await OpenAsync(ct);
            await using (var cmd = conn.CreateCommand())
            {
                cmd.CommandText = @"SELECT vl.label_id, COUNT(1)
                                    FROM video_labels vl INNER JOIN videos v ON v.id = vl.video_id
                                    WHERE v.watch_status != 9
                                    GROUP BY vl.label_id;";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) perLabel[r.GetInt64(0)] = r.GetInt32(1);
            }
            await using var cmd2 = conn.CreateCommand();
            cmd2.CommandText = @"SELECT
                    SUM(CASE WHEN v.watch_status != 9 AND NOT EXISTS (SELECT 1 FROM video_labels x WHERE x.video_id = v.id) THEN 1 ELSE 0 END),
                    SUM(CASE WHEN v.watch_status = 2 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN v.watch_status != 9 AND v.is_favorite = 1 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN v.watch_status = 9 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN v.watch_status != 9 THEN 1 ELSE 0 END)
                FROM videos v;";
            await using var r2 = await cmd2.ExecuteReaderAsync(ct);
            long V(int i) => r2.IsDBNull(i) ? 0 : r2.GetInt64(i);
            await r2.ReadAsync(ct);
            return new SortCounts(perLabel, V(0), V(1), V(2), V(3), V(4));
        }

        /// <summary>今の条件に合う動画の id をすべて返す（Ctrl+A 用。id だけ読む）。</summary>
        public async Task<List<long>> GetAllVideoIdsAsync(VideoQuery query, CancellationToken ct = default)
        {
            var ids = new List<long>();
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            string where = BuildWhere(query, cmd, out string withClause);
            cmd.CommandText = withClause + "SELECT v.id FROM videos v" + where + ";";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) ids.Add(r.GetInt64(0));
            return ids;
        }


        /// <summary>指定の動画を読む（似た動画の一覧用。「いらない」も含めず、並びは決めない）。</summary>
        public async Task<Dictionary<long, VideoItem>> GetVideosByIdsAsync(IEnumerable<long> ids, string thumbnailRootDir, CancellationToken ct = default)
        {
            var result = new Dictionary<long, VideoItem>();
            foreach (var chunk in ids.Distinct().Chunk(400))
            {
                var (items, _) = await SearchVideosAsync(new VideoQuery(OnlyIds: chunk), thumbnailRootDir, 1000, null, ct);
                foreach (var v in items) result[v.Id] = v;
            }
            return result;
        }

        /// <summary>今の条件に合う動画の、id・ファイルの場所・付いているタグ（「フォルダ名から付ける」の計画用。画像は読まない）。</summary>
        public async Task<List<(long Id, string Path, IReadOnlySet<long> LabelIds)>> GetPathsWithLabelsForQueryAsync(VideoQuery query, CancellationToken ct = default)
        {
            var labels = new Dictionary<long, HashSet<long>>();
            await using var conn = await OpenAsync(ct);
            await using (var cmd = conn.CreateCommand())
            {
                string where = BuildWhere(query, cmd, out string withClause);
                cmd.CommandText = withClause + "SELECT vl.video_id, vl.label_id FROM video_labels vl INNER JOIN videos v ON v.id = vl.video_id" + where + ";";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct))
                {
                    long vid = r.GetInt64(0);
                    if (!labels.TryGetValue(vid, out var set)) labels[vid] = set = new HashSet<long>();
                    set.Add(r.GetInt64(1));
                }
            }
            var list = new List<(long, string, IReadOnlySet<long>)>();
            var none = new HashSet<long>();
            await using var cmd2 = conn.CreateCommand();
            string where2 = BuildWhere(query, cmd2, out string with2);
            cmd2.CommandText = with2 + "SELECT v.id, v.file_path FROM videos v" + where2 + ";";
            await using var r2 = await cmd2.ExecuteReaderAsync(ct);
            while (await r2.ReadAsync(ct))
            {
                long id = r2.GetInt64(0);
                list.Add((id, r2.GetString(1), labels.TryGetValue(id, out var s) ? s : none));
            }
            return list;
        }

        /// <summary>今の条件に合う動画の中で、タグごとに何本に付いているか（Ctrl+A で全部選んだときの ✓／－ の計算用）。</summary>
        public async Task<Dictionary<long, int>> GetLabelCountsForQueryAsync(VideoQuery query, CancellationToken ct = default)
        {
            var result = new Dictionary<long, int>();
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            string where = BuildWhere(query, cmd, out string withClause);
            cmd.CommandText = withClause + "SELECT vl.label_id, COUNT(1) FROM video_labels vl INNER JOIN videos v ON v.id = vl.video_id" + where + " GROUP BY vl.label_id;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) result[r.GetInt64(0)] = r.GetInt32(1);
            return result;
        }

        /// <summary>タグの一覧（グループ・枠つき。数は数えない）。</summary>
        public async Task<List<LabelItem>> GetLabelsAsync(CancellationToken ct = default)
        {
            var list = new List<LabelItem>();
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = LabelSelect + "ORDER BY l.sort_order, l.name COLLATE NOCASE, l.id;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) list.Add(ReadLabelRow(r));
            return list;
        }

        // ===== スマートフォルダ =====

        public async Task<List<SmartFolderItem>> GetSmartFoldersAsync(CancellationToken ct = default)
        {
            var list = new List<SmartFolderItem>();
            await using var conn = await OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT id, name, query, sort_order FROM smart_folders ORDER BY sort_order, id;";
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
                list.Add(new SmartFolderItem { Id = r.GetInt64(0), Name = r.GetString(1), Query = r.GetString(2), SortOrder = r.GetInt32(3) });
            return list;
        }

        /// <summary>今の検索の文字に名前を付けて、スマートフォルダとして保存する（いちばん下に）。</summary>
        public async Task<SmartFolderItem> CreateSmartFolderAsync(string name, string query)
        {
            string n = NormalizeName(name, "スマートフォルダー");
            string q = (query ?? "").Trim();
            if (q.Length == 0) throw new ArgumentException(L.T("検索の文字が空です。"), nameof(query));
            await using var conn = await OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"INSERT INTO smart_folders (name, query, sort_order)
                                VALUES ($n, $q, COALESCE((SELECT MAX(sort_order) + 1 FROM smart_folders), 0));
                                SELECT last_insert_rowid();";
            cmd.Parameters.AddWithValue("$n", n);
            cmd.Parameters.AddWithValue("$q", q);
            long id = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            long order = (await ScalarLongAsync(conn, null, "SELECT sort_order FROM smart_folders WHERE id = $id;", ("$id", id))) ?? 0;
            return new SmartFolderItem { Id = id, Name = n, Query = q, SortOrder = (int)order };
        }

        public async Task RenameSmartFolderAsync(long id, string newName)
        {
            string n = NormalizeName(newName, "スマートフォルダー");
            await using var conn = await OpenAsync();
            await ExecAsync(conn, null, "UPDATE smart_folders SET name = $n WHERE id = $id;", ("$n", n), ("$id", id));
        }

        public async Task UpdateSmartFolderQueryAsync(long id, string query)
        {
            string q = (query ?? "").Trim();
            if (q.Length == 0) throw new ArgumentException(L.T("検索の文字が空です。"), nameof(query));
            await using var conn = await OpenAsync();
            await ExecAsync(conn, null, "UPDATE smart_folders SET query = $q WHERE id = $id;", ("$q", q), ("$id", id));
        }

        public async Task MoveSmartFolderOrderAsync(long id, int direction)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException(nameof(direction));
            await using var conn = await OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                var ids = await ScalarListAsync(conn, tx, "SELECT id FROM smart_folders ORDER BY sort_order, id;");
                int index = ids.IndexOf(id);
                int target = index + direction;
                if (index >= 0 && target >= 0 && target < ids.Count)
                {
                    (ids[index], ids[target]) = (ids[target], ids[index]);
                    for (int i = 0; i < ids.Count; i++)
                        await ExecAsync(conn, tx, "UPDATE smart_folders SET sort_order = $o WHERE id = $id;", ("$o", i), ("$id", ids[i]));
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        public async Task DeleteSmartFolderAsync(long id)
        {
            await using var conn = await OpenAsync();
            await ExecAsync(conn, null, "DELETE FROM smart_folders WHERE id = $id;", ("$id", id));
        }

        // ===== 見た =====

        /// <summary>
        /// 「見た」の印（watched_at）を付ける（もう付いていれば最初の日時のまま）。「あとで」は外れる。
        /// 再生の窓の自動（SavePlaybackPositionAsync）と同じ決まり。
        /// </summary>
        public Task MarkWatchedAsync(IEnumerable<long> videoIds)
            => RunForIdsAsync(videoIds, @"UPDATE videos
                SET watched_at = COALESCE(watched_at, CURRENT_TIMESTAMP),
                    watch_status = CASE WHEN watch_status = 2 THEN 0 ELSE watch_status END,
                    updated_at = CURRENT_TIMESTAMP
                WHERE id = $id;", _ => { });

        // ===== 印の変更をまとめて書く（取り消しの土台） =====

        /// <summary>動画への印の変更 1 回分。タグの付け外し・♥・状態を、1 つのトランザクションで書く。</summary>
        public sealed class MarkChange
        {
            public List<(long VideoId, long LabelId)> AddLabels { get; } = new();
            public List<(long VideoId, long LabelId)> RemoveLabels { get; } = new();
            public Dictionary<long, bool> Favorite { get; } = new();
            public Dictionary<long, WatchStatus> Status { get; } = new();

            public bool IsEmpty => AddLabels.Count == 0 && RemoveLabels.Count == 0 && Favorite.Count == 0 && Status.Count == 0;

            /// <summary>変わる動画の本数。</summary>
            public int VideoCount => AddLabels.Select(x => x.VideoId)
                .Concat(RemoveLabels.Select(x => x.VideoId)).Concat(Favorite.Keys).Concat(Status.Keys).Distinct().Count();
        }

        public async Task ApplyMarkChangeAsync(MarkChange change, CancellationToken ct = default)
        {
            if (change.IsEmpty) return;
            await using var conn = await OpenAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            try
            {
                if (change.RemoveLabels.Count > 0)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM video_labels WHERE video_id = $v AND label_id = $l;";
                    var v = cmd.Parameters.Add("$v", SqliteType.Integer);
                    var l = cmd.Parameters.Add("$l", SqliteType.Integer);
                    foreach (var (vid, lid) in change.RemoveLabels) { v.Value = vid; l.Value = lid; await cmd.ExecuteNonQueryAsync(ct); }
                }
                if (change.AddLabels.Count > 0)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "INSERT OR IGNORE INTO video_labels (video_id, label_id) SELECT id, $l FROM videos WHERE id = $v;";
                    var v = cmd.Parameters.Add("$v", SqliteType.Integer);
                    var l = cmd.Parameters.Add("$l", SqliteType.Integer);
                    foreach (var (vid, lid) in change.AddLabels) { v.Value = vid; l.Value = lid; await cmd.ExecuteNonQueryAsync(ct); }
                }
                if (change.Favorite.Count > 0)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE videos SET is_favorite = $f, updated_at = CURRENT_TIMESTAMP WHERE id = $id;";
                    var f = cmd.Parameters.Add("$f", SqliteType.Integer);
                    var id = cmd.Parameters.Add("$id", SqliteType.Integer);
                    foreach (var (vid, fav) in change.Favorite) { id.Value = vid; f.Value = fav ? 1 : 0; await cmd.ExecuteNonQueryAsync(ct); }
                }
                if (change.Status.Count > 0)
                {
                    await using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "UPDATE videos SET watch_status = $s, updated_at = CURRENT_TIMESTAMP WHERE id = $id;";
                    var s = cmd.Parameters.Add("$s", SqliteType.Integer);
                    var id = cmd.Parameters.Add("$id", SqliteType.Integer);
                    foreach (var (vid, st) in change.Status) { id.Value = vid; s.Value = (int)st; await cmd.ExecuteNonQueryAsync(ct); }
                }
                await tx.CommitAsync(ct);
            }
            catch
            {
                try { await tx.RollbackAsync(CancellationToken.None); } catch { /* 既に終わっている */ }
                throw;
            }
        }

        private const int InChunk = 500;

        /// <summary>指定の動画のうち、そのタグがもう付いているものの id。</summary>
        public async Task<HashSet<long>> GetVideoIdsWithLabelAsync(IReadOnlyCollection<long> videoIds, long labelId, CancellationToken ct = default)
        {
            var result = new HashSet<long>();
            await using var conn = await OpenAsync(ct);
            foreach (var chunk in videoIds.Chunk(InChunk))
            {
                await using var cmd = conn.CreateCommand();
                var names = chunk.Select((id, i) => { cmd.Parameters.AddWithValue("$i" + i, id); return "$i" + i; });
                cmd.CommandText = $"SELECT video_id FROM video_labels WHERE label_id = $l AND video_id IN ({string.Join(",", names)});";
                cmd.Parameters.AddWithValue("$l", labelId);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) result.Add(r.GetInt64(0));
            }
            return result;
        }

        /// <summary>指定の動画に付いているタグごとの本数（パレットの ✓／－ を出すため）。</summary>
        public async Task<Dictionary<long, int>> GetLabelCountsForIdsAsync(IReadOnlyCollection<long> videoIds, CancellationToken ct = default)
        {
            var result = new Dictionary<long, int>();
            await using var conn = await OpenAsync(ct);
            foreach (var chunk in videoIds.Chunk(InChunk))
            {
                await using var cmd = conn.CreateCommand();
                var names = chunk.Select((id, i) => { cmd.Parameters.AddWithValue("$i" + i, id); return "$i" + i; });
                cmd.CommandText = $"SELECT label_id, COUNT(1) FROM video_labels WHERE video_id IN ({string.Join(",", names)}) GROUP BY label_id;";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) result[r.GetInt64(0)] = result.GetValueOrDefault(r.GetInt64(0)) + r.GetInt32(1);
            }
            return result;
        }

        /// <summary>指定の動画の、今の ♥ と状態。存在する動画だけ返す。</summary>
        public async Task<Dictionary<long, (bool Favorite, WatchStatus Status)>> GetMarksAsync(IReadOnlyCollection<long> videoIds, CancellationToken ct = default)
        {
            var result = new Dictionary<long, (bool, WatchStatus)>();
            await using var conn = await OpenAsync(ct);
            foreach (var chunk in videoIds.Chunk(InChunk))
            {
                await using var cmd = conn.CreateCommand();
                var names = chunk.Select((id, i) => { cmd.Parameters.AddWithValue("$i" + i, id); return "$i" + i; });
                cmd.CommandText = $"SELECT id, is_favorite, watch_status FROM videos WHERE id IN ({string.Join(",", names)});";
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) result[r.GetInt64(0)] = (r.GetInt32(1) == 1, (WatchStatus)r.GetInt32(2));
            }
            return result;
        }
    }
}
