using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class MigrationTests
{
    private static TestDb SeedV2()
    {
        var t = new TestDb();
        t.CreateV2Schema();
        // 既にあるタグ「旅行」「猫」
        t.Exec("INSERT INTO labels (name, sort_order) VALUES ('旅行', 0), ('猫', 1);");
        // 仮想フォルダ：アニメ ＞ 2024、旅行（タグと同じ名前）
        t.Exec("INSERT INTO virtual_folders (id, name, parent_id, sort_order) VALUES (1, 'アニメ', NULL, 0), (2, '2024', 1, 0), (3, '旅行', NULL, 1);");
        long v1 = t.AddVideo("a.mp4"), v2 = t.AddVideo("b.mp4"), v3 = t.AddVideo("c.mp4"), v4 = t.AddVideo("d.mp4"), v5 = t.AddVideo("e.mp4");
        t.Exec($"INSERT INTO video_virtual_folders VALUES ({v1}, 1), ({v1}, 2), ({v2}, 2), ({v3}, 3);");
        t.Exec($"UPDATE videos SET rating = 5 WHERE id = {v1}; UPDATE videos SET rating = 4 WHERE id = {v2}; UPDATE videos SET rating = 3 WHERE id = {v3};");
        t.Exec($"UPDATE videos SET watch_status = 1, last_played_at = '2026-01-02 03:04:05' WHERE id = {v3};");
        t.Exec($"UPDATE videos SET watch_status = 1, last_played_at = NULL, updated_at = '2026-02-03 04:05:06' WHERE id = {v4};");
        t.Exec($"UPDATE videos SET watch_status = 2 WHERE id = {v5};");
        t.Exec($"INSERT INTO video_labels VALUES ({v1}, 1);");
        return t;
    }

    [Fact]
    public async Task V2_は_今の版に移り_仮想フォルダはタグになる()
    {
        using var t = SeedV2();
        await t.Service().InitializeAsync(t.BackupDir);

        Assert.Equal(DatabaseService.CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
        // 表の移し
        Assert.Equal(-1, t.Scalar("SELECT 1 FROM sqlite_master WHERE name IN ('virtual_folders','video_virtual_folders');"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM tag_groups WHERE name = '旧フォルダ';"));
        Assert.Equal("#8A8F98", t.Text("SELECT color_hex FROM tag_groups WHERE name = '旧フォルダ';"));
        // タグの名前：親／子、重なったら（フォルダ）
        var names = t.Strings("SELECT l.name FROM labels l JOIN tag_groups g ON g.id = l.group_id WHERE g.name = '旧フォルダ' ORDER BY l.sort_order;");
        Assert.Equal(new[] { "アニメ", "アニメ／2024", "旅行（フォルダ）" }, names);
        // 元のタグはグループなしのまま
        Assert.Equal(2, t.Scalar("SELECT COUNT(1) FROM labels WHERE group_id IS NULL;"));
        // 動画とタグの組
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM video_labels vl JOIN labels l ON l.id = vl.label_id WHERE l.name = 'アニメ';"));
        Assert.Equal(2, t.Scalar("SELECT COUNT(1) FROM video_labels vl JOIN labels l ON l.id = vl.label_id WHERE l.name = 'アニメ／2024';"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM video_labels vl JOIN labels l ON l.id = vl.label_id WHERE l.name = '旅行（フォルダ）';"));
        // 元からあったタグの付き方は変わらない
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM video_labels vl JOIN labels l ON l.id = vl.label_id WHERE l.name = '旅行';"));
        // 評価 4〜5 → お気に入り
        Assert.Equal(2, t.Scalar("SELECT COUNT(1) FROM videos WHERE is_favorite = 1;"));
        Assert.Equal(0, t.Scalar("SELECT is_favorite FROM videos WHERE file_name = 'c.mp4';"));
        // rating の列は残り、値も変えない
        Assert.Equal(5, t.Scalar("SELECT rating FROM videos WHERE file_name = 'a.mp4';"));
        // 見た → watched_at
        Assert.Equal("2026-01-02 03:04:05", t.Text("SELECT watched_at FROM videos WHERE file_name = 'c.mp4';"));
        Assert.Equal("2026-02-03 04:05:06", t.Text("SELECT watched_at FROM videos WHERE file_name = 'd.mp4';"));
        Assert.Equal(0, t.Scalar("SELECT COUNT(1) FROM videos WHERE watch_status = 1;"));
        Assert.Equal(2, t.Scalar("SELECT COUNT(1) FROM videos WHERE watched_at IS NOT NULL;"));
        // あとでは、そのまま
        Assert.Equal(2, t.Scalar("SELECT watch_status FROM videos WHERE file_name = 'e.mp4';"));
        Assert.Equal(-1, t.Scalar("SELECT watched_at FROM videos WHERE file_name = 'e.mp4';"));
        // インデックス
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE name = 'idx_labels_group_slot';"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE name = 'idx_labels_group_sort';"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE name = 'idx_videos_watched_at';"));
        // 移す前の写し
        Assert.Single(Directory.GetFiles(t.BackupDir, $"pre-migration-v{DatabaseService.CurrentSchemaVersion}-*.db"));
        // 枠：グループごとに若い順
        Assert.Equal(1, t.Scalar("SELECT palette_slot FROM labels WHERE name = '旅行';"));
        Assert.Equal(2, t.Scalar("SELECT palette_slot FROM labels WHERE name = '猫';"));
        Assert.Equal(1, t.Scalar("SELECT palette_slot FROM labels WHERE name = 'アニメ';"));
        Assert.Equal(3, t.Scalar("SELECT palette_slot FROM labels WHERE name = '旅行（フォルダ）';"));
    }

    [Fact]
    public async Task 移す前の写しは_移す前の形のまま残る()
    {
        using var t = SeedV2();
        await t.Service().InitializeAsync(t.BackupDir);
        string backup = Directory.GetFiles(t.BackupDir, $"pre-migration-v{DatabaseService.CurrentSchemaVersion}-*.db").Single();
        using var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Mode=ReadOnly");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA user_version;";
        Assert.Equal(2L, Convert.ToInt64(cmd.ExecuteScalar()));
        cmd.CommandText = "SELECT COUNT(1) FROM virtual_folders;";
        Assert.Equal(3L, Convert.ToInt64(cmd.ExecuteScalar()));
    }

    [Fact]
    public async Task 何度呼んでも同じ結果()
    {
        using var t = SeedV2();
        await t.Service().InitializeAsync(t.BackupDir);
        long labels = t.Scalar("SELECT COUNT(1) FROM labels;");
        await t.Service().InitializeAsync(t.BackupDir);
        Assert.Equal(labels, t.Scalar("SELECT COUNT(1) FROM labels;"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM tag_groups;"));
        Assert.Single(Directory.GetFiles(t.BackupDir, $"pre-migration-v{DatabaseService.CurrentSchemaVersion}-*.db"));
    }

    [Fact]
    public async Task 仮想フォルダが無ければ_グループ旧フォルダは作らない()
    {
        using var t = new TestDb();
        t.CreateV2Schema();
        t.AddVideo("a.mp4");
        await t.Service().InitializeAsync(t.BackupDir);
        Assert.Equal(0, t.Scalar("SELECT COUNT(1) FROM tag_groups;"));
        Assert.Equal(DatabaseService.CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
    }

    [Fact]
    public async Task 途中で失敗したら_全部もどる()
    {
        using var t = SeedV2();
        // tag_groups という名前の「ビュー」があると、表を作れずに失敗する。
        t.Exec("CREATE VIEW tag_groups AS SELECT 1 AS id;");
        await Assert.ThrowsAnyAsync<Exception>(() => t.Service().InitializeAsync(t.BackupDir));
        Assert.Equal(2, t.Scalar("PRAGMA user_version;"));
        Assert.Equal(3, t.Scalar("SELECT COUNT(1) FROM virtual_folders;"));
        Assert.Equal(-1, t.Scalar("SELECT 1 FROM pragma_table_info('videos') WHERE name = 'watched_at';"));
        Assert.Equal(-1, t.Scalar("SELECT 1 FROM pragma_table_info('labels') WHERE name = 'group_id';"));
        Assert.Equal(1, t.Scalar("SELECT watch_status FROM videos WHERE file_name = 'c.mp4';"));
    }

    [Fact]
    public async Task 新しい_DB_は最初から今の版()
    {
        using var t = new TestDb();
        await t.Service().InitializeAsync(t.BackupDir);
        Assert.Equal(DatabaseService.CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
        Assert.Equal(-1, t.Scalar("SELECT 1 FROM sqlite_master WHERE name LIKE '%virtual_folders%';"));
        foreach (var table in new[] { "tag_groups", "smart_folders", "labels", "videos", "scene_strips", "excluded_files", "scan_failures" })
            Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = $n;", ("$n", table)));
        Assert.False(Directory.Exists(t.BackupDir)); // 新しい DB には移す前の写しを作らない
    }
}
