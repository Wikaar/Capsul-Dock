using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace CapsulDock.Services;

/// <summary>
/// Замечает нажатие на кнопку «Свернуть» в заголовке любого окна — чтобы снять его картинку, пока оно ещё на экране.
/// Сам щелчок не трогает и никуда не записывает. Отдельный поток: занятый поток окон дока не тормозит мышь.
/// </summary>
internal static class MinimizeClickHook
{
    private const int WH_MOUSE_LL = 14, WM_LBUTTONDOWN = 0x201;
    private const uint WM_QUIT = 0x12, WM_NCHITTEST = 0x84;
    private const int HTMINBUTTON = 8, HTCLIENT = 1, HTCAPTION = 2;

    private static Thread? _thread;
    private static uint _threadId;
    private static IntPtr _hook;
    private static HookProc? _proc;

    /// <summary>Похоже, окно сейчас свернут: его снимок уже готов (приходит не в потоке окон).</summary>
    public static event Action<IntPtr, WindowPicture>? Pressed;

    public static void Apply(bool on)
    {
        if (on && _thread == null)
        {
            _thread = new Thread(Loop) { IsBackground = true, Name = "Genie.MinimizeClickHook" };
            _thread.Start();
        }
        else if (!on && _thread != null)
        {
            PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            _thread = null;
        }
    }

    private static void Loop()
    {
        _threadId = GetCurrentThreadId();
        _proc = Hook;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(null), 0);
        if (_hook == IntPtr.Zero)
        {
            Log.Write("эффект сворачивания: кнопка «Свернуть» не отслеживается, код " + Marshal.GetLastWin32Error());
            _thread = null;
            return;
        }
        while (GetMessage(out MSG _, IntPtr.Zero, 0, 0) > 0) { }
        UnhookWindowsHookEx(_hook);
        _hook = IntPtr.Zero;
    }

    private static IntPtr Hook(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code >= 0 && wParam.ToInt32() == WM_LBUTTONDOWN)
        {
            var pt = Marshal.PtrToStructure<Native.POINT>(lParam);
            // окно спрашиваем не здесь: пока обработчик не вернулся, щелчок до него не дойдёт
            ThreadPool.QueueUserWorkItem(_ => Check(pt));
        }
        return CallNextHookEx(_hook, code, wParam, lParam);
    }

    private static void Check(Native.POINT pt)
    {
        try
        {
            IntPtr hwnd = Native.GetAncestor(Native.WindowFromPoint(pt), 2 /* GA_ROOT */);
            if (hwnd == IntPtr.Zero || !Native.FrameBounds(hwnd, out Native.RECT r)) return;
            const int WS_MINIMIZEBOX = 0x20000;
            if ((Native.GetWindowLong(hwnd, -16 /* GWL_STYLE */) & WS_MINIMIZEBOX) == 0) return;
            double k = GetDpiForWindow(hwnd) / 96.0;
            // кнопки заголовка — в правом верхнем углу; остальные щелчки сразу отбрасываем
            if (pt.Y < r.Top || pt.Y > r.Top + 52 * k || pt.X < r.Right - 230 * k || pt.X > r.Right) return;
            // сначала снимок: щелчок длится меньше десятой доли секунды, потом окна на экране уже нет
            WindowPicture? picture = WindowSnapshot.Take(hwnd, true);
            if (picture == null || Native.IsIconic(hwnd)) return;
            IntPtr at = (pt.Y << 16) | (pt.X & 0xFFFF);
            // пока кнопка нажата, Windows сама следит за мышью и окно может не ответить — это тоже похоже на «Свернуть»
            bool answered = Native.SendMessageTimeout(hwnd, WM_NCHITTEST, IntPtr.Zero, at, Native.SMTO_ABORTIFHUNG, 25, out IntPtr hit) != IntPtr.Zero;
            // у программ со своим заголовком (Discord, Steam) кнопка — обычная часть окна
            bool minimize = !answered || hit.ToInt32() is HTMINBUTTON or HTCLIENT
                            // обычный заголовок рисует сама Windows и на вопрос отвечает «заголовок» — тогда смотрим, где её кнопки
                            || hit.ToInt32() == HTCAPTION && OnMinimizeButton(hwnd, pt);
            if (minimize) Pressed?.Invoke(hwnd, picture);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    /// <summary>Кнопки обычного заголовка: «Свернуть», «Развернуть», «Закрыть» — первая из трёх.</summary>
    private static bool OnMinimizeButton(IntPtr hwnd, Native.POINT pt)
    {
        if (Native.DwmGetWindowRect(hwnd, 5 /* DWMWA_CAPTION_BUTTON_BOUNDS */, out Native.RECT b, Marshal.SizeOf<Native.RECT>()) != 0) return false;
        if (b.Width <= 0 || !Native.GetWindowRect(hwnd, out Native.RECT w)) return false;
        int x = pt.X - w.Left, y = pt.Y - w.Top;
        return x >= b.Left && x < b.Left + b.Width * 0.4 && y >= b.Top && y < b.Bottom;
    }

    private delegate IntPtr HookProc(int code, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }

    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? name);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint GetDpiForWindow(IntPtr hWnd);
}
