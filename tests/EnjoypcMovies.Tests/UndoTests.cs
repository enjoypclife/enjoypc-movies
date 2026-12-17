using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class UndoTests
{
    private sealed class Ctx : IDisposable
    {
        public TestDb T = new();
        public DatabaseService Db = null!;
        public UndoService Undo = null!;
        public long[] V = null!;
        public LabelItem Travel = null!, Cat = null!;
        public async Task InitAsync(int videos = 5)
        {
            Db = await T.CreateCurrentAsync();
            Undo = new UndoService(Db);
            V = Enumerable.Range(0, videos).Select(i => T.AddVideo($"v{i}.mp4")).ToArray();
            Travel = await Db.CreateOrGetLabelAsync("旅行");
            Cat = await Db.CreateOrGetLabelAsync("猫");
        }
        public long Count(string sql) => T.Scalar(sql);
        public void Dispose() => T.Dispose();
    }
    private static async Task<Ctx> Make(int n = 5) { var c = new Ctx(); await c.InitAsync(n); return c; }

    [Fact]
    public async Task タグを付けて_1回の取り消しで戻る()
    {
        using var c = await Make();
        int n = await c.Undo.AddLabelAsync(c.V, c.Travel.Id, "旅行");
        Assert.Equal(5, n);
        Assert.Equal(5, c.Count($"SELECT COUNT(1) FROM video_labels WHERE label_id = {c.Travel.Id};"));
        Assert.Equal("タグ「旅行」を 5 本に付けた", c.Undo.LastDescription);
        Assert.Equal("タグ「旅行」を 5 本に付けた", await c.Undo.UndoAsync());
        Assert.Equal(0, c.Count("SELECT COUNT(1) FROM video_labels;"));
        Assert.False(c.Undo.CanUndo);
    }

    [Fact]
    public async Task もう付いている本は_取り消しで外さない()
    {
        using var c = await Make();
        await c.Db.AssignLabelToVideoAsync(c.V[0], c.Travel.Id);
        Assert.Equal(4, await c.Undo.AddLabelAsync(c.V, c.Travel.Id, "旅行"));
        await c.Undo.UndoAsync();
        Assert.Equal(1, c.Count($"SELECT COUNT(1) FROM video_labels WHERE video_id = {c.V[0]};"));
        Assert.Equal(1, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }

    [Fact]
    public async Task 外す操作も戻る()
    {
        using var c = await Make();
        await c.Db.AssignLabelToVideosAsync(c.V, c.Travel.Id);
        Assert.Equal(3, await c.Undo.RemoveLabelAsync(c.V.Take(3), c.Travel.Id, "旅行"));
        Assert.Equal(2, c.Count("SELECT COUNT(1) FROM video_labels;"));
        await c.Undo.UndoAsync();
        Assert.Equal(5, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }

    [Fact]
    public async Task 変わらない操作は_記録に残さない()
    {
        using var c = await Make();
        Assert.Equal(0, await c.Undo.RemoveLabelAsync(c.V, c.Travel.Id, "旅行"));
        Assert.Equal(0, await c.Undo.SetFavoriteAsync(c.V, false));
        Assert.Equal(0, await c.Undo.SetStatusAsync(c.V, WatchStatus.Unwatched));
        Assert.Equal(0, c.Undo.Count);
        Assert.Null(await c.Undo.UndoAsync());
    }

    [Fact]
    public async Task お気に入りと状態は_前の値にぴったり戻る()
    {
        using var c = await Make();
        c.T.Exec($"UPDATE videos SET is_favorite = 1 WHERE id = {c.V[0]};");
        c.T.Exec($"UPDATE videos SET watch_status = 2 WHERE id = {c.V[1]};");
        Assert.Equal(4, await c.Undo.SetFavoriteAsync(c.V, true));   // V[0] はもう ♥
        Assert.Equal(5, c.Count("SELECT SUM(is_favorite) FROM videos;"));
        await c.Undo.UndoAsync();
        Assert.Equal(1, c.Count("SELECT SUM(is_favorite) FROM videos;"));
        Assert.Equal(1, c.Count($"SELECT is_favorite FROM videos WHERE id = {c.V[0]};"));

        Assert.Equal(5, await c.Undo.SetStatusAsync(c.V, WatchStatus.Trash));
        // V[1] は「あとで」→「いらない」→ 取り消しで「あとで」に戻る
        await c.Undo.UndoAsync();
        Assert.Equal(2, c.Count($"SELECT watch_status FROM videos WHERE id = {c.V[1]};"));
        Assert.Equal(0, c.Count($"SELECT watch_status FROM videos WHERE id = {c.V[2]};"));
    }

    [Fact]
    public async Task 見たは_手では付けられない()
    {
        using var c = await Make();
        await Assert.ThrowsAsync<ArgumentException>(() => c.Undo.SetStatusAsync(c.V, WatchStatus.Watched));
    }

    [Fact]
    public async Task 新しいほうから順に戻る_50回まで()
    {
        using var c = await Make(1);
        for (int i = 0; i < 60; i++)
            await c.Undo.SetFavoriteAsync(c.V, i % 2 == 0);   // ♥ を付ける・外すを 60 回
        Assert.Equal(50, c.Undo.Count);
        int undone = 0;
        while (await c.Undo.UndoAsync() != null) undone++;
        Assert.Equal(50, undone);
        // 60 回のうち古い 10 回は戻せない：10 回目まで（偶数回目が付ける）の結果＝外れた状態
        Assert.Equal(0, c.Count("SELECT is_favorite FROM videos;"));
    }

    [Fact]
    public async Task トグル_全部に付いていれば外す_それ以外は付ける()
    {
        using var c = await Make();
        await c.Db.AssignLabelToVideoAsync(c.V[0], c.Travel.Id);
        var r1 = await c.Undo.ToggleLabelAsync(c.V, c.Travel.Id, "旅行");   // 一部だけ → 全部に付ける
        Assert.True(r1.Added); Assert.Equal(4, r1.Count);
        var r2 = await c.Undo.ToggleLabelAsync(c.V, c.Travel.Id, "旅行");   // 全部に付いている → 外す
        Assert.False(r2.Added); Assert.Equal(5, r2.Count);
        Assert.Equal(0, c.Count("SELECT COUNT(1) FROM video_labels;"));
        await c.Undo.UndoAsync();
        Assert.Equal(5, c.Count("SELECT COUNT(1) FROM video_labels;"));
        await c.Undo.UndoAsync();
        Assert.Equal(1, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }

    [Fact]
    public async Task まとめて付ける_は1回の記録で戻る()
    {
        using var c = await Make();
        var pairs = new List<(long, long)> { (c.V[0], c.Travel.Id), (c.V[1], c.Travel.Id), (c.V[1], c.Cat.Id), (c.V[2], c.Cat.Id) };
        await c.Db.AssignLabelToVideoAsync(c.V[2], c.Cat.Id); // もう付いている組
        Assert.Equal(3, await c.Undo.AddLabelsAsync(pairs, "312 本に、7 つのタグを付けた"));
        Assert.Equal(1, c.Undo.Count);
        Assert.Equal("312 本に、7 つのタグを付けた", c.Undo.LastDescription);
        await c.Undo.UndoAsync();
        Assert.Equal(1, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }

    [Fact]
    public async Task 戻すのは_1つのトランザクション_失敗したら何も変わらず_記録も残る()
    {
        using var c = await Make();
        await c.Undo.AddLabelAsync(c.V, c.Travel.Id, "旅行");
        // 戻す途中で失敗させる：video_labels を、削除できないようにする
        c.T.Exec("CREATE TRIGGER block_delete BEFORE DELETE ON video_labels WHEN OLD.video_id = " + c.V[4] + " BEGIN SELECT RAISE(ABORT, 'ブロック'); END;");
        await Assert.ThrowsAnyAsync<Exception>(() => c.Undo.UndoAsync());
        Assert.Equal(5, c.Count("SELECT COUNT(1) FROM video_labels;"));   // 一部だけ消えていない
        Assert.Equal(1, c.Undo.Count);                                    // 記録は残る
        c.T.Exec("DROP TRIGGER block_delete;");
        Assert.NotNull(await c.Undo.UndoAsync());
        Assert.Equal(0, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }

    [Fact]
    public async Task タグを消したら_そのタグを含む記録だけ取り消しから外れる()
    {
        using var c = await Make();
        await c.Undo.SetFavoriteAsync(c.V, true);                               // タグと関係ない記録
        await c.Undo.AddLabelAsync(c.V, c.Travel.Id, "旅行");
        await c.Undo.AddLabelAsync(c.V, c.Cat.Id, "猫");
        await c.Undo.RemoveLabelAsync(c.V.Take(2), c.Travel.Id, "旅行");
        Assert.Equal(4, c.Undo.Count);

        int changedEvents = 0;
        c.Undo.Changed += () => changedEvents++;
        int removed = c.Undo.RemoveEntriesForLabel(c.Travel.Id);

        Assert.Equal(2, removed);
        Assert.Equal(2, c.Undo.Count);
        Assert.Equal(1, changedEvents);
        Assert.Equal("タグ「猫」を 5 本に付けた", c.Undo.LastDescription);   // 残った中で、いちばん新しい記録
        Assert.Equal(0, c.Undo.RemoveEntriesForLabel(c.Travel.Id));            // 2 回目は何も起きない
        Assert.Equal(1, changedEvents);
    }

    [Fact]
    public async Task 消したタグの記録を外したあとも_残りの取り消しは動く()
    {
        using var c = await Make();
        await c.Undo.AddLabelAsync(c.V, c.Travel.Id, "旅行");
        await c.Undo.AddLabelAsync(c.V, c.Cat.Id, "猫");
        await c.Db.DeleteLabelAsync(c.Travel.Id);
        c.Undo.RemoveEntriesForLabel(c.Travel.Id);

        var r = await c.Undo.UndoWithChangeAsync();     // 「猫」を戻す
        Assert.NotNull(r);
        Assert.Equal(5, r!.Applied.RemoveLabels.Count);
        Assert.False(c.Undo.CanUndo);                   // 旅行の記録は残っていない
    }

    [Fact]
    public async Task 条件に合う動画の中で_タグごとの本数を数える()
    {
        using var c = await Make();
        await c.Db.AssignLabelToVideosAsync(c.V, c.Travel.Id);
        await c.Db.AssignLabelToVideosAsync(c.V.Take(2), c.Cat.Id);
        c.T.Exec($"UPDATE videos SET watch_status = 2 WHERE id IN ({c.V[0]}, {c.V[4]});");

        var all = await c.Db.GetLabelCountsForQueryAsync(new DatabaseService.VideoQuery());
        Assert.Equal(5, all[c.Travel.Id]);
        Assert.Equal(2, all[c.Cat.Id]);

        var later = await c.Db.GetLabelCountsForQueryAsync(new DatabaseService.VideoQuery(Status: WatchStatus.PlanToWatch));
        Assert.Equal(2, later[c.Travel.Id]);
        Assert.Equal(1, later[c.Cat.Id]);
    }

    [Fact]
    public async Task 数万本でも待たされない()
    {
        using var c = await Make(1);
        c.T.Exec("WITH RECURSIVE n(i) AS (SELECT 1 UNION ALL SELECT i+1 FROM n WHERE i < 30000) INSERT INTO videos (file_path, file_name, file_size, duration_sec) SELECT 'C:\\bulk\\' || i || '.mp4', i || '.mp4', 1, 60 FROM n;");
        var ids = await c.Db.GetAllVideoIdsAsync(new DatabaseService.VideoQuery());
        Assert.True(ids.Count >= 30000);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await c.Undo.AddLabelAsync(ids, c.Travel.Id, "旅行");
        await c.Undo.UndoAsync();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"{sw.Elapsed}");
        Assert.Equal(0, c.Count("SELECT COUNT(1) FROM video_labels;"));
    }
}
