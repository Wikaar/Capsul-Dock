using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

/// <summary>Микшер громкости: какая дорожка — музыка и что делать с громкостью, пока музыка только включается.</summary>
public class MixerRulesTests
{
    private const string Zero = @"dev|\Device\CapsulDock.exe%b{00000000-0000-0000-0000-000000000000}";
    private const string Own = @"dev|\Device\CapsulDock.exe%b{5E1C2A52-0000-4000-8000-000000000001}";

    private static MixerTrack T(string instance, string id, string label = "", bool active = true) => new(instance, id, label, active);

    [Fact]
    public void Music_FoundAtOnce_WhileVoiceSpeaks() =>
        Assert.Equal("m", MixerRules.FindMusic(new[] { T("v", Zero), T("m", Own) }, new[] { "v" })?.Instance);

    [Fact]
    public void Voice_IsNeverMusic() => Assert.Null(MixerRules.FindMusic(new[] { T("v", Zero) }, System.Array.Empty<string>()));

    [Fact]
    public void Silent_OrLabeled_Skipped() =>
        Assert.Null(MixerRules.FindMusic(new[] { T("a", Own, active: false), T("b", Own, MixerRules.VoiceLabel) }, System.Array.Empty<string>()));

    [Fact]
    public void Two_TakesTheNewOne() =>
        Assert.Equal("new", MixerRules.FindMusic(new[] { T("old", Own), T("new", Own) }, new[] { "old" })?.Instance);

    [Fact]
    public void Two_BothNew_NotSure() =>
        Assert.Null(MixerRules.FindMusic(new[] { T("a", Own), T("b", Own) }, System.Array.Empty<string>()));

    [Fact]
    public void Resumed_OldTrack_IsMusic() =>
        Assert.Equal("m", MixerRules.FindMusic(new[] { T("m", Own) }, new[] { "m" })?.Instance);

    [Theory]
    [InlineData("yandex", MusicSource.Own)]
    [InlineData("radio", MusicSource.Own)]
    [InlineData("youtube", MusicSource.Web)]
    [InlineData("spotify", MusicSource.Other)]
    [InlineData(null, MusicSource.Other)]
    public void Source(string? key, MusicSource source) => Assert.Equal(source, MixerRules.SourceOf(key));

    [Fact]
    public void Pending_StepsAddUp_LevelWins()
    {
        PendingVolume p = MixerRules.Merge(null, null, -0.1f, null);
        p = MixerRules.Merge(p, null, -0.1f, null);
        Assert.Equal(-0.2f, p.Delta!.Value, 3);
        p = MixerRules.Merge(p, 0.2f, null, null);
        Assert.Equal((0.2f, (float?)null), (p.Level!.Value, p.Delta));
        p = MixerRules.Merge(p, null, 0.1f, null);
        Assert.Equal(0.3f, p.Level!.Value, 3);
        Assert.Contains("30%", MixerRules.Describe(p));
    }

    [Fact]
    public void Pending_MuteKeepsLevel()
    {
        PendingVolume p = MixerRules.Merge(MixerRules.Merge(null, 0.4f, null, null), null, null, true);
        Assert.Equal((0.4f, true), (p.Level!.Value, p.Mute!.Value));
        Assert.Contains("без звука", MixerRules.Describe(p));
    }
}
