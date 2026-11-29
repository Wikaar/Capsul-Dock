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
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly StackPanel _running = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
    private FrameworkElement? _runningSeparator;
    private readonly List<DockIcon> _icons = new();
    private readonly List<DockIcon> _runningIcons = new();
    private string _runningKeys = "";
    private readonly List<WidgetTile> _widgets = new();
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private IntPtr _hwnd;
    private uint _appBarMessage;
    private bool _appBarRegistered;
    private bool _hiddenForFullscreen;
    private bool _animating;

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
        // почти прозрачный фон: курсор в щели между увеличенными значками не «проваливается» сквозь док
        _host.Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0));
        _host.Children.Add(_shelf);
        _host.Children.Add(_items);
        Content = _host;

        _host.ContextMenu = new ContextMenu();
        _host.ContextMenu.Opened += (_, _) => FillBackgroundMenu(_host.ContextMenu);
        DragOver += OnDragOver;
        Drop += OnDrop;
        _watch.Tick += (_, _) => Watch();
        App.TasksChanged += OnTasksChanged;
        Closed += (_, _) =>
        {
            App.TasksChanged -= OnTasksChanged;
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

        var launchpad = DockIcon.ForLaunchpad(Base);
        launchpad.Click += (_, _) => App.ToggleLaunchpad();
        AddIcon(launchpad, _items);

        foreach (AppItem item in App.Config.Pinned)
        {
            var icon = new DockIcon(item, Base);
            icon.Click += (_, _) => OnPinnedClick(item, icon);
            icon.ContextMenu = IconMenu(item);
            AddIcon(icon, _items);
        }

        if (App.Config.ShowMusic)
        {
            var music = new MusicWidget(Base);
            AddWidget(music, separatorBefore: true);
        }

        if (App.Config.ShowRunning)
        {
            _runningSeparator = SeparatorLine();
            _runningSeparator.Visibility = Visibility.Collapsed;
            _items.Children.Add(_runningSeparator);
            _items.Children.Add(_running);
        }

        bool first = true;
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
        else if (Launcher.Activate(item, LastForeground)) icon.Bounce();
    }

    private void FillRunningMenu(ContextMenu menu, RunningApp app)
    {
        menu.Items.Clear();
        foreach (ApplicationWindow w in app.Windows)
        {
            ApplicationWindow win = w;
            string title = string.IsNullOrWhiteSpace(w.Title) ? app.Name : w.Title;
            if (title.Length > 60) title = title[..57] + "…";
            menu.Items.Add(Item(title, () => win.BringToFront()));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Закрепить в панели", () => App.Pin(app.ToAppItem())));
        if (app.ExePath != null) menu.Items.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(app.ExePath)));
        menu.Items.Add(new Separator());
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
        bool over = _host.IsMouseOver && !AnyPopupOpen();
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
    public IntPtr LastForeground { get; private set; }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0006 /* WM_ACTIVATE */ && (wParam.ToInt64() & 0xFFFF) != 0)
        {
            LastForeground = lParam;
        }
        else if (msg == Native.WM_HOTKEY && wParam.ToInt32() == 1)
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
        // запоминаем, что было активным (раскладка в виджете берётся у этого окна)
        IntPtr fg = Native.GetForegroundWindow();
        if (fg != IntPtr.Zero && !App.IsOwnWindow(fg)) LastForeground = fg;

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
        menu.Items.Add(Item("Виджеты на рабочий стол…", App.ShowWidgetGallery));
        if (App.Docks.Count > 1)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(Item("Убрать панель с этого монитора", () => App.SetMonitorEnabled(Device, false)));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Настройки…", App.ShowSettings));
        menu.Items.Add(Item("Выход", App.Quit));
    }

    private ContextMenu IconMenu(AppItem item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Открыть ещё раз", () => Launcher.Launch(item)));
        menu.Items.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(item.Path)));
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
