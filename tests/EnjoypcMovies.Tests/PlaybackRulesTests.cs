using System.Text.Json;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class PlaybackRulesTests
{
    [Theory]
    [InlineData(0, 1000, false)]      // 前の位置がない
    [InlineData(4.9, 1000, false)]    // 5 秒より前は最初から
    [InlineData(5, 1000, true)]
    [InlineData(5, 35, false)]        // 終わりの 30 秒の中（ちょうど 30 秒前も最初から）
    [InlineData(5, 35.1, true)]
    [InlineData(970, 1000, false)]
    [InlineData(969, 1000, true)]
    [InlineData(100, 0, false)]       // 長さが分からない
    [InlineData(double.NaN, 1000, false)]
    [InlineData(100, double.PositiveInfinity, false)]
    public void ShouldResume_UsesSameRuleAsBefore(double resume, double duration, bool expected)
        => Assert.Equal(expected, PlaybackRules.ShouldResume(resume, duration));

    [Fact]
    public void StartPosition_ResumesFromListWithoutAsking()
        => Assert.Equal((120.0, true), PlaybackRules.StartPosition(0, allowResume: true, resumePositionSec: 120, durationSec: 600));

    [Fact]
    public void StartPosition_SceneClickKeepsItsPosition()
        => Assert.Equal((42.0, false), PlaybackRules.StartPosition(42, allowResume: false, resumePositionSec: 120, durationSec: 600));

    [Fact]
    public void StartPosition_SceneClickIgnoresResumeEvenIfAllowed()
        => Assert.Equal((42.0, false), PlaybackRules.StartPosition(42, allowResume: true, resumePositionSec: 120, durationSec: 600));

    [Fact]
    public void StartPosition_ExternalPlayerOrNoResumeStartsAtZero()
        => Assert.Equal((0.0, false), PlaybackRules.StartPosition(0, allowResume: false, resumePositionSec: 120, durationSec: 600));

    [Fact]
    public void StartPosition_NearTheEndStartsOver()
        => Assert.Equal((0.0, false), PlaybackRules.StartPosition(0, allowResume: true, resumePositionSec: 590, durationSec: 600));

    [Fact]
    public void ParkedPlayer_IsClosedAfterTenMinutes()
        => Assert.Equal(TimeSpan.FromMinutes(10), PlaybackRules.ParkedPlayerLifetime);

    [Fact]
    public void PreparePlayerInAdvance_IsOnByDefault_AlsoForOldSettingsFiles()
    {
        Assert.True(new AppSettings().PreparePlayerInAdvance);
        var old = JsonSerializer.Deserialize<AppSettings>("{\"DefaultVolume\": 50}");
        Assert.NotNull(old);
        Assert.True(old!.PreparePlayerInAdvance);
        var off = JsonSerializer.Deserialize<AppSettings>("{\"PreparePlayerInAdvance\": false}");
        Assert.False(off!.PreparePlayerInAdvance);
    }

    [Fact]
    public void MpvCache_IsUnderDataFolder()
        => Assert.Equal(Path.Combine(@"X:\app\data", "cache", "mpv"), AppPaths.MpvCacheDirFor(@"X:\app\data"));
}
