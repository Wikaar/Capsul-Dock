using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class GlassTests
{
    private static readonly ScreenBox Second = new(1920, 0, 1920, 1080);

    [Fact]
    public void FillCoversTheMonitorAndKeepsTheCentre()
    {
        ScreenBox r = GlassRules.Image(WallpaperFit.Fill, Second, 1000, 1000);
        Assert.Equal(new ScreenBox(1920, -420, 1920, 1920), r);
    }

    [Fact]
    public void FitLeavesBarsAndCenterKeepsTheSize()
    {
        Assert.Equal(new ScreenBox(1920 + 420, 0, 1080, 1080), GlassRules.Image(WallpaperFit.Fit, Second, 1000, 1000));
        Assert.Equal(new ScreenBox(1920 + 460, 40, 1000, 1000), GlassRules.Image(WallpaperFit.Center, Second, 1000, 1000));
    }

    [Fact]
    public void StretchAndTile()
    {
        Assert.Equal(Second, GlassRules.Image(WallpaperFit.Stretch, Second, 123, 456));
        Assert.Equal(new ScreenBox(1920, 0, 64, 32), GlassRules.Image(WallpaperFit.Tile, Second, 64, 32));
        Assert.Equal(Second, GlassRules.Image(WallpaperFit.Fill, Second, 0, 0)); // картинки нет
    }

    [Fact]
    public void LowElementKeepsAFlatMiddle()
    {
        (double rim, double bend) = GlassRules.Lens(900, 70, 1);
        Assert.True(rim * 2 < 70);
        Assert.True(bend > 0);
        Assert.Equal(0, GlassRules.Lens(900, 70, 0).Bend);
        Assert.True(double.IsFinite(GlassRules.Lens(0, 0, double.NaN).Bend));
    }

    [Fact]
    public void GlassIsNeverFullyClear()
    {
        Assert.True(GlassRules.TintAlpha(-5) > 0.1);
        Assert.True(GlassRules.TintAlpha(5) < 0.9);
    }
}
