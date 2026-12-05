using System.Linq;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class CapsLayoutTests
{
    [Fact]
    public void Default_HasWeatherSystemMusic()
    {
        var d = CapsLayout.Default();
        Assert.Equal(new[] { "weather", "system", "music" }, d.Select(p => p.Kind).ToArray());
        Assert.Equal((0.03, 0.06), (d[0].X, d[0].Y));
        Assert.Equal((0.78, 0.06), (d[1].X, d[1].Y));
        Assert.Equal((0.40, 0.78), (d[2].X, d[2].Y));
    }

    [Fact]
    public void TryAdd_Duplicate_ReturnsFalse()
    {
        var d = CapsLayout.Default();
        Assert.False(CapsLayout.TryAdd(d, "music", out _));
        Assert.Equal(3, d.Count);
    }

    [Fact]
    public void TryAdd_New_PlacesInCenter()
    {
        var d = CapsLayout.Default();
        Assert.True(CapsLayout.TryAdd(d, "clock", out var p));
        Assert.Equal("clock", p.Kind);
        Assert.Equal((0.42, 0.40), (p.X, p.Y));
        Assert.Equal(4, d.Count);
    }

    [Fact]
    public void Remove_Existing_ReturnsTrue()
    {
        var d = CapsLayout.Default();
        Assert.True(CapsLayout.Remove(d, "weather"));
        Assert.DoesNotContain(d, p => p.Kind == "weather");
    }

    [Fact]
    public void Remove_Missing_ReturnsFalse()
    {
        var d = CapsLayout.Default();
        Assert.False(CapsLayout.Remove(d, "clock"));
        Assert.Equal(3, d.Count);
    }

    [Fact]
    public void Clamp_KeepsWidgetInside()
    {
        var (x, y) = CapsLayout.Clamp(0.95, -0.1, 0.2, 0.3);
        Assert.Equal(0.8, x, 9);
        Assert.Equal(0.0, y, 9);
    }

    [Fact]
    public void Clamp_WidgetLargerThanScreen_PinsToZero()
    {
        var (x, y) = CapsLayout.Clamp(0.5, 0.5, 1.4, 1.2);
        Assert.Equal(0.0, x, 9);
        Assert.Equal(0.0, y, 9);
    }
}

public class CapsDesktopWidgetsTests
{
    [Fact]
    public void ShouldHide_ModeOff_Shows() =>
        Assert.False(CapsDesktopWidgets.ShouldHide(enabled: false, monitorPresent: false, onCapsMonitor: false));

    [Fact]
    public void ShouldHide_OnCapsMonitor_Hides() =>
        Assert.True(CapsDesktopWidgets.ShouldHide(enabled: true, monitorPresent: true, onCapsMonitor: true));

    [Fact]
    public void ShouldHide_OtherMonitor_Shows() =>
        Assert.False(CapsDesktopWidgets.ShouldHide(enabled: true, monitorPresent: true, onCapsMonitor: false));

    // монитор Капс-экрана отключили или он уснул: виджеты не трогаем — иначе их перенесёт на рабочий монитор
    [Fact]
    public void ShouldHide_CapsMonitorMissing_LeavesAsIs() =>
        Assert.Null(CapsDesktopWidgets.ShouldHide(enabled: true, monitorPresent: false, onCapsMonitor: false));
}
