using EnjoypcMovies.Services;
using EnjoypcMovies.ViewModels;
using Xunit;
using static EnjoypcMovies.Services.DatabaseService;

namespace EnjoypcMovies.Tests;

/// <summary>サーチの画面：左のタグを押したとき検索欄に入る文字、検索欄から DB までの流れ、スマートフォルダの保存。</summary>
public class SearchScreenTests
{
    [Theory]
    [InlineData("旅行")]
    [InlineData("夏 休み")]
    [InlineData("A|B")]
    [InlineData("親／子")]
    [InlineData("全角　空白")]
    [InlineData("5\"画面")]
    [InlineData("\"引用\" 付き")]
    public void タグの書き方は_読み戻すと同じ名前になる(string name)
    {
        var root = SearchQueryParser.Parse(SearchViewModel.TagToken(name)).Root;
        Assert.Equal(new EnjoypcMovies.Services.TagNode(name), root);
    }

    [Fact]
    public void タグを押したときの検索欄の文字()
    {
        Assert.Equal("#旅行", SearchViewModel.ComposeTagSearch("海", "旅行", TagSearchMode.Replace));
        Assert.Equal("海 #旅行", SearchViewModel.ComposeTagSearch("海", "旅行", TagSearchMode.And));
        Assert.Equal("#旅行", SearchViewModel.ComposeTagSearch("  ", "旅行", TagSearchMode.And));
        Assert.Equal("海 OR #旅行", SearchViewModel.ComposeTagSearch("海", "旅行", TagSearchMode.Or));
        Assert.Equal("海 -#旅行", SearchViewModel.ComposeTagSearch("海", "旅行", TagSearchMode.Not));
        Assert.Equal("-#旅行", SearchViewModel.ComposeTagSearch("", "旅行", TagSearchMode.Not));
        Assert.Equal("海 #\"夏 休み\"", SearchViewModel.ComposeTagSearch("海", "夏 休み", TagSearchMode.And));
    }

    private sealed class Fixture : IDisposable
    {
        public TestDb T = new();
        public DatabaseService Db = null!;
        public async Task InitAsync()
        {
            Db = await T.CreateCurrentAsync();
            long a = T.AddVideo("a-sea.mp4", dir: @"C:\movies\x");
            long b = T.AddVideo("b-mountain.mp4", dir: @"C:\movies\x");
            long c = T.AddVideo("c-city.mp4", dir: @"D:\other");
            long d = T.AddVideo("d-trash.mp4", status: 9, dir: @"C:\movies\x");
            T.Exec("UPDATE videos SET is_favorite = 1 WHERE file_name IN ('a-sea.mp4','c-city.mp4');");
            T.Exec("UPDATE videos SET last_played_at = '2026-01-01 00:00:00' WHERE file_name IN ('b-mountain.mp4');");
            var trip = await Db.CreateOrGetLabelAsync("旅行");
            var summer = await Db.CreateOrGetLabelAsync("夏 休み");
            await Db.AssignLabelToVideosAsync(new[] { a, b, d }, trip.Id);
            await Db.AssignLabelToVideosAsync(new[] { a }, summer.Id);
        }
        public async Task<List<string>> Find(string q, VideoQuery? baseQuery = null)
        {
            var query = (baseQuery ?? new VideoQuery()) with { Keyword = q };
            var (items, _) = await Db.SearchVideosAsync(query, T.ThumbDir, 1000, null);
            Assert.Equal(items.Count, await Db.CountVideosAsync(query));
            return items.Select(i => i.FileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
        public void Dispose() => T.Dispose();
    }

    private static async Task<Fixture> Make() { var f = new Fixture(); await f.InitAsync(); return f; }

    [Fact]
    public async Task 左のタグから作った検索の文字が_そのまま_DBで効く()
    {
        using var f = await Make();
        string q = SearchViewModel.ComposeTagSearch("", "旅行", TagSearchMode.Replace);
        Assert.Equal(new[] { "a-sea.mp4", "b-mountain.mp4" }, await f.Find(q));   // いらない（d）は出ない

        q = SearchViewModel.ComposeTagSearch(q, "夏 休み", TagSearchMode.And);
        Assert.Equal(new[] { "a-sea.mp4" }, await f.Find(q));

        q = SearchViewModel.ComposeTagSearch("#旅行", "夏 休み", TagSearchMode.Not);
        Assert.Equal(new[] { "b-mountain.mp4" }, await f.Find(q));

        q = SearchViewModel.ComposeTagSearch("#夏 休み", "旅行", TagSearchMode.Or);   // 「#夏」「休み」と読まれても、止まらず探せる
        Assert.NotNull(await f.Find(q));
    }

    [Fact]
    public async Task ライブラリの場所と_検索の言葉と_フォルダは_重ねて効く()
    {
        using var f = await Make();
        Assert.Equal(new[] { "a-sea.mp4" }, await f.Find("#旅行", new VideoQuery(FavoriteOnly: true)));
        Assert.Equal(new[] { "b-mountain.mp4" }, await f.Find("#旅行", new VideoQuery(RecentlyPlayedOnly: true)));
        Assert.Equal(new[] { "d-trash.mp4" }, await f.Find("#旅行", new VideoQuery(Status: EnjoypcMovies.Models.WatchStatus.Trash)));
        Assert.Equal(new[] { "c-city.mp4" }, await f.Find("♥", new VideoQuery(FolderPath: @"D:\other")));
        Assert.Equal(new[] { "d-trash.mp4" }, await f.Find("状態:いらない"));
    }

    [Fact]
    public async Task スマートフォルダ_保存した言葉で開くと_直接探したのと同じ結果になる()
    {
        using var f = await Make();
        string text = SearchViewModel.ComposeTagSearch("♥", "旅行", TagSearchMode.And);
        var saved = await f.Db.CreateSmartFolderAsync("旅行のお気に入り", text);
        var loaded = (await f.Db.GetSmartFoldersAsync()).Single(s => s.Id == saved.Id);
        Assert.Equal("♥ #旅行", loaded.Query);
        Assert.Equal(await f.Find(text), await f.Find(loaded.Query));
        Assert.Equal(new[] { "a-sea.mp4" }, await f.Find(loaded.Query));
    }

    [Fact]
    public void 読めない書き方は_検索欄の下の知らせの元になる()
    {
        var parsed = SearchQueryParser.Parse("旅行 長さ:たくさん OR");
        Assert.Contains("長さ:たくさん", parsed.Unreadable);
        Assert.Contains("OR", parsed.Unreadable);
        Assert.Empty(SearchQueryParser.Parse("旅行 #海 -猫 長さ:>30分").Unreadable);
    }
}
