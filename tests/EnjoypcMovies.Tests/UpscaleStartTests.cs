using System.Text.Json;
using System.Text.Json.Serialization;
using EnjoypcMovies.Services;
using Xunit;

namespace EnjoypcMovies.Tests;

public class UpscaleStartTests
{
    private static readonly JsonSerializerOptions Opt = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals, Converters = { new JsonStringEnumConverter() } };

    [Fact]
    public void OldSettingsFile_StartsWithTheFixedMode()
    {
        // 古い設定ファイルには新しい項目がない：最後に選んだものがまだ無いので、設定で決めたものを使う。
        var s = JsonSerializer.Deserialize<AppSettings>("{\"DefaultUpscaleMode\":\"Anime4K\"}", Opt)!;
        Assert.Equal(UpscaleStartKind.Last, s.UpscaleStart);
        Assert.Null(s.LastUpscaleMode);
        Assert.Equal(UpscaleMode.Anime4K, s.StartUpscaleMode);
    }

    [Fact]
    public void LastMode_IsUsedWhenSet_AndFixedWinsWhenChosen()
    {
        var s = new AppSettings { DefaultUpscaleMode = UpscaleMode.Sharpness, LastUpscaleMode = UpscaleMode.RealLife4K };
        Assert.Equal(UpscaleMode.RealLife4K, s.StartUpscaleMode);
        s.UpscaleStart = UpscaleStartKind.Fixed;
        Assert.Equal(UpscaleMode.Sharpness, s.StartUpscaleMode);
    }

    [Fact]
    public void RoundTrip_KeepsTheValues_AndDoesNotWriteTheComputedProperty()
    {
        var s = new AppSettings { UpscaleStart = UpscaleStartKind.Fixed, LastUpscaleMode = UpscaleMode.Off };
        string json = JsonSerializer.Serialize(s, Opt);
        Assert.DoesNotContain("StartUpscaleMode", json);
        var back = JsonSerializer.Deserialize<AppSettings>(json, Opt)!;
        Assert.Equal(UpscaleStartKind.Fixed, back.UpscaleStart);
        Assert.Equal(UpscaleMode.Off, back.LastUpscaleMode);
    }
}
