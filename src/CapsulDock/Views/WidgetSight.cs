using System;
using System.Linq;
using System.Windows.Threading;
using CapsulDock.Services;
using Microsoft.Win32;

namespace CapsulDock.Views;

/// <summary>
/// Видно ли виджеты рабочего стола. Раз в секунду смотрит, не закрыты ли они окнами (или игрой на весь экран)
/// и не заблокирован ли компьютер: такие виджеты засыпают — не опрашивают систему и не рисуют.
/// </summary>
internal static class WidgetSight
{
    /// <summary>Точек по каждой стороне карточки: видна хоть одна — виджет не спит.</summary>
    private const int Grid = 5;

    private static readonly DispatcherTimer Timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private static bool _locked, _hooked;

    /// <summary>Виджет добавили — начать смотреть. Без виджетов таймер останавливается сам.</summary>
    public static void Start()
    {
        if (!_hooked)
        {
            _hooked = true;
            Timer.Tick += (_, _) => Check();
            SystemEvents.SessionSwitch += (_, e) =>
            {
                if (e.Reason == SessionSwitchReason.SessionLock) _locked = true;
                else if (e.Reason == SessionSwitchReason.SessionUnlock) _locked = false;
            };
        }
        Timer.Start();
    }

    private static void Check()
    {
        var windows = App.DesktopWidgetWindows;
        if (windows.Count == 0)
        {
            Timer.Stop();
            return;
        }
        foreach (DesktopWidgetWindow w in windows.ToList()) w.SetAwake(!_locked && Seen(w.Handle));
    }

    private static bool Seen(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !Native.IsWindowVisible(hwnd) || !Native.GetWindowRect(hwnd, out Native.RECT r)) return false;
        // края окна прозрачные (место под тень) — смотрим внутри карточки
        double w = r.Right - r.Left, h = r.Bottom - r.Top;
        for (int i = 1; i <= Grid; i++)
        for (int k = 1; k <= Grid; k++)
        {
            var p = new Native.POINT { X = r.Left + (int)(w * (0.1 + 0.8 * (i - 1) / (Grid - 1))), Y = r.Top + (int)(h * (0.12 + 0.76 * (k - 1) / (Grid - 1))) };
            IntPtr top = Native.WindowFromPoint(p);
            if (top == hwnd || Native.GetAncestor(top, 2 /* GA_ROOT */) == hwnd) return true;
        }
        return false;
    }
}
