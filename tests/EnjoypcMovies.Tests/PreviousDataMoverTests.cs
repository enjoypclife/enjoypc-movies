using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

/// <summary>新しい版を別のフォルダーに広げたときに、前の版の data を見つけて移す決まり。</summary>
public sealed class PreviousDataMoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "enjoypc-prev-" + Guid.NewGuid().ToString("N"));

    public PreviousDataMoverTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch { }
    }

    private static readonly Version Own = new(1, 1, 0, 0);

    // 本物の exe の代わりに、exe のとなりの version.txt を版として読む。
    private static Version? ReadFake(string exe)
    {
        string f = Path.Combine(Path.GetDirectoryName(exe)!, "version.txt");
        return File.Exists(f) ? PreviousDataMover.Normalize(Version.Parse(File.ReadAllText(f))) : null;
    }

    private string MakeApp(string relDir, string version, bool withDb, string? marker = null)
    {
        string dir = Path.Combine(_root, relDir);
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, PreviousDataMover.ExeName), "exe");
        File.WriteAllText(Path.Combine(dir, "version.txt"), version);
        if (withDb)
        {
            string data = Path.Combine(dir, "data");
            Directory.CreateDirectory(Path.Combine(data, "thumbnails", "ab"));
            File.WriteAllText(Path.Combine(data, "library.db"), marker ?? "db");
            File.WriteAllText(Path.Combine(data, "settings.json"), "{}");
            File.WriteAllText(Path.Combine(data, "thumbnails", "ab", "1.jpg"), "jpg");
        }
        return dir;
    }

    [Fact]
    public void となりの前の版のdataを見つける()
    {
        string old = MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        var c = PreviousDataMover.FindPrevious(now, Own, ReadFake);

        Assert.NotNull(c);
        Assert.Equal(Path.Combine(old, "data"), c!.DataDir);
        Assert.Equal(new Version(1, 0, 0, 0), c.Version);
    }

    [Fact]
    public void すべて展開の初めの行き先で1段深くなっていても見つける()
    {
        // ...\ENJOYPC_MOVIES-1.0.0-win-x64\ENJOYPC_MOVIES-1.0.0-win-x64\ENJOYPC_MOVIES.exe の形
        string old = MakeApp(@"ENJOYPC_MOVIES-1.0.0-win-x64\ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp(@"ENJOYPC_MOVIES-1.1.0-win-x64\ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        var c = PreviousDataMover.FindPrevious(now, Own, ReadFake);

        Assert.Equal(Path.Combine(old, "data"), c?.DataDir);
    }

    [Fact]
    public void 名前を変えたふだん使いのフォルダーも見つける()
    {
        string old = MakeApp("ENJOYPC MOVIES", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.Equal(Path.Combine(old, "data"), PreviousDataMover.FindPrevious(now, Own, ReadFake)?.DataDir);
    }

    [Fact]
    public void この版を中に含むフォルダーは候補にしない()
    {
        // 新しい版を前の版のフォルダーの中に広げた形：前の版（親）は、自分の中へは移せない。
        string old = MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp(@"ENJOYPC_MOVIES-1.0.0-win-x64\ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.Null(PreviousDataMover.FindPrevious(now, Own, ReadFake));
        Assert.True(PreviousDataMover.Contains(old, now));
        Assert.True(PreviousDataMover.Contains(old + @"\", now));
        Assert.False(PreviousDataMover.Contains(now, old));
        // 名前の頭が同じだけの別のフォルダーは、含んでいない
        Assert.False(PreviousDataMover.Contains(old, old + "-copy"));
    }

    [Fact]
    public void この版を中に含むフォルダーを外しても_となりの前の版は見つける()
    {
        MakeApp(@"outer\ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp(@"outer\ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.NotNull(PreviousDataMover.FindPrevious(now, Own, ReadFake));
    }

    [Fact]
    public void この版にもう一覧があるときは探さない()
    {
        MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: true);

        Assert.Null(PreviousDataMover.FindPrevious(now, Own, ReadFake));
    }

    [Fact]
    public void いいえと答えて設定だけできた版では_もう聞かない()
    {
        MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);
        Directory.CreateDirectory(Path.Combine(now, "data"));
        File.WriteAllText(Path.Combine(now, "data", "settings.json"), "{}");

        Assert.Null(PreviousDataMover.FindPrevious(now, Own, ReadFake));
    }

    [Fact]
    public void 同じ版や新しい版のdataは案内しない()
    {
        // わざとライブラリを分けて並べている人のデータを取らないため。
        MakeApp("library-a", "1.1.0", withDb: true);
        MakeApp("newer", "1.2.0", withDb: true);
        MakeApp("no-version", "x", withDb: true);
        File.Delete(Path.Combine(_root, "no-version", "version.txt"));
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.Null(PreviousDataMover.FindPrevious(now, Own, ReadFake));
    }

    [Fact]
    public void exeやlibrary_dbが無いフォルダーは案内しない()
    {
        Directory.CreateDirectory(Path.Combine(_root, "just-data", "data"));
        File.WriteAllText(Path.Combine(_root, "just-data", "data", "library.db"), "db");
        MakeApp("no-db", "1.0.0", withDb: false);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.Null(PreviousDataMover.FindPrevious(now, Own, ReadFake));
    }

    [Fact]
    public void いくつもあれば版が新しいものを選ぶ()
    {
        MakeApp("ENJOYPC_MOVIES-0.9.0-win-x64", "0.9.0", withDb: true);
        string mid = MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);

        Assert.Equal(Path.Combine(mid, "data"), PreviousDataMover.FindPrevious(now, Own, ReadFake)?.DataDir);
    }

    [Fact]
    public void 移すとdataが丸ごと新しい版へ動き_前の版にメモが残る()
    {
        string old = MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true, marker: "old-db");
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);
        // 起動のときの確かめで、空の data（と起動の記録）がもうできている形
        Directory.CreateDirectory(Path.Combine(now, "data"));
        File.WriteAllText(Path.Combine(now, "data", "error.log"), "log");

        var c = PreviousDataMover.FindPrevious(now, Own, ReadFake)!;
        var r = PreviousDataMover.Move(c, now, out string? error);

        Assert.Equal(PreviousDataMover.MoveResult.Moved, r);
        Assert.Null(error);
        Assert.Equal("old-db", File.ReadAllText(Path.Combine(now, "data", "library.db")));
        Assert.True(File.Exists(Path.Combine(now, "data", "thumbnails", "ab", "1.jpg")));
        Assert.True(File.Exists(Path.Combine(now, "data", "settings.json")));
        Assert.False(File.Exists(Path.Combine(now, "data", "error.log"))); // よけた起動の記録は消える
        Assert.False(Directory.Exists(Path.Combine(old, "data")));
        Assert.Empty(Directory.GetDirectories(now, "data-before-move-*"));
        Assert.Contains(Path.Combine(now, "data"), File.ReadAllText(Path.Combine(old, PreviousDataMover.MovedNoteName)));
    }

    [Fact]
    public void 前の版のファイルが開いたままなら移さず_何も変えない()
    {
        string old = MakeApp("ENJOYPC_MOVIES-1.0.0-win-x64", "1.0.0", withDb: true);
        string now = MakeApp("ENJOYPC_MOVIES-1.1.0-win-x64", "1.1.0", withDb: false);
        Directory.CreateDirectory(Path.Combine(now, "data"));
        File.WriteAllText(Path.Combine(now, "data", "error.log"), "log");
        var c = PreviousDataMover.FindPrevious(now, Own, ReadFake)!;

        PreviousDataMover.MoveResult r;
        string? error;
        // 前の版が開いている形（SQLite と同じく、消す・名前を変えるのは許さない開き方）
        using (new FileStream(Path.Combine(old, "data", "library.db"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite))
            r = PreviousDataMover.Move(c, now, out error);

        Assert.Equal(PreviousDataMover.MoveResult.Failed, r);
        Assert.NotNull(error);
        Assert.True(File.Exists(Path.Combine(old, "data", "library.db")));
        Assert.Equal("log", File.ReadAllText(Path.Combine(now, "data", "error.log"))); // よけたものは元に戻る
        Assert.Empty(Directory.GetDirectories(now, "data-before-move-*"));
        Assert.False(File.Exists(Path.Combine(old, PreviousDataMover.MovedNoteName)));
    }
}
