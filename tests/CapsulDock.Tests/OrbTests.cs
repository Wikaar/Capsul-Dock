using System;
using System.IO;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class OrbTests
{
    // ---------- голова: те же точки, что в макете (числа получены запуском orb.js) ----------

    [Fact]
    public void Head_IsTheApprovedOne()
    {
        Assert.Equal(6069, OrbHead.Fine.Length);
        Assert.Equal(2078, OrbHead.Coarse.Length);
        Near(OrbHead.Fine[0], -0.024525, -0.595609, 0.067148, 0.7215, 1.064437, 0.313163);
        Near(OrbHead.Fine[3000], -0.059996, 0.043402, 0.20748, 0.816305, 0.976711, 0);
        Near(OrbHead.Fine[^1], 0.205663, 0.503624, 0.358118, 0.898612, 0.8, 0.6);
        Near(OrbHead.Coarse[1000], 0.223459, 0.08502, 0.108303, 0.778556, 0.818989, 0.620326);
    }

    private static void Near(OrbDot d, params double[] want)
    {
        double[] got = { d.X, d.Y, d.Z, d.Light, d.Size, d.White };
        for (int i = 0; i < got.Length; i++) Assert.Equal(want[i], got[i], 0.000002);
    }

    // ---------- движение ----------

    private static OrbMotion Run(CorePhase phase, double seconds, double level = 0, double fps = 60, OrbMotion? m = null)
    {
        m ??= new OrbMotion();
        for (int i = 0; i < seconds * fps; i++) m.Step(1 / fps, phase, level);
        return m;
    }

    [Fact]
    public void Thinking_MatchesMockup()
    {
        OrbMotion m = Run(CorePhase.Thinking, 2);
        Assert.Equal(1, m.Scan, 0.001);
        Assert.Equal(-0.48, m.ScanY, 0.001);
        Assert.Equal(0.11207, m.Yaw, 0.0005);
        Assert.Equal(0.04997, m.Pitch, 0.0005);
        Assert.Equal(0, m.Strip);
        Assert.Equal(0, m.Line);
    }

    [Fact]
    public void Speaking_LinePassesInTwoSeconds_AndStripIsAboutHalfCircle()
    {
        OrbMotion m = Run(CorePhase.Speaking, 1.5, level: 1);
        Assert.Equal(0.045, m.LineY, 0.001);
        Assert.Equal(1, m.Line, 0.01);
        Assert.Equal(1.67, m.StripHalfAngle, 0.01);
        Assert.Equal(0, m.Scan);
        double y = m.LineY;
        Run(CorePhase.Speaking, 2, 1, 60, m);
        Assert.Equal(y, m.LineY, 0.001);
    }

    [Fact]
    public void Listening_HeadFreezes_StripFollowsVolume()
    {
        OrbMotion quiet = Run(CorePhase.Listening, 3), loud = Run(CorePhase.Listening, 3, level: 1);
        Assert.Equal(0, quiet.Yaw, 0.001);
        Assert.Equal(.35, quiet.StripHalfAngle, 0.01);
        Assert.Equal(.8, loud.StripHalfAngle, 0.01);
        Assert.Equal(0, loud.Line);
    }

    [Fact]
    public void Idle_TurnsSlowly_WithoutStrip_AndSettlesAfterTalk()
    {
        OrbMotion m = Run(CorePhase.Speaking, 1, 1);
        Assert.False(m.Settled);
        Run(CorePhase.Idle, 2, 1, 60, m);
        Assert.True(m.Settled);
        double yaw = m.Yaw;
        Run(CorePhase.Idle, 1, 0, 10, m);
        Assert.NotEqual(yaw, m.Yaw);
        Assert.True(Math.Abs(m.Yaw - yaw) < .08);
    }

    [Fact]
    public void Motion_DoesNotDependOnFrameRate()
    {
        OrbMotion a = Run(CorePhase.Speaking, 1, .5, 60), b = Run(CorePhase.Speaking, 1, .5, 30);
        Assert.Equal(a.Strip, b.Strip, 0.0001);
        Assert.Equal(a.Level, b.Level, 0.0001);
        Assert.Equal(a.Yaw, b.Yaw, 0.002);
        a.Step(double.NaN, CorePhase.Speaking, double.NaN);
        a.Step(100, CorePhase.Speaking, double.NaN);
        Assert.InRange(a.Level, 0, 1);
    }

    // ---------- рисовка ----------

    [Theory]
    [InlineData(192)]
    [InlineData(96)]
    [InlineData(48)]
    public void Raster_DrawsHeadInsideCircle_AndClearsOldFrame(int radius)
    {
        int size = radius * 2;
        var px = new byte[size * size * 4];
        Array.Fill(px, (byte)255);
        new OrbRaster().Draw(px, size, radius, new OrbMotion());
        long left = 0, right = 0, lit = 0;
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                int at = (y * size + x) * 4;
                if (px[at + 3] == 0) continue;
                double dx = x + .5 - radius, dy = y + .5 - radius;
                Assert.True(dx * dx + dy * dy < radius * radius);
                Assert.True(px[at] <= px[at + 3] && px[at + 1] <= px[at + 3] && px[at + 2] <= px[at + 3]);
                lit++;
                if (dx < 0) left += px[at + 2]; else right += px[at + 2];
            }
        Assert.InRange(lit, size * size * .05, size * size * .3);
        Assert.True(right > left * 1.5, "справа голова почти белая, слева синяя");
        if (Environment.GetEnvironmentVariable("ORB_DUMP") is { Length: > 0 } dir) File.WriteAllBytes(Path.Combine(dir, $"head-{radius}.bgra"), px);
    }

    // ---------- размер ----------

    [Theory]
    [InlineData(4, OrbAskKind.Smaller, 2)]
    [InlineData(2, OrbAskKind.Larger, 3)]
    [InlineData(1.5, OrbAskKind.Smaller, 1)]
    [InlineData(1, OrbAskKind.Smaller, 1)]
    [InlineData(4, OrbAskKind.Larger, 6)]
    [InlineData(5, OrbAskKind.Larger, 6)]
    [InlineData(1.3, OrbAskKind.Normal, 4)]
    [InlineData(double.NaN, OrbAskKind.Smaller, 2)]
    public void Resize_HalfStepsWithinLimits(double from, OrbAskKind ask, double want) => Assert.Equal(want, OrbRules.Resize(from, ask), 6);

    [Theory]
    [InlineData(92.6, 1, 92.6)]
    [InlineData(163, 1.5, 163)]
    [InlineData(0, 1.5, 144)]
    [InlineData(double.NaN, 1, 96)]
    [InlineData(12, 1.25, 120)]
    [InlineData(2000, 0, 96)]
    public void Inch_IsRealOrNinetySixByScale(double raw, double scale, double want) => Assert.Equal(want, OrbRules.PixelsPerInch(raw, scale), 6);

    // ---------- место ----------

    private static readonly OrbArea Screen = OrbRules.Area(new OrbArea(0, 0, 1920, 1040), 28, 1);

    [Fact]
    public void Area_StaysBelowTopBar()
    {
        Assert.Equal(new OrbArea(10, 38, 1910, 1030), Screen);
        // Windows уже вычла панель из рабочей области
        Assert.Equal(38, OrbRules.Area(new OrbArea(0, 28, 1920, 1040), 28, 1).Top);
    }

    [Theory]
    [InlineData(OrbSpot.TopLeft)]
    [InlineData(OrbSpot.TopRight)]
    [InlineData(OrbSpot.BottomLeft)]
    [InlineData(OrbSpot.BottomRight)]
    public void Corner_StaysCornerForAnySize(OrbSpot spot)
    {
        foreach (double inches in new[] { 1, 2, 4, 6.0 })
        {
            OrbPlace p = OrbRules.Put(spot, OrbRules.Diameter(inches, 96, Screen), Screen);
            Assert.Equal(spot, OrbRules.SpotAt(p, Screen, 1));
            Inside(p, Screen);
        }
    }

    private static void Inside(OrbPlace p, OrbArea a) =>
        Assert.True(p.X >= a.Left && p.Y >= a.Top && p.X + p.Size <= a.Right && p.Y + p.Size <= a.Bottom, $"{p} вне {a}");

    [Fact]
    public void Center_IsNotACorner()
    {
        OrbPlace p = OrbRules.Put(OrbSpot.Center, 384, Screen);
        Assert.Equal(960, p.CenterX);
        Assert.Equal(534, p.CenterY);
        Assert.Equal(OrbSpot.None, OrbRules.SpotAt(p, Screen, 1));
    }

    [Theory]
    [InlineData(-500, -500)]
    [InlineData(5000, 5000)]
    [InlineData(960, 0)]
    public void Drag_NeverLeavesScreen(double x, double y) => Inside(OrbRules.Around(x, y, 384, Screen), Screen);

    [Fact]
    public void SmallScreen_LimitsDiameter()
    {
        OrbArea small = OrbRules.Area(new OrbArea(0, 0, 800, 480), 28, 1);
        double d = OrbRules.Diameter(6, 96, small);
        Assert.Equal(small.Height, d);
        Inside(OrbRules.Put(OrbSpot.BottomRight, d, small), small);
    }

    [Theory]
    [InlineData(384)]
    [InlineData(192)]
    [InlineData(97.5)]
    public void Frame_IsRound_AndStripAppearsOnlyInTalk(double diameter)
    {
        var frame = new OrbFrame();
        var motion = new OrbMotion();
        frame.Draw(diameter, motion);
        int size = frame.Size, mid = size / 2, top = (int)(mid - diameter / 2 * .99);
        byte Alpha(int x, int y) => frame.Pixels[(y * size + x) * 4 + 3];
        byte Blue(int x, int y) => frame.Pixels[(y * size + x) * 4];
        Assert.Equal(0, Alpha(1, 1)); // за кругом прозрачно — щелчки проходят
        Assert.Equal(0, Alpha(size - 2, size - 2));
        Assert.InRange(Alpha(mid, mid - (int)(diameter * .4)), 240, 255);
        Assert.InRange(Blue(mid, top + 1), 0, 90);

        for (int i = 0; i < 100; i++) motion.Step(.016, CorePhase.Speaking, 1);
        frame.Draw(diameter, motion);
        Assert.InRange(Blue(mid, top + 1), 200, 255);
        for (int i = 0; i < 300; i++) motion.Step(.016, CorePhase.Idle, 0);
        frame.Draw(diameter, motion);
        Assert.InRange(Blue(mid, top + 1), 0, 90);
    }

    [Fact]
    public void Shadow_FadesToNothing()
    {
        byte[] px = OrbFrame.Shadow(200, out int size);
        Assert.Equal(size * size * 4, px.Length);
        Assert.Equal(0, px[3]);
        Assert.InRange(px[(size / 2 * size + 1) * 4 + 3], 0, 3);
        Assert.InRange(px[(size / 2 * size + size / 2) * 4 + 3], 138, 142);
    }

    [Fact]
    public void Frames_AreRareWhenIdle_AndStopWithoutIdleMotion()
    {
        Assert.Equal(100, OrbRules.FrameInterval(CorePhase.Idle, settled: true, moving: false, idleMotion: true));
        Assert.Equal(0, OrbRules.FrameInterval(CorePhase.Idle, true, false, idleMotion: false));
        Assert.Equal(16, OrbRules.FrameInterval(CorePhase.Idle, true, moving: true, false));
        Assert.Equal(16, OrbRules.FrameInterval(CorePhase.Idle, settled: false, false, false));
        Assert.Equal(16, OrbRules.FrameInterval(CorePhase.Speaking, false, false, true));
    }

    // ---------- просьбы ----------

    [Theory]
    [InlineData("уменьшись")]
    [InlineData("Уменьшиться.")]
    [InlineData("стань меньше")]
    [InlineData("стань ещё поменьше, пожалуйста")]
    [InlineData("шарик, уменьшись")]
    [InlineData("уменьши шарик")]
    public void Ask_Smaller(string t) => Assert.Equal(new OrbAsk(OrbAskKind.Smaller), OrbRules.Parse(t));

    [Theory]
    [InlineData("увеличься")]
    [InlineData("увеличиться")]
    [InlineData("стань больше")]
    [InlineData("сделай шарик побольше")]
    [InlineData("увеличь шарик")]
    public void Ask_Larger(string t) => Assert.Equal(new OrbAsk(OrbAskKind.Larger), OrbRules.Parse(t));

    [Theory]
    [InlineData("обычный размер")]
    [InlineData("верни обычный размер")]
    [InlineData("вернись к обычному размеру")]
    [InlineData("стань обычного размера")]
    [InlineData("стандартный размер")]
    public void Ask_Normal(string t) => Assert.Equal(new OrbAsk(OrbAskKind.Normal), OrbRules.Parse(t));

    [Theory]
    [InlineData("в угол", OrbSpot.BottomRight)]
    [InlineData("перейди в угол", OrbSpot.BottomRight)]
    [InlineData("переместиться в угол экрана", OrbSpot.BottomRight)]
    [InlineData("в правый угол", OrbSpot.BottomRight)]
    [InlineData("в левый угол", OrbSpot.BottomLeft)]
    [InlineData("встань в левый верхний угол", OrbSpot.TopLeft)]
    [InlineData("в верхний правый угол", OrbSpot.TopRight)]
    [InlineData("в верхний угол слева", OrbSpot.TopLeft)]
    [InlineData("переместись в нижний левый угол", OrbSpot.BottomLeft)]
    [InlineData("в центр", OrbSpot.Center)]
    [InlineData("перейди в центр экрана", OrbSpot.Center)]
    [InlineData("встань по центру", OrbSpot.Center)]
    public void Ask_Move(string t, OrbSpot want) => Assert.Equal(new OrbAsk(OrbAskKind.Move, want), OrbRules.Parse(t));

    [Theory]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("уменьши громкость")]
    [InlineData("увеличь яркость")]
    [InlineData("сделай музыку меньше")]
    [InlineData("открой центр управления")]
    [InlineData("перейди в центр управления")]
    [InlineData("в центре города есть кафе")]
    [InlineData("поставь окно в левый угол")]
    [InlineData("какой размер у файла")]
    [InlineData("больше")]
    public void Ask_OtherPhrasesAreNotForOrb(string? t) => Assert.Null(OrbRules.Parse(t));

    [Theory]
    [InlineData("smaller", OrbAskKind.Smaller, OrbSpot.None)]
    [InlineData("corner", OrbAskKind.Move, OrbSpot.BottomRight)]
    [InlineData("top_left", OrbAskKind.Move, OrbSpot.TopLeft)]
    [InlineData("в левый угол", OrbAskKind.Move, OrbSpot.BottomLeft)]
    public void Ask_FromTool(string action, OrbAskKind kind, OrbSpot spot) => Assert.Equal(new OrbAsk(kind, spot), OrbRules.FromTool(action));
}
