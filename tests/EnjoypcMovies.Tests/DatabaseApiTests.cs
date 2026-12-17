using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using Microsoft.Data.Sqlite;
using Xunit;

namespace EnjoypcMovies.Tests;

public class DatabaseApiTests
{
    [Fact]
    public async Task グループ_作る_名前_色_並べ替え()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var a = await db.CreateTagGroupAsync("人物");
        var b = await db.CreateTagGroupAsync("場所", "#112233");
        Assert.Equal("#112233", b.ColorHex);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CreateTagGroupAsync("人物"));
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.CreateTagGroupAsync("人物".ToUpperInvariant() + ""));  // 同じ
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateTagGroupAsync("  "));
        await Assert.ThrowsAsync<ArgumentException>(() => db.SetTagGroupColorAsync(a.Id, "赤"));
        await db.RenameTagGroupAsync(a.Id, "人");
        await db.SetTagGroupColorAsync(a.Id, "#abcdef");
        var groups = await db.GetTagGroupsAsync();
        Assert.Equal(new[] { "人", "場所" }, groups.Select(g => g.Name));
        Assert.Equal("#ABCDEF", groups[0].ColorHex);
        await db.MoveTagGroupOrderAsync(a.Id, 1);
        Assert.Equal(new[] { "場所", "人" }, (await db.GetTagGroupsAsync()).Select(g => g.Name));
        await db.MoveTagGroupOrderAsync(a.Id, 1); // 端：何も起きない
        await db.ReorderTagGroupsAsync(new[] { a.Id, b.Id });
        Assert.Equal(new[] { "人", "場所" }, (await db.GetTagGroupsAsync()).Select(g => g.Name));
    }

    [Fact]
    public async Task グループを消すと_中のタグはグループなしへ_動画の印は残る()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var g = await db.CreateTagGroupAsync("人物");
        long v = t.AddVideo("a.mp4");
        var none = await db.CreateOrGetLabelAsync("無所属");           // グループなし 枠 1
        var x = await db.CreateOrGetLabelAsync("太郎", groupId: g.Id);  // 枠 1
        var y = await db.CreateOrGetLabelAsync("花子", groupId: g.Id);  // 枠 2
        Assert.Equal(1, x.PaletteSlot); Assert.Equal(2, y.PaletteSlot); Assert.Equal(1, none.PaletteSlot);
        await db.AssignLabelToVideoAsync(v, x.Id);
        await db.DeleteTagGroupAsync(g.Id);
        Assert.Empty(await db.GetTagGroupsAsync());
        var all = (await db.GetAllLabelsAsync()).ToDictionary(l => l.Name);
        Assert.Null(all["太郎"].GroupId);
        Assert.Equal(1, t.Scalar($"SELECT COUNT(1) FROM video_labels WHERE video_id = {v};"));
        // 枠はグループなしの中で重ならない（無所属が 1 を持っているので、太郎・花子は空いている枠へ）
        var slots = all.Values.Select(l => l.PaletteSlot).ToList();
        Assert.Equal(slots.Count, slots.Distinct().Count());
        Assert.All(slots, s => Assert.NotNull(s));
    }

    [Fact]
    public async Task 新しいタグは_空いているいちばん若い枠へ_9個まで_10個目は枠なし()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var g = await db.CreateTagGroupAsync("g");
        var labels = new List<LabelItem>();
        for (int i = 1; i <= 10; i++) labels.Add(await db.CreateOrGetLabelAsync("t" + i, groupId: g.Id));
        Assert.Equal(Enumerable.Range(1, 9).Select(i => (int?)i), labels.Take(9).Select(l => l.PaletteSlot));
        Assert.Null(labels[9].PaletteSlot);
        // 枠を空けると、次の新しいタグが入る
        await db.SetLabelPaletteSlotAsync(labels[3].Id, null);
        var next = await db.CreateOrGetLabelAsync("新", groupId: g.Id);
        Assert.Equal(4, next.PaletteSlot);
        // 同じ名前なら新しく作らない
        var again = await db.CreateOrGetLabelAsync("新", groupId: g.Id);
        Assert.Equal(next.Id, again.Id);
    }

    [Fact]
    public async Task 枠の入れかえ()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var a = await db.CreateOrGetLabelAsync("A");  // 1
        var b = await db.CreateOrGetLabelAsync("B");  // 2
        var c = await db.CreateOrGetLabelAsync("C");  // 3
        await db.SetLabelPaletteSlotAsync(a.Id, 3);   // A↔C
        var pal = await db.GetPaletteAsync(null);
        Assert.Equal("C", pal[0]!.Name); Assert.Equal("B", pal[1]!.Name); Assert.Equal("A", pal[2]!.Name);
        Assert.Null(pal[3]);
        await db.SetLabelPaletteSlotAsync(a.Id, 9);   // 空いている枠へ
        pal = await db.GetPaletteAsync(null);
        Assert.Equal("A", pal[8]!.Name); Assert.Null(pal[2]);
        await db.SetLabelPaletteSlotAsync(b.Id, null);
        Assert.Null((await db.GetPaletteAsync(null))[1]);
        // 枠なしのタグを、使われている枠に置く → 追い出されたタグは枠なし
        await db.SetLabelPaletteSlotAsync(b.Id, 1);
        pal = await db.GetPaletteAsync(null);
        Assert.Equal("B", pal[0]!.Name);
        Assert.Null((await db.GetAllLabelsAsync()).Single(l => l.Name == "C").PaletteSlot);
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => db.SetLabelPaletteSlotAsync(a.Id, 10));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => db.SetLabelPaletteSlotAsync(a.Id, 0));
    }

    [Fact]
    public async Task 同じグループの中で枠は重ならない_データベースの決まり()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        await db.CreateOrGetLabelAsync("A");
        await db.CreateOrGetLabelAsync("B");
        Assert.Throws<SqliteException>(() => t.Exec("UPDATE labels SET palette_slot = 1;"));
    }

    [Fact]
    public async Task タグを別のグループへ移す()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var g = await db.CreateTagGroupAsync("g");
        var a = await db.CreateOrGetLabelAsync("A");                  // グループなし 1
        var x = await db.CreateOrGetLabelAsync("X", groupId: g.Id);   // g の 1
        await db.SetLabelGroupAsync(a.Id, g.Id);                      // 1 は使われている → 2
        var moved = (await db.GetAllLabelsAsync()).Single(l => l.Name == "A");
        Assert.Equal(g.Id, moved.GroupId); Assert.Equal(2, moved.PaletteSlot);
        await db.SetLabelGroupAsync(a.Id, null);                      // 元の枠 2 がグループなしで空いている → 2
        Assert.Equal(2, (await db.GetAllLabelsAsync()).Single(l => l.Name == "A").PaletteSlot);
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SetLabelGroupAsync(a.Id, 9999));
        // 点の色はグループの色
        await db.SetTagGroupColorAsync(g.Id, "#FF0000");
        Assert.Equal("#FF0000", (await db.GetAllLabelsAsync()).Single(l => l.Name == "X").ColorHex);
        Assert.Equal(TagGroupItem.NoGroupColor, (await db.GetAllLabelsAsync()).Single(l => l.Name == "A").ColorHex);
    }

    [Fact]
    public async Task 数の集計()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4"), b = t.AddVideo("b.mp4"), c = t.AddVideo("c.mp4"), d = t.AddVideo("d.mp4", status: 9), e = t.AddVideo("e.mp4", status: 2);
        t.Exec($"UPDATE videos SET is_favorite = 1 WHERE id IN ({a}, {d});");
        var x = await db.CreateOrGetLabelAsync("X"); var y = await db.CreateOrGetLabelAsync("Y");
        await db.AssignLabelToVideosAsync(new[] { a, b, d }, x.Id);
        await db.AssignLabelToVideosAsync(new[] { a }, y.Id);
        var counts = await db.GetSortCountsAsync();
        Assert.Equal(2, counts.PerLabel[x.Id]);       // 隔離の d は数えない
        Assert.Equal(1, counts.PerLabel[y.Id]);
        Assert.Equal(2, counts.Unsorted);             // c, e
        Assert.Equal(1, counts.Later);
        Assert.Equal(1, counts.Favorites);
        Assert.Equal(1, counts.Trash);
        Assert.Equal(4, counts.Total);
        var rows = await db.GetLabelsWithCountsAsync();
        Assert.Equal(2, rows.Single(r => r.Label.Name == "X").VideoCount);
    }

    [Fact]
    public async Task スマートフォルダ()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var a = await db.CreateSmartFolderAsync("旅行の長いの", "#旅行 長さ:>30分");
        var b = await db.CreateSmartFolderAsync("猫", "猫");
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateSmartFolderAsync("", "x"));
        await Assert.ThrowsAsync<ArgumentException>(() => db.CreateSmartFolderAsync("x", "  "));
        Assert.Equal(new[] { "旅行の長いの", "猫" }, (await db.GetSmartFoldersAsync()).Select(s => s.Name));
        await db.MoveSmartFolderOrderAsync(b.Id, -1);
        Assert.Equal(new[] { "猫", "旅行の長いの" }, (await db.GetSmartFoldersAsync()).Select(s => s.Name));
        await db.RenameSmartFolderAsync(a.Id, "長い旅行");
        await db.UpdateSmartFolderQueryAsync(a.Id, "#旅行 長さ:>1時間");
        var list = await db.GetSmartFoldersAsync();
        Assert.Equal("長い旅行", list[1].Name); Assert.Equal("#旅行 長さ:>1時間", list[1].Query);
        await db.DeleteSmartFolderAsync(b.Id);
        Assert.Single(await db.GetSmartFoldersAsync());
    }

    [Fact]
    public async Task 見たを付けると_あとでが外れる()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4", status: 2), b = t.AddVideo("b.mp4", status: 9);
        await db.MarkWatchedAsync(new[] { a, b });
        Assert.Equal(0, t.Scalar($"SELECT watch_status FROM videos WHERE id = {a};"));
        Assert.Equal(9, t.Scalar($"SELECT watch_status FROM videos WHERE id = {b};"));  // いらないは変えない
        string? first = t.Text($"SELECT watched_at FROM videos WHERE id = {a};");
        Assert.NotNull(first);
        await Task.Delay(1100);
        await db.MarkWatchedAsync(new[] { a });
        Assert.Equal(first, t.Text($"SELECT watched_at FROM videos WHERE id = {a};"));  // 最初の日時のまま
    }

    [Theory]
    [InlineData(89.0, false)]
    [InlineData(90.0, true)]
    [InlineData(100.0, true)]
    public async Task 再生で_長さの90パーセントまで見たら見たが付く(double pos, bool watched)
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4", duration: 100, status: 2);
        string path = t.Text($"SELECT file_path FROM videos WHERE id = {a};")!;
        await db.SavePlaybackPositionAsync(path, pos, 100);
        Assert.Equal(watched, t.Scalar($"SELECT watched_at IS NOT NULL FROM videos WHERE id = {a};") == 1);
        Assert.Equal(watched ? 0 : 2, t.Scalar($"SELECT watch_status FROM videos WHERE id = {a};"));
    }

    [Fact]
    public async Task 再生の記録の係を通しても_見たが付く()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4", duration: 100);
        string path = t.Text($"SELECT file_path FROM videos WHERE id = {a};")!;
        var writer = new PlaybackHistoryWriter(db);
        writer.ReportStarted(path, 0);
        writer.ReportPosition(path, 95, 100);
        Assert.True(writer.Complete(TimeSpan.FromSeconds(10)));
        Assert.Equal(1, t.Scalar($"SELECT watched_at IS NOT NULL FROM videos WHERE id = {a};"));
        Assert.Equal(1, t.Scalar($"SELECT play_count FROM videos WHERE id = {a};"));
    }

    [Fact]
    public async Task 再生位置だけなら_見たは付かない_長さ不明でも付かない()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4", duration: 100);
        string path = t.Text($"SELECT file_path FROM videos WHERE id = {a};")!;
        await db.SavePlaybackPositionAsync(path, 50, 100);
        await db.SavePlaybackPositionAsync(path, 50, 0);
        Assert.Equal(0, t.Scalar($"SELECT watched_at IS NOT NULL FROM videos WHERE id = {a};"));
    }

    [Fact]
    public async Task 検索の結果に_見た日時とグループの色が付く()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4");
        var g = await db.CreateTagGroupAsync("g", "#123456");
        var l = await db.CreateOrGetLabelAsync("L", groupId: g.Id);
        await db.AssignLabelToVideoAsync(a, l.Id);
        t.Exec($"UPDATE videos SET watched_at = '2026-03-04 05:06:07' WHERE id = {a};");
        var (items, _) = await db.SearchVideosAsync(new DatabaseService.VideoQuery(), t.ThumbDir, 10, null);
        var v = Assert.Single(items);
        Assert.NotNull(v.WatchedAt);
        Assert.Equal("#123456", v.Labels.Single().ColorHex);
        Assert.Equal(g.Id, v.Labels.Single().GroupId);
    }
}
