using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using EnjoypcMovies.ViewModels;
using Microsoft.Data.Sqlite;
using Xunit;
using static EnjoypcMovies.Services.DatabaseService;

namespace EnjoypcMovies.Tests;

/// <summary>仕分けの見直し ⑥ の直し①：一覧の速さ（索引・続き読み）、DB の鍵、取り消し、壊れた画像。</summary>
public class ListFixTests
{
    private static readonly string[] SortIndexes =
        { "idx_videos_sort_created", "idx_videos_sort_played", "idx_videos_sort_playcount", "idx_videos_sort_name" };

    /// <summary>並びのキーは DatabaseService.OrderKeys と同じ式にしておく。</summary>
    private static readonly (string Mode, string OrderBy, string Index)[] Orders =
    {
        ("DEFAULT", "COALESCE(v.created_at,'') DESC, v.id DESC", "idx_videos_sort_created"),
        ("OLDEST", "COALESCE(v.created_at,'') ASC, v.id ASC", "idx_videos_sort_created"),
        ("RECENT", "COALESCE(v.last_played_at,'') DESC, v.id DESC", "idx_videos_sort_played"),
        ("PLAYCOUNT", "v.play_count DESC, COALESCE(v.last_played_at,'') DESC, v.id DESC", "idx_videos_sort_playcount"),
        ("NAME", "v.file_name COLLATE NOCASE ASC, v.id DESC", "idx_videos_sort_name"),
    };

    private static void AddMany(TestDb t, int n)
    {
        using var c = t.Open();
        using var tx = c.BeginTransaction();
        using var cmd = c.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = @"INSERT INTO videos (file_path, file_name, file_size, duration_sec, width, height, watch_status, play_count, last_played_at, created_at)
                            VALUES ($p, $n, 1000, 600, 1920, 1080, $s, $pc, $lp, $c);";
        var p = cmd.Parameters.Add("$p", SqliteType.Text);
        var nm = cmd.Parameters.Add("$n", SqliteType.Text);
        var s = cmd.Parameters.Add("$s", SqliteType.Integer);
        var pc = cmd.Parameters.Add("$pc", SqliteType.Integer);
        var lp = cmd.Parameters.Add("$lp", SqliteType.Text);
        var cr = cmd.Parameters.Add("$c", SqliteType.Text);
        for (int i = 0; i < n; i++)
        {
            // 同じ値がたくさん並ぶように（並びのキーが同じでも、id で重ならず抜けないことを見る）。
            string name = (i % 3 == 0 ? "Fake_" : "fake_") + (i % 40).ToString("D2") + ".mp4";
            p.Value = $@"C:\test-videos\{i:D4}_{name}";
            nm.Value = name;
            s.Value = i % 11 == 0 ? 9 : 0;
            pc.Value = i % 4;
            lp.Value = i % 5 == 0 ? DBNull.Value : $"2026-12-0{1 + i % 3} 10:00:00";
            cr.Value = i % 7 == 0 ? DBNull.Value : $"2026-12-1{i % 3} 13:14:32";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    [Fact]
    public async Task 古いDBにも並びの索引ができ_一覧は並べ直さずに索引を使う()
    {
        using var t = new TestDb();
        await t.CreateCurrentAsync();
        // 直す前の版 3 の DB（並びの索引がない）にする。
        foreach (var ix in SortIndexes) t.Exec($"DROP INDEX {ix};");
        Assert.Equal(CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
        AddMany(t, 300);

        await t.Service().InitializeAsync(t.BackupDir);

        foreach (var ix in SortIndexes)
            Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE type = 'index' AND name = $n;", ("$n", ix)));
        Assert.Equal(CurrentSchemaVersion, t.Scalar("PRAGMA user_version;"));
        Assert.Empty(Directory.Exists(t.BackupDir) ? Directory.GetFiles(t.BackupDir) : Array.Empty<string>());   // 索引だけなので、移す前の写しは作らない

        foreach (var (mode, orderBy, index) in Orders)
        {
            var plan = Plan(t, "SELECT v.id FROM videos v LEFT JOIN scene_strips s ON s.video_id = v.id " +
                $"WHERE v.watch_status != 9 AND NOT EXISTS (SELECT 1 FROM video_labels vlu WHERE vlu.video_id = v.id) ORDER BY {orderBy} LIMIT 150;");
            Assert.Contains(index, plan);
            Assert.DoesNotContain("TEMP B-TREE", plan);
        }
    }

    /// <summary>EXPLAIN QUERY PLAN の説明の列（4 列目）をつないだもの。</summary>
    private static string Plan(TestDb t, string sql)
    {
        using var c = t.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "EXPLAIN QUERY PLAN " + sql;
        using var r = cmd.ExecuteReader();
        var parts = new List<string>();
        while (r.Read()) parts.Add(r.GetString(3));
        return string.Join(" / ", parts);
    }

    [Theory]
    [InlineData("DEFAULT", false)]
    [InlineData("OLDEST", false)]
    [InlineData("RECENT", false)]
    [InlineData("PLAYCOUNT", false)]
    [InlineData("NAME", false)]
    [InlineData("DEFAULT", true)]
    public async Task 続き読みは_どの並びでも_重ならず抜けない(string mode, bool unsorted)
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        AddMany(t, 400);
        var query = new VideoQuery(SortMode: mode, UnsortedOnly: unsorted);
        var (all, _) = await db.SearchVideosAsync(query, t.ThumbDir, 1000, null);

        var paged = new List<long>();
        VideoCursor? cursor = null;
        for (int guard = 0; guard < 100; guard++)
        {
            var (items, next) = await db.SearchVideosAsync(query, t.ThumbDir, 17, cursor);
            paged.AddRange(items.Select(v => v.Id));
            if (items.Count < 17) break;
            cursor = next;
        }
        Assert.Equal(all.Select(v => v.Id), paged);
        Assert.Equal(await db.CountVideosAsync(query), paged.Count);
    }

    [Fact]
    public async Task 一覧の続き読みは_頼んだ本数を読み_読み直す前の続きは捨てる()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        AddMany(t, 520);
        var pager = new VideoPager(db, t.ThumbDir);
        var query = new VideoQuery();
        long total = await db.CountVideosAsync(query);

        await pager.ReloadAsync(query);
        Assert.Equal(VideoPager.ChunkSize, pager.Cards.Count);
        await pager.LoadMoreAsync(230);
        Assert.Equal(VideoPager.ChunkSize + 230, pager.Cards.Count);
        Assert.True(pager.HasMore);
        while (pager.HasMore) await pager.LoadMoreAsync(VideoPager.MaxChunk);
        Assert.Equal(total, pager.Cards.Count);
        Assert.Equal(pager.Cards.Count, pager.Cards.Select(c => c.Id).Distinct().Count());

        // 続きを読んでいる間に読み直した：古い続きは足さない。
        await pager.ReloadAsync(query);
        var more = pager.LoadMoreAsync(300);
        await pager.ReloadAsync(query with { SortMode = "NAME" });
        await more;
        await pager.WaitIdleAsync();
        Assert.False(pager.IsBusy);
        Assert.Equal(VideoPager.ChunkSize, pager.Cards.Count);
        var (expected, _) = await db.SearchVideosAsync(query with { SortMode = "NAME" }, t.ThumbDir, VideoPager.ChunkSize, null);
        Assert.Equal(expected.Select(v => v.Id), pager.Cards.Select(c => c.Id));
    }

    [Fact]
    public async Task 書いているトランザクションの間も_一覧を読める()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        AddMany(t, 50);
        // アプリと同じ接続の決まりで書く（共有キャッシュだと、ここで読む側が待たされた）。
        string cs = (string)typeof(DatabaseService).GetField("_connectionString", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(db)!;
        using var writer = new SqliteConnection(cs);
        writer.Open();
        using var tx = writer.BeginTransaction();
        using (var up = writer.CreateCommand())
        {
            up.Transaction = tx;
            up.CommandText = "UPDATE videos SET memo = 'x';";
            up.ExecuteNonQuery();
        }
        var read = Task.Run(() => db.SearchVideosAsync(new VideoQuery(), t.ThumbDir, 20, null));
        var done = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(5)));
        Assert.Same(read, done);
        Assert.Equal(20, (await read).Items.Count);
        tx.Rollback();
    }

    [Fact]
    public async Task 選んだ動画のタグの数を_idで数える()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var ids = Enumerable.Range(0, 700).Select(i => t.AddVideo($"x{i}.mp4")).ToList();
        var a = await db.CreateOrGetLabelAsync("A");
        var b = await db.CreateOrGetLabelAsync("B");
        await db.AssignLabelToVideosAsync(ids.Take(600), a.Id);
        await db.AssignLabelToVideosAsync(ids.Skip(650), b.Id);
        var counts = await db.GetLabelCountsForIdsAsync(ids.Skip(1).ToList());   // 1 本だけ外した（Ctrl+A のあと Ctrl+クリック）
        Assert.Equal(599, counts[a.Id]);
        Assert.Equal(50, counts[b.Id]);
        Assert.Empty(await db.GetLabelCountsForIdsAsync(Array.Empty<long>()));
    }

    [Fact]
    public async Task 消した動画の取り消しの記録は外し_ほかの記録は残す()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long v1 = t.AddVideo("v1.mp4"), v2 = t.AddVideo("v2.mp4");
        var label = await db.CreateOrGetLabelAsync("旅行");
        var undo = new UndoService(db);
        await undo.AddLabelAsync(new[] { v2 }, label.Id, label.Name);
        await undo.SetStatusAsync(new[] { v1 }, WatchStatus.Trash);
        Assert.Equal(2, undo.Count);

        t.Exec($"DELETE FROM videos WHERE id = {v1};");   // 「いらない」の一括削除
        Assert.Equal(1, undo.RemoveEntriesForVideos(new[] { v1 }));
        Assert.Equal(1, undo.Count);
        Assert.Contains("旅行", undo.LastDescription);
        Assert.NotNull(await undo.UndoAsync());
        Assert.Equal(0, t.Scalar($"SELECT COUNT(1) FROM video_labels WHERE video_id = {v2};"));
    }

    private static byte[] StripJpeg(byte seed)
    {
        const int w = 320 * 6, h = 180;
        var px = new byte[w * h * 3];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 3;
                byte v = (byte)((x * 7 + y * 3 + seed * 40) % 256);
                px[i] = v; px[i + 1] = (byte)(255 - v); px[i + 2] = (byte)(x % 64 * 4);
            }
        var bmp = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, px, w * 3);
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(bmp));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    [Fact]
    public async Task 壊れた画像があっても_似た動画を探し続ける()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        Directory.CreateDirectory(t.ThumbDir);
        byte[] good = StripJpeg(1);
        var files = new (string Name, byte[] Bytes)[]
        {
            ("a.jpg", good), ("b.jpg", good),
            ("broken-cut.jpg", good.Take(400).ToArray()),                   // 途中で切れた画像
            ("broken-junk.jpg", Enumerable.Range(0, 3000).Select(i => (byte)(i * 31)).ToArray()),
            ("broken-head.jpg", new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F', 0, 1, 1, 0, 0, 1, 0, 1, 0, 0 }),
        };
        foreach (var (name, bytes) in files)
        {
            File.WriteAllBytes(Path.Combine(t.ThumbDir, name), bytes);
            long id = t.AddVideo(Path.ChangeExtension(name, ".mp4"), duration: 600);
            t.Exec($"INSERT INTO scene_strips (video_id, frame_count, frame_width, frame_height, timestamps, image_path) VALUES ({id}, 6, 320, 180, '', '{name}');");
        }

        var finder = new SimilarVideoService(t.DbPath, t.ThumbDir);
        var groups = await finder.FindAsync(null, CancellationToken.None);

        var g = Assert.Single(groups);
        Assert.Equal(new[] { "a.mp4", "b.mp4" }, g.Members.Select(m => m.FileName).OrderBy(x => x));
        // 作れたハッシュは残す（壊れた画像の分は空のまま）。
        Assert.Equal(2, t.Scalar("SELECT COUNT(1) FROM scene_strips WHERE phash IS NOT NULL;"));
    }

    [Fact]
    public void とても大きい画像は_縮めて読む()
    {
        Assert.Equal(0, SimilarVideoService.ReducedHeightFor(320 * 12, 180));       // ふつうの帯
        Assert.True(SimilarVideoService.ReducedHeightFor(20000, 20000) > 0);       // 4 億画素
        Assert.Equal(0, SimilarVideoService.ReducedHeightFor(100000, 200));        // 横に長いが高さは小さい
        Assert.True(SimilarVideoService.IsImageFailure(new FileFormatException()));
        Assert.True(SimilarVideoService.IsImageFailure(new System.Runtime.InteropServices.COMException()));
        Assert.False(SimilarVideoService.IsImageFailure(new OperationCanceledException()));
    }
}
