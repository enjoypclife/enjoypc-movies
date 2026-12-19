// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 enjoypclife
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.Sqlite;
using EnjoypcMovies.Models;

namespace EnjoypcMovies.Services
{
    public partial class DatabaseService
    {
        private readonly string _connectionString;

        public DatabaseService(string dbPath)
        {
            var dir = Path.GetDirectoryName(dbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);

            // 共有キャッシュ（Cache=Shared）は使わない。共有キャッシュでは表ごとの鍵になり、
            // 似た動画のハッシュの保存（大きなトランザクション）の間、一覧の読み込みが待たされる（table is locked）。
            // ふつうの接続なら WAL のおかげで、書いている間も読める。
            _connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = dbPath,
                ForeignKeys = true
            }.ToString();
        }

        /// <summary>今のDBの形の版。PRAGMA user_version に入れる。</summary>
        public const int CurrentSchemaVersion = 5;

        /// <summary>
        /// DBを作る・新しい形に移す。何度呼んでも同じ結果になる（IF NOT EXISTS と user_version で判定）。
        /// 版 2：場面の画像を「1本1枚の帯」で持つ scene_strips を足す。古い thumbnails の行と画像は
        /// その動画の帯ができたときに消す（ここでは消さない）。
        /// 版 3：タググループ・パレットの枠・スマートフォルダ・見た日時（watched_at）を足し、
        /// 仮想フォルダをタグに、評価 4〜5 をお気に入りに移す（MigrateToV3Async）。
        /// 版 4：一括削除した動画の場所（excluded_files）と、登録できなかった動画（scan_failures）を足す（MigrateToV4Async）。
        /// 版 5：サーチでタグを選んだ回数（label_search_uses）を足す（MigrateToV5Async）。
        /// </summary>
        public async Task InitializeAsync(string? preMigrationBackupDirectory = null)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            var pragmaCmd = conn.CreateCommand();
            pragmaCmd.CommandText = "PRAGMA journal_mode = WAL; PRAGMA synchronous = NORMAL; PRAGMA foreign_keys = ON;";
            await pragmaCmd.ExecuteNonQueryAsync();

            bool hadLibrary;
            long schemaVersion;
            await using (var probe = conn.CreateCommand())
            {
                probe.CommandText = "SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'videos';";
                hadLibrary = Convert.ToInt64(await probe.ExecuteScalarAsync()) > 0;
                probe.CommandText = "PRAGMA user_version;";
                schemaVersion = Convert.ToInt64(await probe.ExecuteScalarAsync());
            }

            // 古い形のライブラリを初めて移すときだけ、移す前の状態をバックアップに残す。
            // バックアップに失敗したら移行しない（呼び出し側にエラーを返す）。
            if (hadLibrary && schemaVersion < CurrentSchemaVersion && !string.IsNullOrWhiteSpace(preMigrationBackupDirectory))
            {
                string backupPath = Path.Combine(preMigrationBackupDirectory,
                    $"pre-migration-v{CurrentSchemaVersion}-{DateTime.Now:yyyyMMdd-HHmmss}.db");
                await CreateBackupAsync(backupPath);
            }

            var createTableSql = @"
                CREATE TABLE IF NOT EXISTS videos (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    file_path TEXT NOT NULL UNIQUE,
                    file_name TEXT NOT NULL,
                    file_size INTEGER NOT NULL,
                    file_hash TEXT,
                    duration_sec REAL NOT NULL,
                    width INTEGER,
                    height INTEGER,
                    video_codec TEXT,
                    fps REAL,
                    watch_status INTEGER DEFAULT 0,
                    is_favorite INTEGER DEFAULT 0,
                    rating INTEGER DEFAULT 0,
                    play_count INTEGER DEFAULT 0,
                    last_played_at DATETIME,
                    resume_position_sec REAL NOT NULL DEFAULT 0,
                    memo TEXT,
                    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                    updated_at DATETIME DEFAULT CURRENT_TIMESTAMP
                );

                CREATE TABLE IF NOT EXISTS thumbnails (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    video_id INTEGER NOT NULL,
                    seq_index INTEGER NOT NULL,
                    timestamp_sec REAL NOT NULL,
                    image_path TEXT NOT NULL,
                    phash TEXT,
                    FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE
                );

                CREATE TABLE IF NOT EXISTS labels (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    name TEXT NOT NULL UNIQUE,
                    color_hex TEXT DEFAULT '#4A90E2',
                    parent_id INTEGER,
                    sort_order INTEGER DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS video_labels (
                    video_id INTEGER NOT NULL,
                    label_id INTEGER NOT NULL,
                    PRIMARY KEY (video_id, label_id),
                    FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE,
                    FOREIGN KEY (label_id) REFERENCES labels(id) ON DELETE CASCADE
                );

                CREATE INDEX IF NOT EXISTS idx_videos_status ON videos(watch_status, is_favorite);
                CREATE INDEX IF NOT EXISTS idx_videos_name ON videos(file_name);
                CREATE INDEX IF NOT EXISTS idx_videos_created_at_id ON videos(created_at DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_videos_last_played_at ON videos(last_played_at DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_thumbnails_video_id ON thumbnails(video_id, seq_index);
                CREATE INDEX IF NOT EXISTS idx_video_labels_label_id ON video_labels(label_id);

                -- 一覧の並び順のキー（OrderKeys）と同じ式の索引。式が違うと索引が使えず、毎回全部を並べ直すことになる。
                -- 古い DB にも、ここで足す（IF NOT EXISTS。DB の版は変えない）。
                CREATE INDEX IF NOT EXISTS idx_videos_sort_created ON videos(COALESCE(created_at, '') DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_videos_sort_played ON videos(COALESCE(last_played_at, '') DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_videos_sort_playcount ON videos(play_count DESC, COALESCE(last_played_at, '') DESC, id DESC);
                CREATE INDEX IF NOT EXISTS idx_videos_sort_name ON videos(file_name COLLATE NOCASE, id DESC);

                -- 版 2：1本につき1枚の帯の画像（場面を横につないだ JPEG）。
                -- image_path は data/thumbnails からの相対パス。timestamps は秒を ';' でつないだ文字列。
                CREATE TABLE IF NOT EXISTS scene_strips (
                    video_id INTEGER PRIMARY KEY,
                    frame_count INTEGER NOT NULL,
                    frame_width INTEGER NOT NULL DEFAULT 320,
                    frame_height INTEGER NOT NULL DEFAULT 180,
                    timestamps TEXT NOT NULL DEFAULT '',
                    image_path TEXT NOT NULL,
                    phash TEXT,
                    created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                    FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE
                );
                CREATE INDEX IF NOT EXISTS idx_scene_strips_frame_count ON scene_strips(frame_count, video_id);

                -- 帯を作れなかった動画（壊れた動画など）。同じ枚数で何度も作り直さないための印。
                CREATE TABLE IF NOT EXISTS scene_strip_failures (
                    video_id INTEGER PRIMARY KEY,
                    frame_count INTEGER NOT NULL,
                    failed_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                    FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE
                );
            ";

            var cmd = conn.CreateCommand();
            cmd.CommandText = createTableSql;
            await cmd.ExecuteNonQueryAsync();

            // 既存ライブラリにも後方互換で再生位置列を追加する。
            await using var columnsCmd = conn.CreateCommand();
            columnsCmd.CommandText = "PRAGMA table_info(videos);";
            var hasResumePosition = false;
            await using (var columnsReader = await columnsCmd.ExecuteReaderAsync())
            {
                while (await columnsReader.ReadAsync())
                {
                    if (string.Equals(columnsReader.GetString(1), "resume_position_sec", StringComparison.OrdinalIgnoreCase))
                    {
                        hasResumePosition = true;
                        break;
                    }
                }
            }
            if (!hasResumePosition)
            {
                await using var alterCmd = conn.CreateCommand();
                alterCmd.CommandText = "ALTER TABLE videos ADD COLUMN resume_position_sec REAL NOT NULL DEFAULT 0;";
                await alterCmd.ExecuteNonQueryAsync();
            }

            // 版 3 への移し（1 つのトランザクション。失敗したら全部もどる）。
            if (schemaVersion < 3) await MigrateToV3Async(conn);
            // 版 4 への移し（表を 2 つ足すだけ。1 つのトランザクション）。
            if (schemaVersion < 4) await MigrateToV4Async(conn);
            // 版 5 への移し（表を 1 つ足すだけ。1 つのトランザクション）。
            if (schemaVersion < 5) await MigrateToV5Async(conn);
        }

        public async Task CreateBackupAsync(string destinationPath, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var destinationDirectory = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(destinationDirectory)) Directory.CreateDirectory(destinationDirectory);

            await using var source = new SqliteConnection(_connectionString);
            var destinationBuilder = new SqliteConnectionStringBuilder { DataSource = destinationPath };
            await using var destination = new SqliteConnection(destinationBuilder.ToString());
            await source.OpenAsync(cancellationToken).ConfigureAwait(false);
            await destination.OpenAsync(cancellationToken).ConfigureAwait(false);
            // SQLite's online backup API includes committed WAL content; do not copy library.db directly.
            // The caller runs this operation on the scan worker, not the WPF UI thread.
            source.BackupDatabase(destination);
            cancellationToken.ThrowIfCancellationRequested();
        }

        public async Task<List<ThumbnailRepairCandidate>> GetMissingThumbnailCandidatesAsync(
            string thumbnailRootDir, CancellationToken cancellationToken = default)
        {
            string root = Path.GetFullPath(thumbnailRootDir);
            var candidates = new List<ThumbnailRepairCandidate>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT t.id, t.video_id, v.file_path, v.duration_sec, t.timestamp_sec, t.image_path
                FROM thumbnails t
                INNER JOIN videos v ON v.id = t.video_id
                ORDER BY t.video_id, t.seq_index;
            ";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                cancellationToken.ThrowIfCancellationRequested();
                string stored = reader.IsDBNull(5) ? string.Empty : reader.GetString(5);
                if (string.IsNullOrWhiteSpace(stored) || Path.IsPathRooted(stored)) continue;
                string fullPath;
                try { fullPath = Path.GetFullPath(Path.Combine(root, stored)); }
                catch { continue; }
                string prefix = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) continue;
                if (File.Exists(fullPath)) continue;

                candidates.Add(new ThumbnailRepairCandidate
                {
                    ThumbnailId = reader.GetInt64(0),
                    VideoId = reader.GetInt64(1),
                    VideoPath = reader.GetString(2),
                    DurationSec = reader.GetDouble(3),
                    TimestampSec = reader.GetDouble(4),
                    ImagePath = stored
                });
            }
            return candidates;
        }

        public async Task<bool> VideoExistsAsync(string filePath)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();

            var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM videos WHERE file_path = $path;";
            cmd.Parameters.AddWithValue("$path", filePath);

            var count = Convert.ToInt64(await cmd.ExecuteScalarAsync());
            return count > 0;
        }

        /// <summary>動画1本と、その帯の画像（あれば）を1つのトランザクションで登録する。</summary>
        public async Task<long> InsertVideoWithSceneStripAsync(VideoItem video, string? stripRelativePath)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();

            try
            {
                var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = @"
                    INSERT INTO videos (file_path, file_name, file_size, file_hash, duration_sec, width, height, video_codec, fps)
                    VALUES ($path, $name, $size, $hash, $duration, $width, $height, $codec, $fps);
                    SELECT last_insert_rowid();
                ";
                cmd.Parameters.AddWithValue("$path", video.FilePath);
                cmd.Parameters.AddWithValue("$name", video.FileName);
                cmd.Parameters.AddWithValue("$size", video.FileSize);
                cmd.Parameters.AddWithValue("$hash", video.FileHash);
                cmd.Parameters.AddWithValue("$duration", video.DurationSec);
                cmd.Parameters.AddWithValue("$width", video.Width);
                cmd.Parameters.AddWithValue("$height", video.Height);
                cmd.Parameters.AddWithValue("$codec", video.VideoCodec);
                cmd.Parameters.AddWithValue("$fps", video.Fps);

                var videoId = Convert.ToInt64(await cmd.ExecuteScalarAsync());
                video.Id = videoId;

                // 前に登録できなかった記録があれば消す（今回は登録できた）。
                await using (var clearFailure = conn.CreateCommand())
                {
                    clearFailure.Transaction = (SqliteTransaction)tx;
                    clearFailure.CommandText = "DELETE FROM scan_failures WHERE file_path = $path;";
                    clearFailure.Parameters.AddWithValue("$path", video.FilePath);
                    await clearFailure.ExecuteNonQueryAsync();
                }

                if (video.SceneStrip != null && !string.IsNullOrWhiteSpace(stripRelativePath))
                {
                    await UpsertSceneStripAsync(conn, (SqliteTransaction)tx, videoId, video.SceneStrip, stripRelativePath);
                }
                else if (video.SceneStrip != null)
                {
                    throw new ArgumentException(L.T("帯の画像の相対パスがありません。"), nameof(stripRelativePath));
                }

                await tx.CommitAsync();
                return videoId;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        private static async Task UpsertSceneStripAsync(SqliteConnection conn, SqliteTransaction tx, long videoId, SceneStripInfo strip, string relativePath)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = @"
                INSERT INTO scene_strips (video_id, frame_count, frame_width, frame_height, timestamps, image_path, phash, created_at)
                VALUES ($vid, $n, $w, $h, $ts, $path, NULL, CURRENT_TIMESTAMP)
                ON CONFLICT(video_id) DO UPDATE SET
                    frame_count = excluded.frame_count,
                    frame_width = excluded.frame_width,
                    frame_height = excluded.frame_height,
                    timestamps = excluded.timestamps,
                    image_path = excluded.image_path,
                    phash = NULL,
                    created_at = CURRENT_TIMESTAMP;
                DELETE FROM scene_strip_failures WHERE video_id = $vid;";
            cmd.Parameters.AddWithValue("$vid", videoId);
            cmd.Parameters.AddWithValue("$n", strip.FrameCount);
            cmd.Parameters.AddWithValue("$w", strip.FrameWidth);
            cmd.Parameters.AddWithValue("$h", strip.FrameHeight);
            cmd.Parameters.AddWithValue("$ts", SceneStripInfo.FormatTimestamps(strip.Timestamps));
            cmd.Parameters.AddWithValue("$path", relativePath);
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// 一覧の絞り込み条件。一覧の読み込みと件数の数えで同じものを使う。
        /// Keyword は検索欄の文字そのもの（書き方は SearchQueryParser）。
        /// </summary>
        public sealed record VideoQuery(
            string? Keyword = null,
            WatchStatus? Status = null,
            bool FavoriteOnly = false,
            long? LabelId = null,
            string? FolderPath = null,
            bool RecentlyPlayedOnly = false,
            string SortMode = "DEFAULT",
            bool UnsortedOnly = false,
            bool? Watched = null,
            IReadOnlyCollection<long>? OnlyIds = null);

        // ラベルは EXISTS で絞る（JOIN + DISTINCT だと並べ替えに索引が使えず、数万本で遅くなる）。
        private static string BuildWhere(VideoQuery q, SqliteCommand cmd, out string withClause)
        {
            withClause = string.Empty;
            var sql = new System.Text.StringBuilder(" WHERE 1=1");
            bool includesTrash = false;
            if (!string.IsNullOrWhiteSpace(q.Keyword))
            {
                var parsed = SearchQueryParser.Parse(q.Keyword);
                var cond = SearchSqlBuilder.Build(parsed);
                if (cond.Sql.Length > 0)
                {
                    sql.Append(" AND (").Append(cond.Sql).Append(')');
                    foreach (var kv in cond.Parameters) cmd.Parameters.AddWithValue(kv.Key, kv.Value);
                }
                includesTrash = parsed.IncludesTrash;
            }
            if (q.Status.HasValue)
            {
                sql.Append(" AND v.watch_status = $status");
                cmd.Parameters.AddWithValue("$status", (int)q.Status.Value);
            }
            else if (!includesTrash)
            {
                sql.Append(" AND v.watch_status != 9");
            }
            if (q.Watched == true) sql.Append(" AND v.watched_at IS NOT NULL");
            else if (q.Watched == false) sql.Append(" AND v.watched_at IS NULL");
            if (q.UnsortedOnly)
                sql.Append(" AND v.watch_status != 9 AND NOT EXISTS (SELECT 1 FROM video_labels vlu WHERE vlu.video_id = v.id)");
            if (q.OnlyIds != null)
            {
                if (q.OnlyIds.Count == 0) sql.Append(" AND 0 = 1");
                else
                {
                    int k = 0;
                    var names = q.OnlyIds.Select(id => { string n = "$only" + k++; cmd.Parameters.AddWithValue(n, id); return n; });
                    sql.Append(" AND v.id IN (").Append(string.Join(",", names)).Append(')');
                }
            }
            if (q.FavoriteOnly) sql.Append(" AND v.is_favorite = 1");
            if (q.RecentlyPlayedOnly) sql.Append(" AND v.last_played_at IS NOT NULL");
            if (q.LabelId.HasValue)
            {
                sql.Append(" AND EXISTS (SELECT 1 FROM video_labels vl WHERE vl.video_id = v.id AND vl.label_id = $labelId)");
                cmd.Parameters.AddWithValue("$labelId", q.LabelId.Value);
            }
            if (!string.IsNullOrWhiteSpace(q.FolderPath))
            {
                // Windowsパスを大文字小文字を区別せず、選択フォルダ配下に限定する。
                string normalizedFolder = Path.GetFullPath(q.FolderPath)
                    .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                    + Path.DirectorySeparatorChar;
                sql.Append(" AND substr(v.file_path, 1, length($folderPrefix)) = $folderPrefix COLLATE NOCASE");
                cmd.Parameters.AddWithValue("$folderPrefix", normalizedFolder);
            }
            return sql.ToString();
        }

        /// <summary>
        /// 続きの読み始めの目印。最後に読んだ行の「並び順のキー」の値を持つ。
        /// OFFSET と違い、読んでいる間に動画が増えたり消えたりしても、ずれたり重なったりしない。
        /// </summary>
        public sealed class VideoCursor
        {
            public object?[] Values { get; }
            public VideoCursor(object?[] values) { Values = values; }
        }

        /// <summary>
        /// 並び順のキー（式、新しい順か）。最後は必ず一意の v.id にする。
        /// 式は InitializeAsync の idx_videos_sort_* の索引と同じにしておく（変えるときは両方を直す）。
        /// </summary>
        private static List<(string Expr, bool Desc)> OrderKeys(VideoQuery q) => q.SortMode switch
        {
            "PLAYCOUNT" => new() { ("v.play_count", true), ("COALESCE(v.last_played_at,'')", true), ("v.id", true) },
            "NAME" => new() { ("v.file_name COLLATE NOCASE", false), ("v.id", true) },
            "OLDEST" => new() { ("COALESCE(v.created_at,'')", false), ("v.id", false) },
            "RECENT" => new() { ("COALESCE(v.last_played_at,'')", true), ("v.id", true) },
            _ => q.RecentlyPlayedOnly
                ? new() { ("COALESCE(v.last_played_at,'')", true), ("v.id", true) }
                : new() { ("COALESCE(v.created_at,'')", true), ("v.id", true) }
        };

        /// <summary>
        /// 続きの読み始めの条件。「k1 &lt;= c1 AND (k1 &lt; c1 OR (k2 &lt;= c2 AND (k2 &lt; c2 OR …)))」の形にする
        /// （新しい順は &lt;、古い順は &gt;）。いちばん外の「k1 &lt;= c1」で、索引の途中から読み始められる
        /// （OR だけの形だと、索引を先頭から読み飛ばすことになる）。NULL は COALESCE で空文字にしてあるので比べられる。
        /// </summary>
        private static string CursorCondition(IReadOnlyList<(string Expr, bool Desc)> keys)
        {
            string Build(int i)
            {
                var (expr, desc) = keys[i];
                string op = desc ? "<" : ">";
                if (i == keys.Count - 1) return $"{expr} {op} $c{i}";
                return $"{expr} {op}= $c{i} AND ({expr} {op} $c{i} OR ({Build(i + 1)}))";
            }
            return Build(0);
        }

        /// <summary>
        /// 一覧の一部（cursor の次から limit 件）を読む。cursor が null なら先頭から。
        /// 帯の画像があればそれを、なければ旧形式のサムネイルを付ける。
        /// 返す Next は、次に続きを読むときの目印（もう無ければ null）。
        /// </summary>
        public async Task<(List<VideoItem> Items, VideoCursor? Next)> SearchVideosAsync(
            VideoQuery query,
            string thumbnailRootDir,
            int limit,
            VideoCursor? after,
            CancellationToken cancellationToken = default)
        {
            var results = new List<VideoItem>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken);

            var cmd = conn.CreateCommand();
            string where = BuildWhere(query, cmd, out string withClause);
            var keys = OrderKeys(query);
            if (after != null && after.Values.Length == keys.Count)
            {
                where += " AND (" + CursorCondition(keys) + ")";
                for (int i = 0; i < keys.Count; i++) cmd.Parameters.AddWithValue($"$c{i}", after.Values[i] ?? DBNull.Value);
            }
            string orderBy = string.Join(", ", keys.Select(k => k.Expr + (k.Desc ? " DESC" : " ASC")));
            string keySelect = string.Join(", ", keys.Select((k, i) => $"{k.Expr} AS k{i}"));
            cmd.CommandText = withClause + @"
                SELECT v.id, v.file_path, v.file_name, v.file_size, v.duration_sec,
                       v.width, v.height, v.video_codec, v.fps, v.watch_status,
                       v.is_favorite, v.watched_at, v.play_count, v.memo, COALESCE(v.resume_position_sec, 0), v.last_played_at,
                       s.frame_count, s.frame_width, s.frame_height, s.timestamps, s.image_path, v.created_at, v.file_hash, " + keySelect + @"
                FROM videos v
                LEFT JOIN scene_strips s ON s.video_id = v.id" + where +
                $" ORDER BY {orderBy} LIMIT $limit;";
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
            object?[]? lastKeys = null;

            var videoMap = new Dictionary<long, VideoItem>();
            var withoutStrip = new List<long>();
            await using (var reader = await cmd.ExecuteReaderAsync(cancellationToken))
            {
                while (await reader.ReadAsync(cancellationToken))
                {
                    var v = new VideoItem
                    {
                        Id = reader.GetInt64(0),
                        FilePath = reader.GetString(1),
                        FileName = reader.GetString(2),
                        FileSize = reader.GetInt64(3),
                        DurationSec = reader.GetDouble(4),
                        Width = reader.IsDBNull(5) ? 0 : reader.GetInt32(5),
                        Height = reader.IsDBNull(6) ? 0 : reader.GetInt32(6),
                        VideoCodec = reader.IsDBNull(7) ? "" : reader.GetString(7),
                        Fps = reader.IsDBNull(8) ? 0 : reader.GetDouble(8),
                        Status = (WatchStatus)reader.GetInt32(9),
                        IsFavorite = reader.GetInt32(10) == 1,
                        WatchedAt = reader.IsDBNull(11) ? null : ParseUtc(reader.GetString(11)),
                        PlayCount = reader.GetInt32(12),
                        Memo = reader.IsDBNull(13) ? "" : reader.GetString(13),
                        ResumePositionSec = reader.IsDBNull(14) ? 0 : Math.Max(0, reader.GetDouble(14)),
                        LastPlayedAt = reader.IsDBNull(15) ? null : ParseUtc(reader.GetString(15)),
                        CreatedAt = reader.IsDBNull(21) ? null : ParseUtc(reader.GetString(21)),
                        FileHash = reader.IsDBNull(22) ? "" : reader.GetString(22)
                    };
                    if (!reader.IsDBNull(16) && !reader.IsDBNull(20))
                    {
                        string rel = reader.GetString(20);
                        string? full = ResolveInsideRoot(thumbnailRootDir, rel);
                        if (full != null)
                        {
                            v.SceneStrip = new SceneStripInfo
                            {
                                FrameCount = reader.GetInt32(16),
                                FrameWidth = reader.GetInt32(17),
                                FrameHeight = reader.GetInt32(18),
                                Timestamps = SceneStripInfo.ParseTimestamps(reader.IsDBNull(19) ? null : reader.GetString(19)),
                                ImagePath = full
                            };
                        }
                    }
                    if (v.SceneStrip == null) withoutStrip.Add(v.Id);
                    results.Add(v);
                    videoMap[v.Id] = v;
                    lastKeys = new object?[keys.Count];
                    for (int i = 0; i < keys.Count; i++) lastKeys[i] = reader.IsDBNull(23 + i) ? null : reader.GetValue(23 + i);
                }
            }

            if (videoMap.Count == 0) return (results, null);

            // 帯の画像がまだない動画だけ、旧形式のサムネイルを読む（移行中の表示用）。
            if (withoutStrip.Count > 0)
            {
                var thumbCmd = conn.CreateCommand();
                var ids = withoutStrip.Select((id, index) =>
                {
                    string parameterName = "$videoId" + index;
                    thumbCmd.Parameters.AddWithValue(parameterName, id);
                    return parameterName;
                }).ToArray();
                thumbCmd.CommandText = $@"SELECT id, video_id, seq_index, timestamp_sec, image_path
                                          FROM thumbnails
                                          WHERE video_id IN ({string.Join(",", ids)})
                                          ORDER BY video_id, seq_index;";
                await using var tReader = await thumbCmd.ExecuteReaderAsync(cancellationToken);
                while (await tReader.ReadAsync(cancellationToken))
                {
                    long vid = tReader.GetInt64(1);
                    if (!videoMap.TryGetValue(vid, out var video)) continue;
                    string? full = ResolveInsideRoot(thumbnailRootDir, tReader.GetString(4));
                    if (full == null) continue;
                    video.Thumbnails.Add(new ThumbnailItem
                    {
                        Id = tReader.GetInt64(0),
                        VideoId = vid,
                        SeqIndex = tReader.GetInt32(2),
                        TimestampSec = tReader.GetDouble(3),
                        ImagePath = full
                    });
                }
            }

            var labelCmd = conn.CreateCommand();
            var labelVideoIdParameters = videoMap.Keys.Select((id, index) =>
            {
                string parameterName = "$labelVideoId" + index;
                labelCmd.Parameters.AddWithValue(parameterName, id);
                return parameterName;
            }).ToArray();
            labelCmd.CommandText = $@"
                SELECT vl.video_id, l.id, l.name, COALESCE(g.color_hex, '#8A8F98'), l.group_id, l.palette_slot
                FROM video_labels vl
                INNER JOIN labels l ON vl.label_id = l.id
                LEFT JOIN tag_groups g ON g.id = l.group_id
                WHERE vl.video_id IN ({string.Join(",", labelVideoIdParameters)});
            ";
            await using (var lReader = await labelCmd.ExecuteReaderAsync(cancellationToken))
            {
                while (await lReader.ReadAsync(cancellationToken))
                {
                    long vid = lReader.GetInt64(0);
                    if (videoMap.TryGetValue(vid, out var video))
                    {
                        video.Labels.Add(new LabelItem
                        {
                            Id = lReader.GetInt64(1),
                            Name = lReader.GetString(2),
                            ColorHex = lReader.GetString(3),
                            GroupId = lReader.IsDBNull(4) ? null : lReader.GetInt64(4),
                            PaletteSlot = lReader.IsDBNull(5) ? null : lReader.GetInt32(5)
                        });
                    }
                }
            }

            return (results, lastKeys == null ? null : new VideoCursor(lastKeys));
        }

        /// <summary>登録している動画のファイルの場所を全部（1.1.0 より前の設定から「登録したフォルダー」を作るときだけ使う）。</summary>
        public async Task<List<string>> GetAllVideoPathsAsync(CancellationToken cancellationToken = default)
        {
            var list = new List<string>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT file_path FROM videos";
            await using var reader = await cmd.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken)) list.Add(reader.GetString(0));
            return list;
        }

        public async Task<long> CountVideosAsync(VideoQuery query, CancellationToken cancellationToken = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(cancellationToken);
            await using var cmd = conn.CreateCommand();
            string where = BuildWhere(query, cmd, out string withClause);
            cmd.CommandText = withClause + "SELECT COUNT(1) FROM videos v" + where + ";";
            var result = await cmd.ExecuteScalarAsync(cancellationToken);
            return Convert.ToInt64(result ?? 0);
        }

        private static DateTime ParseUtc(string text)
            => DateTime.SpecifyKind(DateTime.Parse(text, System.Globalization.CultureInfo.InvariantCulture), DateTimeKind.Utc);

        /// <summary>DB に入っている相対パスを、サムネイル置き場の中に限ってフルパスにする。外を指すものは null。</summary>
        public static string? ResolveInsideRoot(string rootDir, string? storedRelativePath)
        {
            if (string.IsNullOrWhiteSpace(rootDir) || string.IsNullOrWhiteSpace(storedRelativePath) || Path.IsPathRooted(storedRelativePath))
                return null;
            try
            {
                string root = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                string full = Path.GetFullPath(Path.Combine(root, storedRelativePath));
                return full.StartsWith(root, StringComparison.OrdinalIgnoreCase) ? full : null;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException)
            {
                return null;
            }
        }

        public async Task AssignLabelToVideosAsync(IEnumerable<long> videoIds, long labelId)
        {
            var ids = videoIds.Where(id => id > 0).Distinct().ToArray();
            if (ids.Length == 0) return;
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = (SqliteTransaction)tx;
                cmd.CommandText = "INSERT OR IGNORE INTO video_labels(video_id, label_id) SELECT id, $label FROM videos WHERE id = $video;";
                var videoParameter = cmd.Parameters.Add("$video", SqliteType.Integer);
                cmd.Parameters.AddWithValue("$label", labelId);
                foreach (long id in ids)
                {
                    videoParameter.Value = id;
                    await cmd.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public async Task<(long Total, long Unwatched, long Watched, long Planned, long Favorites, long Played, long PlayCount)> GetLibraryStatisticsAsync()
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT
                    SUM(CASE WHEN watch_status != 9 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status != 9 AND watched_at IS NULL THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status != 9 AND watched_at IS NOT NULL THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status = 2 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status != 9 AND is_favorite = 1 THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status != 9 AND last_played_at IS NOT NULL THEN 1 ELSE 0 END),
                    SUM(CASE WHEN watch_status != 9 THEN play_count ELSE 0 END)
                FROM videos;";
            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return (0, 0, 0, 0, 0, 0, 0);
            long Value(int index) => reader.IsDBNull(index) ? 0 : reader.GetInt64(index);
            return (Value(0), Value(1), Value(2), Value(3), Value(4), Value(5), Value(6));
        }

        public async Task RecordPlaybackStartedAsync(string filePath, double initialPositionSec = 0)
        {
            if (string.IsNullOrWhiteSpace(filePath)) return;
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"UPDATE videos
                                SET play_count = play_count + 1,
                                    last_played_at = CURRENT_TIMESTAMP,
                                    resume_position_sec = $position,
                                    updated_at = CURRENT_TIMESTAMP
                                WHERE file_path = $path;";
            cmd.Parameters.AddWithValue("$position", double.IsFinite(initialPositionSec) ? Math.Max(0, initialPositionSec) : 0);
            cmd.Parameters.AddWithValue("$path", Path.GetFullPath(filePath));
            await ExecuteByPathAsync(cmd);
        }

        /// <summary>この割合（長さに対する再生位置）まで見たら「見た」にする。</summary>
        public const double WatchedRatio = 0.9;

        public async Task SavePlaybackPositionAsync(string filePath, double positionSec, double durationSec)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !double.IsFinite(positionSec) || positionSec < 0) return;
            if (!double.IsFinite(durationSec) || durationSec < 0) durationSec = 0;

            // 終了間際まで視聴した場合は次回の再生位置を先頭に戻す。
            double savedPosition = durationSec > 0 && (positionSec >= durationSec - 30 || positionSec / durationSec >= 0.95)
                ? 0 : positionSec;
            if (savedPosition > 0 && savedPosition < 5) savedPosition = 0;

            // 終わりまで、または長さの 90% まで見たら「見た」を付ける（「あとで」は外れる）。
            bool watched = durationSec > 0 && positionSec / durationSec >= WatchedRatio;

            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = watched
                ? @"UPDATE videos
                    SET resume_position_sec = $position,
                        watched_at = COALESCE(watched_at, CURRENT_TIMESTAMP),
                        watch_status = CASE WHEN watch_status = 2 THEN 0 ELSE watch_status END,
                        updated_at = CURRENT_TIMESTAMP
                    WHERE file_path = $path;"
                : @"UPDATE videos
                    SET resume_position_sec = $position,
                        updated_at = CURRENT_TIMESTAMP
                    WHERE file_path = $path;";
            cmd.Parameters.AddWithValue("$position", savedPosition);
            cmd.Parameters.AddWithValue("$path", Path.GetFullPath(filePath));
            await ExecuteByPathAsync(cmd);
        }

        /// <summary>
        /// 「WHERE file_path = $path」で終わる UPDATE を流す。まず同じ文字のパスで探し（索引が使えて速い）、
        /// 1行も当たらなかったときだけ、大文字・小文字を区別せずにもう一度探す（索引が使えず全部の行を読む）。
        /// 再生位置は5秒ごとに書くので、ふだんは速いほうで済ませる。
        /// </summary>
        private static async Task ExecuteByPathAsync(SqliteCommand cmd)
        {
            if (await cmd.ExecuteNonQueryAsync() > 0) return;
            cmd.CommandText = cmd.CommandText.TrimEnd().TrimEnd(';') + " COLLATE NOCASE;";
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task UpdateStatusAsync(long videoId, WatchStatus status)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE videos SET watch_status = $st, updated_at = CURRENT_TIMESTAMP WHERE id = $id;";
            cmd.Parameters.AddWithValue("$st", (int)status);
            cmd.Parameters.AddWithValue("$id", videoId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task ToggleFavoriteAsync(long videoId, bool isFavorite)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE videos SET is_favorite = $fav, updated_at = CURRENT_TIMESTAMP WHERE id = $id;";
            cmd.Parameters.AddWithValue("$fav", isFavorite ? 1 : 0);
            cmd.Parameters.AddWithValue("$id", videoId);
            await cmd.ExecuteNonQueryAsync();
        }

        /// <summary>
        /// 名前でタグを探し、なければ作る（大文字小文字は区別して同じ名前）。
        /// 新しいタグは groupId のグループに入り、そのグループの空いているいちばん若い枠（1〜9）に自動で入る。
        /// colorHex は使わない（色はグループ）。古い呼び出しとの互換のために残してある。
        /// </summary>
        public async Task<LabelItem> CreateOrGetLabelAsync(string name, string colorHex = "#3B82F6", long? groupId = null)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) throw new ArgumentException(L.T("タグの名前を入力してください。"), nameof(name));
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                long? existing = await ScalarLongAsync(conn, tx, "SELECT id FROM labels WHERE name = $n;", ("$n", name));
                if (existing == null)
                {
                    int? slot = await FindFreeSlotAsync(conn, tx, groupId);
                    await using var ins = conn.CreateCommand();
                    ins.Transaction = tx;
                    ins.CommandText = @"INSERT INTO labels (name, color_hex, group_id, palette_slot, sort_order)
                                        VALUES ($n, $c, $g, $s, COALESCE((SELECT MAX(sort_order) + 1 FROM labels), 0));";
                    ins.Parameters.AddWithValue("$n", name);
                    ins.Parameters.AddWithValue("$c", colorHex);
                    ins.Parameters.AddWithValue("$g", (object?)groupId ?? DBNull.Value);
                    ins.Parameters.AddWithValue("$s", (object?)slot ?? DBNull.Value);
                    await ins.ExecuteNonQueryAsync();
                }
                var item = await ReadLabelAsync(conn, tx, "WHERE l.name = $n", ("$n", name));
                await tx.CommitAsync();
                return item ?? throw new InvalidOperationException(L.T("タグを作れませんでした。"));
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        public async Task AssignLabelToVideoAsync(long videoId, long labelId)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT OR IGNORE INTO video_labels (video_id, label_id) VALUES ($vid, $lid);";
            cmd.Parameters.AddWithValue("$vid", videoId);
            cmd.Parameters.AddWithValue("$lid", labelId);
            await cmd.ExecuteNonQueryAsync();
        }

        public async Task<List<LabelItem>> GetAllLabelsAsync()
        {
            var rows = await GetLabelsWithCountsAsync();
            return rows.Select(r => r.Label).ToList();
        }

        // ===== 帯の画像（scene_strips）を作る係が使う =====

        /// <summary>
        /// 場面の画像を作れなかった動画をやり直す決まり：
        /// ・作れなかった日から 7 日たったら、次の起動（または枚数の変更）のときに自動でもう一度試す。
        /// ・待たずにやり直したいときは、仕分けの左の「作れなかった動画をやり直す」で印を消す。
        /// ・動画のファイルが見つからないだけのとき（ドライブが外れているなど）は印を付けず、次の起動でまた試す。
        /// </summary>
        public const int SceneStripRetryDays = 7;

        /// <summary>作れなかった印（scene_strip_failures）の数。</summary>
        public async Task<long> CountSceneStripFailuresAsync(CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT COUNT(1) FROM scene_strip_failures;";
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0);
        }

        /// <summary>作れなかった印をすべて消す（次の作り直しでもう一度試される）。消した数を返す。</summary>
        public async Task<int> ClearSceneStripFailuresAsync(CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM scene_strip_failures;";
            return await cmd.ExecuteNonQueryAsync(ct);
        }

        public sealed record SceneStripWorkItem(long VideoId, string FilePath, double DurationSec, string FileHash);

        /// <summary>
        /// 指定の枚数の帯がまだない動画を、id の小さい順に読む（afterId より後）。
        /// 同じ枚数で作れなかった動画（scene_strip_failures）は除く。ゴミ箱の動画も対象（一覧に戻すことがあるため）。
        /// </summary>
        public async Task<List<SceneStripWorkItem>> GetSceneStripWorkAsync(int frameCount, long afterId, int limit, CancellationToken ct = default)
        {
            var list = new List<SceneStripWorkItem>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT v.id, v.file_path, v.duration_sec, COALESCE(v.file_hash, '')
                FROM videos v
                WHERE v.id > $after
                  AND NOT EXISTS (SELECT 1 FROM scene_strips s WHERE s.video_id = v.id AND s.frame_count = $n)
                  AND NOT EXISTS (SELECT 1 FROM scene_strip_failures f WHERE f.video_id = v.id AND f.frame_count = $n AND f.failed_at > datetime('now', '-' || $retryDays || ' days'))
                ORDER BY v.id
                LIMIT $limit;";
            cmd.Parameters.AddWithValue("$after", afterId);
            cmd.Parameters.AddWithValue("$retryDays", SceneStripRetryDays);
            cmd.Parameters.AddWithValue("$n", frameCount);
            cmd.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 1000));
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
                list.Add(new SceneStripWorkItem(reader.GetInt64(0), reader.GetString(1), reader.GetDouble(2), reader.GetString(3)));
            return list;
        }

        public async Task<long> CountSceneStripWorkAsync(int frameCount, CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT COUNT(1) FROM videos v
                WHERE NOT EXISTS (SELECT 1 FROM scene_strips s WHERE s.video_id = v.id AND s.frame_count = $n)
                  AND NOT EXISTS (SELECT 1 FROM scene_strip_failures f WHERE f.video_id = v.id AND f.frame_count = $n AND f.failed_at > datetime('now', '-' || $retryDays || ' days'));";
            cmd.Parameters.AddWithValue("$retryDays", SceneStripRetryDays);
            cmd.Parameters.AddWithValue("$n", frameCount);
            return Convert.ToInt64(await cmd.ExecuteScalarAsync(ct) ?? 0);
        }

        /// <summary>
        /// 新しい帯を保存し、同じトランザクションで、その動画の古いサムネイルの行を消す。
        /// 消してよくなった古い画像の相対パス（旧サムネイルと、枚数の違う古い帯）を返す。
        /// ファイルの削除は呼び出し側がコミットのあとに行う（DB が先、ファイルが後）。
        /// </summary>
        public async Task<List<string>> SaveSceneStripAsync(long videoId, SceneStripInfo strip, string relativePath, CancellationToken ct = default)
        {
            var oldPaths = new List<string>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync(ct);
            try
            {
                await using (var exists = conn.CreateCommand())
                {
                    exists.Transaction = tx;
                    exists.CommandText = "SELECT COUNT(1) FROM videos WHERE id = $id;";
                    exists.Parameters.AddWithValue("$id", videoId);
                    if (Convert.ToInt64(await exists.ExecuteScalarAsync(ct)) == 0)
                    {
                        // 作っている間に動画の登録が消えた。新しい画像のほうを捨ててもらう。
                        await tx.RollbackAsync(ct);
                        oldPaths.Add(relativePath);
                        return oldPaths;
                    }
                }

                await using (var select = conn.CreateCommand())
                {
                    select.Transaction = tx;
                    select.CommandText = @"
                        SELECT image_path FROM scene_strips WHERE video_id = $id
                        UNION ALL
                        SELECT image_path FROM thumbnails WHERE video_id = $id;";
                    select.Parameters.AddWithValue("$id", videoId);
                    await using var reader = await select.ExecuteReaderAsync(ct);
                    while (await reader.ReadAsync(ct))
                    {
                        if (reader.IsDBNull(0)) continue;
                        string p = reader.GetString(0);
                        if (!string.Equals(p, relativePath, StringComparison.OrdinalIgnoreCase)) oldPaths.Add(p);
                    }
                }

                await UpsertSceneStripAsync(conn, tx, videoId, strip, relativePath);

                await using (var delete = conn.CreateCommand())
                {
                    delete.Transaction = tx;
                    delete.CommandText = "DELETE FROM thumbnails WHERE video_id = $id;";
                    delete.Parameters.AddWithValue("$id", videoId);
                    await delete.ExecuteNonQueryAsync(ct);
                }

                await tx.CommitAsync(ct);
                return oldPaths;
            }
            catch
            {
                try { await tx.RollbackAsync(CancellationToken.None); } catch { /* 既に終わっている */ }
                throw;
            }
        }

        public async Task MarkSceneStripFailedAsync(long videoId, int frameCount, CancellationToken ct = default)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                INSERT INTO scene_strip_failures (video_id, frame_count, failed_at)
                SELECT id, $n, CURRENT_TIMESTAMP FROM videos WHERE id = $id
                ON CONFLICT(video_id) DO UPDATE SET frame_count = excluded.frame_count, failed_at = CURRENT_TIMESTAMP;";
            cmd.Parameters.AddWithValue("$id", videoId);
            cmd.Parameters.AddWithValue("$n", frameCount);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        /// <summary>帯の行はあるのに画像ファイルがない動画（作り直しの対象）。</summary>
        public async Task<List<SceneStripWorkItem>> GetSceneStripsWithMissingFilesAsync(string thumbnailRootDir, CancellationToken ct = default)
        {
            var list = new List<SceneStripWorkItem>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"
                SELECT v.id, v.file_path, v.duration_sec, COALESCE(v.file_hash, ''), s.image_path
                FROM scene_strips s INNER JOIN videos v ON v.id = s.video_id
                ORDER BY v.id;";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                string? full = ResolveInsideRoot(thumbnailRootDir, reader.GetString(4));
                if (full != null && File.Exists(full)) continue;
                list.Add(new SceneStripWorkItem(reader.GetInt64(0), reader.GetString(1), reader.GetDouble(2), reader.GetString(3)));
            }
            return list;
        }

        // ===== 段階3b：複数の動画へのまとめ操作と、タグの整理 =====
        // どれも DB の中の分類情報だけを書き換える。元の動画ファイルには触れない。

        private async Task RunForIdsAsync(IEnumerable<long> videoIds, string sql, Action<SqliteCommand> bind)
        {
            var ids = videoIds.Where(id => id > 0).Distinct().ToArray();
            if (ids.Length == 0) return;
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                await using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = sql;
                var idParam = cmd.Parameters.Add("$id", SqliteType.Integer);
                bind(cmd);
                foreach (long id in ids)
                {
                    idParam.Value = id;
                    await cmd.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }

        public Task SetStatusForVideosAsync(IEnumerable<long> videoIds, WatchStatus status)
            => RunForIdsAsync(videoIds, "UPDATE videos SET watch_status = $st, updated_at = CURRENT_TIMESTAMP WHERE id = $id;",
                c => c.Parameters.AddWithValue("$st", (int)status));

        public Task SetFavoriteForVideosAsync(IEnumerable<long> videoIds, bool favorite)
            => RunForIdsAsync(videoIds, "UPDATE videos SET is_favorite = $fav, updated_at = CURRENT_TIMESTAMP WHERE id = $id;",
                c => c.Parameters.AddWithValue("$fav", favorite ? 1 : 0));

        public async Task SetMemoAsync(long videoId, string memo)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE videos SET memo = $m, updated_at = CURRENT_TIMESTAMP WHERE id = $id;";
            cmd.Parameters.AddWithValue("$m", memo);
            cmd.Parameters.AddWithValue("$id", videoId);
            await cmd.ExecuteNonQueryAsync();
        }

        public Task RemoveLabelFromVideosAsync(IEnumerable<long> videoIds, long labelId)
            => RunForIdsAsync(videoIds, "DELETE FROM video_labels WHERE video_id = $id AND label_id = $label;",
                c => c.Parameters.AddWithValue("$label", labelId));

        private const string LabelSelect = @"SELECT l.id, l.name, COALESCE(g.color_hex, '#8A8F98'), l.group_id, l.palette_slot
                                             FROM labels l LEFT JOIN tag_groups g ON g.id = l.group_id ";

        private static LabelItem ReadLabelRow(SqliteDataReader r) => new LabelItem
        {
            Id = r.GetInt64(0),
            Name = r.GetString(1),
            ColorHex = r.GetString(2),
            GroupId = r.IsDBNull(3) ? null : r.GetInt64(3),
            PaletteSlot = r.IsDBNull(4) ? null : r.GetInt32(4)
        };

        private static async Task<LabelItem?> ReadLabelAsync(SqliteConnection conn, SqliteTransaction? tx, string where, (string, object) p)
        {
            await using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText = LabelSelect + where + ";";
            cmd.Parameters.AddWithValue(p.Item1, p.Item2);
            await using var r = await cmd.ExecuteReaderAsync();
            return await r.ReadAsync() ? ReadLabelRow(r) : null;
        }

        /// <summary>タグの一覧（使っている動画の数つき。数には「いらない」の動画を入れない）。</summary>
        public async Task<List<(LabelItem Label, int VideoCount)>> GetLabelsWithCountsAsync()
        {
            var list = new List<(LabelItem, int)>();
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = @"SELECT l.id, l.name, COALESCE(g.color_hex, '#8A8F98'), l.group_id, l.palette_slot,
                                       COUNT(v.id)
                                FROM labels l
                                LEFT JOIN tag_groups g ON g.id = l.group_id
                                LEFT JOIN video_labels vl ON vl.label_id = l.id
                                LEFT JOIN videos v ON v.id = vl.video_id AND v.watch_status != 9
                                GROUP BY l.id ORDER BY l.sort_order, l.name;";
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync()) list.Add((ReadLabelRow(r), r.GetInt32(5)));
            return list;
        }

        public async Task RenameLabelAsync(long labelId, string newName)
        {
            newName = (newName ?? "").Trim();
            if (newName.Length == 0) throw new InvalidOperationException(L.T("タグの名前を入力してください。"));
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE labels SET name = $n WHERE id = $id;";
            cmd.Parameters.AddWithValue("$n", newName);
            cmd.Parameters.AddWithValue("$id", labelId);
            try { await cmd.ExecuteNonQueryAsync(); }
            catch (SqliteException ex) when (ex.SqliteErrorCode == 19)
            {
                throw new InvalidOperationException(L.F("「{0}」という名前のタグはもうあります。まとめたいときは「まとめる」を使ってください。", newName));
            }
        }

        /// <summary>タグ source を target にまとめる（source が付いていた動画に target を付け、source を消す）。</summary>
        public async Task MergeLabelsAsync(long sourceId, long targetId)
        {
            if (sourceId == targetId) return;
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var tx = (SqliteTransaction)await conn.BeginTransactionAsync();
            try
            {
                await using (var c1 = conn.CreateCommand())
                {
                    c1.Transaction = tx;
                    c1.CommandText = "INSERT OR IGNORE INTO video_labels(video_id, label_id) SELECT video_id, $t FROM video_labels WHERE label_id = $s;";
                    c1.Parameters.AddWithValue("$t", targetId);
                    c1.Parameters.AddWithValue("$s", sourceId);
                    await c1.ExecuteNonQueryAsync();
                }
                // サーチで選んだ回数は、まとめた先に足す（「よく使う」の並びが急に変わらないように）。
                await using (var cu = conn.CreateCommand())
                {
                    cu.Transaction = tx;
                    cu.CommandText = @"INSERT INTO label_search_uses (label_id, use_count, last_used_at)
                                       SELECT $t, use_count, last_used_at FROM label_search_uses WHERE label_id = $s
                                       ON CONFLICT(label_id) DO UPDATE SET use_count = use_count + excluded.use_count,
                                           last_used_at = MAX(COALESCE(last_used_at, ''), COALESCE(excluded.last_used_at, ''));";
                    cu.Parameters.AddWithValue("$t", targetId);
                    cu.Parameters.AddWithValue("$s", sourceId);
                    await cu.ExecuteNonQueryAsync();
                }
                await using (var c2 = conn.CreateCommand())
                {
                    c2.Transaction = tx;
                    c2.CommandText = "DELETE FROM labels WHERE id = $s;"; // video_labels・label_search_uses は ON DELETE CASCADE
                    c2.Parameters.AddWithValue("$s", sourceId);
                    await c2.ExecuteNonQueryAsync();
                }
                await tx.CommitAsync();
            }
            catch { await tx.RollbackAsync(); throw; }
        }

        /// <summary>タグを消す（動画から外れるだけ。動画は消えない）。</summary>
        public async Task DeleteLabelAsync(long labelId)
        {
            await using var conn = new SqliteConnection(_connectionString);
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM labels WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", labelId);
            await cmd.ExecuteNonQueryAsync();
        }
    }
}
