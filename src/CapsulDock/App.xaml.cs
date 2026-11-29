using System;
using System.IO;
using System.Threading;
using System.Windows;
using CapsulDock.Services;
using CapsulDock.Views;
using WF = System.Windows.Forms;

namespace CapsulDock;

public partial class App : Application
{
    public static DockConfig Config { get; private set; } = null!;
    public static WeatherService Weather { get; private set; } = null!;
    public static MediaService Media { get; private set; } = null!;
    public static SystemStats Stats { get; private set; } = null!;
    public static DockWindow Dock { get; private set; } = null!;

    private static LaunchpadWindow? _launchpad;
    private static WidgetGalleryWindow? _gallery;
    private static readonly System.Collections.Generic.List<DesktopWidgetWindow> DesktopWidgets = new();
    private static SettingsWindow? _settings;
    private static Mutex? _instance;
    private static WF.NotifyIcon? _tray;
    /// <summary>Состояние панели задач до запуска дока — вернуть при выходе.</summary>
    private static int? _taskbarStateBefore;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instance = new Mutex(true, "CapsulDock.SingleInstance", out bool first);
        if (!first)
        {
            // второй запуск (например, ярлык) — просто открываем Launchpad в уже работающем доке
            SignalRunningInstance();
            Shutdown();
            return;
        }

        base.OnStartup(e);
        DispatcherUnhandledException += (_, ev) =>
        {
            Log.Error(ev.Exception);
            ev.Handled = true; // док не должен падать из-за одной ошибки
        };
        AppDomain.CurrentDomain.UnhandledException += (_, ev) =>
        {
            if (ev.ExceptionObject is Exception ex) Log.Error(ex);
            RestoreTaskbar();
        };

        Config = DockConfig.Load();
        if (!Config.FirstRunDone) FirstRun();

        Weather = new WeatherService();
        Media = new MediaService();
        Stats = new SystemStats();

        Dock = new DockWindow();
        Dock.Show();

        Weather.Start();
        _ = Media.StartAsync();
        Stats.Start();

        foreach (DesktopWidgetConfig w in Config.DesktopWidgets) ShowDesktopWidget(w);

        ApplyTaskbar();
        AutoStart.Apply(Config.AutoStart);
        CreateTray();
        ListenForSecondInstance();
    }

    private static void FirstRun()
    {
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        Config.Pinned.Add(new AppItem { Path = explorer, Name = "Проводник" });
        Config.FirstRunDone = true;
        Config.Save();
    }

    // ---------- окна ----------

    public static void ToggleLaunchpad()
    {
        if (_launchpad is { IsVisible: true })
        {
            _launchpad.CloseAnimated();
            return;
        }
        _launchpad ??= new LaunchpadWindow();
        _launchpad.ShowAnimated();
    }

    public static void ShowSettings()
    {
        if (_settings == null)
        {
            _settings = new SettingsWindow();
            _settings.Closed += (_, _) => _settings = null;
            _settings.Show();
        }
        _settings.Activate();
    }

    // ---------- виджеты на рабочем столе ----------

    public static void ShowWidgetGallery()
    {
        if (_gallery == null)
        {
            _gallery = new WidgetGalleryWindow();
            _gallery.Closed += (_, _) => _gallery = null;
            _gallery.Show();
        }
        _gallery.Activate();
    }

    /// <summary>Новый виджет — в середину монитора, где сейчас курсор.</summary>
    public static void AddDesktopWidget(string kind)
    {
        MonitorInfo m = Monitors.UnderCursor();
        var cfg = new DesktopWidgetConfig
        {
            Kind = kind,
            X = m.Work.Left + m.Work.Width / 2 - (int)(180 * m.Scale),
            Y = m.Work.Top + m.Work.Height / 2 - (int)(150 * m.Scale),
        };
        Config.DesktopWidgets.Add(cfg);
        Config.Save();
        ShowDesktopWidget(cfg);
    }

    private static void ShowDesktopWidget(DesktopWidgetConfig cfg)
    {
        try
        {
            var w = new DesktopWidgetWindow(cfg);
            DesktopWidgets.Add(w);
            w.PlaceAndShow();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    public static void RemoveDesktopWidget(DesktopWidgetWindow w)
    {
        Config.DesktopWidgets.Remove(w.Config);
        Config.Save();
        DesktopWidgets.Remove(w);
        w.Close();
    }

    /// <summary>Ярлыки Launchpad изменились (например, добавили из дока) — перерисовать, если окно уже создано.</summary>
    public static void LaunchpadChanged() => _launchpad?.Reload();

    // ---------- панель задач Windows ----------

    public static void ApplyTaskbar()
    {
        try
        {
            if (Config.HideTaskbar)
            {
                _taskbarStateBefore ??= Native.GetTaskbarState();
                Native.SetTaskbarState(Native.ABS_AUTOHIDE);
            }
            else
            {
                RestoreTaskbar();
            }
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    }

    private static void RestoreTaskbar()
    {
        if (_taskbarStateBefore is int state)
        {
            try { Native.SetTaskbarState(state); } catch { }
            _taskbarStateBefore = null;
        }
    }

    // ---------- трей ----------

    private static void CreateTray()
    {
        var menu = new WF.ContextMenuStrip();
        menu.Items.Add("Launchpad", null, (_, _) => ToggleLaunchpad());
        menu.Items.Add("Настройки", null, (_, _) => ShowSettings());
        menu.Items.Add(new WF.ToolStripSeparator());
        menu.Items.Add("Выход", null, (_, _) => Quit());
        _tray = new WF.NotifyIcon
        {
            Icon = TrayIcon.Create(),
            Text = "Capsul Dock",
            Visible = true,
            ContextMenuStrip = menu,
        };
        _tray.MouseClick += (_, e) =>
        {
            if (e.Button == WF.MouseButtons.Left) ToggleLaunchpad();
        };
    }

    public static void Quit()
    {
        RestoreTaskbar();
        Dock?.ReleaseAppBar();
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        RestoreTaskbar();
        base.OnExit(e);
    }

    // ---------- второй экземпляр ----------

    private static EventWaitHandle? _signal;

    private static void ListenForSecondInstance()
    {
        _signal = new EventWaitHandle(false, EventResetMode.AutoReset, "CapsulDock.ShowLaunchpad");
        var t = new Thread(() =>
        {
            while (_signal.WaitOne())
                Current.Dispatcher.BeginInvoke(new Action(ToggleLaunchpad));
        }) { IsBackground = true };
        t.Start();
    }

    private static void SignalRunningInstance()
    {
        try
        {
            if (EventWaitHandle.TryOpenExisting("CapsulDock.ShowLaunchpad", out EventWaitHandle? h)) h.Set();
        }
        catch
        {
            // первый экземпляр ещё запускается
        }
    }
}
