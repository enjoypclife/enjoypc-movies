using EnjoypcMovies.Models;
using EnjoypcMovies.Services;
using EnjoypcMovies.ViewModels;
using Xunit;
using static EnjoypcMovies.Services.DatabaseService;

namespace EnjoypcMovies.Tests;

/// <summary>サーチの検索欄の下のタグ（よく使う・すべてのタグ）：検索欄との食い違いがないこと、「よく使う」の並び、選んだ回数の記録（版 5）。</summary>
public class TagPickerTests
{
    // ===== 検索欄の言葉とボタンの状態 =====

    [Theory]
    [InlineData("", new string[0])]
    [InlineData("   ", new string[0])]
    [InlineData("#旅行", new[] { "旅行" })]
    [InlineData("#旅行 OR #海", new[] { "旅行", "海" })]
    [InlineData("#旅行 | #海 OR #猫", new[] { "旅行", "海", "猫" })]
    [InlineData("#\"夏 休み\" OR #海", new[] { "夏 休み", "海" })]
    public void タグだけをORでつないだ形は_選んだタグとして読める(string text, string[] expected)
        => Assert.Equal(expected, TagPickRules.ReadOrTags(text));

    [Theory]
    [InlineData("海")]
    [InlineData("#旅行 #海")]        // AND
    [InlineData("-#旅行")]           // 除く
    [InlineData("#旅行 OR 海")]      // 言葉がまじる
    [InlineData("#親*")]             // 頭がそろうタグ
    [InlineData("#旅行 OR")]         // 読めない OR
    [InlineData("♥ #旅行")]
    public void それ以外の書き方は_選んだ印を付けない(string text)
        => Assert.Null(TagPickRules.ReadOrTags(text));

    [Fact]
    public void 押すと足し_もう一度押すと外す()
    {
        string t = TagPickRules.Toggle("", "旅行", out bool added);
        Assert.True(added);
        Assert.Equal("#旅行", t);

        t = TagPickRules.Toggle(t, "夏 休み", out added);
        Assert.True(added);
        Assert.Equal("#旅行 OR #\"夏 休み\"", t);

        t = TagPickRules.Toggle(t, "旅行", out added);
        Assert.False(added);
        Assert.Equal("#\"夏 休み\"", t);

        t = TagPickRules.Toggle(t, "夏 休み", out added);
        Assert.False(added);
        Assert.Equal("", t);
    }

    [Fact]
    public void 検索欄を手で書き換えた形でも_合わせて足し外しできる()
    {
        // 大文字・小文字、「/」「／」の違いは同じタグ（DB の探し方と同じ）
        Assert.Equal("#海", TagPickRules.Toggle("#Travel | #海", "travel", out bool added));
        Assert.False(added);
        Assert.Equal("", TagPickRules.Toggle("#親/子", "親／子", out added));
        Assert.False(added);
        // 同じタグが 2 回書いてあっても、外すと両方消える
        Assert.Equal("#海", TagPickRules.Toggle("#旅行 OR #海 OR #旅行", "旅行", out added));
        Assert.False(added);
        // タグだけの形でないときは、このタグだけにする
        Assert.Equal("#旅行", TagPickRules.Toggle("海 長さ:>30分", "旅行", out added));
        Assert.True(added);
    }

    [Theory]
    [InlineData("旅行")]
    [InlineData("夏 休み")]
    [InlineData("A|B")]
    [InlineData("5\"画面")]
    [InlineData("全角　空白")]
    public void 作った言葉は_読み戻すと同じタグになる(string name)
    {
        var names = new[] { "海", name };
        Assert.Equal(names, TagPickRules.ReadOrTags(TagPickRules.ComposeOrTags(names)));
    }

    // ===== よく使う・絞り込み =====

    private static LabelItem L(long id, string name) => new() { Id = id, Name = name };

    [Fact]
    public void よく使うは_選んだ回数の多い順で_足りないぶんは付いた動画の多い順で埋める()
    {
        var labels = Enumerable.Range(1, 12).Select(i => L(i, $"t{i:00}")).ToList();
        var uses = new Dictionary<long, int> { [5] = 3, [9] = 7 };
        var counts = new Dictionary<long, int> { [1] = 2, [2] = 50, [3] = 50, [5] = 1, [12] = 10 };
        var picked = TagPickRules.PickFrequent(labels, uses, counts).Select(l => l.Id).ToList();
        Assert.Equal(TagPickRules.FrequentCount, picked.Count);
        // 9（7 回）→ 5（3 回）→ 動画の多い順 2・3（50 本。名前の順）→ 12 → 1 → 残りは名前の順
        Assert.Equal(new long[] { 9, 5, 2, 3, 12, 1, 4, 6 }, picked);
    }

    [Fact]
    public void タグが少なければ_あるぶんだけ並ぶ()
    {
        Assert.Empty(TagPickRules.PickFrequent(new List<LabelItem>(), new Dictionary<long, int>(), new Dictionary<long, int>()));
        Assert.Equal(2, TagPickRules.PickFrequent(new[] { L(1, "a"), L(2, "b") }, new Dictionary<long, int>(), new Dictionary<long, int>()).Count);
    }

    [Theory]
    [InlineData("旅行・夏", "", true)]
    [InlineData("旅行・夏", "旅", true)]
    [InlineData("Travel", "tra", true)]
    [InlineData("旅行・夏", "旅　夏", true)]
    [InlineData("旅行・夏", "海", false)]
    public void 名前で絞り込む(string name, string filter, bool expected)
        => Assert.Equal(expected, TagPickRules.MatchesFilter(name, filter));

    // ===== 選んだ回数の記録（DB） =====

    [Fact]
    public async Task 選んだ回数は_名前を変えても残り_消すと消え_まとめると足される()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        var a = await db.CreateOrGetLabelAsync("旅行");
        var b = await db.CreateOrGetLabelAsync("海");
        var c = await db.CreateOrGetLabelAsync("猫");

        await db.RecordTagSearchUseAsync(a.Id);
        await db.RecordTagSearchUseAsync(a.Id);
        await db.RecordTagSearchUseAsync(b.Id);
        await db.RecordTagSearchUseAsync(c.Id);
        await db.RecordTagSearchUseAsync(999_999);   // もう無いタグ：何もしない
        var uses = await db.GetTagSearchUsesAsync();
        Assert.Equal(2, uses[a.Id]);
        Assert.Equal(1, uses[b.Id]);
        Assert.False(uses.ContainsKey(999_999));

        await db.RenameLabelAsync(a.Id, "旅");
        Assert.Equal(2, (await db.GetTagSearchUsesAsync())[a.Id]);

        await db.MergeLabelsAsync(b.Id, a.Id);
        uses = await db.GetTagSearchUsesAsync();
        Assert.Equal(3, uses[a.Id]);
        Assert.False(uses.ContainsKey(b.Id));

        await db.DeleteLabelAsync(c.Id);
        Assert.False((await db.GetTagSearchUsesAsync()).ContainsKey(c.Id));
        Assert.Equal(0, t.Scalar("SELECT COUNT(1) FROM label_search_uses WHERE label_id = $id;", ("$id", c.Id)));
    }

    [Fact]
    public async Task 版4のDBは版5に上がり_記録の表が足され_今までのデータはそのまま()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long v = t.AddVideo("a.mp4");
        var trip = await db.CreateOrGetLabelAsync("旅行");
        await db.AssignLabelToVideosAsync(new[] { v }, trip.Id);
        t.Exec("DROP TABLE label_search_uses; PRAGMA user_version = 4;");

        var db2 = t.Service();
        await db2.InitializeAsync(t.BackupDir);

        Assert.Equal(5, DatabaseService.CurrentSchemaVersion);
        Assert.Equal(5, t.Scalar("PRAGMA user_version;"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM sqlite_master WHERE type = 'table' AND name = 'label_search_uses';"));
        Assert.Equal(1, t.Scalar("SELECT COUNT(1) FROM video_labels;"));
        Assert.Empty(await db2.GetTagSearchUsesAsync());
        await db2.RecordTagSearchUseAsync(trip.Id);
        Assert.Equal(1, (await db2.GetTagSearchUsesAsync())[trip.Id]);

        string backup = Assert.Single(Directory.GetFiles(t.BackupDir, "pre-migration-v5-*.db"));
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={backup};Mode=ReadOnly;Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version;";
            Assert.Equal(4L, Convert.ToInt64(cmd.ExecuteScalar()));
        }

        // もう一度開いても同じ（写しも増えない）
        await t.Service().InitializeAsync(t.BackupDir);
        Assert.Equal(5, t.Scalar("PRAGMA user_version;"));
        Assert.Single(Directory.GetFiles(t.BackupDir, "pre-migration-v5-*.db"));
        Assert.Equal(1, (await t.Service().GetTagSearchUsesAsync())[trip.Id]);
    }

    [Fact]
    public async Task ORでつないだタグの言葉は_どれか1つでも付いた動画を出す()
    {
        using var t = new TestDb();
        var db = await t.CreateCurrentAsync();
        long a = t.AddVideo("a.mp4"), b = t.AddVideo("b.mp4"), c = t.AddVideo("c.mp4"), d = t.AddVideo("d-trash.mp4", status: 9);
        var trip = await db.CreateOrGetLabelAsync("旅行");
        var summer = await db.CreateOrGetLabelAsync("夏 休み");
        await db.AssignLabelToVideosAsync(new[] { a, d }, trip.Id);
        await db.AssignLabelToVideosAsync(new[] { a, b }, summer.Id);

        async Task<List<string>> Find(string q)
        {
            var (items, _) = await db.SearchVideosAsync(new VideoQuery(Keyword: q), t.ThumbDir, 100, null);
            return items.Select(i => i.FileName).OrderBy(x => x, StringComparer.Ordinal).ToList();
        }

        string q1 = TagPickRules.Toggle("", "旅行", out _);
        Assert.Equal(new[] { "a.mp4" }, await Find(q1));                    // いらない（d）は出ない
        string q2 = TagPickRules.Toggle(q1, "夏 休み", out _);
        Assert.Equal(new[] { "a.mp4", "b.mp4" }, await Find(q2));            // 加わる
        string q3 = TagPickRules.Toggle(q2, "旅行", out _);
        Assert.Equal(new[] { "a.mp4", "b.mp4" }, await Find(q3));            // a は「夏 休み」も付いているので残る
        Assert.Equal(3, (await Find(TagPickRules.Toggle(q3, "夏 休み", out _))).Count);   // 全部外すと、ぜんぶ出る
    }
}
