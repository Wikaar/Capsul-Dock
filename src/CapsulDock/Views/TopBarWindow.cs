using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Верхняя панель, как строка меню macOS: слева меню Капсулы и активной программы, справа значки чата, встроенных панелей и плагинов, трей, состояние
/// системы, поиск, «Пункт управления» и часы с календарём. По одной на монитор.
/// </summary>
public sealed class TopBarWindow : Window
{
    internal const double BarHeight = 28;

    private static TopBarConfig Cfg => App.Config.TopBar;

    private readonly Menu _menu = new() { Background = Brushes.Transparent, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly StackPanel _right = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly StackPanel _side = new() { Orientation = Orientation.Horizontal };
    private readonly List<TopBarItem> _items = new();
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(500) };
    private readonly DispatcherTimer _cursor = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private TopBarItem? _clock, _layout, _net, _volume, _battery;
    private IntPtr _hwnd;
    private uint _appBarMessage;
    private bool _appBar, _fullscreen, _slidOut;
    private DateTime _leftAt;
    private MonitorInfo _monitor;
    private IntPtr _window;      // окно, чьё меню сейчас показано
    private string _shown = "";  // что нарисовано слева — чтобы не перерисовывать то же самое
    private int _menuRequest, _slowTick;

    /// <summary>Имя устройства монитора, на котором стоит эта панель.</summary>
    public string Device { get; }

    internal TopBarWindow(MonitorInfo monitor)
    {
        Device = monitor.Device;
        _monitor = monitor;
        Title = "Capsul Dock — верхняя панель";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        FontSize = 13;
        Foreground = (Brush)Application.Current.Resources["TextBrush"];

        // MainMenu: Alt в наших окнах не должен открывать эту строку
        _menu.IsMainMenu = false;
        _menu.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(StackPanel)));
        _menu.ItemsPanel.VisualTree.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        _menu.Template = new ControlTemplate(typeof(Menu)) { VisualTree = new FrameworkElementFactory(typeof(ItemsPresenter)) };

        var row = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(_right, Dock.Right);
        row.Children.Add(_right);
        row.Children.Add(new Border { ClipToBounds = true, Child = _menu, HorizontalAlignment = HorizontalAlignment.Left });
        var root = new Border
        {
            Background = (Brush)Application.Current.Resources["GlassBrush"],
            BorderBrush = (Brush)Application.Current.Resources["DividerBrush"],
            BorderThickness = new Thickness(0, 0, 0, 1),
            Padding = new Thickness(8, 0, 6, 0),
            Child = row,
        };
        Content = root;
        root.ContextMenu = new ContextMenu();
        root.ContextMenu.Opened += (_, _) => FillContext(root.ContextMenu);

        // Кнопку отпустили над самой строкой меню — это не щелчок мимо, даже если под курсором оказалось чужое окно
        row.AddHandler(Mouse.PreviewMouseUpOutsideCapturedElementEvent, new MouseButtonEventHandler((_, e) =>
        {
            Point p = e.GetPosition(_menu);
            if (p.X >= 0 && p.Y >= 0 && p.X < _menu.ActualWidth && p.Y < _menu.ActualHeight) e.Handled = true;
        }));

        _tick.Tick += (_, _) => Tick();
        _cursor.Tick += (_, _) => FollowCursor();
        ForegroundTracker.Changed += UpdateApp;
        App.TasksChanged += UpdateApp;
        PluginHost.Changed += OnPluginsChanged;
        // Выбрали пункт или закрыли меню — фокус обратно программе, как будто панели и не касались. Именно по выходу из
        // режима меню: если забрать фокус раньше (первый Esc закрывает только список), WPF больше не откроет ни одного.
        InputManager.Current.LeaveMenuMode += OnLeaveMenu;
        Closed += (_, _) =>
        {
            InputManager.Current.LeaveMenuMode -= OnLeaveMenu;
            ForegroundTracker.Changed -= UpdateApp;
            App.TasksChanged -= UpdateApp;
            PluginHost.Changed -= OnPluginsChanged;
            _tick.Stop();
            _cursor.Stop();
            foreach (TopBarItem i in _items) i.Detach();
            ReleaseAppBar();
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(_hwnd);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
        DpiChanged += (_, _) => Dispatcher.BeginInvoke(new Action(Reposition), DispatcherPriority.Background);
        // пока окно только показывается, менять его видимость нельзя
        Dispatcher.BeginInvoke(new Action(Rebuild));
        _tick.Start();
    }

    // ---------- состав ----------

    /// <summary>Собрать панель по настройкам.</summary>
    public void Rebuild()
    {
        foreach (TopBarItem i in _items) i.Detach();
        _items.Clear();
        _right.Children.Clear();
        _clock = _layout = _net = _volume = _battery = null;

        FillSide();
        _right.Children.Add(_side);
        if (Cfg.Tray) Add(TopBarItem.Glyphed("\uE70D", "Скрытые значки", i => new TrayPanel(i.ClosePopup, i.HoldPopup)));
        if (Cfg.Status)
        {
            _layout = Add(TopBarItem.Lettered("", "Язык ввода — нажмите, чтобы переключить", () =>
            {
                KeyboardLayouts.Next(ForegroundTracker.Last);
                ReturnFocus();
            }));
            _battery = Add(TopBarItem.Glyphed("", "Батарея", () => UI.Launch("ms-settings:powersleep")));
            _net = Add(TopBarItem.Glyphed("\uE701", "Сеть", () => NetworkState.OpenFlyout()));
            _volume = Add(TopBarItem.Glyphed("\uE767", "Громкость", i => StatusWidget.VolumePopup(UpdateStatus, i.ClosePopup)));
            _volume.PreviewMouseWheel += (_, e) =>
            {
                if (App.Stats.Volume is double v) App.Stats.Volume = Math.Clamp(v + (e.Delta > 0 ? 2 : -2), 0, 100);
                UpdateStatus();
                e.Handled = true;
            };
        }
        if (Cfg.Search && App.Config.SearchEnabled) Add(TopBarItem.Glyphed("\uE721", $"Быстрый поиск ({App.Config.SearchHotkey})", SearchWindow.Toggle));
        if (Cfg.ControlCenter) Add(TopBarItem.Glyphed("\uE9E9", "Пункт управления", i => new ControlCenterPanel(_monitor, i.ClosePopup)));
        _clock = Add(TopBarItem.Lettered("", "", ClockPopup));

        _shown = "";
        _fullscreen = false;
        _cursor.Stop();
        if (Cfg.AutoHide) _cursor.Start();
        _slidOut = !Cfg.AutoHide;
        Visibility wanted = _slidOut ? Visibility.Visible : Visibility.Hidden;
        if (Visibility != wanted) Visibility = wanted;
        Reposition();
        UpdateApp();
        UpdateStatus();
        UpdateClock();
    }

    /// <summary>Значки бывшей боковой панели окна Капсулы: встроенные панели, плагины, настройки — между группами черта.</summary>
    private void FillSide()
    {
        _side.Children.Clear();
        if (!Cfg.SideIcons) return;
        int group = -1;
        foreach (SideItem item in BarIcons.Visible())
        {
            int own = BarIcons.Group(item);
            if (group >= 0 && own != group) _side.Children.Add(Divider());
            group = own;
            SideItem mine = item;
            TopBarItem icon = null!;
            icon = TopBarItem.Glyphed(item.Glyph, item.Title, () => BarIcons.Toggle(mine, icon, _monitor));
            icon.ContextMenu = BarIcons.Menu(item);
            System.Windows.Automation.AutomationProperties.SetName(icon, item.Title);
            _side.Children.Add(icon);
        }
        if (_side.Children.Count > 0) _side.Children.Add(Divider());
    }

    private static Border Divider() => new()
    {
        Width = 1,
        Height = 14,
        Margin = new Thickness(5, 0, 5, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Background = (Brush)Application.Current.Resources["GlassBorderBrush"],
    };

    /// <summary>Плагин запустили, остановили или добавили — его значок появляется или исчезает.</summary>
    private void OnPluginsChanged() => Dispatcher.BeginInvoke(new Action(FillSide));

    private TopBarItem Add(TopBarItem item)
    {
        _items.Add(item);
        _right.Children.Add(item);
        return item;
    }

    /// <summary>Часы: сегодняшняя дата, календарь с событиями и уведомления Windows.</summary>
    private static UIElement ClockPopup(TopBarItem item)
    {
        var p = new StackPanel { Children = { new ClockPanel(), new Border { Height = 12 }, new CalendarWidget() } };
        var buttons = new WrapPanel { Margin = new Thickness(0, 12, 0, -6) };
        void Pill(string text, Action click)
        {
            var b = new Button { Content = text, Style = Res("PillButton"), Margin = new Thickness(0, 0, 6, 6) };
            b.Click += (_, _) =>
            {
                item.ClosePopup();
                click();
            };
            buttons.Children.Add(b);
        }
        // Win+N — центр уведомлений Windows 11, в Windows 10 он открывался по Win+A
        Pill("Уведомления Windows", () => AppMenu.Keys(IntPtr.Zero, 0x5B, Environment.OSVersion.Version.Build >= 22000 ? 'N' : 'A'));
        Pill("Дата и время…", () => UI.Launch("ms-settings:dateandtime"));
        p.Children.Add(buttons);
        return p;
    }

    private static Style Res(string key) => (Style)Application.Current.Resources[key];

    // ---------- меню активной программы ----------

    private bool MenuOpen => _menu.Items.OfType<MenuItem>().Any(i => i.IsSubmenuOpen);
    /// <summary>По строке меню сейчас ходят, даже если список закрыт.</summary>
    private bool MenuBusy => MenuOpen || (InputManager.Current.IsInMenuMode && _menu.IsKeyboardFocusWithin);

    private async void UpdateApp()
    {
        if (MenuBusy) return; // не выдёргивать меню из-под курсора; обновится, когда закроется
        IntPtr front = ForegroundTracker.Last, window = Native.RootOwner(front);
        List<RunningApp> apps = App.RunningApps();
        RunningApp? app = apps.FirstOrDefault(a => a.Windows.Any(w => w.Handle == window || w.Handle == front));
        string cls = Native.ClassName(window);
        bool own = window != IntPtr.Zero && App.IsOwnWindow(window);
        bool desktop = window == IntPtr.Zero || cls is "Progman" or "WorkerW";
        bool explorer = desktop || cls == "CabinetWClass";
        string name = own ? "Капсула" : explorer ? "Проводник" : app?.Name ?? "";
        if (name.Length == 0) name = WikarIsland.Services.WindowControl.All().FirstOrDefault(w => w.Handle == window)?.Title ?? "Windows";
        string key = window + "|" + name + "|" + (app != null);
        if (key == _shown) return;
        _shown = key;
        _window = window;
        int request = ++_menuRequest;
        // пункты своего меню программа отдаёт не сразу — сначала показываем общие
        Draw(app, name, window, explorer, own, new List<AppMenuItem>());
        if (!Cfg.AppMenus || own || explorer) return;
        List<AppMenuItem> menus = await AppMenu.ReadAsync(window);
        if (request != _menuRequest || menus.Count == 0) return;
        if (MenuBusy) _shown = ""; // меню успели открыть — дорисуем, когда закроется
        else Draw(app, name, window, explorer, own, menus);
    }

    private void Draw(RunningApp? app, string name, IntPtr window, bool explorer, bool own, List<AppMenuItem> menus)
    {
        _menu.Items.Clear();
        _menu.Items.Add(TopBarMenus.Top(Logo(), TopBarMenus.FillCapsul));
        var title = new TextBlock { Text = TopBarRules.Shorten(name, 40), FontWeight = FontWeights.Bold };
        MenuItem appItem = own ? TopBarMenus.Top(title, m =>
            {
                m.Add(DockWindow.Item("Шарик Капсулы", OrbWindow.Toggle));
                m.Add(DockWindow.Item("Центр Капсулы…", () => App.ShowSettings("control")));
            })
            : TopBarMenus.Top(title, m =>
            {
                if (app != null) TopBarMenus.FillApp(m, app, window);
                else m.Add(DockWindow.Item("Новое окно", () => UI.Launch("shell:MyComputerFolder")));
            });
        System.Windows.Automation.AutomationProperties.SetName(appItem, name);
        _menu.Items.Add(appItem);
        if (Cfg.AppMenus && !own)
        {
            foreach (AppMenuItem i in menus) _menu.Items.Add(TopBarMenus.FromApp(i));
            if (explorer) _menu.Items.Add(TopBarMenus.Top("Переход", TopBarMenus.FillGo));
            else if (menus.Count == 0) _menu.Items.Add(TopBarMenus.Top("Правка", m => TopBarMenus.FillEdit(m, window)));
        }
        if (!menus.Any(i => TopBarRules.IsWindowMenu(i.Text)))
            _menu.Items.Add(TopBarMenus.Top("Окно", m => TopBarMenus.FillWindow(m, app, own ? IntPtr.Zero : window)));
    }

    /// <summary>Вместо яблока — нейроядро Капсулы, как на кнопке в доке.</summary>
    private static FrameworkElement Logo()
    {
        var ring = new LinearGradientBrush(Color.FromRgb(0x3F, 0xE0, 0xD0), Color.FromRgb(0xA7, 0x78, 0xFF), 0);
        var logo = new Grid { Width = 17, Height = 17, VerticalAlignment = VerticalAlignment.Center };
        logo.Children.Add(new Ellipse { Stroke = ring, StrokeThickness = 1.8 });
        logo.Children.Add(new Ellipse { Width = 6, Height = 6, Fill = new SolidColorBrush(Color.FromRgb(0x9C, 0xD4, 0xFF)) });
        System.Windows.Automation.AutomationProperties.SetName(logo, "Меню Капсулы");
        return logo;
    }

    private void OnLeaveMenu(object? sender, EventArgs e) => ReturnFocus();

    private void ReturnFocus() => Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
    {
        if (MenuBusy) return;
        // фокус всё ещё у панели — значит, пункт никакого окна не открыл
        if (Native.GetForegroundWindow() == _hwnd && Native.IsWindow(_window) && !Native.IsIconic(_window)) Native.SetForegroundWindow(ForegroundTracker.Last);
        UpdateApp();
    });

    // ---------- состояние ----------

    private void Tick()
    {
        UpdateClock();
        if (_layout != null) _layout.Label = KeyboardLayouts.Name(ForegroundTracker.Last);
        if (_slowTick++ % 4 == 0)
        {
            UpdateStatus();
            ForegroundTracker.Refresh();
        }
        bool fullscreen = App.Config.HideInFullscreen && Native.IsFullscreenForeground(_hwnd, _monitor.Bounds);
        if (fullscreen == _fullscreen) return;
        _fullscreen = fullscreen;
        if (fullscreen)
        {
            foreach (TopBarItem i in _items) i.ClosePopup();
            Visibility = Visibility.Hidden;
        }
        else if (_slidOut)
        {
            Visibility = Visibility.Visible;
            Topmost = false;
            Topmost = true;
        }
    }

    private void UpdateClock()
    {
        if (_clock != null) _clock.Label = TopBarRules.Clock(DateTime.Now, Cfg.Date, Cfg.Seconds);
    }

    private void UpdateStatus()
    {
        if (_net != null)
        {
            (string glyph, string text, bool online) = NetworkState.Current();
            _net.Label = glyph;
            _net.Opacity = online ? 1 : 0.4;
            _net.Tip = text + " — нажмите, чтобы выбрать сеть";
        }
        if (_volume != null)
        {
            double? v = App.Stats.Volume;
            bool muted = App.Stats.Muted;
            _volume.Label = TopBarRules.VolumeGlyph(v, muted);
            _volume.Tip = v == null ? "Нет устройства вывода звука" : $"Громкость {v:0}%" + (muted ? " (выключен)" : "") + " — колесо: громче и тише";
        }
        if (_battery != null)
        {
            var p = System.Windows.Forms.SystemInformation.PowerStatus;
            // у настольного компьютера батареи нет — значка тоже
            bool has = (p.BatteryChargeStatus & (System.Windows.Forms.BatteryChargeStatus.NoSystemBattery | System.Windows.Forms.BatteryChargeStatus.Unknown)) == 0;
            _battery.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
            if (has)
            {
                int percent = (int)Math.Round(p.BatteryLifePercent * 100);
                bool charging = p.PowerLineStatus == System.Windows.Forms.PowerLineStatus.Online;
                _battery.Label = TopBarRules.BatteryGlyph(percent, charging);
                _battery.Tip = $"Батарея {percent}%" + (charging ? ", питание от сети" : "");
            }
        }
    }

    private void FillContext(ContextMenu m)
    {
        m.Items.Clear();
        MenuItem Toggle(string text, bool on, Action<bool> set)
        {
            MenuItem mi = DockWindow.Item(text, () =>
            {
                set(!on);
                App.Config.Save();
                App.ReconcileTopBars();
            });
            mi.IsChecked = on;
            return mi;
        }
        m.Items.Add(Toggle("Прятать, пока курсор не у верхнего края", Cfg.AutoHide, v => Cfg.AutoHide = v));
        m.Items.Add(Toggle("Секунды в часах", Cfg.Seconds, v => Cfg.Seconds = v));
        m.Items.Add(new Separator());
        m.Items.Add(DockWindow.Item("Настройки верхней панели…", () => App.ShowSettings("dock", "Верхняя панель")));
        m.Items.Add(DockWindow.Item("Убрать верхнюю панель", () =>
        {
            Cfg.Enabled = false;
            App.Config.Save();
            // окно закрываем, когда меню уже закрылось
            Dispatcher.BeginInvoke(new Action(App.ReconcileTopBars), DispatcherPriority.Background);
        }));
    }

    // ---------- «прятать, пока курсор не у края» ----------

    private void FollowCursor()
    {
        if (_fullscreen || !Native.GetCursorPos(out Native.POINT c)) return;
        Native.RECT m = _monitor.Bounds;
        bool here = c.X >= m.Left && c.X < m.Right && c.Y >= m.Top;
        bool busy = MenuOpen || BarPanel.IsOpen || _items.Any(i => i.IsPopupOpen);
        if (!_slidOut)
        {
            if (here && c.Y <= m.Top + 1) Slide(true);
            return;
        }
        if (busy || (here && c.Y < m.Top + BarHeight * _monitor.Scale)) _leftAt = DateTime.Now;
        else if ((DateTime.Now - _leftAt).TotalMilliseconds > 500) Slide(false);
    }

    private void Slide(bool show)
    {
        _slidOut = show;
        _leftAt = DateTime.Now;
        Visibility = show ? Visibility.Visible : Visibility.Hidden;
        if (show) Reposition();
    }

    // ---------- место ----------

    public void Reposition()
    {
        if (_hwnd == IntPtr.Zero) return;
        MonitorInfo? m = Monitors.All().FirstOrDefault(x => x.Device == Device);
        if (m == null) return; // монитор отключили — App закроет эту панель
        _monitor = m;
        int height = (int)Math.Ceiling(BarHeight * m.Scale);
        int top = m.Bounds.Top;
        if (Cfg.AutoHide) ReleaseAppBar();
        else if (ReserveAppBar()) top = SetAppBarPos(height);
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, m.Bounds.Left, top, m.Bounds.Width, height, Native.SWP_NOACTIVATE);
    }

    private bool ReserveAppBar()
    {
        if (_appBar) return true;
        _appBarMessage = Native.RegisterWindowMessage("CapsulDock.TopBar");
        var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd, uCallbackMessage = _appBarMessage };
        return _appBar = Native.SHAppBarMessage(Native.ABM_NEW, ref abd) != IntPtr.Zero;
    }

    public void ReleaseAppBar()
    {
        if (!_appBar) return;
        var abd = new Native.APPBARDATA { cbSize = Marshal.SizeOf<Native.APPBARDATA>(), hWnd = _hwnd };
        Native.SHAppBarMessage(Native.ABM_REMOVE, ref abd);
        _appBar = false;
    }

    /// <summary>Попросить у Windows полосу у верхнего края: развёрнутые окна начинаются под панелью.</summary>
    private int SetAppBarPos(int height)
    {
        Native.RECT m = _monitor.Bounds;
        var abd = new Native.APPBARDATA
        {
            cbSize = Marshal.SizeOf<Native.APPBARDATA>(),
            hWnd = _hwnd,
            uEdge = Native.ABE_TOP,
            rc = new Native.RECT { Left = m.Left, Right = m.Right, Top = m.Top, Bottom = m.Top + height },
        };
        Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref abd);
        abd.rc.Bottom = abd.rc.Top + height;
        Native.SHAppBarMessage(Native.ABM_SETPOS, ref abd);
        return abd.rc.Top;
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_appBar && msg == _appBarMessage && wParam.ToInt32() == Native.ABN_POSCHANGED)
            Dispatcher.BeginInvoke(new Action(Reposition));
        return IntPtr.Zero;
    }
}
