using System;
using CapsulDock.Services;
using CapsulDock.Services.Guard;
using Xunit;

namespace CapsulDock.Tests;

public class GuardTests
{
    /// <summary>Часы идут по [step] мс, компьютер не спит, Док молчит — вернуть, на какой секунде сторож счёл его зависшим.</summary>
    private static double HungAfter(HeartbeatWatch w, int step)
    {
        long t = 0;
        w.Step(t, t, beat: true);
        for (int i = 0; i < 1000; i++)
        {
            t += step;
            if (w.Step(t, t, beat: false) == GuardVerdict.Hung) return t / 1000.0;
        }
        return -1;
    }

    [Fact]
    public void SilentDockIsHungAfterTheLimit() => Assert.Equal(20, HungAfter(new HeartbeatWatch(), 1000));

    [Fact]
    public void BeatingDockIsNeverHung()
    {
        var w = new HeartbeatWatch();
        for (long t = 0; t < 600_000; t += 1000) Assert.Equal(GuardVerdict.Ok, w.Step(t, t, beat: true));
        Assert.False(w.Hung);
    }

    [Fact]
    public void SleepIsNotAHang()
    {
        var w = new HeartbeatWatch();
        w.Step(0, 0, true);
        for (int s = 1; s <= 19; s++) Assert.Equal(GuardVerdict.Ok, w.Step(s * 1000, s * 1000, false));
        // восемь часов сна: одни часы стояли, другие шли
        const long slept = 8 * 3600_000L;
        Assert.Equal(GuardVerdict.Ok, w.Step(20_000, 20_000 + slept, false));
        // после пробуждения у Дока снова полный срок
        for (int s = 21; s <= 39; s++) Assert.Equal(GuardVerdict.Ok, w.Step(s * 1000, s * 1000 + slept, false));
        Assert.Equal(GuardVerdict.Hung, w.Step(40_000, 40_000 + slept, false));
    }

    [Fact]
    public void LongPauseOfTheGuardItselfIsNotAHang()
    {
        // обе пары часов ушли вперёд разом (Windows не давала сторожу работать) — Док не виноват
        var w = new HeartbeatWatch();
        w.Step(0, 0, true);
        Assert.Equal(GuardVerdict.Ok, w.Step(60_000, 60_000, false));
        Assert.False(w.Hung);
    }

    [Fact]
    public void HungDockIsReportedOnceAndMayRecover()
    {
        var w = new HeartbeatWatch(TimeSpan.FromSeconds(2));
        w.Step(0, 0, true);
        w.Step(1000, 1000, false);
        Assert.Equal(GuardVerdict.Hung, w.Step(2000, 2000, false));
        Assert.Equal(GuardVerdict.Ok, w.Step(3000, 3000, false));
        Assert.Equal(GuardVerdict.Recovered, w.Step(4000, 4000, true));
        Assert.False(w.Hung);
    }

    [Fact]
    public void SnapshotSurvivesTheFile()
    {
        var saved = new TaskbarSnapshot(4242, true, TaskbarSnapshot.AutoHide, new[]
        {
            new GuardMonitor(new GuardRect(0, 0, 2560, 1440), new GuardRect(0, 0, 2560, 1392)),
            new GuardMonitor(new GuardRect(-1920, 100, 0, 1180), new GuardRect(-1920, 100, 0, 1132)),
        });
        TaskbarSnapshot read = TaskbarSnapshot.Read(saved.Write().Replace("\n", "\r\n"))!;
        Assert.Equal((4242, true, TaskbarSnapshot.AutoHide), (read.Pid, read.Hidden, read.State));
        Assert.Equal(saved.Monitors, read.Monitors);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pid=12\n")]
    [InlineData("pid=abc\nstate=1\n")]
    [InlineData("pid=12\nstate=99\n")]
    [InlineData("\0\0\0\0\0\0")]
    public void BrokenSnapshotIsRejected(string text) => Assert.Null(TaskbarSnapshot.Read(text));

    [Fact]
    public void BrokenMonitorLineIsSkipped()
    {
        TaskbarSnapshot s = TaskbarSnapshot.Read("pid=1\nstate=0\nmonitor=0,0,100,100|0,0,100\nmonitor=0,0,10,10|0,0,10,8\n")!;
        Assert.Single(s.Monitors);
    }

    [Fact]
    public void WorkAreaIsReturnedOnlyToTheSameMonitor()
    {
        var bounds = new GuardRect(0, 0, 1920, 1080);
        var work = new GuardRect(0, 0, 1920, 1032);
        var s = new TaskbarSnapshot(1, true, 0, new[] { new GuardMonitor(bounds, work) });
        Assert.Equal(work, s.WorkFor(bounds, current: bounds));
        Assert.Null(s.WorkFor(bounds, current: work)); // уже на месте
        Assert.Null(s.WorkFor(new GuardRect(0, 0, 2560, 1440), current: bounds)); // разрешение сменили
    }
}

public class DockPanelRulesTests
{
    private static readonly ScreenBox Work = new(0, 0, 1920, 1080);

    [Fact]
    public void PanelStandsAboveTheDockOverTheEyes()
    {
        (double x, double y) = DockPanelRules.Place(new ScreenBox(900, 1000, 100, 70), Work, 460, 620, 10);
        Assert.Equal((720, 370), (x, y));
    }

    [Fact]
    public void PanelStaysOnTheMonitorWhereItWasAsked()
    {
        var second = new ScreenBox(1920, 0, 1280, 1024);
        (double x, double y) = DockPanelRules.Place(new ScreenBox(1930, 950, 60, 70), second, 460, 620, 10);
        Assert.Equal((1930, 320), (x, y));
        (x, _) = DockPanelRules.Place(new ScreenBox(3150, 950, 60, 70), second, 460, 620, 10);
        Assert.Equal(3200 - 460 - 10, x);
    }

    [Fact]
    public void DockAtTheTopOpensThePanelBelow()
    {
        (_, double y) = DockPanelRules.Place(new ScreenBox(900, 5, 100, 70), Work, 460, 620, 10);
        Assert.Equal(85, y);
    }

    [Fact]
    public void PanelTallerThanTheScreenKeepsItsTopVisible()
    {
        (_, double y) = DockPanelRules.Place(new ScreenBox(900, 1000, 100, 70), Work, 460, 1400, 10);
        Assert.Equal(10, y);
    }
}
