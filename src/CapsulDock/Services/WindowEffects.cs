using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using CapsulDock.Views;

namespace CapsulDock.Services;

/// <summary>
/// Сворачивание и разворачивание программ «в док», как в macOS. Работает, когда окно сворачивают щелчком по значку,
/// из верхней панели или кнопкой «Свернуть» в заголовке, и когда его возвращают щелчком по значку.
/// Если снять картинку не вышло, окно сворачивается как обычно: эффект никогда не мешает самому действию.
/// </summary>
internal static class WindowEffects
{
    private const int MaxRemembered = 6;

    private sealed class Pending
    {
        public required GenieWindow Overlay;
        public required WindowPicture Picture;
        public DateTime At;
    }

    // снимки свёрнутых окон — чтобы было что показать при разворачивании
    private static readonly List<(IntPtr hwnd, WindowPicture picture)> Remembered = new();
    // окно, у которого нажали «Свернуть»: картинка готова, ждём, свернётся ли оно
    private static readonly Dictionary<IntPtr, Pending> Waiting = new();
    private static readonly Dictionary<IntPtr, GenieWindow> Playing = new();
    private static Native.WinEventProc? _proc;
    private static IntPtr _hook;
    private static DateTime _oneTimeLog;

    private static string Effect => App.Config.WindowEffect;
    private static bool On => GenieMath.Enabled(Effect);

    /// <summary>Включить или выключить по настройкам. Только в потоке окон.</summary>
    public static void Apply()
    {
        bool buttons = On && App.Config.WindowEffectOnButton;
        MinimizeClickHook.Pressed -= OnMinimizeButton;
        if (buttons) MinimizeClickHook.Pressed += OnMinimizeButton;
        MinimizeClickHook.Apply(buttons);
        if (buttons && _hook == IntPtr.Zero)
        {
            _proc = (_, _, hwnd, _, _, _, _) => OnMinimizing(hwnd);
            _hook = Native.SetWinEventHook(Native.EVENT_SYSTEM_MINIMIZESTART, Native.EVENT_SYSTEM_MINIMIZESTART, IntPtr.Zero, _proc, 0, 0, 0);
        }
        else if (!buttons && _hook != IntPtr.Zero)
        {
            Native.UnhookWinEvent(_hook);
            _hook = IntPtr.Zero;
        }
        if (!On) Remembered.Clear();
        else if (!_warm)
        {
            _warm = true;
            After(6000, Warm);
        }
    }

    private static bool _warm;

    /// <summary>Первое 3D-окно WPF создаёт долго — делаем это заранее, крошечным и невидимым.</summary>
    private static void Warm()
    {
        try
        {
            Native.RECT at = Native.PrimaryMonitor().rcMonitor;
            var dot = new Native.RECT { Left = at.Left, Top = at.Top, Right = at.Left + 4, Bottom = at.Top + 4 };
            var image = System.Windows.Media.Imaging.BitmapSource.Create(1, 1, 96, 96, System.Windows.Media.PixelFormats.Bgr32, null, new byte[4], 4);
            image.Freeze();
            var w = new GenieWindow(new WindowPicture(image, dot), dot, GenieMath.Scale);
            w.Prepare(0);
            After(300, w.Close);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    public static void Stop()
    {
        MinimizeClickHook.Apply(false);
        if (_hook != IntPtr.Zero) Native.UnhookWinEvent(_hook);
        _hook = IntPtr.Zero;
        foreach (IntPtr h in Playing.Keys.Concat(Waiting.Keys).ToList()) Transitions(h, true);
    }

    // ---------- свернуть ----------

    /// <summary>Свернуть окно с эффектом (выключен или не вышло — обычным способом).</summary>
    public static void Minimize(IntPtr hwnd)
    {
        if (Native.IsIconic(hwnd)) return;
        void Plain() => Native.PostMessage(hwnd, Native.WM_SYSCOMMAND, Native.SC_MINIMIZE, IntPtr.Zero);
        Finish(hwnd);
        if (!On || IconOf(hwnd) is not { } icon)
        {
            Plain();
            return;
        }
        // окно «впереди», даже если фокус только что забрал док: между ними ничего нет
        bool front = Native.RootOwner(ForegroundTracker.Last) == hwnd && ForegroundTracker.Last == hwnd;
        WindowPicture? picture = WindowSnapshot.Take(hwnd, front);
        GenieWindow? overlay = picture == null ? null : Create(picture, icon, 0);
        if (overlay == null)
        {
            Plain();
            return;
        }
        Playing[hwnd] = overlay;
        Transitions(hwnd, false);
        overlay.Opacity = 1;
        // сначала показать снимок поверх окна, потом свернуть само окно — тогда ничего не мигает
        AfterFrames(4, () =>
        {
            // успели щёлкнуть ещё раз — эффект уже завершён
            if (!Playing.TryGetValue(hwnd, out GenieWindow? now) || now != overlay) return;
            Plain();
            WaitIconic(hwnd, DateTime.Now, ok =>
            {
                if (!ok)
                {
                    // программа от администратора или с вопросом «сохранить?» — осталась на месте
                    End(hwnd, overlay);
                    return;
                }
                Run(hwnd, overlay, picture!);
            });
        });
    }

    private static void Run(IntPtr hwnd, GenieWindow overlay, WindowPicture picture)
    {
        Remember(hwnd, picture.Small());
        overlay.Play(0, 1, App.Config.WindowEffectMs, () =>
        {
            LogSpeed(overlay);
            End(hwnd, overlay);
        });
    }

    // ---------- кнопка «Свернуть» в заголовке ----------

    /// <summary>Нажали там, где бывает кнопка «Свернуть»: готовим эффект заранее (сейчас мы в потоке пула).</summary>
    private static void OnMinimizeButton(IntPtr hwnd, WindowPicture picture)
    {
        Application.Current?.Dispatcher.BeginInvoke(DispatcherPriority.Send, () =>
        {
            Drop(hwnd);
            if (!On || Playing.ContainsKey(hwnd) || IconOf(hwnd) is not { } icon) return;
            GenieWindow? overlay = Create(picture, icon, 0);
            if (overlay == null) return;
            if (Native.IsIconic(hwnd))
            {
                // кнопку отпустили очень быстро: событие уже прошло, играем сразу
                Playing[hwnd] = overlay;
                Run(hwnd, overlay, picture);
                return;
            }
            var p = new Pending { Overlay = overlay, Picture = picture, At = DateTime.Now };
            Waiting[hwnd] = p;
            Transitions(hwnd, false);
            // отпустили мимо кнопки или нажали другую — подготовленное не понадобилось
            After(1500, () =>
            {
                if (Waiting.TryGetValue(hwnd, out Pending? now) && now == p)
                {
                    Drop(hwnd);
                    Transitions(hwnd, true);
                }
            });
        });
    }

    private static void OnMinimizing(IntPtr hwnd)
    {
        if (!Waiting.Remove(hwnd, out Pending? p)) return;
        Playing[hwnd] = p.Overlay;
        Run(hwnd, p.Overlay, p.Picture);
    }

    private static void Drop(IntPtr hwnd)
    {
        if (Waiting.Remove(hwnd, out Pending? p)) p.Overlay.Close();
    }

    // ---------- развернуть ----------

    /// <summary>Вернуть свёрнутое окно из значка; <paramref name="restore"/> разворачивает его и выводит вперёд.</summary>
    public static void Restore(IntPtr hwnd, Action restore)
    {
        Finish(hwnd);
        int i = Remembered.FindIndex(r => r.hwnd == hwnd);
        if (!On || i < 0 || !Native.IsIconic(hwnd) || IconOf(hwnd) is not { } icon)
        {
            restore();
            return;
        }
        WindowPicture picture = Remembered[i].picture;
        Remembered.RemoveAt(i);
        GenieWindow? overlay = Create(picture, icon, 1);
        if (overlay == null)
        {
            restore();
            return;
        }
        Playing[hwnd] = overlay;
        Transitions(hwnd, false);
        AfterFrames(1, () =>
        {
            // пока готовились, эффект уже завершили повторным щелчком
            if (!Playing.TryGetValue(hwnd, out GenieWindow? now) || now != overlay) return;
            overlay.Play(1, 0, App.Config.WindowEffectMs, () =>
            {
                LogSpeed(overlay);
                restore();
                // программе нужно мгновение, чтобы нарисовать себя заново, — до этого держим снимок
                After(140, () => End(hwnd, overlay));
            });
        });
        // повторный щелчок посреди эффекта: окно всё равно должно открыться
        overlay.Tag = restore;
    }

    // ---------- общее ----------

    /// <summary>Эффект для этого окна уже идёт — довести дело до конца сразу.</summary>
    private static void Finish(IntPtr hwnd)
    {
        Drop(hwnd);
        if (!Playing.TryGetValue(hwnd, out GenieWindow? overlay)) return;
        if (overlay.Tag is Action restore && Native.IsIconic(hwnd)) restore();
        End(hwnd, overlay);
    }

    private static void End(IntPtr hwnd, GenieWindow overlay)
    {
        if (Playing.TryGetValue(hwnd, out GenieWindow? now) && now == overlay)
        {
            Playing.Remove(hwnd);
            Transitions(hwnd, true);
        }
        overlay.Tag = null;
        overlay.Close();
    }

    private static GenieWindow? Create(WindowPicture picture, Native.RECT icon, double t)
    {
        try
        {
            var w = new GenieWindow(picture, icon, Effect);
            w.Prepare(t);
            return w;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return null;
        }
    }

    /// <summary>Значок программы в доке того монитора, где стоит окно.</summary>
    private static Native.RECT? IconOf(IntPtr hwnd)
    {
        try
        {
            IntPtr monitor = Native.MonitorFromWindow(hwnd, Native.MONITOR_DEFAULTTONEAREST);
            DockWindow? dock = App.Docks.FirstOrDefault(d => d.Monitor.Handle == monitor)
                               ?? App.Docks.FirstOrDefault(d => d.IsPrimary) ?? App.Docks.FirstOrDefault();
            return dock?.IconRect(hwnd);
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return null;
        }
    }

    private static void Remember(IntPtr hwnd, WindowPicture picture)
    {
        Remembered.RemoveAll(r => r.hwnd == hwnd || !Native.IsWindow(r.hwnd) || !Native.IsIconic(r.hwnd));
        Remembered.Add((hwnd, picture));
        if (Remembered.Count > MaxRemembered) Remembered.RemoveAt(0);
    }

    /// <summary>На время эффекта выключаем собственную анимацию Windows для этого окна, иначе их видно две.</summary>
    private static void Transitions(IntPtr hwnd, bool on)
    {
        int off = on ? 0 : 1;
        Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref off, sizeof(int));
    }

    private static void WaitIconic(IntPtr hwnd, DateTime since, Action<bool> then)
    {
        if (Native.IsIconic(hwnd) || !Native.IsWindowVisible(hwnd)) then(true); // свернулось или спряталось в трей
        else if ((DateTime.Now - since).TotalMilliseconds > 600) then(false);
        else After(12, () => WaitIconic(hwnd, since, then));
    }

    private static void After(double ms, Action action)
    {
        var t = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(ms) };
        t.Tick += (_, _) =>
        {
            t.Stop();
            action();
        };
        t.Start();
    }

    private static void AfterFrames(int frames, Action action)
    {
        void Frame(object? s, EventArgs e)
        {
            if (--frames > 0) return;
            System.Windows.Media.CompositionTarget.Rendering -= Frame;
            action();
        }
        System.Windows.Media.CompositionTarget.Rendering += Frame;
    }

    /// <summary>Раз в час — плавность в журнал: если эффект дёргается, причину видно по числу кадров.</summary>
    private static void LogSpeed(GenieWindow w)
    {
        if ((DateTime.Now - _oneTimeLog).TotalHours < 1) return;
        _oneTimeLog = DateTime.Now;
        Log.Write($"эффект сворачивания: {w.Frames} кадров за {App.Config.WindowEffectMs:0} мс");
    }
}
