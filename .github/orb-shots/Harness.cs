using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using CapsulDock.Services;
using CapsulDock.Views;
using SD = System.Drawing;

namespace CapsulDock;

internal static class OrbHarness
{
    [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] static extern void mouse_event(uint f, int x, int y, uint d, IntPtr e);
    static readonly string Out = Environment.GetEnvironmentVariable("ORB_SHOTS")!;
    static readonly List<string> Report = new();
    const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Public;

    static void Say(string s) { Report.Add(s); File.WriteAllLines(Path.Combine(Out, "report.txt"), Report); }
    static object? Get(object o, string n) => o.GetType().GetField(n, F)!.GetValue(o);
    static OrbWindow? Orb => (OrbWindow?)typeof(OrbWindow).GetField("_instance", F)!.GetValue(null);
    static OrbPlace Place => (OrbPlace)Get(Orb!, "_place")!;

    static void Shot(string name, int x, int y, int w, int h)
    {
        using var b = new SD.Bitmap(w, h);
        using (var g = SD.Graphics.FromImage(b)) g.CopyFromScreen(x, y, 0, 0, b.Size);
        b.Save(Path.Combine(Out, name + ".png"));
    }
    static void Full(string name)
    {
        var r = System.Windows.Forms.Screen.PrimaryScreen!.Bounds;
        Shot(name, r.X, r.Y, r.Width, r.Height);
    }
    static async Task Click(double x, double y, bool right = false)
    {
        SetCursorPos((int)x, (int)y); await Task.Delay(120);
        mouse_event(right ? 8u : 2u, 0, 0, 0, 0); await Task.Delay(60);
        mouse_event(right ? 16u : 4u, 0, 0, 0, 0); await Task.Delay(200);
    }
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Native.POINT p);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr h, System.Text.StringBuilder s, int n);
    static string Under(int x, int y) { var b = new System.Text.StringBuilder(200); GetWindowTextW(WindowFromPoint(new Native.POINT { X = x, Y = y }), b, 200); return "«" + b + "»"; }
    [DllImport("user32.dll")] static extern void keybd_event(byte k, byte s, uint f, nint e);
    static async Task Cpu(string what)
    {
        await Task.Delay(1500);
        var p = Process.GetCurrentProcess(); var a = p.TotalProcessorTime; var w = Stopwatch.StartNew();
        await Task.Delay(8000);
        p.Refresh();
        Say($"CPU {what}: {(p.TotalProcessorTime - a).TotalMilliseconds / w.Elapsed.TotalMilliseconds * 100:0.0}% of one core");
    }

    public static async void Run()
    {
        try { await Go(); } catch (Exception ex) { Say("FAIL " + ex); }
        Say("DONE");
        App.Quit();
    }

    static async Task Go()
    {
        for (int i = 0; i < 60 && !WikarIsland.App.Started; i++) await Task.Delay(500);
        await Task.Delay(8000);
        foreach (MonitorInfo m in Monitors.All())
        {
            Native.GetDpiForMonitor(m.Handle, 2, out uint raw, out _);
            Say($"monitor {m.Bounds.Width}x{m.Bounds.Height} work {m.Work.Top}..{m.Work.Bottom} scale {m.Scale} raw {raw}");
        }
        foreach (Window x in Application.Current.Windows) if (x is not (DockWindow or TopBarWindow)) Say($"window {x.GetType().Name} {x.Title} {x.IsVisible}");
        var back = new Window { Title = "BACK", WindowStyle = WindowStyle.None, Background = new SolidColorBrush(Color.FromRgb(59, 66, 80)), ShowInTaskbar = false, Left = 0, Top = 0, Width = 1920, Height = 1000, ShowActivated = false };
        App.Config.HideInFullscreen = false;
        back.Show();
        await Cpu("orb closed");
        OrbWindow.Open();
        await Task.Delay(1500);
        Say($"orb open {OrbWindow.IsOpen} visible {OrbWindow.IsVisibleOnScreen} place {Place}");
        Full("full");
        await Cpu("orb idle 4in");

        var phaseField = typeof(OrbWindow).GetField("_phase", F)!;
        var wake = typeof(OrbWindow).GetMethod("Wake", F)!;
        async Task States(string tag)
        {
            foreach (CorePhase ph in new[] { CorePhase.Idle, CorePhase.Listening, CorePhase.Thinking, CorePhase.Speaking })
            {
                phaseField.SetValue(Orb, ph); wake.Invoke(Orb, null);
                await Task.Delay(1500);
                var motion = (OrbMotion)Get(Orb!, "_motion")!;
                for (int i = 0; i < 200; i++)
                {
                    await Task.Delay(15);
                    if (ph == CorePhase.Thinking && Math.Abs(motion.ScanY + .1) < .08) break;
                    if (ph == CorePhase.Speaking && Math.Abs(motion.LineY + .2) < .05) break;
                    if (ph is CorePhase.Idle or CorePhase.Listening) break;
                }
                int p = (int)(Place.Size * .1);
                Shot($"{tag}-{ph}", (int)Place.X - p, (int)Place.Y - p, (int)Place.Size + 2 * p, (int)Place.Size + 2 * p);
                Say($"{tag} {ph}: strip {motion.StripHalfAngle:0.00} level {motion.Level:0.00}");
            }
        }
        OrbWindow.Ask(new OrbAsk(OrbAskKind.Move, OrbSpot.Center)); await Task.Delay(1500);
        Say("center " + Place);
        await States("4in");
        { var sw = Stopwatch.StartNew(); int seen = 0; double last = -9; var mo = (OrbMotion)Get(Orb!, "_motion")!; while (sw.ElapsedMilliseconds < 3000) { await Task.Delay(1); if (mo.LineY != last) { seen++; last = mo.LineY; } } Say($"frames per second, speaking: {seen / 3.0:0}"); }
        phaseField.SetValue(Orb, CorePhase.Speaking); wake.Invoke(Orb, null); await Cpu("speaking 4in");
        OrbWindow.Ask(new OrbAsk(OrbAskKind.Smaller)); await Task.Delay(1500);
        Say("smaller " + Place);
        await States("2in");
        phaseField.SetValue(Orb, CorePhase.Idle); wake.Invoke(Orb, null);
        App.Config.CapsulWindow.IdleMotion = false; await Cpu("orb idle, idle motion off");
        App.Config.CapsulWindow.IdleMotion = true; wake.Invoke(Orb, null);
        foreach (OrbSpot s in new[] { OrbSpot.TopLeft, OrbSpot.TopRight, OrbSpot.BottomLeft, OrbSpot.BottomRight })
        {
            OrbWindow.Ask(new OrbAsk(OrbAskKind.Move, s)); await Task.Delay(300);
            var mid = Place; await Task.Delay(1200);
            Native.GetWindowRect(((LayeredSurface)Get(Orb!, "_surface")!).Handle, out var wr);
            Say($"{s}: mid {mid.X:0},{mid.Y:0} end {Place} window {wr.Left},{wr.Top},{wr.Width}x{wr.Height}");
        }
        OrbWindow.Ask(new OrbAsk(OrbAskKind.Larger)); await Task.Delay(1000); Say("larger in corner " + Place);
        for (int i = 0; i < 5; i++) Say("larger: " + OrbWindow.Ask(new OrbAsk(OrbAskKind.Larger)));
        await Task.Delay(1000); Say("max " + Place + " in " + App.Config.Orb.Inches); Full("max");
        for (int i = 0; i < 6; i++) Say("smaller: " + OrbWindow.Ask(new OrbAsk(OrbAskKind.Smaller)));
        await Task.Delay(1000); Say("min " + Place + " in " + App.Config.Orb.Inches);
        OrbWindow.Ask(new OrbAsk(OrbAskKind.Normal)); await Task.Delay(1000); Say("normal " + Place);
        // мышь
        var pl = Place; SetCursorPos((int)pl.CenterX, (int)pl.CenterY); await Task.Delay(150);
        mouse_event(2, 0, 0, 0, 0); await Task.Delay(80);
        for (int i = 1; i <= 20; i++) { SetCursorPos((int)pl.CenterX - i * 20, (int)pl.CenterY - i * 10); await Task.Delay(16); }
        await Task.Delay(100); Say("drag " + pl + " -> " + Place);
        SetCursorPos(0, 0); await Task.Delay(150); Say("drag beyond corner " + Place);
        mouse_event(4, 0, 0, 0, 0); await Task.Delay(900);
        Say($"dropped {Place} spot {App.Config.Orb.Spot} saved {App.Config.Orb.X:0.00},{App.Config.Orb.Y:0.00}");
        await Click(Place.CenterX, Place.CenterY, right: true); await Task.Delay(500); Full("menu");
        await Click(1000, 600); await Task.Delay(400); Say("menu after click away: " + ((System.Windows.Controls.ContextMenu)Get(Orb!, "_menu")!).IsOpen);
        OrbWindow.Ask(new OrbAsk(OrbAskKind.Move, OrbSpot.BottomRight));
        await Task.Delay(1200);
        { var pp = Place; int k = (int)(pp.Size / 2 * .74);
          Say("under circle edge: " + Under((int)pp.CenterX - k + 6, (int)pp.CenterY - k + 6) + "; in shadow: " + Under((int)pp.CenterX, (int)(pp.CenterY - pp.Size / 2 - 14)) + "; center: " + Under((int)pp.CenterX, (int)pp.CenterY)); }
        // значки
        var bar = Application.Current.Windows.OfType<TopBarWindow>().First();
        var side = (System.Windows.Controls.StackPanel)Get(bar, "_side")!;
        Say("icons: " + string.Join(" | ", side.Children.OfType<FrameworkElement>().Select(c => c is TopBarItem t ? t.ToolTip : "----")));
        Shot("bar", 0, 0, (int)System.Windows.Forms.Screen.PrimaryScreen!.Bounds.Width, 34);
        int n = 0;
        foreach (TopBarItem t in side.Children.OfType<TopBarItem>().ToArray())
        {
            string tip = (string)t.ToolTip;
            Point c = t.PointToScreen(new Point(t.ActualWidth / 2, t.ActualHeight / 2));
            await Click(c.X, c.Y); await Task.Delay(1800);
            bool open = BarPanel.IsOpen;
            if (tip.StartsWith("Чат")) { foreach (char k in "HELLO") { keybd_event((byte)k, 0, 0, 0); keybd_event((byte)k, 0, 2, 0); await Task.Delay(40); } await Task.Delay(400);
                var chat = typeof(BarPanel).GetField("_chat", F)!.GetValue(null)!; Say("typed: «" + ((System.Windows.Controls.TextBox)Get(chat, "_input")!).Text + "» active " + Application.Current.Windows.OfType<BarPanel>().First().IsActive); }
            Full($"panel{n++:00}");
            if (tip == "Настройки") { Say($"{tip}: center {Application.Current.Windows.OfType<CenterWindow>().Any()}"); break; }
            await Click(c.X, c.Y); await Task.Delay(500);
            Say($"{tip}: open {open}, after second click {BarPanel.IsOpen}");
            if (n == 2)
            {
                await Click(c.X, c.Y); await Task.Delay(500); bool o = BarPanel.IsOpen;
                await Click(300, 500); await Task.Delay(400); Say($"click away: {o} -> {BarPanel.IsOpen}");
                back.Activate();
            }
        }
        // спрятан
        OrbWindow.CloseIfOpen(); await Task.Delay(300);
        Say($"closed: open {OrbWindow.IsOpen}");
        await Cpu("orb closed again");
        CenterWindow.Open("caps"); await Task.Delay(1500); Full("settings");
        string log = Path.Combine(DockConfig.Folder, "log.txt");
        if (File.Exists(log)) foreach (string l in File.ReadLines(log).Where(l => !l.Contains("PROC")).TakeLast(60)) Say("LOG " + l);
    }
}
