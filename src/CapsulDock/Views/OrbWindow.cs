using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Controls;
using CapsulDock.Services;
using WikarIsland.Controls;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Шарик Капсулы: круглое окно поверх остальных с точечной головой. Показывает, что делает помощник (ждёт, слушает, думает,
/// говорит), таскается мышью, по просьбе меняет размер и переезжает. Щелчок прерывает Капсулку, правый щелчок — меню.
/// Фокус не забирает. Закрыт или спрятан за полноэкранной программой — ни кадров, ни разбора звука.
/// </summary>
public sealed class OrbWindow : Window
{
    private static OrbWindow? _instance;
    private static volatile bool _visibleOnScreen;

    private static OrbConfig Cfg => App.Config.Orb;

    public static bool IsOpen => _instance != null;

    /// <summary>Шарик на экране и не спрятан. Можно читать из любого потока.</summary>
    public static bool IsVisibleOnScreen => _visibleOnScreen;

    /// <summary>Шарик открыли или закрыли — точка под кнопкой в доке.</summary>
    public static event Action? OpenChanged;

    // ---------- открыть и закрыть ----------

    public static void Open()
    {
        if (_instance != null || !WikarIsland.App.Started) return; // шарику нужен голос Капсулы
        try
        {
            _instance = new OrbWindow();
            _instance.Show();
        }
        catch (Exception ex)
        {
            Log.Error(ex);
            OrbWindow? broken = _instance;
            _instance = null;
            broken?.Close();
            return;
        }
        OpenChanged?.Invoke();
    }

    public static void CloseIfOpen() => _instance?.Close();

    public static void Toggle()
    {
        if (_instance != null) _instance.Close();
        else Open();
    }

    /// <summary>Открыть вместе с Доком (если включено): ждём, пока запустится Капсула.</summary>
    public static void OpenOnStart()
    {
        if (!App.Config.CapsulWindow.OpenOnStart) return;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        wait.Tick += (_, _) =>
        {
            if (!WikarIsland.App.Started) return;
            wait.Stop();
            if (App.Config.CapsulWindow.OpenOnStart) Open();
        };
        wait.Start();
    }

    /// <summary>Настройки шарика или верхней панели изменились.</summary>
    public static void ApplySettings() => _instance?.Settle(animate: true);

    /// <summary>
    /// Выполнить просьбу: размер или переезд. Закрытый шарик сначала открывается. Возвращает, что сказать; пусто — всё видно и так.
    /// Можно звать из любого потока.
    /// </summary>
    public static string Ask(OrbAsk ask)
    {
        Dispatcher ui = Application.Current.Dispatcher;
        if (!ui.CheckAccess()) return ui.Invoke(() => Ask(ask));
        string answer = "";
        if (ask.Kind == OrbAskKind.Move) Cfg.Spot = ask.Spot;
        else
        {
            double was = OrbRules.ClampInches(Cfg.Inches);
            Cfg.Inches = OrbRules.Resize(was, ask.Kind);
            if (Cfg.Inches == was && ask.Kind == OrbAskKind.Smaller) answer = "Меньше уже некуда, сэр.";
            if (Cfg.Inches == was && ask.Kind == OrbAskKind.Larger) answer = "Больше уже некуда, сэр.";
        }
        App.Config.Save();
        if (_instance is { } w) w.Settle(animate: true);
        else Open();
        return answer;
    }

    // ---------- окно ----------

    private const double ResizeSeconds = .45, MoveSeconds = .7;

    private readonly OrbView _view = new();
    private readonly OrbMotion _motion = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _frames = new(DispatcherPriority.Render);
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly OrbCard _card;
    private IntPtr _hwnd;
    private MonitorInfo _monitor;
    private CorePhase _phase = CorePhase.Idle;
    private double _lastFrame;
    private bool _running, _closed;

    private OrbPlace _place, _from, _to; // где шарик сейчас и откуда-куда едет
    private OrbArea _window;             // окно вокруг него
    private double _moveStart = -1, _moveSeconds;

    private OrbWindow()
    {
        Title = "Капсула";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = Height = 100; // настоящий размер ставит Apply в пикселях
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        Content = _view;
        _view.Cursor = Cursors.Hand;
        _view.ContextMenu = new ContextMenu();
        _view.ContextMenu.Opened += (_, _) => FillMenu(_view.ContextMenu);
        System.Windows.Automation.AutomationProperties.SetName(this, "Шарик Капсулы");
        _monitor = FindMonitor();
        _card = new OrbCard(() => (_place, _monitor));

        _frames.Tick += (_, _) => OnFrame();
        _watch.Tick += (_, _) => UpdateVisibility();
        WikarIsland.App.Voice.Changed += UpdatePhase;
        WikarIsland.App.Speech.SpeakingChanged += UpdatePhase;
        ChatPanel.ActivityChanged += UpdatePhase;
        KnowledgeCards.ScreenVisible = () => IsVisibleOnScreen;
        Loaded += (_, _) =>
        {
            UpdateVisibility();
            UpdatePhase();
            _watch.Start();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(_hwnd);
        NativeMethods.AddExStyle(_hwnd, NativeMethods.WS_EX_NOACTIVATE);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        Settle(animate: false);
    }

    private const int WmSettingChange = 0x1A, WmDisplayChange = 0x7E, SpiSetWorkArea = 0x2F;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // экран, масштаб или панели изменились — шарик остаётся в своём углу
        if (msg == WmDisplayChange || (msg == WmSettingChange && wParam.ToInt64() == SpiSetWorkArea))
            Dispatcher.BeginInvoke(() => Settle(animate: false), DispatcherPriority.Background);
        return IntPtr.Zero;
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        // WPF растянул окно под новый масштаб, а размер шарика задан в пикселях
        Dispatcher.BeginInvoke(() => Apply(force: true), DispatcherPriority.Render);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _watch.Stop();
        UpdateVisibility();
        WikarIsland.App.Voice.Changed -= UpdatePhase;
        WikarIsland.App.Speech.SpeakingChanged -= UpdatePhase;
        ChatPanel.ActivityChanged -= UpdatePhase;
        _card.Dispose();
        if (ReferenceEquals(_instance, this)) _instance = null;
        OpenChanged?.Invoke();
        base.OnClosed(e);
    }

    // ---------- кадры ----------

    /// <summary>За полноэкранной игрой или видео шарика нет, как и дока.</summary>
    private void UpdateVisibility()
    {
        bool hide = App.Config.HideInFullscreen && !_dragging && Native.IsFullscreenForeground(_hwnd, _monitor.Bounds);
        bool visible = !_closed && !hide;
        if (!_closed && (Visibility == Visibility.Visible) != visible)
        {
            Visibility = visible ? Visibility.Visible : Visibility.Hidden;
            if (visible)
            {
                Topmost = false;
                Topmost = true;
            }
        }
        _visibleOnScreen = visible;
        if (visible == _running) return;
        _running = visible;
        if (visible)
        {
            AssistantAudioMeter.Attach();
            Wake();
        }
        else
        {
            _frames.Stop();
            AssistantAudioMeter.Detach();
            KnowledgeCards.Close(); // шарика не видно — карточку показывать не рядом с чем
        }
    }

    private void UpdatePhase()
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(UpdatePhase));
            return;
        }
        if (_closed) return;
        CorePhase phase = CoreDriver.CurrentPhase(error: false);
        if (phase == _phase) return;
        _phase = phase;
        Wake();
    }

    private void Wake()
    {
        if (!_running) return;
        if (!_frames.IsEnabled) _lastFrame = _clock.Elapsed.TotalSeconds; // стояли — без скачка времени
        SetInterval(16);
    }

    private void SetInterval(int ms)
    {
        if (ms <= 0)
        {
            _frames.Stop();
            return;
        }
        var span = TimeSpan.FromMilliseconds(ms);
        if (_frames.Interval != span) _frames.Interval = span;
        if (!_frames.IsEnabled) _frames.Start();
    }

    private void OnFrame()
    {
        if (_closed || !_running) return;
        double now = _clock.Elapsed.TotalSeconds, dt = now - _lastFrame;
        _lastFrame = now;
        double level = _phase switch
        {
            CorePhase.Listening => WikarIsland.App.Voice.MicLevel,
            CorePhase.Speaking => AssistantAudioMeter.Level,
            _ => 0,
        };
        _motion.Step(dt, _phase, level);
        if (_moveStart >= 0)
        {
            double t = (now - _moveStart) / _moveSeconds;
            _place = t >= 1 ? _to : OrbPlace.Mix(_from, _to, OrbRules.Ease(t));
            if (t >= 1) _moveStart = -1;
        }
        Apply();
        SetInterval(OrbRules.FrameInterval(_phase, _motion.Settled, _moveStart >= 0, App.Config.CapsulWindow.IdleMotion));
    }

    /// <summary>Поставить окно вокруг шарика и нарисовать его.</summary>
    private void Apply(bool force = false)
    {
        if (_hwnd == IntPtr.Zero || _closed) return;
        // пока размер меняется, окно сразу охватывает начало и конец пути: иначе круг дрожал бы вместе с окном
        bool resizing = _moveStart >= 0 && _from.Size != _to.Size;
        OrbArea need = resizing ? Union(Around(_from), Around(_to)) : Around(_place);
        if (force || need != _window)
        {
            _window = need;
            Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, (int)need.Left, (int)need.Top, (int)need.Width, (int)need.Height, Native.SWP_NOACTIVATE);
        }
        _view.Show(_motion, _place.X - need.Left, _place.Y - need.Top, _place.Size, VisualTreeHelper.GetDpi(this).DpiScaleX);
    }

    private static OrbArea Around(OrbPlace p)
    {
        double pad = Math.Ceiling(p.Size / 2 * OrbView.Halo) + 2, x = Math.Round(p.X), y = Math.Round(p.Y), side = Math.Ceiling(p.Size);
        return new OrbArea(x - pad, y - pad, x + side + pad, y + side + pad);
    }

    private static OrbArea Union(OrbArea a, OrbArea b) =>
        new(Math.Min(a.Left, b.Left), Math.Min(a.Top, b.Top), Math.Max(a.Right, b.Right), Math.Max(a.Bottom, b.Bottom));

    // ---------- место и размер ----------

    private static MonitorInfo FindMonitor() =>
        Monitors.All().FirstOrDefault(m => Cfg.Monitor.Length > 0 && (m.Id ?? m.Device) == Cfg.Monitor) ?? Monitors.Primary();

    private static OrbArea AreaOf(MonitorInfo m)
    {
        TopBarConfig bar = App.Config.TopBar;
        double scale = m.Scale;
        bool hasBar = bar.Enabled && (bar.AllMonitors || m.Primary);
        double barBottom = hasBar ? m.Bounds.Top + Math.Ceiling(TopBarWindow.BarHeight * scale) : m.Bounds.Top;
        return OrbRules.Area(new OrbArea(m.Work.Left, m.Work.Top, m.Work.Right, m.Work.Bottom), barBottom, scale);
    }

    private static double DiameterOn(MonitorInfo m, OrbArea area)
    {
        double raw = 0;
        try
        {
            if (Native.GetDpiForMonitor(m.Handle, 2 /* MDT_RAW_DPI: настоящая плотность по паспорту монитора */, out uint x, out _) == 0) raw = x;
        }
        catch
        {
            // Windows не знает размер монитора — считаем по масштабу
        }
        return OrbRules.Diameter(Cfg.Inches, OrbRules.PixelsPerInch(raw, m.Scale), area);
    }

    /// <summary>Привести шарик к настройкам: размер в дюймах, угол или место, монитор.</summary>
    private void Settle(bool animate)
    {
        if (_closed || _dragging || _hwnd == IntPtr.Zero) return;
        _monitor = FindMonitor();
        OrbArea area = AreaOf(_monitor);
        double size = DiameterOn(_monitor, area);
        OrbPlace to = Cfg.Spot != OrbSpot.None ? OrbRules.Put(Cfg.Spot, size, area)
            : OrbRules.Around(area.Left + Cfg.X * area.Width, area.Top + Cfg.Y * area.Height, size, area);
        if (animate && _running)
        {
            if (to == (_moveStart >= 0 ? _to : _place)) return;
            _from = _place;
            _to = to;
            _moveSeconds = _from.Size != to.Size ? ResizeSeconds : MoveSeconds;
            _moveStart = _clock.Elapsed.TotalSeconds;
            Wake();
            return;
        }
        _moveStart = -1;
        _place = to;
        Apply();
    }

    // ---------- мышь ----------

    private bool _dragging, _moved;
    private Native.POINT _grab;
    private double _grabX, _grabY;

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (!Native.GetCursorPos(out _grab) || !_view.CaptureMouse()) return;
        // схватили на ходу — остаётся там, где сейчас; размер доводится после
        _moveStart = -1;
        _grabX = _grab.X - _place.CenterX;
        _grabY = _grab.Y - _place.CenterY;
        _dragging = true;
        _moved = false;
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (!_dragging || !Native.GetCursorPos(out Native.POINT c)) return;
        if (!_moved && Math.Abs(c.X - _grab.X) + Math.Abs(c.Y - _grab.Y) < 5) return;
        _moved = true;
        _monitor = Monitors.UnderCursor();
        _place = OrbRules.Around(c.X - _grabX, c.Y - _grabY, _place.Size, AreaOf(_monitor));
        Apply();
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        if (!_dragging) return;
        bool click = !_moved;
        _view.ReleaseMouseCapture(); // дальше — OnLostMouseCapture
        if (click) CoreDriver.InterruptVoice("Шарик");
    }

    protected override void OnLostMouseCapture(MouseEventArgs e)
    {
        base.OnLostMouseCapture(e);
        if (!_dragging) return;
        _dragging = false;
        if (_moved)
        {
            OrbArea area = AreaOf(_monitor);
            Cfg.Monitor = _monitor.Id ?? _monitor.Device;
            Cfg.Spot = OrbRules.SpotAt(_place, area, _monitor.Scale);
            Cfg.X = (_place.CenterX - area.Left) / Math.Max(1, area.Width);
            Cfg.Y = (_place.CenterY - area.Top) / Math.Max(1, area.Height);
            App.Config.Save();
        }
        Settle(animate: true); // у другого монитора дюйм в пикселях другой, а у угла шарик прилипает
    }

    // ---------- меню ----------

    private static void FillMenu(ContextMenu m)
    {
        m.Items.Clear();
        m.Items.Add(DockWindow.Item("Уменьшить", () => Ask(new OrbAsk(OrbAskKind.Smaller))));
        m.Items.Add(DockWindow.Item("Увеличить", () => Ask(new OrbAsk(OrbAskKind.Larger))));
        m.Items.Add(DockWindow.Item("Обычный размер", () => Ask(new OrbAsk(OrbAskKind.Normal))));
        var where = new MenuItem { Header = "Переместить" };
        foreach ((string title, OrbSpot spot) in new[]
                 {
                     ("В правый нижний угол", OrbSpot.BottomRight), ("В левый нижний угол", OrbSpot.BottomLeft),
                     ("В правый верхний угол", OrbSpot.TopRight), ("В левый верхний угол", OrbSpot.TopLeft), ("В центр", OrbSpot.Center),
                 })
        {
            MenuItem i = DockWindow.Item(title, () => Ask(new OrbAsk(OrbAskKind.Move, spot)));
            i.IsChecked = Cfg.Spot == spot;
            where.Items.Add(i);
        }
        m.Items.Add(where);
        m.Items.Add(new Separator());
        // верхняя панель может быть выключена — то же самое доступно отсюда
        var panels = new MenuItem { Header = "Открыть" };
        foreach (SideItem item in BarIcons.Visible())
        {
            SideItem mine = item;
            panels.Items.Add(DockWindow.Item(item.Title, () => BarIcons.OpenAtCursor(mine)));
        }
        m.Items.Add(panels);
        m.Items.Add(DockWindow.Item("Настройки шарика…", () => CenterWindow.Open("caps")));
        m.Items.Add(new Separator());
        m.Items.Add(DockWindow.Item("Скрыть шарик", CloseIfOpen));
    }
}
