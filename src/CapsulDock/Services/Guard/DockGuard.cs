using System;
using System.IO;
using System.Threading;
using System.Windows.Threading;

namespace CapsulDock.Services.Guard;

/// <summary>
/// Сторона Дока: перед запуском запоминает панель задач, запускает сторожа (CapsulGuard.exe) и раз в секунду подаёт
/// признак жизни из потока окон — зависли окна, замолчал и признак.
/// </summary>
internal static class DockGuard
{
    private static readonly int Pid = Environment.ProcessId;
    private static DispatcherTimer? _timer;
    private static EventWaitHandle? _beat, _stop, _toggle, _show;
    private static long _last;
    private static int _starts;
    private static long _startedAt;

    public static string ExePath => Path.Combine(AppContext.BaseDirectory, "CapsulGuard.exe");
    public static bool Installed => File.Exists(ExePath);

    /// <summary>Панель показали аварийной клавишей: Док её не прячет, пока не нажмут снова.</summary>
    public static bool Released { get; private set; }

    /// <summary>Док «ожил» после зависания: панель могли вернуть без него — настроить всё заново.</summary>
    public static event Action? Thawed;
    /// <summary>Аварийная клавиша или --restore поменяли <see cref="Released"/>.</summary>
    public static event Action? ReleasedChanged;

    /// <summary>До первого скрытия панели и до запуска ManagedShell: запомнить, какой она была.</summary>
    public static void Prepare(bool hide)
    {
        try
        {
            if (TaskbarRescue.Load() is { } left)
            {
                // прошлый Док не вернул панель, и сторожа рядом не было: сначала вернуть, иначе запомним уже спрятанную
                Log.Write("панель задач осталась от прошлого запуска — возвращаю");
                TaskbarRescue.Restore(left);
            }
            TaskbarRescue.Save(TaskbarRescue.Capture(Pid, hide));
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    /// <summary>Скрытие включили или выключили в настройках — сторож должен знать, что возвращать.</summary>
    public static void HiddenChanged(bool hide)
    {
        try
        {
            if (TaskbarRescue.Load() is { } s && s.Pid == Pid && s.Hidden != hide) TaskbarRescue.Save(s with { Hidden = hide });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    /// <summary>Док вернул панель сам — сторожу делать нечего.</summary>
    public static void Finished()
    {
        _timer?.Stop();
        TaskbarRescue.Forget(Pid);
    }

    public static void Start()
    {
        try
        {
            _beat = new EventWaitHandle(false, EventResetMode.AutoReset, GuardNames.Beat(Pid));
            _stop = new EventWaitHandle(false, EventResetMode.ManualReset, GuardNames.Stop(Pid));
            _toggle = new EventWaitHandle(false, EventResetMode.AutoReset, GuardNames.Toggle);
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, GuardNames.Show);
            Listen(_toggle, () => SetReleased(!Released));
            Listen(_show, () => SetReleased(true));
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            return;
        }
        _last = Environment.TickCount64;
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        if (App.Config.GuardEnabled) Launch();
    }

    /// <summary>Применить настройки: включить, выключить, сменить клавишу. false — клавиша не подошла.</summary>
    public static bool Apply(out string error)
    {
        error = "";
        uint mods = 0, key = 0;
        _stop?.Set();
        // прежний сторож отпускает клавишу, когда выходит
        for (int i = 0; i < 30 && Running(); i++) Thread.Sleep(50);
        _stop?.Reset();
        if (!App.Config.GuardEnabled) return true;
        bool ok = Hotkey(out mods, out key, out error);
        _starts = 0;
        Launch(mods, key);
        return ok;
    }

    /// <summary>Сторож на месте.</summary>
    public static bool Running()
    {
        if (!Mutex.TryOpenExisting(GuardNames.Alive(Pid), out Mutex? m)) return false;
        m.Dispose();
        return true;
    }

    private static bool Hotkey(out uint mods, out uint key, out string error)
    {
        mods = key = 0;
        error = "";
        string text = App.Config.GuardHotkey;
        if (string.IsNullOrWhiteSpace(text)) return true;
        if (!WikarIsland.Services.HotkeyService.TryParse(GlobalHotkeys.Normalize(text), out mods, out key, out error))
        {
            mods = key = 0;
            return false;
        }
        // занята ли она, проверяем здесь: сторож сообщить об этом не может
        if (!Native.RegisterHotKey(IntPtr.Zero, 0xC1F0, mods | Native.MOD_NOREPEAT, key))
        {
            error = "Это сочетание уже занято другой программой";
            mods = key = 0;
            return false;
        }
        Native.UnregisterHotKey(IntPtr.Zero, 0xC1F0);
        return true;
    }

    private static void Launch()
    {
        if (!Hotkey(out uint mods, out uint key, out string error)) Log.Write($"сторож: клавиша {App.Config.GuardHotkey} — {error}");
        Launch(mods, key);
    }

    private static void Launch(uint mods, uint key)
    {
        _startedAt = Environment.TickCount64;
        _starts++;
        if (!Installed)
        {
            Log.Write("сторож: нет файла " + ExePath);
            return;
        }
        try
        {
            using var p = ProcessLaunch.Start(new System.Diagnostics.ProcessStartInfo(ExePath, $"--start {Pid} {mods} {key}")
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetTempPath(),
            });
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    private static void Tick()
    {
        long now = Environment.TickCount64;
        bool thawed = now - _last > HeartbeatWatch.DefaultLimit.TotalMilliseconds;
        _last = now;
        _beat?.Set();
        if (thawed) Thawed?.Invoke();
        // сторожа сняли — поднять, но не бесконечно: раз в 10 секунд, не больше пяти раз подряд
        if (App.Config.GuardEnabled && Installed && now - _startedAt > 10_000)
        {
            if (Running())
            {
                if (now - _startedAt > 600_000) _starts = 0;
            }
            else if (_starts < 5) Launch();
        }
    }

    private static void SetReleased(bool released)
    {
        if (Released == released) return;
        Released = released;
        Log.Write(released ? "панель задач показана аварийной клавишей" : "панель задач снова спрятана");
        ReleasedChanged?.Invoke();
    }

    private static void Listen(EventWaitHandle handle, Action action)
    {
        Dispatcher ui = Dispatcher.CurrentDispatcher;
        ThreadPool.RegisterWaitForSingleObject(handle, (_, _) => ui.BeginInvoke(action), null, Timeout.Infinite, false);
    }
}
