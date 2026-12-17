using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class SuggestAndSimilarTests
{
    private static readonly string[] Roots = { @"D:\動画", @"E:\Movies\" };
    private static LabelItem L(long id, string name) => new() { Id = id, Name = name };
    private static SuggestVideo V(string path, int h = 1080, double sec = 600, params long[] has)
        => new(path, h, sec, has.ToHashSet());

    // ===== 候補の選び方 =====

    [Fact]
    public void フォルダ名は_登録元から動画までの名前で_登録元そのものは入れない()
    {
        Assert.Equal(new[] { "旅行", "2024" }, TagSuggester.FolderNames(@"D:\動画\旅行\2024\a.mp4", Roots));
        Assert.Empty(TagSuggester.FolderNames(@"D:\動画\a.mp4", Roots));
        Assert.Empty(TagSuggester.FolderNames(@"C:\ほか\旅行\a.mp4", Roots));
        Assert.Equal(new[] { "猫" }, TagSuggester.FolderNames(@"E:\Movies\猫\a.mp4", Roots));   // 登録元の最後の \ があっても同じ
        Assert.Empty(TagSuggester.FolderNames(@"D:\動画だけ\旅行\a.mp4", Roots));                 // 名前の前半だけ同じ別のフォルダは、登録元の中ではない
    }

    [Fact]
    public void 今あるタグと同じ名前は_大文字小文字を区別せず候補になる()
    {
        var labels = new[] { L(1, "Travel"), L(2, "猫") };
        var s = TagSuggester.Suggest(new[] { V(@"D:\動画\travel\猫\a.mp4") }, Roots, labels);
        Assert.Equal(new long?[] { 1, 2 }, s.Select(x => x.LabelId).ToArray());
        Assert.All(s, x => Assert.Equal(SuggestionKind.Folder, x.Kind));
        Assert.Equal("Travel", s[0].Name);   // 出すのは今あるタグの名前
    }

    [Fact]
    public void 今あるタグにない名前は_新しいタグとして1つまで_いちばん内側()
    {
        var labels = new[] { L(1, "旅行") };
        var s = TagSuggester.Suggest(new[] { V(@"D:\動画\旅行\沖縄\2024\a.mp4") }, Roots, labels);
        Assert.Equal(2, s.Count);
        Assert.Equal("旅行", s[0].Name);
        Assert.True(s[1].IsNew);
        Assert.Equal("2024", s[1].Name);
        Assert.Equal("新しいタグ：2024", s[1].Text);
        Assert.Null(s[1].LabelId);
    }

    [Fact]
    public void 解像度と長さのタグは_自分で作ってあるときだけ候補になる()
    {
        var video = V(@"D:\動画\a.mp4", h: 2160, sec: 120);
        Assert.Empty(TagSuggester.Suggest(new[] { video }, Roots, Array.Empty<LabelItem>()));   // タグがなければ出さない（勝手に作らない）
        var s = TagSuggester.Suggest(new[] { video }, Roots, new[] { L(5, "4K"), L(6, "短い"), L(7, "SD") });
        Assert.Equal(new long?[] { 5, 6 }, s.Select(x => x.LabelId).ToArray());   // SD は当てはまらない
        Assert.All(s, x => Assert.Equal(SuggestionKind.Resolution, x.Kind));
        Assert.Equal(new[] { "フルHD" }, TagSuggester.ClassesOf(1080, 900));
        Assert.Equal(new[] { "SD", "長い" }, TagSuggester.ClassesOf(480, 4000));
    }

    [Fact]
    public void すでに全部に付いているタグは_候補に出さない()
    {
        var labels = new[] { L(1, "旅行") };
        Assert.Empty(TagSuggester.Suggest(new[] { V(@"D:\動画\旅行\a.mp4", 1080, 600, 1) }, Roots, labels));
        // 1 本だけ付いていないなら、まだ候補
        var two = new[] { V(@"D:\動画\旅行\a.mp4", 1080, 600, 1), V(@"D:\動画\旅行\b.mp4") };
        Assert.Single(TagSuggester.Suggest(two, Roots, labels));
    }

    [Fact]
    public void 何本も選んだときは_全部に共通する候補だけ()
    {
        var labels = new[] { L(1, "旅行"), L(2, "猫"), L(3, "HD") };
        var vids = new[]
        {
            V(@"D:\動画\旅行\猫\a.mp4", 720), V(@"D:\動画\旅行\b.mp4", 720), V(@"D:\動画\旅行\猫\c.mp4", 720),
        };
        var s = TagSuggester.Suggest(vids, Roots, labels);
        Assert.Equal(new long?[] { 1, 3 }, s.Select(x => x.LabelId).ToArray());   // 旅行（全部）と HD（全部）。猫は 2 本だけなので出さない
        // 解像度がばらばらなら、解像度のタグは出さない
        var mixed = new[] { V(@"D:\動画\a.mp4", 720), V(@"D:\動画\b.mp4", 1080) };
        Assert.Empty(TagSuggester.Suggest(mixed, Roots, labels));
        Assert.Empty(TagSuggester.Suggest(Array.Empty<SuggestVideo>(), Roots, labels));
    }

    // ===== フォルダ名から付ける =====

    [Fact]
    public void 計画は_本数とタグの数を数え_付いているものと作っていないタグは入れない()
    {
        var labels = new[] { L(1, "旅行"), L(2, "猫") };
        IReadOnlySet<long> none = new HashSet<long>();
        IReadOnlySet<long> hasTravel = new HashSet<long> { 1 };
        var videos = new (long, string, IReadOnlySet<long>)[]
        {
            (10, @"D:\動画\旅行\猫\a.mp4", none),        // 旅行・猫の 2 組
            (11, @"D:\動画\旅行\b.mp4", hasTravel),       // もう付いている → 入れない
            (12, @"D:\動画\犬\c.mp4", none),             // 犬のタグはない → 入れない
            (13, @"D:\動画\猫\d.mp4", none),             // 猫の 1 組
            (14, @"D:\動画\e.mp4", none),                // 登録元の直下 → なし
        };
        var plan = TagSuggester.PlanFolderTags(videos, Roots, labels);
        Assert.Equal(3, plan.Pairs.Count);
        Assert.Equal(2, plan.VideoCount);
        Assert.Equal(2, plan.TagCount);
        Assert.Equal(new[] { "猫", "旅行" }.OrderBy(x => x, StringComparer.CurrentCultureIgnoreCase), plan.TagNames);
        Assert.False(plan.IsEmpty);
    }

    [Fact]
    public async Task フォルダ名から付けると_1回の取り消しで全部戻る()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var undo = new UndoService(db);
        string root = @"D:\動画";
        var v1 = t.AddVideo("a.mp4", dir: root + @"\旅行\猫");
        var v2 = t.AddVideo("b.mp4", dir: root + @"\旅行");
        var v3 = t.AddVideo("c.mp4", dir: root + @"\ほか");
        var travel = await db.CreateOrGetLabelAsync("旅行");
        var cat = await db.CreateOrGetLabelAsync("猫");
        await db.AssignLabelToVideoAsync(v2, travel.Id);   // v2 にはもう付いている

        var query = new DatabaseService.VideoQuery(UnsortedOnly: true);
        var videos = await db.GetPathsWithLabelsForQueryAsync(query);
        Assert.Equal(2, videos.Count);   // v2 はタグがあるので未仕分けではない
        var plan = TagSuggester.PlanFolderTags(videos, new[] { root }, await db.GetLabelsAsync());
        Assert.Equal(2, plan.Pairs.Count);
        Assert.Equal(1, plan.VideoCount);
        Assert.Equal(2, plan.TagCount);

        int n = await undo.AddLabelsAsync(plan.Pairs, "フォルダ名のタグを付けた");
        Assert.Equal(2, n);
        Assert.Equal(3, t.Scalar("SELECT COUNT(1) FROM video_labels;"));
        Assert.Equal(1, undo.Count);                      // 1 つの記録
        await undo.UndoAsync();                            // 1 回で
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM video_labels;"));   // 最初からあった 1 件だけ
        Assert.Equal(1, t.Scalar($"SELECT COUNT(1) FROM video_labels WHERE video_id = {v2} AND label_id = {travel.Id};"));
        Assert.Equal(0, t.Scalar($"SELECT COUNT(1) FROM video_labels WHERE video_id = {v1};"));
        Assert.False(undo.CanUndo);
        _ = v3; _ = cat;
    }

    // ===== 似た動画のまとめ方 =====

    private static SimilarEntry E(long id, double sec, ulong hash, int w = 1920, int h = 1080, long size = 1000, string? name = null)
        => new(id, name ?? $"v{id}.mp4", sec, w, h, size, hash);

    [Fact]
    public void 長さの差は_2秒か2パーセント以内()
    {
        Assert.True(SimilarGrouping.DurationClose(100, 102));      // 2 秒
        Assert.False(SimilarGrouping.DurationClose(100, 102.5));   // 2 秒を超え、2% も超える
        Assert.True(SimilarGrouping.DurationClose(1000, 1019));    // 19 秒だが 2% 以内
        Assert.False(SimilarGrouping.DurationClose(1000, 1021));
    }

    [Fact]
    public void 同じ場面でも_長さが離れていれば_まとめない()
    {
        var g = SimilarGrouping.Group(new[] { E(1, 600, 0xFF), E(2, 640, 0xFF) });
        Assert.Empty(g);
        var near = SimilarGrouping.Group(new[] { E(1, 600, 0xFF), E(2, 601.5, 0xFF) });
        Assert.Single(near);
        Assert.Equal(2, near[0].Members.Count);
    }

    [Fact]
    public void 場面が似ていなければ_長さが同じでもまとめない_ちがい6以下はまとめる()
    {
        // 基準 0x8000 から、1 ビットずつ変えたもの。ちがい 8 → まとめない、6 → まとめる、7 → まとめない。
        const ulong B = 0x8000;
        Assert.Empty(SimilarGrouping.Group(new[] { E(1, 600, B), E(2, 600, B ^ 0xFF) }));
        Assert.Single(SimilarGrouping.Group(new[] { E(1, 600, B), E(2, 600, B ^ 0x3F) }));
        Assert.Equal(6, SimilarGrouping.Distance(B, B ^ 0x3F));
        Assert.Empty(SimilarGrouping.Group(new[] { E(1, 600, B), E(2, 600, B ^ 0x7F) }));
    }

    [Fact]
    public void いちばん良いものは_解像度_大きさ_の順で決まり_先頭に来る()
    {
        var a = E(1, 600, 0xFF, 1280, 720, size: 9000);
        var b = E(2, 600, 0xFF, 1920, 1080, size: 100);
        var c = E(3, 600, 0xFF, 1920, 1080, size: 500);   // b と同じ解像度で、大きさが大きい
        var g = Assert.Single(SimilarGrouping.Group(new[] { a, b, c }));
        Assert.Equal(new long[] { 3, 2, 1 }, g.Members.Select(m => m.Id).ToArray());
        Assert.Equal(3, g.Best.Id);
        Assert.Equal(3, SimilarGrouping.PickBest(new[] { a, b, c }).Id);
    }

    [Fact]
    public void まとまりは_1本の動画が2つに入らず_ハッシュがない動画は入れない()
    {
        var entries = new[]
        {
            E(1, 600, 0xFF), E(2, 601, 0xFF), E(3, 602, 0xFF),     // 3 本のまとまり
            E(4, 900, 0xAA), E(5, 900.5, 0xAA),                    // 2 本のまとまり
            E(6, 600, 0), E(7, 600, 0),                            // ハッシュなし → 入れない
            E(8, 3000, 0x123456),                                  // 1 本だけ → まとまりにならない
        };
        var groups = SimilarGrouping.Group(entries);
        Assert.Equal(2, groups.Count);
        Assert.Equal(3, groups[0].Members.Count);   // 多い順
        var all = groups.SelectMany(g => g.Members.Select(m => m.Id)).ToList();
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.DoesNotContain(6L, all);
    }

    [Fact]
    public void 進み具合を知らせ_止められる()
    {
        var entries = Enumerable.Range(1, 2000).Select(i => E(i, i * 10, (ulong)i)).ToList();
        int reports = 0;
        var progress = new Progress<(int, int)>(_ => reports++);
        SimilarGrouping.Group(entries, progress: progress);
        Assert.True(reports > 0);
        var cts = new CancellationTokenSource();
        cts.Cancel();
        Assert.Throws<OperationCanceledException>(() => SimilarGrouping.Group(entries, ct: cts.Token));
    }

    [Fact]
    public async Task 指定した動画だけを読める()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var ids = Enumerable.Range(0, 5).Select(i => t.AddVideo($"x{i}.mp4")).ToArray();
        var got = await db.GetVideosByIdsAsync(new[] { ids[1], ids[3] }, t.ThumbDir);
        Assert.Equal(new[] { ids[1], ids[3] }.OrderBy(x => x), got.Keys.OrderBy(x => x));
        Assert.Empty(await db.GetVideosByIdsAsync(Array.Empty<long>(), t.ThumbDir));
    }
}
