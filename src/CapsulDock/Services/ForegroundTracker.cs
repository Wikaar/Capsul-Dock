using System;

namespace CapsulDock.Services;

/// <summary>
/// Какое окно пользователь видит впереди. Сам док, верхняя панель и их окошки не считаются: щелчок по ним забирает
/// фокус, а сворачивать и показывать в меню нужно программу, которая была впереди до щелчка.
/// </summary>
internal static class ForegroundTracker
{
    private static Native.WinEventProc? _proc; // держим делегат, иначе сборщик мусора его уберёт
    private static IntPtr _hook;

    /// <summary>Последнее активное окно программы (или обычное окно Капсулы).</summary>
    public static IntPtr Last { get; private set; }

    /// <summary>Впереди другое окно.</summary>
    public static event Action? Changed;

    /// <summary>Вызывать в потоке окон: события приходят в него же.</summary>
    public static void Start()
    {
        if (_hook != IntPtr.Zero) return;
        _proc = (_, _, hwnd, _, _, _, _) => Set(hwnd);
        _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_FOREGROUND, Native.EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _proc, 0, 0, 0);
        Refresh();
    }

    public static void Stop()
    {
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
    }

    /// <summary>Свериться с Windows — на случай пропущенного события.</summary>
    public static void Refresh() => Set(Native.GetForegroundWindow());

    private static void Set(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == Last || !Counts(hwnd)) return;
        Last = hwnd;
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error(ex); }
    }

    private static bool Counts(IntPtr hwnd)
    {
        // свои окна — только обычные, с кнопкой на панели задач (окно Капсулы, «Центр»)
        if (App.IsOwnWindow(hwnd)) return (Native.GetWindowLong(hwnd, Native.GWL_EXSTYLE) & Native.WS_EX_APPWINDOW) != 0;
        // переключатель Alt+Tab и панель задач появляются на мгновение
        return Native.ClassName(hwnd) is not ("Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "XamlExplorerHostIslandWindow"
            or "MultitaskingViewFrame" or "TaskSwitcherWnd" or "ForegroundStaging");
    }
}
