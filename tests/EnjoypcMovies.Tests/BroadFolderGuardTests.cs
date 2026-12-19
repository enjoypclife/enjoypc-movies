using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

/// <summary>「とても大きな場所」（ドライブのいちばん上・Windows・Program Files・ユーザーのフォルダー）を登録するとき、聞くための判定。</summary>
public sealed class BroadFolderGuardTests
{
    private static readonly string[] Special =
    {
        @"C:\Windows", @"C:\Program Files", @"C:\Program Files (x86)", @"C:\Users\user",
    };

    [Theory]
    [InlineData(@"C:\")]
    [InlineData(@"d:\")]
    [InlineData(@"C:\Windows")]
    [InlineData(@"c:\windows\")]
    [InlineData(@"C:\Program Files")]
    [InlineData(@"C:\Program Files (x86)")]
    [InlineData(@"C:\Users\user")]
    [InlineData(@"C:\Users\user\")]
    [InlineData(@"C:\Users\user\..\user")]
    public void 大きな場所は_聞く(string folder) =>
        Assert.True(BroadFolderGuard.IsBroad(folder, Special));

    [Theory]
    [InlineData(@"C:\Users\user\Videos")]
    [InlineData(@"C:\Users\username")]
    [InlineData(@"C:\Windows\Temp")]
    [InlineData(@"C:\Program Files\MyVideos")]
    [InlineData(@"D:\Movies")]
    [InlineData(@"C:\Videos")]
    [InlineData("")]
    [InlineData("   ")]
    public void ふつうのフォルダーは_聞かない(string folder) =>
        Assert.False(BroadFolderGuard.IsBroad(folder, Special));

    [Fact]
    public void この_PCの大きな場所の一覧に_Windowsとユーザーのフォルダーが入る()
    {
        var list = BroadFolderGuard.SpecialFolders();
        Assert.Contains(list, p => string.Equals(p.TrimEnd('\\'), Environment.GetFolderPath(Environment.SpecialFolder.Windows).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        Assert.True(BroadFolderGuard.IsBroad(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)));
        Assert.True(BroadFolderGuard.IsBroad(Path.GetPathRoot(Environment.SystemDirectory)!));
        Assert.False(BroadFolderGuard.IsBroad(Path.GetTempPath() + "enjoypc-guard-test"));
    }
}
