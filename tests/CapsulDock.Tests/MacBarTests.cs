using System;
using System.Linq;
using CapsulDock.Services;
using Xunit;

namespace CapsulDock.Tests;

public class GenieMathTests
{
    private static readonly GenieBox Win = new(100, 50, 1100, 750);
    private static readonly GenieBox Icon = new(900, 1000, 960, 1060);

    [Theory]
    [InlineData(GenieMath.Genie)]
    [InlineData(GenieMath.Scale)]
    public void At_start_the_window_is_untouched(string effect)
    {
        foreach (double v in new[] { 0, 0.3, 1 })
        {
            GenieRow r = GenieMath.Row(effect, 0, v, Win, Icon);
            Assert.Equal(100, r.Left, 6);
            Assert.Equal(1100, r.Right, 6);
            Assert.Equal(50 + 700 * v, r.Y, 6);
        }
    }

    [Theory]
    [InlineData(GenieMath.Genie)]
    [InlineData(GenieMath.Scale)]
    public void At_the_end_everything_is_inside_the_icon(string effect)
    {
        foreach (double v in new[] { 0, 0.5, 1 })
        {
            GenieRow r = GenieMath.Row(effect, 1, v, Win, Icon);
            Assert.Equal(900, r.Left, 6);
            Assert.Equal(960, r.Right, 6);
            Assert.InRange(r.Y, 1000, 1060);
        }
    }

    [Fact]
    public void Genie_narrows_the_side_near_the_icon_first()
    {
        GenieRow top = GenieMath.Row(GenieMath.Genie, 0.3, 0, Win, Icon), bottom = GenieMath.Row(GenieMath.Genie, 0.3, 1, Win, Icon);
        Assert.True(bottom.Right - bottom.Left < (top.Right - top.Left) * 0.7);
    }

    [Theory]
    [InlineData(1000, 1060)] // док внизу
    [InlineData(-200, -140)] // док наверху
    [InlineData(700, 760)]   // окно заходит под док
    public void Rows_keep_their_order_and_never_jump(double iconTop, double iconBottom)
    {
        var icon = new GenieBox(900, iconTop, 960, iconBottom);
        double[]? before = null;
        for (int step = 0; step <= 100; step++)
        {
            double[] y = Enumerable.Range(0, 41).Select(i => GenieMath.Row(GenieMath.Genie, step / 100.0, i / 40.0, Win, icon).Y).ToArray();
            for (int i = 1; i < y.Length; i++) Assert.True(y[i] >= y[i - 1] - 1e-6, $"t={step} строка {i}");
            if (before != null)
                for (int i = 0; i < y.Length; i++) Assert.True(Math.Abs(y[i] - before[i]) < 45, $"рывок t={step} строка {i}");
            before = y;
        }
    }

    [Fact]
    public void Dock_above_the_window_mirrors_the_picture()
    {
        var icon = new GenieBox(500, -200, 560, -140);
        GenieRow top = GenieMath.Row(GenieMath.Genie, 0.3, 0, Win, icon), bottom = GenieMath.Row(GenieMath.Genie, 0.3, 1, Win, icon);
        Assert.True(top.Right - top.Left < bottom.Right - bottom.Left);
    }
}

public class DockClickRulesTests
{
    private static readonly IntPtr A = new(1), B = new(2), C = new(3), Other = new(99);
    private static DockClickWindow W(IntPtr h, bool min = false) => new(h, min);

    [Fact]
    public void Front_window_is_minimized()
    {
        DockClickPlan p = DockClickRules.Decide(new[] { W(A) }, A, true, true);
        Assert.Equal(DockClickKind.Minimize, p.Kind);
        Assert.Equal(new[] { A }, p.Windows);
    }

    [Fact]
    public void Setting_off_leaves_the_window_open() =>
        Assert.Equal(DockClickKind.Show, DockClickRules.Decide(new[] { W(A) }, A, false, true).Kind);

    [Fact]
    public void Window_behind_others_comes_forward_first() =>
        Assert.Equal(DockClickKind.Show, DockClickRules.Decide(new[] { W(A) }, Other, true, true).Kind);

    [Fact]
    public void Several_windows_are_minimized_together_and_come_back_together()
    {
        DockClickPlan p = DockClickRules.Decide(new[] { W(A), W(B), W(C, true) }, A, true, true);
        Assert.Equal(DockClickKind.Minimize, p.Kind);
        Assert.Equal(new[] { B, A }, p.Windows);
        DockClickPlan back = DockClickRules.Decide(new[] { W(A, true), W(B, true), W(C, true) }, Other, true, true, p.Windows);
        Assert.Equal(DockClickKind.Show, back.Kind);
        Assert.Equal(new[] { B, A }, back.Windows);
    }

    [Fact]
    public void Several_windows_can_be_switched_in_turn()
    {
        Assert.Equal(new[] { B }, DockClickRules.Decide(new[] { W(A), W(B) }, A, true, false).Windows);
        Assert.Equal(new[] { A }, DockClickRules.Decide(new[] { W(A), W(B) }, B, true, false).Windows);
        Assert.Equal(new[] { B }, DockClickRules.Decide(new[] { W(A), W(B) }, A, false, true).Windows);
    }

    [Fact]
    public void Closed_windows_are_forgotten() =>
        Assert.Equal(new[] { A }, DockClickRules.Decide(new[] { W(A, true) }, Other, true, true, new[] { B }).Windows);

    [Fact]
    public void Minimized_window_is_not_front_even_if_Windows_says_so() =>
        Assert.Equal(DockClickKind.Show, DockClickRules.Decide(new[] { W(A, true) }, A, true, true).Kind);
}

public class TopBarRulesTests
{
    [Theory]
    [InlineData("&Файл", "Файл", "")]
    [InlineData("Со&хранить\tCtrl+S", "Сохранить", "Ctrl+S")]
    [InlineData("R&&D", "R&D", "")]
    [InlineData("File(&F)", "File", "")]
    [InlineData("Вид (x)", "Вид (x)", "")]
    [InlineData(null, "", "")]
    public void Menu_text_is_cleaned(string? raw, string text, string gesture) =>
        Assert.Equal((text, gesture), TopBarRules.MenuText(raw));

    [Fact]
    public void Clock_reads_like_macos()
    {
        var t = new DateTime(2026, 12, 22, 16, 46, 5);
        Assert.Equal("Вт 22 дек  16:46", TopBarRules.Clock(t, true, false));
        Assert.Equal("16:46:05", TopBarRules.Clock(t, false, true));
    }

    [Theory]
    [InlineData(0, false, 0xE850)]
    [InlineData(100, false, 0xE83F)]
    [InlineData(52, false, 0xE855)]
    [InlineData(100, true, 0xEA93)]
    [InlineData(90, true, 0xE83E)]
    [InlineData(50, true, 0xE85F)]
    public void Battery_glyph(int percent, bool charging, int code) =>
        Assert.Equal(((char)code).ToString(), TopBarRules.BatteryGlyph(percent, charging));

    [Fact]
    public void Halves_cover_the_monitor_without_a_gap()
    {
        var l = TopBarRules.Place(WindowPlace.Left, 10, 28, 1921, 1000, 0, 0);
        var r = TopBarRules.Place(WindowPlace.Right, 10, 28, 1921, 1000, 0, 0);
        Assert.Equal(l.x + l.w, r.x);
        Assert.Equal(10 + 1921, r.x + r.w);
    }

    [Fact]
    public void Center_keeps_the_size_but_fits_the_monitor()
    {
        Assert.Equal((500, 250, 1000, 500), TopBarRules.Place(WindowPlace.Center, 0, 0, 2000, 1000, 1000, 500));
        Assert.Equal((0, 0, 800, 600), TopBarRules.Place(WindowPlace.Center, 0, 0, 800, 600, 3000, 3000));
    }

    [Fact]
    public void Underscore_survives_the_menu() => Assert.Equal("a__b", TopBarRules.Escape("a_b"));
}
