using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace CapsulDock.Services.Guard;

/// <summary>
/// Запомнить панель задач Windows и вернуть её. Общий код Дока и сторожа, поэтому без WPF и ManagedShell.
/// Пока Док работает, в системе два окна «Shell_TrayWnd»: настоящее у Проводника и подставное у Дока (через него он
/// получает значки трея). Поэтому настоящее ищем по владельцу.
/// </summary>
internal static class TaskbarRescue
{
    public static string FilePath { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "CapsulDock", "taskbar.state");

    public static TaskbarSnapshot? Load()
    {
        try { return File.Exists(FilePath) ? TaskbarSnapshot.Read(File.ReadAllText(FilePath)) : null; }
        catch { return null; }
    }

    public static void Save(TaskbarSnapshot s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, s.Write());
        File.Move(tmp, FilePath, true);
    }

    /// <summary>Панель на месте — запоминать больше нечего. Чужую запись (уже нового Дока) не трогаем.</summary>
    public static void Forget(int pid)
    {
        try
        {
            if (Load() is { } s && s.Pid != pid) return;
            File.Delete(FilePath);
        }
        catch { /* останется до следующего запуска */ }
    }

    /// <summary>Как панель выглядит сейчас.</summary>
    public static TaskbarSnapshot Capture(int pid, bool hidden) =>
        new(pid, hidden, State() & (TaskbarSnapshot.AutoHide | TaskbarSnapshot.OnTop), Monitors());

    /// <summary>Вернуть панель, её режим (в том числе автоскрытие) и рабочую область. true — панель видна.</summary>
    public static bool Restore(TaskbarSnapshot? s)
    {
        IntPtr tray = Tray();
        if (tray == IntPtr.Zero) return false; // Проводник не запущен — при запуске он покажет панель сам

        Show(tray);
        // режим панели Windows меняет через первое найденное окно Shell_TrayWnd: подставное окно зависшего Дока не ответит
        if (s is { Hidden: true } && OnTop(tray)) Timed(() => SetState(tray, s.State));
        if (s != null)
        {
            Thread.Sleep(700); // Проводник сам пересчитывает рабочую область — поправляем только то, что осталось
            foreach (GuardMonitor m in Monitors())
                if (s.WorkFor(m.Bounds, m.Work) is { } work) SetWork(work);
        }
        Show(tray);
        return IsWindowVisible(tray);
    }

    public static bool TaskbarVisible => Tray() is var t && t != IntPtr.Zero && IsWindowVisible(t);

    /// <summary>Настоящая панель задач: окно Shell_TrayWnd, которым владеет Проводник.</summary>
    private static IntPtr Tray()
    {
        GetWindowThreadProcessId(GetShellWindow(), out uint shell);
        IntPtr first = IntPtr.Zero;
        for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null); h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, "Shell_TrayWnd", null))
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (shell != 0 && pid == shell) return h;
            // у настоящей панели внутри кнопка «Пуск» или список задач, у подставной Дока их нет
            if (first == IntPtr.Zero && FindWindowEx(h, IntPtr.Zero, "ReBarWindow32", null) != IntPtr.Zero) first = h;
        }
        return first;
    }

    private static void Show(IntPtr tray)
    {
        const uint flags = 0x1 /* NOSIZE */ | 0x2 /* NOMOVE */ | 0x10 /* NOACTIVATE */ | 0x40 /* SHOWWINDOW */ | 0x4000 /* ASYNC */;
        SetWindowPos(tray, new IntPtr(-1), 0, 0, 0, 0, flags);
        // отдельная кнопка «Пуск» (класс-атом 0xC017) есть только в старых Windows
        IntPtr start = FindWindowEx(IntPtr.Zero, IntPtr.Zero, new IntPtr(0xC017), null);
        if (start != IntPtr.Zero) SetWindowPos(start, new IntPtr(-1), 0, 0, 0, 0, flags);
        for (IntPtr h = FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_SecondaryTrayWnd", null); h != IntPtr.Zero;
             h = FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null))
            SetWindowPos(h, new IntPtr(-1), 0, 0, 0, 0, flags);
    }

    /// <summary>Дождаться, пока настоящая панель окажется выше подставной.</summary>
    private static bool OnTop(IntPtr tray)
    {
        for (int i = 0; i < 20; i++)
        {
            if (FindWindowEx(IntPtr.Zero, IntPtr.Zero, "Shell_TrayWnd", null) == tray) return true;
            SetWindowPos(tray, new IntPtr(-1), 0, 0, 0, 0, 0x1 | 0x2 | 0x10 | 0x4000);
            Thread.Sleep(50);
        }
        return false;
    }

    /// <summary>Проводник может не ответить — ждём не дольше трёх секунд.</summary>
    private static void Timed(Action action)
    {
        var t = new Thread(() => action()) { IsBackground = true };
        t.Start();
        t.Join(3000);
    }

    private static int State()
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>() };
        return (int)SHAppBarMessage(4 /* ABM_GETSTATE */, ref d);
    }

    private static void SetState(IntPtr tray, int state)
    {
        var d = new APPBARDATA { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = tray, lParam = new IntPtr(state) };
        SHAppBarMessage(10 /* ABM_SETSTATE */, ref d);
    }

    private static void SetWork(GuardRect work)
    {
        var r = new RECT { Left = work.Left, Top = work.Top, Right = work.Right, Bottom = work.Bottom };
        // окна узнают о новой области сразу; зависшие рассылку не задерживают
        Timed(() => SystemParametersInfo(0x002F /* SPI_SETWORKAREA */, 0, ref r, 0x2 /* SPIF_SENDCHANGE */));
    }

    private static List<GuardMonitor> Monitors()
    {
        var list = new List<GuardMonitor>();
        MonitorProc proc = (IntPtr h, IntPtr _, IntPtr _, IntPtr _) =>
        {
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (GetMonitorInfo(h, ref mi)) list.Add(new GuardMonitor(mi.Monitor.ToRect(), mi.Work.ToRect()));
            return 1;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero);
        GC.KeepAlive(proc);
        return list;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
        public readonly GuardRect ToRect() => new(Left, Top, Right, Bottom);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO { public int cbSize; public RECT Monitor, Work; public uint Flags; }

    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint Callback, Edge; public RECT rc; public IntPtr lParam; }

    private delegate int MonitorProc(IntPtr monitor, IntPtr dc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")] private static extern bool EnumDisplayMonitors(IntPtr dc, IntPtr clip, MonitorProc proc, IntPtr data);
    [DllImport("user32.dll", EntryPoint = "GetMonitorInfoW")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string? title);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, IntPtr atom, string? title);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern IntPtr GetShellWindow();
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool SystemParametersInfo(uint action, uint param, ref RECT rect, uint ini);
    [DllImport("shell32.dll")] private static extern IntPtr SHAppBarMessage(uint msg, ref APPBARDATA data);
}
