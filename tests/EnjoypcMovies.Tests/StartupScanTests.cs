using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

/// <summary>起動のときの見に行き（新しい動画だけを選ぶ決まり）・一括削除した動画の記録・登録できなかった動画の記録。</summary>
public class StartupScanTests
{
    private static string MakeFile(string dir, string name, int bytes = 100)
    {
        string path = Path.Combine(dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private static DatabaseService.ScanFailureStamp StampOf(string path)
    {
        var fi = new FileInfo(path);
        return new DatabaseService.ScanFailureStamp(fi.Length, fi.LastWriteTimeUtc.Ticks);
    }

    [Fact]
    public async Task 版3のDBは今の版に上がり_表が足され_移す前の写しが残る()
    {
        using var t = new TestDb();
        await t.CreateCurrentAsync();
        t.Exec("DROP TABLE excluded_files; DROP TABLE scan_failures; PRAGMA user_version = 3;");
        t.AddVideo("a.mp4");

        await t.Service().InitializeAsync(t.BackupDir);

        Assert.Equal(DatabaseService.CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
        foreach (var table in new[] { "excluded_files", "scan_failures" })
            Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = $n;", ("$n", table)));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM videos;"));
        string backup = Assert.Single(Directory.GetFiles(t.BackupDir, $"pre-migration-v{DatabaseService.CurrentSchemaVersion}-*.db"));
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(3L, Convert.ToInt64(cmd.ExecuteScalar()));
        }

        // もう一度開いても、写しは増えない
        await t.Service().InitializeAsync(t.BackupDir);
        Assert.Single(Directory.GetFiles(t.BackupDir, $"pre-migration-v{DatabaseService.CurrentSchemaVersion}-*.db"));
    }

    [Fact]
    public async Task 新しい動画だけを選ぶ_大文字小文字_除いた場所_登録できなかった動画_空のファイル()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        string root = Path.Combine(t.Dir, "watch");
        MakeFile(root, "Known.mp4");
        MakeFile(root, "excluded.mkv");
        string broken = MakeFile(root, "broken.mp4", 50);
        string changed = MakeFile(root, "changed.mp4", 70);
        string fresh = MakeFile(root, "new.mp4");
        MakeFile(root, "note.txt");
        MakeFile(root, "empty.mp4", 0);   // 空のファイル（書いている途中かもしれない）は足さない
        string deep = MakeFile(root, Path.Combine("sub", "deep.AVI"));

        // 登録ずみ（場所の大文字・小文字が違う）・一括削除（大文字）・登録できなかった（同じ／変わった）
        t.AddVideo("known.MP4", dir: root.ToLowerInvariant());
        t.Exec($"INSERT INTO excluded_files (file_path) VALUES ('{Path.Combine(root, "EXCLUDED.MKV").Replace("'", "''")}');");
        await db.RecordScanFailureAsync(broken, StampOf(broken), "テスト");
        var old = StampOf(changed);
        await db.RecordScanFailureAsync(changed, new DatabaseService.ScanFailureStamp(old.Size + 1, old.LastWriteUtcTicks), "テスト");

        var (known, failures) = await db.GetWatchSkipListsAsync();
        string missing = Path.Combine(t.Dir, "外したドライブ");
        // 重なったフォルダー（root と root\sub）と、見つからないフォルダー
        var r = WatchedFolderCatchUpService.FindNewFiles(new[] { root, Path.Combine(root, "sub"), missing }, known, failures);

        Assert.Equal(new[] { changed, deep, fresh }.OrderBy(x => x, StringComparer.OrdinalIgnoreCase),
            r.NewFiles.OrderBy(x => x, StringComparer.OrdinalIgnoreCase));
        Assert.Equal(7, r.Counted);          // 動画 7 本（txt は数えない。sub は 1 回だけ）
        Assert.Equal(1, r.SkippedFailures);  // broken.mp4
        Assert.Equal(1, r.SkippedEmpty);     // empty.mp4
        Assert.Equal(new[] { missing }, r.MissingFolders);
    }

    [Fact]
    public void 足すかどうかの決まり()
    {
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\v\A.mp4" };
        var stamp = new DatabaseService.ScanFailureStamp(10, 20);
        var failures = new Dictionary<string, DatabaseService.ScanFailureStamp>(StringComparer.OrdinalIgnoreCase) { [@"C:\v\bad.mp4"] = stamp };

        Assert.False(WatchedFolderCatchUpService.IsNewCandidate(@"c:\V\a.MP4", known, failures, _ => null));   // 登録ずみ（大文字・小文字は区別しない）
        Assert.False(WatchedFolderCatchUpService.IsNewCandidate(@"C:\v\memo.txt", known, failures, _ => null)); // 動画でない
        Assert.False(WatchedFolderCatchUpService.IsNewCandidate(@"C:\V\BAD.mp4", known, failures, _ => stamp)); // 前に登録できず、変わっていない
        Assert.False(WatchedFolderCatchUpService.IsNewCandidate(@"C:\v\bad.mp4", known, failures, _ => null));  // 今は読めない
        Assert.True(WatchedFolderCatchUpService.IsNewCandidate(@"C:\v\bad.mp4", known, failures, _ => new DatabaseService.ScanFailureStamp(10, 21))); // 更新日時が変わった
        Assert.True(WatchedFolderCatchUpService.IsNewCandidate(@"C:\v\bad.mp4", known, failures, _ => new DatabaseService.ScanFailureStamp(11, 20))); // 大きさが変わった
        Assert.True(WatchedFolderCatchUpService.IsNewCandidate(@"C:\v\new.mkv", known, failures, _ => null));
    }

    [Fact]
    public async Task 一括削除した動画は記録され_戻らず_記録を消すと戻る()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        string root = Path.Combine(t.Dir, "watch");
        string a = MakeFile(root, "a.mp4");
        string b = MakeFile(root, "b.mp4");
        t.AddVideo("a.mp4", status: 9, dir: root);
        t.AddVideo("b.mp4", status: 0, dir: root);

        var maintenance = new MaintenanceAndExportService(t.DbPath, t.Dir);
        var deleted = await maintenance.PurgeTrashVideosAsync(t.ThumbDir);

        Assert.Single(deleted);
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM videos;"));
        Assert.Equal(new[] { a }, t.Strings("SELECT file_path FROM excluded_files;"));
        Assert.Equal(1, await db.CountExcludedFilesAsync());
        // 読み込み直し・監視（ScanFileAsync が使う確かめ）でも、見に行きでも足さない
        Assert.True(await db.IsRegisteredOrExcludedAsync(a.ToUpperInvariant()));
        Assert.True(await db.IsRegisteredOrExcludedAsync(b));
        var (known, failures) = await db.GetWatchSkipListsAsync();
        Assert.Empty(WatchedFolderCatchUpService.FindNewFiles(new[] { root }, known, failures).NewFiles);

        // 記録を消すと、また新しい動画になる
        Assert.Equal(1, await db.ClearExcludedFilesAsync());
        Assert.Equal(0, await db.CountExcludedFilesAsync());
        Assert.False(await db.IsRegisteredOrExcludedAsync(a));
        (known, failures) = await db.GetWatchSkipListsAsync();
        Assert.Equal(new[] { a }, WatchedFolderCatchUpService.FindNewFiles(new[] { root }, known, failures).NewFiles);
    }

    [Fact]
    public async Task 一括削除した動画は_ffprobe_にかけずに飛ばす()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        string root = Path.Combine(t.Dir, "watch");
        string a = MakeFile(root, "a.mp4");
        string other = MakeFile(root, "other.mp4");
        t.Exec($"INSERT INTO excluded_files (file_path) VALUES ('{a.ToUpperInvariant().Replace("'", "''")}');");
        // ffprobe の無い場所を土台にする：ffprobe まで進むと FileNotFoundException になる
        var scanner = new VideoScannerService(db, Path.Combine(t.Dir, "no-tools"));

        Assert.False(await scanner.ScanFileAsync(a));
        await Assert.ThrowsAsync<FileNotFoundException>(() => scanner.ScanFileAsync(other));
        // ffprobe が無いのは動画のせいではないので、登録できなかった動画として覚えない
        Assert.Equal(0, t.Scalar("SELECT COUNT(1) FROM scan_failures;"));
    }

    [Fact]
    public async Task 登録できなかった記録は_読めて_登録できたら消える()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        string path = @"C:\test-videos\later-ok.mp4";
        await db.RecordScanFailureAsync(path, new DatabaseService.ScanFailureStamp(123, 456), "テスト");
        await db.RecordScanFailureAsync(path, new DatabaseService.ScanFailureStamp(124, 457), "上書き");

        var (_, failures) = await db.GetWatchSkipListsAsync();
        Assert.Equal(new DatabaseService.ScanFailureStamp(124, 457), failures[path.ToUpperInvariant()]);
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM scan_failures;"));

        await db.InsertVideoWithSceneStripAsync(new VideoItem
        {
            FilePath = path, FileName = "later-ok.mp4", FileSize = 124, FileHash = "ab", DurationSec = 10, Width = 640, Height = 360, VideoCodec = "h264", Fps = 30
        }, null);
        Assert.Equal(0, t.Scalar("SELECT COUNT(1) FROM scan_failures;"));
    }
}
