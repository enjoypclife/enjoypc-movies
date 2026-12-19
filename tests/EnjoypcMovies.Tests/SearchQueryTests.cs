using EnjoypcMovies.Services;
using Xunit;
using static EnjoypcMovies.Services.DatabaseService;

namespace EnjoypcMovies.Tests;

public class SearchQueryParserTests
{
    private static SearchNode Root(string q) => SearchQueryParser.Parse(q).Root!;

    [Fact]
    public void 空白で区切ると_AND()
    {
        var and = Assert.IsType<AndNode>(Root("旅行 海"));
        Assert.Equal(new SearchNode[] { new TermNode("旅行"), new TermNode("海") }, and.Items);
    }

    [Fact]
    public void 空の文字は_空()
    {
        Assert.True(SearchQueryParser.Parse("   ").IsEmpty);
        Assert.True(SearchQueryParser.Parse(null).IsEmpty);
    }

    [Theory]
    [InlineData("旅行 OR 海")]
    [InlineData("旅行 | 海")]
    [InlineData("旅行|海")]
    public void OR_は_どちらか(string q)
    {
        var or = Assert.IsType<OrNode>(Root(q));
        Assert.Equal(new SearchNode[] { new TermNode("旅行"), new TermNode("海") }, or.Items);
    }

    [Fact]
    public void OR_は_となりの2つをまとめる()
    {
        // a b OR c ＝ a かつ（b または c）
        var and = Assert.IsType<AndNode>(Root("a b OR c"));
        Assert.Equal(new TermNode("a"), and.Items[0]);
        var or = Assert.IsType<OrNode>(and.Items[1]);
        Assert.Equal(new SearchNode[] { new TermNode("b"), new TermNode("c") }, or.Items);
    }

    [Fact]
    public void OR_は_つなげられる()
    {
        var or = Assert.IsType<OrNode>(Root("a OR b OR c"));
        Assert.Equal(3, or.Items.Count);
    }

    [Theory]
    [InlineData("-海")]
    [InlineData("NOT 海")]
    public void 含まない(string q)
    {
        var not = Assert.IsType<NotNode>(Root(q));
        Assert.Equal(new TermNode("海"), not.Item);
    }

    [Fact]
    public void 引用符の中の空白は_1つの言葉()
    {
        Assert.Equal(new TermNode("夏 休み"), Root("\"夏 休み\""));
        var and = Assert.IsType<AndNode>(Root("-\"夏 休み\" 海"));
        Assert.Equal(new NotNode(new TermNode("夏 休み")), and.Items[0]);
    }

    [Fact]
    public void 引用符の中の記号は_ただの文字()
    {
        Assert.Equal(new TermNode("#旅行"), Root("\"#旅行\""));
        Assert.Equal(new TermNode("a OR b"), Root("\"a OR b\""));
        Assert.Equal(new TermNode("a|b"), Root("\"a|b\""));
    }

    [Fact]
    public void タグ()
    {
        Assert.Equal(new TagNode("旅行"), Root("#旅行"));
        Assert.Equal(new TagNode("夏 休み"), Root("#\"夏 休み\""));
        Assert.Equal(new TagPrefixNode("アニメ／"), Root("#アニメ／*"));
        Assert.Equal(new NotNode(new TagNode("猫")), Root("-#猫"));
    }

    [Fact]
    public void お気に入り()
    {
        Assert.Equal(new FavoriteNode(), Root("♥"));
    }

    [Theory]
    [InlineData("状態:あとで", SearchState.Later)]
    [InlineData("状態:見た", SearchState.Watched)]
    [InlineData("状態:未見", SearchState.Unwatched)]
    [InlineData("状態:未仕分け", SearchState.Unsorted)]
    [InlineData("状態:いらない", SearchState.Trash)]
    [InlineData("状態：あとで", SearchState.Later)]
    public void 状態(string q, SearchState expected)
    {
        Assert.Equal(new StateNode(expected), Root(q));
    }

    [Theory]
    [InlineData("長さ:>30分", CompareOp.Greater, 1800)]
    [InlineData("長さ:<5分", CompareOp.Less, 300)]
    [InlineData("長さ:>=90秒", CompareOp.GreaterOrEqual, 90)]
    [InlineData("長さ:<=2時間", CompareOp.LessOrEqual, 7200)]
    [InlineData("長さ:>１０分", CompareOp.Greater, 600)]
    [InlineData("長さ:>1.5h", CompareOp.Greater, 5400)]
    [InlineData("長さ:>30", CompareOp.Greater, 1800)]
    public void 長さ(string q, CompareOp op, double seconds)
    {
        Assert.Equal(new DurationNode(op, seconds), Root(q));
    }

    [Theory]
    [InlineData("解像度:4k", 2160)]
    [InlineData("解像度:4K", 2160)]
    [InlineData("解像度:1080", 1080)]
    [InlineData("解像度:720p", 720)]
    public void 解像度(string q, int height)
    {
        Assert.Equal(new ResolutionNode(height), Root(q));
    }

    // ===== 英語の書き方（日本語の書き方は、どちらの言語でもそのまま使える） =====

    [Theory]
    [InlineData("status:later", SearchState.Later)]
    [InlineData("state:watched", SearchState.Watched)]
    [InlineData("status:unwatched", SearchState.Unwatched)]
    [InlineData("status:new", SearchState.Unwatched)]
    [InlineData("STATUS:Unsorted", SearchState.Unsorted)]
    [InlineData("status:unwanted", SearchState.Trash)]
    [InlineData("status:trash", SearchState.Trash)]
    [InlineData("status：later", SearchState.Later)]
    [InlineData("状態:later", SearchState.Later)]
    [InlineData("status:あとで", SearchState.Later)]
    public void 状態_英語(string q, SearchState expected)
    {
        Assert.Equal(new StateNode(expected), Root(q));
    }

    [Theory]
    [InlineData("length:>30m", CompareOp.Greater, 1800)]
    [InlineData("duration:<5min", CompareOp.Less, 300)]
    [InlineData("len:>=90s", CompareOp.GreaterOrEqual, 90)]
    [InlineData("length:<=2h", CompareOp.LessOrEqual, 7200)]
    [InlineData("Length:>1.5hours", CompareOp.Greater, 5400)]
    [InlineData("length:>30分", CompareOp.Greater, 1800)]
    public void 長さ_英語(string q, CompareOp op, double seconds)
    {
        Assert.Equal(new DurationNode(op, seconds), Root(q));
    }

    [Theory]
    [InlineData("res:4k", 2160)]
    [InlineData("resolution:1080", 1080)]
    [InlineData("RES:720p", 720)]
    public void 解像度_英語(string q, int height)
    {
        Assert.Equal(new ResolutionNode(height), Root(q));
    }

    [Theory]
    [InlineData("place:travel")]
    [InlineData("path:travel")]
    [InlineData("folder:travel")]
    public void 場所_英語(string q)
    {
        Assert.Equal(new PlaceNode("travel"), Root(q));
    }

    [Theory]
    [InlineData("status:strange")]
    [InlineData("length:30m")]
    [InlineData("res:pretty")]
    [InlineData("place:")]
    public void 英語の読めない書き方も_言葉として探し_知らせる(string q)
    {
        var parsed = SearchQueryParser.Parse(q);
        Assert.False(parsed.IsEmpty);
        Assert.Contains(q, parsed.Unreadable);
    }

    [Fact]
    public void 検索欄の英語の例が_そのまま読める()
    {
        var parsed = SearchQueryParser.Parse("trip beach / #trip / ♥ / status:later / length:>30m / res:4k / -beach");
        Assert.DoesNotContain(parsed.Unreadable, u => u.Contains(':'));
    }

    [Theory]
    [InlineData("状態:あとで 長さ:>30分 解像度:4k")]
    [InlineData("status:later length:>30m res:4k")]
    public void 日本語と英語は_同じ木になる(string q)
    {
        var expected = ((AndNode)SearchQueryParser.Parse("状態:あとで 長さ:>30分 解像度:4k").Root!).Items;
        var actual = ((AndNode)SearchQueryParser.Parse(q).Root!).Items;
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void 場所()
    {
        Assert.Equal(new PlaceNode("旅行"), Root("場所:旅行"));
    }

    [Theory]
    [InlineData("OR 海", "OR")]
    [InlineData("海 OR", "OR")]
    [InlineData("海 OR OR 空", "OR")]
    [InlineData("NOT", "NOT")]
    [InlineData("-", "-")]
    [InlineData("#", "#")]
    [InlineData("状態:ふしぎ", "状態:ふしぎ")]
    [InlineData("長さ:30分", "長さ:30分")]
    [InlineData("解像度:きれい", "解像度:きれい")]
    [InlineData("場所:", "場所:")]
    public void 読めない書き方は_言葉として探し_知らせる(string q, string unreadable)
    {
        var parsed = SearchQueryParser.Parse(q);
        Assert.False(parsed.IsEmpty);
        Assert.Contains(unreadable, parsed.Unreadable);
    }

    [Fact]
    public void 読めない書き方は_言葉の節になる()
    {
        Assert.Equal(new TermNode("状態:ふしぎ"), Root("状態:ふしぎ"));
    }

    [Fact]
    public void ふつうの検索は_読めないに入らない()
    {
        Assert.Empty(SearchQueryParser.Parse("旅行 OR 海 -猫 #犬 ♥ 状態:あとで 長さ:>3分").Unreadable);
    }

    [Fact]
    public void 状態_いらない_を最上位に書いたときだけ_隔離を見せる()
    {
        Assert.True(SearchQueryParser.Parse("状態:いらない").IncludesTrash);
        Assert.True(SearchQueryParser.Parse("旅行 状態:いらない").IncludesTrash);
        Assert.False(SearchQueryParser.Parse("旅行 -状態:いらない").IncludesTrash);
        Assert.False(SearchQueryParser.Parse("旅行 OR 状態:いらない").IncludesTrash);
        Assert.False(SearchQueryParser.Parse("旅行").IncludesTrash);
    }

    [Fact]
    public void 文字はすべてパラメーター_SQL_に直接入らない()
    {
        var cond = SearchSqlBuilder.Build(SearchQueryParser.Parse("'; DROP TABLE videos; -- #x'y 場所:a'b 長さ:>1"));
        Assert.DoesNotContain("DROP", cond.Sql);
        Assert.DoesNotContain("'b", cond.Sql.Replace("ESCAPE '\\'", ""));
        Assert.All(cond.Parameters, p => Assert.StartsWith("$s", p.Key));
    }
}

/// <summary>読んだ木が、本物の DB で正しく絞り込めること。</summary>
public class SearchSqlTests
{
    private sealed class Fixture : IDisposable
    {
        public TestDb T = new();
        public DatabaseService Db = null!;
        public Dictionary<string, long> V = new();
        public async Task InitAsync()
        {
            Db = await T.CreateCurrentAsync();
            long Add(string name, double dur, int h, int status = 0, string dir = @"C:\movies\2024") { var id = T.AddVideo(name, dur, h, status, dir); V[name] = id; return id; }
            Add("trip-sea.mp4", 600, 1080);                 // 10分 FHD
            Add("trip-mountain.mp4", 1800, 2160);           // 30分 4K
            Add("cat_100%.mp4", 120, 720);                  // 2分 HD  （% と _ を含む名前）
            Add("later.mp4", 3600, 1080, 2);                // 1時間 あとで
            Add("trashed.mp4", 60, 480, 9);                 // いらない
            Add("watched.mp4", 300, 1080, 0, @"D:\other");
            T.Exec($"UPDATE videos SET is_favorite = 1 WHERE file_name IN ('trip-sea.mp4','cat_100%.mp4');");
            T.Exec($"UPDATE videos SET watched_at = '2026-01-01 00:00:00' WHERE file_name = 'watched.mp4';");
            T.Exec($"UPDATE videos SET memo = '夏の思い出' WHERE file_name = 'trip-sea.mp4';");
            var travel = await Db.CreateOrGetLabelAsync("旅行");
            var anime = await Db.CreateOrGetLabelAsync("アニメ／2024");
            var anime2 = await Db.CreateOrGetLabelAsync("アニメ／2025");
            await Db.AssignLabelToVideosAsync(new[] { V["trip-sea.mp4"], V["trip-mountain.mp4"] }, travel.Id);
            await Db.AssignLabelToVideosAsync(new[] { V["watched.mp4"] }, anime.Id);
            await Db.AssignLabelToVideosAsync(new[] { V["cat_100%.mp4"] }, anime2.Id);
            await Db.AssignLabelToVideosAsync(new[] { V["trashed.mp4"] }, travel.Id);
        }
        public async Task<List<string>> Find(string q, DatabaseService.VideoQuery? baseQuery = null)
        {
            var query = (baseQuery ?? new DatabaseService.VideoQuery()) with { Keyword = q };
            var ids = await Db.GetAllVideoIdsAsync(query);
            long count = await Db.CountVideosAsync(query);
            Assert.Equal(ids.Count, count);
            var (items, _) = await Db.SearchVideosAsync(query, T.ThumbDir, 1000, null);
            Assert.Equal(ids.OrderBy(x => x), items.Select(i => i.Id).OrderBy(x => x));
            return items.Select(i => i.FileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
        public void Dispose() => T.Dispose();
    }

    private static async Task<Fixture> Make() { var f = new Fixture(); await f.InitAsync(); return f; }

    [Fact]
    public async Task 言葉は_ファイル名_メモ_タグの名前に含む()
    {
        using var f = await Make();
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("trip"));
        Assert.Equal(new[] { "trip-sea.mp4" }, await f.Find("夏の"));            // メモ
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("旅行")); // タグの名前（隔離は除く）
    }

    [Fact]
    public async Task パーセントとアンダーバーは_ただの文字()
    {
        using var f = await Make();
        Assert.Equal(new[] { "cat_100%.mp4" }, await f.Find("100%"));
        Assert.Equal(new[] { "cat_100%.mp4" }, await f.Find("cat_"));
        Assert.Empty(await f.Find("c_t"));
    }

    [Fact]
    public async Task AND_OR_NOT()
    {
        using var f = await Make();
        Assert.Equal(new[] { "trip-sea.mp4" }, await f.Find("trip sea"));
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("sea OR mountain"));
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("sea | mountain"));
        Assert.Equal(new[] { "trip-mountain.mp4" }, await f.Find("trip -sea"));
        Assert.Equal(new[] { "trip-mountain.mp4" }, await f.Find("trip NOT sea"));
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("trip mountain OR sea")); // trip かつ（mountain または sea）
    }

    [Fact]
    public async Task タグ_ぴったりと_前方一致()
    {
        using var f = await Make();
        Assert.Equal(new[] { "trip-mountain.mp4", "trip-sea.mp4" }, await f.Find("#旅行"));
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("#アニメ／2024"));
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("#アニメ/2024"));   // 半角のスラッシュでも
        Assert.Empty(await f.Find("#アニメ"));                                 // ぴったり同じではない
        Assert.Equal(new[] { "cat_100%.mp4", "watched.mp4" }, await f.Find("#アニメ／*"));
        Assert.Equal(new[] { "cat_100%.mp4", "watched.mp4" }, await f.Find("#アニメ/*"));
        Assert.Equal(new[] { "trip-sea.mp4" }, await f.Find("#旅行 -#アニメ／* -mountain"));
    }

    [Fact]
    public async Task お気に入りと状態()
    {
        using var f = await Make();
        Assert.Equal(new[] { "cat_100%.mp4", "trip-sea.mp4" }, await f.Find("♥"));
        Assert.Equal(new[] { "later.mp4" }, await f.Find("状態:あとで"));
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("状態:見た"));
        Assert.Equal(4, (await f.Find("状態:未見")).Count);                      // 隔離を除く 5 本 − 見た 1 本
        Assert.Equal(new[] { "trashed.mp4" }, await f.Find("状態:いらない"));   // 書いたときだけ隔離が出る
        Assert.Equal(new[] { "later.mp4" }, await f.Find("状態:未仕分け"));      // タグ 0 個・隔離でない
    }

    [Fact]
    public async Task 長さと解像度と場所()
    {
        using var f = await Make();
        Assert.Equal(new[] { "later.mp4", "trip-mountain.mp4" }, await f.Find("長さ:>20分"));
        Assert.Equal(new[] { "cat_100%.mp4" }, await f.Find("長さ:<5分"));
        Assert.Equal(new[] { "trip-mountain.mp4" }, await f.Find("解像度:4k"));
        Assert.Equal(new[] { "later.mp4", "trip-mountain.mp4", "trip-sea.mp4", "watched.mp4" }, await f.Find("解像度:1080"));
        Assert.Equal(5, (await f.Find("解像度:720")).Count);
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("場所:other"));
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("場所:D:/other"));
    }

    [Fact]
    public async Task 読めない書き方は_言葉として探す()
    {
        using var f = await Make();
        Assert.Empty(await f.Find("状態:ふしぎ"));
        // 終わりの OR は、言葉「OR」として探す（どの動画の名前にも OR は入っていない）
        Assert.Empty(await f.Find("trip sea OR"));
    }

    [Fact]
    public async Task 未仕分けの条件()
    {
        using var f = await Make();
        var ids = await f.Db.GetAllVideoIdsAsync(new DatabaseService.VideoQuery(UnsortedOnly: true));
        Assert.Equal(new[] { f.V["later.mp4"] }, ids);
    }

    [Fact]
    public async Task 古い条件_と_検索の書き方は一緒に使える()
    {
        using var f = await Make();
        Assert.Equal(new[] { "trip-sea.mp4" }, await f.Find("trip", new DatabaseService.VideoQuery(FavoriteOnly: true)));
        Assert.Equal(new[] { "watched.mp4" }, await f.Find("", new DatabaseService.VideoQuery(Watched: true)));
    }

    [Fact]
    public async Task 全部の_ID_は_読み込んだ分でなく_条件に合うすべて()
    {
        using var f = await Make();
        for (int i = 0; i < 400; i++) f.T.AddVideo($"bulk-{i}.mp4");
        var ids = await f.Db.GetAllVideoIdsAsync(new DatabaseService.VideoQuery(Keyword: "bulk"));
        Assert.Equal(400, ids.Count);
        Assert.Equal(400, ids.Distinct().Count());
    }
}
