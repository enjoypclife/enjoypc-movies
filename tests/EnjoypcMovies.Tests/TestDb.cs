using EnjoypcMovies.Services;
using Microsoft.Data.Sqlite;

namespace EnjoypcMovies.Tests;

/// <summary>テスト用の、使い捨てのフォルダと DB。</summary>
public sealed class TestDb : IDisposable
{
    public string Dir { get; } = Path.Combine(Path.GetTempPath(), "enjoypc-movies-test-" + Guid.NewGuid().ToString("N"));
    public string DbPath => Path.Combine(Dir, "library.db");
    public string BackupDir => Path.Combine(Dir, "backups");
    public string ThumbDir => Path.Combine(Dir, "thumbs");

    public TestDb() { Directory.CreateDirectory(Dir); }

    public DatabaseService Service() => new DatabaseService(DbPath);

    /// <summary>新しい形（今の版）の DB を作って返す。</summary>
    public async Task<DatabaseService> CreateCurrentAsync()
    {
        var db = Service();
        await db.InitializeAsync(BackupDir);
        return db;
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = DbPath }.ToString());
        c.Open();
        return c;
    }

    public long Scalar(string sql, params (string, object)[] ps)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        foreach (var (n, v) in ps) cmd.Parameters.AddWithValue(n, v);
        var o = cmd.ExecuteScalar();
        return o == null || o == DBNull.Value ? -1 : Convert.ToInt64(o);
    }

    public string? Text(string sql)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        var o = cmd.ExecuteScalar();
        return o == null || o == DBNull.Value ? null : Convert.ToString(o);
    }

    public void Exec(string sql)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public List<string> Strings(string sql)
    {
        var list = new List<string>();
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>動画を 1 本、直接 SQL で入れる（合成の行。実ファイルは使わない）。</summary>
    public long AddVideo(string name, double duration = 600, int height = 1080, int status = 0, string? dir = null)
    {
        string path = Path.Combine(dir ?? @"C:\test-videos", name);
        Exec($"INSERT INTO videos (file_path, file_name, file_size, duration_sec, width, height, watch_status) VALUES ('{path.Replace("'", "''")}', '{name.Replace("'", "''")}', 1000, {duration.ToString(System.Globalization.CultureInfo.InvariantCulture)}, {height * 16 / 9}, {height}, {status});");
        return Scalar("SELECT id FROM videos WHERE file_name = $n;", ("$n", name));
    }

    /// <summary>版 2 の形の DB を作る（今のコードが版 2 で作っていた表そのまま）。</summary>
    public void CreateV2Schema()
    {
        Exec(@"
            CREATE TABLE videos (
                id INTEGER PRIMARY KEY AUTOINCREMENT, file_path TEXT NOT NULL UNIQUE, file_name TEXT NOT NULL,
                file_size INTEGER NOT NULL, file_hash TEXT, duration_sec REAL NOT NULL, width INTEGER, height INTEGER,
                video_codec TEXT, fps REAL, watch_status INTEGER DEFAULT 0, is_favorite INTEGER DEFAULT 0,
                rating INTEGER DEFAULT 0, play_count INTEGER DEFAULT 0, last_played_at DATETIME,
                resume_position_sec REAL NOT NULL DEFAULT 0, memo TEXT,
                created_at DATETIME DEFAULT CURRENT_TIMESTAMP, updated_at DATETIME DEFAULT CURRENT_TIMESTAMP);
            CREATE TABLE thumbnails (id INTEGER PRIMARY KEY AUTOINCREMENT, video_id INTEGER NOT NULL, seq_index INTEGER NOT NULL,
                timestamp_sec REAL NOT NULL, image_path TEXT NOT NULL, phash TEXT,
                FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE);
            CREATE TABLE labels (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL UNIQUE,
                color_hex TEXT DEFAULT '#4A90E2', parent_id INTEGER, sort_order INTEGER DEFAULT 0);
            CREATE TABLE video_labels (video_id INTEGER NOT NULL, label_id INTEGER NOT NULL, PRIMARY KEY (video_id, label_id),
                FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE,
                FOREIGN KEY (label_id) REFERENCES labels(id) ON DELETE CASCADE);
            CREATE TABLE virtual_folders (id INTEGER PRIMARY KEY AUTOINCREMENT, name TEXT NOT NULL, parent_id INTEGER NULL,
                sort_order INTEGER NOT NULL DEFAULT 0, created_at DATETIME DEFAULT CURRENT_TIMESTAMP,
                FOREIGN KEY (parent_id) REFERENCES virtual_folders(id) ON DELETE CASCADE);
            CREATE UNIQUE INDEX idx_virtual_folders_parent_name ON virtual_folders(COALESCE(parent_id, 0), name COLLATE NOCASE);
            CREATE TABLE video_virtual_folders (video_id INTEGER NOT NULL, folder_id INTEGER NOT NULL, PRIMARY KEY (video_id, folder_id),
                FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE,
                FOREIGN KEY (folder_id) REFERENCES virtual_folders(id) ON DELETE CASCADE);
            CREATE TABLE scene_strips (video_id INTEGER PRIMARY KEY, frame_count INTEGER NOT NULL, frame_width INTEGER NOT NULL DEFAULT 320,
                frame_height INTEGER NOT NULL DEFAULT 180, timestamps TEXT NOT NULL DEFAULT '', image_path TEXT NOT NULL, phash TEXT,
                created_at DATETIME DEFAULT CURRENT_TIMESTAMP, FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE);
            CREATE TABLE scene_strip_failures (video_id INTEGER PRIMARY KEY, frame_count INTEGER NOT NULL,
                failed_at DATETIME DEFAULT CURRENT_TIMESTAMP, FOREIGN KEY (video_id) REFERENCES videos(id) ON DELETE CASCADE);
            PRAGMA user_version = 2;");
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(Dir, true); } catch { /* 後で消える */ }
    }
}
