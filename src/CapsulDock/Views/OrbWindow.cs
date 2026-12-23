using System;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using CapsulDock.Services;
using WikarIsland.Controls;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Шарик Капсулы: круглое окно поверх остальных с точечной головой. Показывает, что делает помощник (ждёт, слушает, думает,
/// говорит), таскается мышью, по просьбе меняет размер и переезжает. Щелчок прерывает Капсулку, правый щелчок — меню.
/// Фокус не забирает. Закрыт или спрятан за полноэкранной программой — ни кадров, ни разбора звука.
/// Окно не WPF: прозрачное окно WPF на каждый кадр тратит в десятки раз больше, чем сама рисовка (<see cref="OrbFrame"/>).
/// </summary>
public sealed class OrbWindow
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
            _instance.Start();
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
    public static void ApplySettings()
    {
        _instance?.Settle(animate: true);
        _instance?.Wake(); // движение в покое могли только что включить
    }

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

    private readonly LayeredSurface _shadow, _surface; // тень пропускает щелчки, шарик — нет
    private readonly OrbFrame _frame = new();
    private readonly ContextMenu _menu = new();
    private readonly OrbMotion _motion = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _frames = new(DispatcherPriority.Render);
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly OrbCard _card;
    private MonitorInfo _monitor;
    private CorePhase _phase = CorePhase.Idle;
    private double _lastFrame;
    private bool _running, _closed;

    private OrbPlace _place, _from, _to; // где шарик сейчас и откуда-куда едет
    private double _shadowSize = -1;     // для какого диаметра нарисована тень
    private int _shadowSide;
    private (int X, int Y) _shadowAt;
    private double _moveStart = -1, _moveSeconds;

    private OrbWindow()
    {
        _shadow = new LayeredSurface("", clickThrough: true);
        _surface = new LayeredSurface("Шарик Капсулы", clickThrough: false, OnMessage);
        _menu.Closed += (_, _) =>
        {
            // меню закрыли, ничего не открыв, — фокус обратно программе
            if (!_closed && Native.GetForegroundWindow() == _surface.Handle && Native.IsWindow(ForegroundTracker.Last) && !Native.IsIconic(ForegroundTracker.Last))
                Native.SetForegroundWindow(ForegroundTracker.Last);
        };
        _monitor = FindMonitor();
        _card = new OrbCard(() => (_place, _monitor));

        _frames.Tick += (_, _) => OnFrame();
        _watch.Tick += (_, _) => UpdateVisibility();
        WikarIsland.App.Voice.Changed += UpdatePhase;
        WikarIsland.App.Speech.SpeakingChanged += UpdatePhase;
        ChatPanel.ActivityChanged += UpdatePhase;
        KnowledgeCards.ScreenVisible = () => IsVisibleOnScreen;
    }

    private void Start()
    {
        Settle(animate: false);
        UpdateVisibility();
        UpdatePhase();
        _watch.Start();
    }

    private void Close()
    {
        if (_closed) return;
        _closed = true;
        _dragging = false;
        _watch.Stop();
        UpdateVisibility();
        WikarIsland.App.Voice.Changed -= UpdatePhase;
        WikarIsland.App.Speech.SpeakingChanged -= UpdatePhase;
        ChatPanel.ActivityChanged -= UpdatePhase;
        _card.Dispose();
        _menu.IsOpen = false;
        _surface.Dispose();
        _shadow.Dispose();
        if (ReferenceEquals(_instance, this)) _instance = null;
        OpenChanged?.Invoke();
    }

    // ---------- кадры ----------

    /// <summary>За полноэкранной игрой или видео шарика нет, как и дока.</summary>
    private void UpdateVisibility()
    {
        bool hide = App.Config.HideInFullscreen && !_dragging && Native.IsFullscreenForeground(_surface.Handle, _monitor.Bounds);
        bool visible = !_closed && !hide;
        _visibleOnScreen = visible;
        if (visible == _running) return;
        _running = visible;
        if (!_closed)
        {
            // тень показываем первой: шарик ложится поверх неё
            _shadow.Show(visible);
            _surface.Show(visible);
        }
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
        if (!_frames.Dispatcher.CheckAccess())
        {
            _frames.Dispatcher.BeginInvoke(new Action(UpdatePhase));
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
        SetInterval(10);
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

    /// <summary>Нарисовать шарик и показать его на своём месте.</summary>
    private void Apply()
    {
        if (_closed) return;
        _frame.Draw(_place.Size, _motion);
        PlaceShadow();
        _surface.Update(_frame.Pixels, _frame.Size, _frame.Size, Edge(_place.CenterX, _frame.Size), Edge(_place.CenterY, _frame.Size));
    }

    private void PlaceShadow()
    {
        int x = Edge(_place.CenterX, _shadowSide), y = Edge(_place.CenterY, _shadowSide);
        if (_shadowSize == _place.Size)
        {
            if ((x, y) != _shadowAt) _shadow.Move(x, y);
        }
        else
        {
            byte[] shadow = OrbFrame.Shadow(_place.Size, out _shadowSide);
            (x, y) = (Edge(_place.CenterX, _shadowSide), Edge(_place.CenterY, _shadowSide));
            _shadow.Update(shadow, _shadowSide, _shadowSide, x, y);
            _shadowSize = _place.Size;
        }
        _shadowAt = (x, y);
    }

    private static int Edge(double center, int side) => (int)Math.Round(center - side / 2.0);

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
        if (_closed || _dragging) return;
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

    // ---------- мышь и сообщения Windows ----------

    private bool _dragging, _moved;
    private Native.POINT _grab;
    private double _grabX, _grabY;

    [DllImport("user32.dll")] private static extern IntPtr SetCapture(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool ReleaseCapture();
    [DllImport("user32.dll")] private static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] private static extern IntPtr LoadCursorW(IntPtr instance, IntPtr name);
    private static readonly IntPtr Hand = LoadCursorW(IntPtr.Zero, 32649 /* IDC_HAND */);

    private IntPtr? OnMessage(int msg, IntPtr wParam, IntPtr lParam)
    {
        switch (msg)
        {
            case 0x21: // WM_MOUSEACTIVATE: фокус остаётся у программы
                return 3; // MA_NOACTIVATE
            case 0x20: // WM_SETCURSOR
                SetCursor(Hand);
                return 1;
            case 0x201: // WM_LBUTTONDOWN
                Grab();
                return 0;
            case 0x200: // WM_MOUSEMOVE
                Drag();
                return 0;
            case 0x202: // WM_LBUTTONUP
                bool click = _dragging && !_moved;
                if (_dragging) ReleaseCapture(); // дальше — WM_CAPTURECHANGED
                if (click) CoreDriver.InterruptVoice("Шарик");
                return 0;
            case 0x215: // WM_CAPTURECHANGED: отпустили или Windows забрала мышь
                Drop();
                return 0;
            case 0x205: // WM_RBUTTONUP
                if (_dragging) return 0;
                // без этого меню не закрылось бы щелчком мимо
                Native.SetForegroundWindow(_surface.Handle);
                _menu.Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint;
                FillMenu(_menu);
                _menu.IsOpen = true;
                return 0;
            case 0x10: // WM_CLOSE
                Close();
                return 0;
            case 0x7E: // WM_DISPLAYCHANGE
            case 0x1A when wParam.ToInt64() == 0x2F: // WM_SETTINGCHANGE, SPI_SETWORKAREA
                // экран, масштаб или панели изменились — шарик остаётся в своём углу
                _frames.Dispatcher.BeginInvoke(() => Settle(animate: false), DispatcherPriority.Background);
                return null;
            default:
                return null;
        }
    }

    private void Grab()
    {
        if (!Native.GetCursorPos(out _grab)) return;
        // схватили на ходу — остаётся там, где сейчас; размер доводится после
        _moveStart = -1;
        _grabX = _grab.X - _place.CenterX;
        _grabY = _grab.Y - _place.CenterY;
        _dragging = true;
        _moved = false;
        SetCapture(_surface.Handle);
    }

    private void Drag()
    {
        if (!_dragging || !Native.GetCursorPos(out Native.POINT c)) return;
        if (!_moved && Math.Abs(c.X - _grab.X) + Math.Abs(c.Y - _grab.Y) < 5) return;
        _moved = true;
        _monitor = Monitors.UnderCursor();
        _place = OrbRules.Around(c.X - _grabX, c.Y - _grabY, _place.Size, AreaOf(_monitor));
        PlaceShadow();
        _surface.Move(Edge(_place.CenterX, _frame.Size), Edge(_place.CenterY, _frame.Size));
    }

    private void Drop()
    {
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
