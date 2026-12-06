using System;
using System.Linq;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class CapsHudLookTests
{
    [Theory]
    [InlineData(null, true)]
    [InlineData("", true)]
    [InlineData("cyber", true)]
    [InlineData("что-то новое", true)]
    [InlineData("space", false)]
    [InlineData(" Space ", false)]
    public void IsCyber_NewDesignByDefault_SpaceOnlyWhenChosen(string? style, bool cyber) =>
        Assert.Equal(cyber, CapsHudLook.IsCyber(style));

    [Fact]
    public void Config_DefaultsToCyber()
    {
        Assert.True(CapsHudLook.IsCyber(new CapsScreenConfig().Style));
    }

    [Theory]
    [InlineData(CapsHudMode.Idle, CapsHudLook.VideoIdle, "КАПСУЛЬ: ОЖИДАНИЕ")]
    [InlineData(CapsHudMode.Listening, CapsHudLook.VideoListen, "КАПСУЛЬ: СЛУШАЮ")]
    [InlineData(CapsHudMode.Thinking, CapsHudLook.VideoListen, "КАПСУЛЬ: ДУМАЮ")]
    [InlineData(CapsHudMode.Speaking, CapsHudLook.VideoSpeak, "КАПСУЛЬ: ГОВОРЮ")]
    [InlineData(CapsHudMode.Error, CapsHudLook.VideoIdle, "КАПСУЛЬ: СБОЙ")]
    public void Mode_PicksVideoAndLabel(CapsHudMode mode, string video, string label)
    {
        HudLook look = CapsHudLook.For(mode);
        Assert.Equal(video, look.Video);
        Assert.Equal(label, look.Label);
        Assert.True(look.Speed > 0);
    }

    [Fact]
    public void Idle_IsBlueNeon()
    {
        HudRgb a = CapsHudLook.For(CapsHudMode.Idle).Accent;
        Assert.True(a.B > 200 && a.G > 200 && a.R < 60);
    }

    [Fact]
    public void Listening_IsBrightWhiteBlue()
    {
        HudRgb a = CapsHudLook.For(CapsHudMode.Listening).Accent;
        Assert.True(a.R > 200 && a.G > 200 && a.B > 240);
    }

    [Fact]
    public void Speaking_IsRedNeon_AndFasterThanIdle()
    {
        HudLook s = CapsHudLook.For(CapsHudMode.Speaking);
        Assert.True(s.Accent.R > 240 && s.Accent.G < 80);
        Assert.True(s.Speed > CapsHudLook.For(CapsHudMode.Idle).Speed);
    }

    [Fact]
    public void EveryMode_UsesOneOfThreeVideos()
    {
        var videos = new[] { CapsHudLook.VideoIdle, CapsHudLook.VideoListen, CapsHudLook.VideoSpeak };
        foreach (CapsHudMode m in Enum.GetValues<CapsHudMode>())
            Assert.Contains(CapsHudLook.For(m).Video, videos);
    }

    [Theory]
    [InlineData(CapsHudLook.VideoIdle, 0.6)]
    [InlineData(CapsHudLook.VideoListen, 3.2)]
    [InlineData(CapsHudLook.VideoSpeak, 1.7)]
    public void LoopStart_SkipsIntroOnRepeat(string video, double start) =>
        Assert.Equal(start, CapsHudLook.LoopStart(video));

    [Fact]
    public void LoopStart_IsInsideEveryVideo()
    {
        // все ролики ~4.5–5 с: точка петли раньше конца с запасом
        foreach (string v in new[] { CapsHudLook.VideoIdle, CapsHudLook.VideoListen, CapsHudLook.VideoSpeak })
            Assert.InRange(CapsHudLook.LoopStart(v), 0.1, 4.0);
    }

    [Theory]
    [InlineData(CapsHudMode.Idle, "plate-idle.jpg")]
    [InlineData(CapsHudMode.Listening, "plate-listen.jpg")]
    [InlineData(CapsHudMode.Thinking, "plate-listen.jpg")]
    [InlineData(CapsHudMode.Speaking, "plate-speak.jpg")]
    [InlineData(CapsHudMode.Error, "plate-speak.jpg")]
    public void PlateFile_FollowsMode(CapsHudMode mode, string file)
    {
        Assert.Equal(file, CapsHudLook.PlateFile(mode));
        Assert.Contains(file, CapsHudLook.PlateFiles);
    }

    [Fact]
    public void PlateFit_FullHd_ScalesExactly()
    {
        var (k, ox, oy) = CapsHudLook.PlateFit(1920, 1080);
        Assert.Equal(1.5, k, 6);
        Assert.Equal(0, ox, 6);
        Assert.Equal(0, oy, 6);
    }

    [Fact]
    public void PlateFit_Ultrawide_FillsWidthAndCropsTopBottom()
    {
        var (k, ox, oy) = CapsHudLook.PlateFit(2560, 1080);
        Assert.Equal(2, k, 6);
        Assert.Equal(0, ox, 6);
        Assert.Equal((1080 - 1440) / 2.0, oy, 6);
    }

    [Fact]
    public void PlateFit_Portrait_FillsHeightAndCropsSides()
    {
        var (k, ox, oy) = CapsHudLook.PlateFit(1080, 1920);
        Assert.Equal(1920 / 720.0, k, 6);
        Assert.True(ox < 0);
        Assert.Equal(0, oy, 6);
    }

    [Fact]
    public void Spaced_PutsThinSpacesBetweenLetters()
    {
        Assert.Equal("К\u2009А\u2009П", CapsHudLook.Spaced("КАП"));
        Assert.Equal("A\u2009\u2002\u2009B", CapsHudLook.Spaced("A B"));
        Assert.Equal("", CapsHudLook.Spaced(""));
        Assert.Equal("Ж", CapsHudLook.Spaced("Ж"));
    }
}
