using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Нижняя панель в стиле macOS: значки с увеличением под курсором, точки у открытых программ,
/// виджеты. Окно прозрачное и широкое — сквозь пустые места клики проходят на рабочий стол.
/// </summary>
public sealed class DockWindow : Window
{
    public const string DragFormat = "CapsulDock.Item";
    private const double Pad = 8, DotArea = 8, BottomGap = 6;

    private readonly Grid _host = new() { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly Border _shelf = new();
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom };
    private readonly List<DockIcon> _icons = new();
    private readonly List<WidgetTile> _widgets = new();
    private readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(1) };
    private IntPtr _hwnd;
    private uint _appBarMessage;
    private bool _appBarRegistered;
    private bool _hiddenForFullscreen;
    private bool _animating;
    private int _runningTick;

    private double Base => App.Config.IconSize;
    private double MaxScale => App.Config.Magnify ? App.Config.MagnifyScale : 1.0;

    public DockWindow()
    {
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

        _host.ContextMenu = BackgroundMenu();
        DragOver += OnDragOver;
        Drop += OnDrop;
        _watch.Tick += (_, _) => Watch();

        Rebuild();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        Native.RegisterHotKey(_hwnd, 1, Native.MOD_CONTROL | Native.MOD_ALT | Native.MOD_NOREPEAT, Native.VK_SPACE);
        Reposition();
        SystemParameters.StaticPropertyChanged += (_, ev) =>
        {
            if (ev.PropertyName == nameof(SystemParameters.WorkArea) && !_appBarRegistered) Dispatcher.BeginInvoke(new Action(Reposition));
        };
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Reposition));
        _watch.Start();
    }

    // ---------- состав дока ----------

    /// <summary>Пересобрать док по настройкам (после изменения ярлыков или виджетов).</summary>
    public void Rebuild()
    {
        foreach (WidgetTile w in _widgets) w.Detach();
        _items.Children.Clear();
        _icons.Clear();
        _widgets.Clear();

        _items.Margin = new Thickness(Pad, 0, Pad, Pad);
        _shelf.Height = Base + DotArea + Pad * 2;
        _shelf.CornerRadius = new CornerRadius(Math.Min(24, Base * 0.42));

        var launchpad = DockIcon.ForLaunchpad(Base);
        launchpad.Click += (_, _) => App.ToggleLaunchpad();
        AddIcon(launchpad);

        foreach (AppItem item in App.Config.Pinned)
        {
            var icon = new DockIcon(item, Base);
            icon.Click += (_, _) =>
            {
                if (Launcher.Activate(item, LastForeground)) icon.Bounce();
                Dispatcher.BeginInvoke(new Action(RefreshRunning), DispatcherPriority.Background);
            };
            icon.ContextMenu = IconMenu(item);
            AddIcon(icon);
        }

        var widgets = new List<WidgetTile>();
        if (App.Config.ShowClock) widgets.Add(new ClockWidget(Base));
        if (App.Config.ShowWeather) widgets.Add(new WeatherWidget(Base));
        if (App.Config.ShowMusic) widgets.Add(new MusicWidget(Base));
        if (App.Config.ShowSystem) widgets.Add(new SystemWidget(Base));
        if (widgets.Count > 0)
        {
            _items.Children.Add(SeparatorLine());
            foreach (WidgetTile w in widgets)
            {
                w.Margin = new Thickness(Base * 0.08, 0, Base * 0.08, DotArea);
                _items.Children.Add(w);
                _widgets.Add(w);
            }
        }

        Height = Base * Math.Max(1, MaxScale) + DotArea + Pad * 2 + BottomGap + 12;
        if (_hwnd != IntPtr.Zero) Reposition();
        RefreshRunning();
    }

    private void AddIcon(DockIcon icon)
    {
        icon.Margin = new Thickness(Base * 0.06, 0, Base * 0.06, 0);
        icon.MouseEnter += (_, _) => StartAnimation();
        _items.Children.Add(icon);
        _icons.Add(icon);
    }

    private FrameworkElement SeparatorLine() => new Border
    {
        Width = 1,
        Height = Base * 0.8,
        Margin = new Thickness(Base * 0.14, 0, Base * 0.14, DotArea + Base * 0.1),
        Background = (Brush)Application.Current.Resources["DividerBrush"],
        VerticalAlignment = VerticalAlignment.Bottom,
    };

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
            if (over && MaxScale > 1)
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

    private double DpiScale => PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M22 ?? 1.0;

    /// <summary>Высота полосы, которую док занимает у нижнего края (без места под увеличение).</summary>
    private double BandHeight => Base + DotArea + Pad * 2 + BottomGap;

    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        if (App.Config.ReserveSpace) RegisterAppBar();
        else ReleaseAppBar();

        if (_appBarRegistered)
        {
            Native.RECT rc = SetAppBarPos();
            double k = DpiScale;
            Left = rc.Left / k;
            Width = rc.Width / k;
            Top = rc.Bottom / k - Height;
        }
        else
        {
            Rect work = SystemParameters.WorkArea;
            Left = work.Left;
            Width = work.Width;
            Top = work.Bottom - Height;
        }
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

    /// <summary>Попросить у Windows полосу у нижнего края основного монитора (над панелью задач).</summary>
    private Native.RECT SetAppBarPos()
    {
        Native.RECT mon = Native.PrimaryMonitor().rcMonitor;
        int band = (int)Math.Ceiling(BandHeight * DpiScale);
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

    /// <summary>Окно, которое было активным до нажатия на док (чтобы повторный клик сворачивал его).</summary>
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

    // ---------- полноэкранные игры, открытые программы ----------

    private void Watch()
    {
        bool fullscreen = App.Config.HideInFullscreen && Native.IsFullscreenForeground(_hwnd);
        if (fullscreen != _hiddenForFullscreen)
        {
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
        if (++_runningTick % 2 == 0) RefreshRunning();
    }

    private async void RefreshRunning()
    {
        List<(DockIcon icon, AppItem item)> pinned = _icons.Where(i => i.Item != null).Select(i => (i, i.Item!)).ToList();
        if (pinned.Count == 0) return;
        bool[] running = await Task.Run(() => pinned.Select(p => Launcher.IsRunning(p.item)).ToArray());
        for (int i = 0; i < pinned.Count; i++) pinned[i].icon.Running = running[i];
    }

    // ---------- меню ----------

    private ContextMenu BackgroundMenu()
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Launchpad", App.ToggleLaunchpad));
        menu.Items.Add(Item("Настройки…", App.ShowSettings));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Выход", App.Quit));
        return menu;
    }

    private ContextMenu IconMenu(AppItem item)
    {
        var menu = new ContextMenu();
        menu.Items.Add(Item("Открыть ещё раз", () => Launcher.Launch(item)));
        menu.Items.Add(Item("Показать в папке", () => Launcher.ShowInExplorer(item.Path)));
        if (!App.Config.Launchpad.Any(a => string.Equals(a.Path, item.Path, StringComparison.OrdinalIgnoreCase)))
        {
            menu.Items.Add(Item("Добавить в Launchpad", () =>
            {
                App.Config.Launchpad.Add(new AppItem { Path = item.Path, Name = item.Name, Args = item.Args });
                App.Config.Save();
                App.LaunchpadChanged();
                Rebuild();
            }));
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("Убрать из дока", () => Unpin(item)));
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

    // ---------- закрепление ----------

    public void Pin(string path, int index = -1)
    {
        if (App.Config.Pinned.Any(a => string.Equals(a.Path, path, StringComparison.OrdinalIgnoreCase))) return;
        var item = new AppItem { Path = path, Name = Launcher.DisplayName(path) };
        if (index < 0 || index > App.Config.Pinned.Count) App.Config.Pinned.Add(item);
        else App.Config.Pinned.Insert(index, item);
        App.Config.Save();
        Rebuild();
    }

    public void Unpin(AppItem item)
    {
        App.Config.Pinned.Remove(item);
        App.Config.Save();
        Rebuild();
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
                Rebuild();
            }
        }
        else if (e.Data.GetData(DataFormats.FileDrop) is string[] files)
        {
            foreach (string f in files.Reverse()) Pin(f, index);
        }
        e.Handled = true;
    }

    /// <summary>Значок утащили из дока и отпустили выше него — убрать (как в macOS).</summary>
    internal void DraggedOut(AppItem item)
    {
        System.Drawing.Point cursor = System.Windows.Forms.Control.MousePosition;
        double y = cursor.Y / DpiScale;
        if (y < Top + Height - BandHeight - Base * 1.2 && App.Config.Pinned.Contains(item)) Unpin(item);
    }
}
