using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Glass;
using CapsulDock.Services;
using ManagedShell.WindowsTasks;

namespace CapsulDock.Views;

/// <summary>
/// Нижняя панель в стиле macOS на одном мониторе: Launchpad, закреплённые программы, музыка,
/// справа — запущенные программы, значки трея, раскладка, сеть и громкость.
/// Окно прозрачное и широкое — сквозь пустые места клики проходят на рабочий стол.
/// </summary>
public sealed class DockWindow : Window
{
    public const string DragFormat = "CapsulDock.Item";
    private const double Pad = 8, DotArea = 8, BottomGap = 6;

    private readonly Grid _host = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Border _shelf = new();
    private readonly GlassPane _glass;
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly StackPanel _running = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
    private FrameworkElement? _runningSeparator;
    private readonly List<DockIcon> _icons = new();
    private readonly List<DockIcon> _runningIcons = new();
    private string _runningKeys = "";
    private readonly List<WidgetTile> _widgets = new();
    private DockEyes? _eyesTile;
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private IntPtr _hwnd;
    private uint _appBarMessage;
    private bool _appBarRegistered;
    private bool _hiddenForFullscreen;
    private bool _animating;
    /// <summary>Идёт перетаскивание панели мышью.</summary>
    private bool _dragging;
    private Native.POINT _dragStartCursor;
    private DockPlacement? _dragStartPlacement;

    /// <summary>Имя устройства монитора (\\.\DISPLAY1), на котором стоит эта панель.</summary>
    public string Device { get; }
    private MonitorInfo _monitor;

    private double Base => App.Config.IconSize;
    private double MaxScale => App.Config.Magnify ? App.Config.MagnifyScale : 1.0;

    internal DockWindow(MonitorInfo monitor)
    {
        Device = monitor.Device;
        _monitor = monitor;
        Title = "Capsul Dock";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        Topmost = true;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        AllowDrop = true;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];

        _shelf.VerticalAlignment = VerticalAlignment.Bottom;
        _shelf.Background = (Brush)Application.Current.Resources["GlassBrush"];
        _shelf.BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"];
        _shelf.BorderThickness = new Thickness(1);
        _shelf.Child = _glass = new GlassPane(_shelf, GlassPlace.Dock, () => _shelf.CornerRadius.TopLeft);
        // почти прозрачный фон: курсор в щели между увеличенными значками не «проваливается» сквозь док
        _host.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        _host.Children.Add(_shelf);
        _host.Children.Add(_items);
        Content = _host;

        _host.ContextMenu = new ContextMenu();
        _host.ContextMenu.Opened += (_, _) => FillBackgroundMenu(_host.ContextMenu);
        DragOver += OnDragOver;
        Drop += OnDrop;

        // откреплённую панель тянем за полку (пустое место между значками)
        _host.MouseLeftButtonDown += (_, e) =>
        {
            if (!App.Config.DockUnlocked) return;
            if (e.OriginalSource != _shelf && e.OriginalSource != _host && e.OriginalSource != _items && e.OriginalSource != _running) return;
            Native.GetCursorPos(out _dragStartCursor);
            _dragStartPlacement = CurrentPlacement();
            _dragging = true;
            _host.CaptureMouse();
            e.Handled = true;
        };
        _host.MouseMove += (_, _) =>
        {
            if (!_dragging || _dragStartPlacement == null) return;
            Native.GetCursorPos(out Native.POINT c);
            Native.RECT m = _monitor.Bounds;
            double cx = _dragStartPlacement.CenterX + (c.X - _dragStartCursor.X) / (double)m.Width;
            double bottom = _dragStartPlacement.Bottom + (c.Y - _dragStartCursor.Y) / (double)m.Height;
            ApplyPlacement(Clamp(new DockPlacement { CenterX = cx, Bottom = bottom }));
        };
        _host.MouseLeftButtonUp += (_, e) =>
        {
            if (!_dragging) return;
            _dragging = false;
            _host.ReleaseMouseCapture();
            App.Config.Placements[Device] = _livePlacement ?? CurrentPlacement();
            App.Config.Save();
            e.Handled = true;
        };
        _host.SizeChanged += (_, _) =>
        {
            if (App.Config.Placements.ContainsKey(Device)) ApplyHorizontal(_livePlacement ?? CurrentPlacement());
        };
        _watch.Tick += (_, _) => Watch();
        App.TasksChanged += OnTasksChanged;
        OrbWindow.OpenChanged += OnCapsulWindow;
        Closed += (_, _) =>
        {
            App.TasksChanged -= OnTasksChanged;
            OrbWindow.OpenChanged -= OnCapsulWindow;
            _watch.Stop();
            foreach (WidgetTile w in _widgets) w.Detach();
            ReleaseAppBar();
        };

        Rebuild();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        // сочетание регистрируется один раз на систему — у второй панели вызов просто не сработает
        Native.RegisterHotKey(_hwnd, 1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_SPACE);
        Reposition();
        // на мониторе с другим масштабом WPF пересчитывает размер окна — ставим док заново
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Background);
        _watch.Start();
    }

    // ---------- состав дока ----------

    /// <summary>Кнопка окна Капсулы (выключается в настройках); точка под ней — окно открыто.</summary>
    private DockIcon? _capsulIcon;

    private void OnCapsulWindow()
    {
        if (_capsulIcon != null) _capsulIcon.Running = OrbWindow.IsOpen;
    }

    /// <summary>Пересобрать док по настройкам (после изменения ярлыков или виджетов).</summary>
    public void Rebuild()
    {
        foreach (WidgetTile w in _widgets) w.Detach();
        _items.Children.Clear();
        _running.Children.Clear();
        _icons.Clear();
        _runningIcons.Clear();
        _runningKeys = "";
        _widgets.Clear();

        _items.Margin = new Thickness(Pad, 0, Pad, Pad);
        _shelf.Height = Base + DotArea + Pad * 2;
        _shelf.CornerRadius = new CornerRadius(Math.Min(24, Base * 0.42));
        // откреплённая панель — подсвеченная рамка и курсор «переместить»
        _shelf.BorderBrush = (Brush)Application.Current.Resources[App.Config.DockUnlocked ? "AccentBrush" : "GlassBorderBrush"];
        _shelf.BorderThickness = new Thickness(App.Config.DockUnlocked ? 2 : 1);
        _glass.Update();
        _host.Cursor = App.Config.DockUnlocked ? Cursors.SizeAll : null;

        var launchpad = DockIcon.ForLaunchpad(Base);
        launchpad.Click += (_, _) => App.ToggleLaunchpad();
        AddIcon(launchpad, _items);

        _capsulIcon = null;
        if (App.Config.ShowCapsulButton)
        {
            _capsulIcon = DockIcon.ForCapsul(Base);
            _capsulIcon.Running = OrbWindow.IsOpen;
            _capsulIcon.Click += (_, _) => OrbWindow.Toggle();
            var menu = new ContextMenu();
            menu.Items.Add(Item("Показать или скрыть шарик", OrbWindow.Toggle));
            menu.Items.Add(Item("Центр Капсулы…", () => CenterWindow.Open("control")));
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Убрать кнопку из дока", () =>
            {
                App.Config.ShowCapsulButton = false;
                App.Config.Save();
                App.RebuildDocks();
            }));
            _capsulIcon.ContextMenu = menu;
            AddIcon(_capsulIcon, _items);
        }

        foreach (AppItem item in App.Config.Pinned)
        {
            var icon = new DockIcon(item, Base);
            // папка-стопка: по клику — веер или сетка её файлов, а не окно Проводника
            if (item.Stack && App.Config.StacksEnabled && System.IO.Directory.Exists(item.Path)) _ = new StackTile(item, icon, Base);
            else icon.Click += (_, _) => OnPinnedClick(item, icon);
            icon.ContextMenu = IconMenu(item);
            AddIcon(icon, _items);
        }

        // глаза Капсулы — по центру дока, между закреплёнными программами и виджетами
        _items.Children.Add(SeparatorLine());
        _eyesTile = new DockEyes(Base) { Margin = new Thickness(Base * 0.06, 0, Base * 0.06, DotArea) };
        _items.Children.Add(_eyesTile);

        if (App.Config.ShowPanelButton)
        {
            _items.Children.Add(SeparatorLine());
            _items.Children.Add(new PanelTile(this, Base) { Margin = new Thickness(Base * 0.04, 0, Base * 0.04, DotArea) });
        }

        if (App.Config.ShowMusic)
        {
            var music = new MusicWidget(Base);
            AddWidget(music, separatorBefore: true);
            // ничего не играет — плитки нет, и черта перед ней не нужна
            if (_items.Children[_items.Children.Count - 2] is FrameworkElement line)
                line.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Visibility)) { Source = music });
        }

        if (App.Config.ShowRunning)
        {
            _runningSeparator = SeparatorLine();
            _runningSeparator.Visibility = Visibility.Collapsed;
            _items.Children.Add(_runningSeparator);
            _items.Children.Add(_running);
        }

        bool first = true;
        if (App.Config.PhoneEnabled && App.Config.PhoneDockIcon && App.Config.PhoneDevices.Count > 0)
        {
            _items.Children.Add(SeparatorLine());
            _items.Children.Add(new PhoneTile(Base) { Margin = new Thickness(Base * 0.04, 0, Base * 0.04, DotArea) });
        }
        if (App.Config.ShowTray)
        {
            AddWidget(new TrayWidget(Base), separatorBefore: first);
            first = false;
        }
        if (App.Config.ShowStatus) AddWidget(new StatusWidget(Base, this), separatorBefore: first);

        Height = Base * Math.Max(1, MaxScale) + DotArea + Pad * 2 + BottomGap + 12;
        if (_hwnd != IntPtr.Zero) Reposition();
        OnTasksChanged();
    }

    /// <summary>Глаза Капсулы в этой панели.</summary>
    internal DockEyes? Eyes => _eyesTile;

    public bool IsPrimary => _monitor.Primary;

    /// <summary>Где глаза на экране (DIP) — от них открывается панель Капсулы и над ними всплывает карточка.</summary>
    public Rect? EyesAnchor() => _hiddenForFullscreen ? null : _eyesTile?.ScreenRect(_shelf);

    /// <summary>Место для панели Капсулы: над полкой, по центру глаз (физические пиксели).</summary>
    internal WikarIsland.DockPlace? PanelPlace()
    {
        if (_hiddenForFullscreen || _eyesTile is not { IsVisible: true, ActualWidth: > 0 } eyes) return null;
        Point a = eyes.PointToScreen(new Point(0, 0)), b = eyes.PointToScreen(new Point(eyes.ActualWidth, 0));
        Point top = _shelf.PointToScreen(new Point(0, 0)), bottom = _shelf.PointToScreen(new Point(0, _shelf.ActualHeight));
        Native.RECT w = (Monitors.All().FirstOrDefault(m => m.Device == Device) ?? _monitor).Work;
        return new WikarIsland.DockPlace(new ScreenBox(a.X, top.Y, Math.Max(1, b.X - a.X), Math.Max(1, bottom.Y - top.Y)),
            new ScreenBox(w.Left, w.Top, w.Width, w.Height), _monitor.Scale);
    }

    private void AddIcon(DockIcon icon, Panel panel)
    {
        icon.Margin = new Thickness(Base * 0.06, 0, Base * 0.06, 0);
        icon.MouseEnter += (_, _) => StartAnimation();
        panel.Children.Add(icon);
        _icons.Add(icon);
    }

    private void AddWidget(WidgetTile w, bool separatorBefore)
    {
        if (separatorBefore) _items.Children.Add(SeparatorLine());
        w.Margin = new Thickness(Base * 0.08, 0, Base * 0.08, DotArea);
        _items.Children.Add(w);
        _widgets.Add(w);
    }

    private FrameworkElement SeparatorLine() => new Border
    {
        Width = 1,
        Height = Base * 0.8,
        Margin = new Thickness(Base * 0.14, 0, Base * 0.14, DotArea + Base * 0.1),
        Background = (Brush)Application.Current.Resources["DividerBrush"],
        VerticalAlignment = VerticalAlignment.Bottom,
    };

    // ---------- запущенные программы ----------

    private void OnTasksChanged()
    {
        List<RunningApp> all = App.RunningApps();

        // точки у закреплённых
        foreach (DockIcon icon in _icons.Where(i => i.Item != null))
            icon.Running = all.Any(a => a.Matches(icon.Item!));

        if (!App.Config.ShowRunning) return;
        // справа — только то, что не закреплено
        List<RunningApp> extra = all.Where(a => !App.Config.Pinned.Any(a.Matches)).ToList();
        string keys = string.Join("|", extra.Select(a => a.Key));
        if (keys == _runningKeys)
        {
            // те же программы — обновить подписи и окна
            for (int i = 0; i < extra.Count && i < _runningIcons.Count; i++)
            {
                _runningIcons[i].Tag = extra[i];
                _runningIcons[i].ToolTip = extra[i].Name;
            }
            return;
        }
        _runningKeys = keys;
        foreach (DockIcon old in _runningIcons) _icons.Remove(old);
        _runningIcons.Clear();
        _running.Children.Clear();
        foreach (RunningApp app in extra)
        {
            DockIcon icon = DockIcon.ForRunning(app, Base);
            icon.Tag = app;
            icon.Click += (_, _) =>
            {
                if (icon.Tag is RunningApp a) a.Activate(LastForeground);
            };
            icon.ContextMenu = new ContextMenu();
            icon.ContextMenu.Opened += (_, _) =>
            {
                if (icon.Tag is RunningApp a) FillRunningMenu(icon.ContextMenu, a);
            };
            AddIcon(icon, _running);
            _runningIcons.Add(icon);
        }
        if (_runningSeparator != null) _runningSeparator.Visibility = extra.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnPinnedClick(AppItem item, DockIcon icon)
    {
        // у программы есть окна — переключиться на них, иначе запустить
        RunningApp? app = App.RunningApps().FirstOrDefault(a => a.Matches(item));
        if (app != null) app.Activate(LastForeground);
        else if (Launcher.Activate(item, LastForeground, "dock")) icon.Bounce();
    }

    private void FillRunningMenu(ContextMenu menu, RunningApp app)
    {
        menu.Items.Clear();
        foreach (ApplicationWindow w in app.Windows)
        {
            ApplicationWindow win = w;
            string title = string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title;
            if (title.Length > 60) title = title[..57] + "…";
            menu.Items.Add(Item(title, () => app.Show(win.Handle)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Закрепить в панели", () => App.Pin(app.ToAppItem())));
        if (app.ExePath != null) menu.Items.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(app.ExePath)));
        menu.Items.Add(new Separator());
        if (app.Windows.Any(w => !w.IsMinimized)) menu.Items.Add(Item("Свернуть", app.HideAll));
        menu.Items.Add(Item(app.Windows.Count > 1 ? "Закрыть все окна" : "Закрыть окно", () =>
        {
            foreach (ApplicationWindow w in app.Windows.ToList()) w.Close();
        }));
    }

    // ---------- увеличение под курсором ----------

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        StartAnimation();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        StartAnimation();
    }

    private void StartAnimation()
    {
        if (_animating) return;
        _animating = true;
        CompositionTarget.Rendering += OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        bool over = _host.IsMouseOver && !AnyPopupOpen() && !_dragging;
        double mouseX = Mouse.GetPosition(_items).X;
        double range = Base * 2.6;
        bool settled = true;
        foreach (DockIcon icon in _icons)
        {
            double target = 1;
            if (over && MaxScale > 1 && icon.IsVisible)
            {
                double center = icon.TranslatePoint(new Point(icon.ActualWidth / 2, 0), _items).X;
                double t = Math.Min(Math.Abs(mouseX - center) / range, 1);
                target = 1 + (MaxScale - 1) * (Math.Cos(t * Math.PI) + 1) / 2;
            }
            double next = icon.Scale + (target - icon.Scale) * 0.3;
            if (Math.Abs(target - next) < 0.003) next = target;
            else settled = false;
            if (next != icon.Scale) icon.Scale = next;
        }
        if (settled && !over)
        {
            CompositionTarget.Rendering -= OnRendering;
            _animating = false;
        }
    }

    private bool AnyPopupOpen() => _widgets.Any(w => w.IsPopupOpen);

    // ---------- положение и резерв места ----------

    /// <summary>Высота полосы, которую док занимает у нижнего края (без места под увеличение).</summary>
    private double BandHeight => Base + DotArea + Pad * 2 + BottomGap;

    internal MonitorInfo Monitor => _monitor;

    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        MonitorInfo? m = Monitors.All().FirstOrDefault(x => x.Device == Device);
        if (m == null) return; // монитор отключили — App закроет эту панель
        _monitor = m;
        // передвинутая панель стоит где угодно — место у края экрана не резервируем
        if (App.Config.Placements.TryGetValue(Device, out DockPlacement? placement))
        {
            ReleaseAppBar();
            ApplyPlacement(placement);
            return;
        }
        _livePlacement = null;
        _host.HorizontalAlignment = HorizontalAlignment.Center;
        _host.Margin = new Thickness(0);
        if (App.Config.ReserveSpace) RegisterAppBar();
        else ReleaseAppBar();

        double k = _monitor.Scale;
        Native.RECT band = _appBarRegistered ? SetAppBarPos() : _monitor.Work;
        // панель задач Windows спрятана целиком — рабочая область может ещё учитывать её место
        if (!_appBarRegistered && App.Config.HideTaskbar) band = _monitor.Bounds;
        int heightPx = (int)Math.Ceiling(Height * k);
        // ставим окно в физических пикселях: так док верно встаёт на мониторе с другим масштабом
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _monitor.Bounds.Left, band.Bottom - heightPx,
            _monitor.Bounds.Width, heightPx, Native.SWP_NOACTIVATE);
    }

    // ---------- своё место панели (перетаскивание мышью) ----------

    private DockPlacement? _livePlacement;

    /// <summary>Где панель сейчас: своё место или «внизу по центру».</summary>
    private DockPlacement CurrentPlacement()
    {
        if (_livePlacement != null) return _livePlacement;
        if (App.Config.Placements.TryGetValue(Device, out DockPlacement? p)) return p;
        // по умолчанию: по центру, нижний край — у нижнего края окна дока
        double bottom = 1;
        if (Native.GetWindowRect(_hwnd, out Native.RECT r) && _monitor.Bounds.Height > 0)
            bottom = (r.Bottom - _monitor.Bounds.Top) / (double)_monitor.Bounds.Height;
        return new DockPlacement { CenterX = 0.5, Bottom = bottom };
    }

    /// <summary>Панель не выходит за край монитора.</summary>
    private DockPlacement Clamp(DockPlacement p)
    {
        double k = _monitor.Scale;
        double halfW = (_host.ActualWidth / 2 * k) / Math.Max(1, _monitor.Bounds.Width);
        double minBottom = (BandHeight * k) / Math.Max(1, _monitor.Bounds.Height);
        return new DockPlacement
        {
            CenterX = Math.Clamp(p.CenterX, Math.Min(0.5, halfW), Math.Max(0.5, 1 - halfW)),
            Bottom = Math.Clamp(p.Bottom, Math.Min(1, minBottom), 1),
        };
    }

    private void ApplyPlacement(DockPlacement p)
    {
        _livePlacement = p;
        double k = _monitor.Scale;
        int heightPx = (int)Math.Ceiling(Height * k);
        int bottomPx = _monitor.Bounds.Top + (int)Math.Round(p.Bottom * _monitor.Bounds.Height);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, _monitor.Bounds.Left, bottomPx - heightPx,
            _monitor.Bounds.Width, heightPx, Native.SWP_NOACTIVATE);
        ApplyHorizontal(p);
    }

    private void ApplyHorizontal(DockPlacement p)
    {
        double widthDip = _monitor.Bounds.Width / _monitor.Scale;
        _host.HorizontalAlignment = HorizontalAlignment.Left;
        _host.Margin = new Thickness(Math.Max(0, p.CenterX * widthDip - _host.ActualWidth / 2), 0, 0, 0);
    }

    /// <summary>Открепить (двигать мышью) или закрепить панели на всех мониторах.</summary>
    public static void SetUnlocked(bool unlocked)
    {
        App.Config.DockUnlocked = unlocked;
        App.Config.Save();
        App.RebuildDocks();
    }

    /// <summary>Вернуть панель этого монитора на обычное место — внизу по центру.</summary>
    public void ResetPlacement()
    {
        App.Config.Placements.Remove(Device);
        App.Config.Save();
        Reposition();
    }

    private void RegisterAppBar()
    {
        if (_appBarRegistered) return;
        _appBarMessage = Native.RegisterWindowMessage("CapsulDock.AppBar");
        var abd = new Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = _hwnd,
            uCallbackMessage = _appBarMessage,
        };
        _appBarRegistered = Native.SHAppBarMessage(Native.ABM_NEW, ref abd) != IntPtr.Zero;
    }

    public void ReleaseAppBar()
    {
        if (!_appBarRegistered) return;
        var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
        _appBarRegistered = false;
    }

    /// <summary>Попросить у Windows полосу у нижнего края монитора.</summary>
    private Native.RECT SetAppBarPos()
    {
        Native.RECT mon = _monitor.Bounds;
        int band = (int)Math.Ceiling(BandHeight * _monitor.Scale);
        var abd = new Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = _hwnd,
            uEdge = Native.ABE_BOTTOM,
            rc = new Native.RECT { Left = mon.Left, Right = mon.Right, Top = mon.Bottom - band, Bottom = mon.Bottom },
        };
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
        abd.rc.Top = abd.rc.Bottom - band;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
        return abd.rc;
    }

    /// <summary>Окно, которое было активным до нажатия на док (чтобы повторный клик сворачивал его, а раскладка бралась у него).</summary>
    public IntPtr LastForeground => ForegroundTracker.Last;

    /// <summary>
    /// Где на экране значок программы этого окна (физические пиксели) — туда «стекает» сворачиваемое окно.
    /// Значка нет — середина дока; док спрятан — null.
    /// </summary>
    internal Native.RECT? IconRect(IntPtr window)
    {
        if (_hwnd == IntPtr.Zero || _hiddenForFullscreen || !IsVisible) return null;
        FrameworkElement? target = null;
        if (App.IsOwnWindow(window)) target = _capsulIcon;
        else
        {
            RunningApp? app = App.RunningApps().FirstOrDefault(a => a.Windows.Any(w => w.Handle == window));
            if (app != null)
                target = _icons.FirstOrDefault(i => i.Item != null && app.Matches(i.Item))
                         ?? _runningIcons.FirstOrDefault(i => i.Tag is RunningApp a && a.Key == app.Key);
        }
        if (target is { IsVisible: true, ActualWidth: > 0 })
        {
            Point a = target.PointToScreen(new Point(0, 0)), b = target.PointToScreen(new Point(target.ActualWidth, target.ActualHeight));
            return new Native.RECT { Left = (int)a.X, Top = (int)a.Y, Right = (int)b.X, Bottom = (int)b.Y };
        }
        if (_shelf.ActualWidth <= 0) return null;
        double half = Base / 2;
        Point c = _shelf.PointToScreen(new Point(_shelf.ActualWidth / 2, _shelf.ActualHeight / 2));
        double k = _monitor.Scale;
        return new Native.RECT { Left = (int)(c.X - half * k), Top = (int)(c.Y - half * k), Right = (int)(c.X + half * k), Bottom = (int)(c.Y + half * k) };
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == Native.WM_HOTKEY && wParam.ToInt32() == 1)
        {
            App.ToggleLaunchpad();
            handled = true;
        }
        else if (_appBarRegistered && msg == _appBarMessage)
        {
            switch (wParam.ToInt32())
            {
                case Native.ABN_POSCHANGED:
                    Dispatcher.BeginInvoke(new Action(Reposition));
                    break;
                case Native.ABN_FULLSCREENAPP:
                    Dispatcher.BeginInvoke(new Action(Watch));
                    break;
            }
        }
        return IntPtr.Zero;
    }

    // ---------- полноэкранные игры ----------

    private void Watch()
    {
        ForegroundTracker.Refresh();

        bool fullscreen = App.Config.HideInFullscreen && Native.IsFullscreenForeground(_hwnd, _monitor.Bounds);
        if (fullscreen == _hiddenForFullscreen) return;
        _hiddenForFullscreen = fullscreen;
        if (fullscreen)
        {
            foreach (WidgetTile w in _widgets) w.ClosePopup();
            Visibility = Visibility.Hidden;
        }
        else
        {
            Visibility = Visibility.Visible;
            // вернуть поверх окон: после игры Windows может опустить док
            Topmost = false;
            Topmost = true;
        }
    }

    // ---------- меню ----------

    private void FillBackgroundMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        menu.Items.Add(Item("Launchpad", App.ToggleLaunchpad));
        menu.Items.Add(Item("Шарик Капсулы", OrbWindow.Toggle));
        if (App.Config.SearchEnabled) menu.Items.Add(Item($"Быстрый поиск ({App.Config.SearchHotkey})", SearchWindow.Toggle));
        menu.Items.Add(Item("Виджеты на рабочий стол…", App.ShowWidgetGallery));
        var system = new MenuItem { Header = "Добавить системный значок" };
        foreach (var (name, path) in SystemItems.All)
        {
            bool pinned = App.Config.Pinned.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase));
            MenuItem mi = Item(name, () => App.Pin(new AppItem { Path = path, Name = name }));
            mi.IsEnabled = !pinned;
            system.Items.Add(mi);
        }
        menu.Items.Add(system);
        if (App.Config.StacksEnabled)
        {
            string? downloads = StackTile.Downloads();
            if (downloads != null && !App.Config.Pinned.Any(a => a.Stack && string.Equals(a.Path, downloads, StringComparison.OrdinalIgnoreCase)))
                menu.Items.Add(Item("Добавить стопку «Загрузки»", () => StackTile.PinFolder(downloads)));
            menu.Items.Add(Item("Добавить стопку из папки…", () =>
            {
                using var dialog = new System.Windows.Forms.FolderBrowserDialog
                {
                    Description = "Папка для стопки в доке",
                    UseDescriptionForTitle = true,
                };
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) StackTile.PinFolder(dialog.SelectedPath);
            }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(App.Config.DockUnlocked
            ? Item("Закрепить панель", () => SetUnlocked(false))
            : Item("Открепить панель (двигать мышью)", () => SetUnlocked(true)));
        if (App.Config.Placements.ContainsKey(Device))
            menu.Items.Add(Item("Вернуть панель вниз по центру", ResetPlacement));
        if (App.Docks.Count > 1)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Убрать панель с этого монитора", () => App.SetMonitorEnabled(Device, false)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Настройки…", App.ShowSettings)); // «Центр Капсулы» → «Док и панель»
        menu.Items.Add(Item("Выход", App.Quit));
    }

    private ContextMenu IconMenu(AppItem item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Открыть ещё раз", () => Launcher.Launch(item)));
        if (string.Equals(item.Path, SystemItems.RecycleBin, StringComparison.OrdinalIgnoreCase))
        {
            MenuItem empty = Item("Очистить корзину", () =>
            {
                SystemItems.EmptyRecycleBin();
                App.RebuildDocks(); // значок корзины — пустая
            });
            menu.Opened += (_, _) => empty.IsEnabled = !SystemItems.RecycleBinEmpty();
            menu.Items.Add(empty);
        }
        else if (item.Stack && App.Config.StacksEnabled && System.IO.Directory.Exists(item.Path))
        {
            StackTile.AddMenu(menu, item);
        }
        else if (!SystemItems.IsSystem(item.Path))
        {
            menu.Items.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(item.Path)));
            if (App.Config.StacksEnabled && System.IO.Directory.Exists(item.Path))
                menu.Items.Add(Item("Показывать как стопку", () => StackTile.PinFolder(item.Path)));
        }
        if (!App.Config.Launchpad.Any(a => string.Equals(a.Path, item.Path, StringComparison.OrdinalIgnoreCase) && a.Args == item.Args))
        {
            menu.Items.Add(Item("Добавить в Launchpad", () =>
            {
                App.Config.Launchpad.Add(new AppItem { Path = item.Path, Name = item.Name, Args = item.Args, Category = item.Category, Image = item.Image });
                App.Config.Save();
                App.LaunchpadChanged();
                App.RebuildDocks();
            }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Убрать из панели", () => App.Unpin(item)));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Настройки дока…", App.ShowSettings));
        return menu;
    }

    public static MenuItem Item(string header, Action action)
    {
        var mi = new MenuItem { Header = header };
        mi.Click += (_, _) => action();
        return mi;
    }

    // ---------- перетаскивание ----------

    /// <summary>Позиция вставки среди закреплённых значков по X курсора.</summary>
    private int PinnedIndexAt(Point p)
    {
        double x = TranslatePoint(p, _items).X;
        int index = 0;
        foreach (DockIcon icon in _icons.Where(i => i.Item != null))
        {
            double center = icon.TranslatePoint(new Point(icon.ActualWidth / 2, 0), _items).X;
            if (x > center) index++;
        }
        return index;
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DragFormat)) e.Effects = DragDropEffects.Move;
        else if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effects = DragDropEffects.Link;
        else e.Effects = DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        int index = PinnedIndexAt(e.GetPosition(this));
        if (e.Data.GetData(DragFormat) is AppItem moved)
        {
            int from = App.Config.Pinned.IndexOf(moved);
            if (from >= 0)
            {
                App.Config.Pinned.RemoveAt(from);
                if (index > from) index--;
                App.Config.Pinned.Insert(Math.Clamp(index, 0, App.Config.Pinned.Count), moved);
                App.Config.Save();
                App.RebuildDocks();
            }
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (string f in files.Reverse())
                App.Pin(new AppItem { Path = f, Name = Launcher.DisplayName(f) }, index);
        }
        e.Handled = true;
    }

    /// <summary>Значок утащили из дока и отпустили выше него — убрать (как в macOS).</summary>
    internal void DraggedOut(AppItem item)
    {
        Native.GetCursorPos(out Native.POINT cursor);
        if (!Native.GetWindowRect(_hwnd, out Native.RECT r)) return;
        double limit = r.Bottom - (BandHeight + Base * 1.2) * _monitor.Scale;
        if (cursor.Y < limit && cursor.X >= r.Left && cursor.X < r.Right && App.Config.Pinned.Contains(item)) App.Unpin(item);
    }
}
