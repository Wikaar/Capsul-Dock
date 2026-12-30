using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Значки бывшей боковой панели окна Капсулы, теперь на верхней панели: чат, календарь, погода, музыка, состояние ПК,
/// расход Claude, плагины и настройки. Нажатие открывает под значком окошко с тем же содержимым.
/// </summary>
internal static class BarIcons
{
    public const string Pc = "pc", Settings = "settings";

    public static List<SideItem> All()
    {
        var items = new List<SideItem>();
        foreach (SideItem i in SideItems.All())
        {
            // график — это состояние ПК; у расхода Claude был такой же рисунок, поэтому здесь у него шкала
            if (i.Key == "claude")
            {
                items.Add(new SideItem(Pc, "Состояние ПК", "\uE9D9"));
                items.Add(i with { Glyph = "\uEC4A" });
            }
            else items.Add(i);
        }
        // виджеты, у которых раньше значка не было, — сразу за своими, перед плагинами
        int plugins = items.FindIndex(i => i.Plugin != null);
        items.InsertRange(plugins < 0 ? items.Count : plugins, Extras);
        items.Add(new SideItem(Settings, "Настройки", "\uE713"));
        return items;
    }

    /// <summary>Эти значки сами не появляются: их включают в настройках, иначе панель разом стала бы вдвое длиннее.</summary>
    private static readonly SideItem[] Extras =
    {
        new("timer", "Таймер и секундомер", "\uE916"),
        new("disks", "Диски и программы", "\uEDA2"),
        new("notes", "Заметки", "\uE70B"),
        new("todo", "Дела", "\uE73A"),
        new("steam", "Steam", "\uE7FC"),
        new("lyrics", "Текст песни", "\uE90B"),
        new("discord", "Звонок Discord", "\uE717"),
    };

    public static bool IsExtra(string key) => Extras.Any(e => e.Key == key);

    public static bool IsShown(string key) => IsExtra(key)
        ? App.Config.CapsulWindow.ExtraItems.Contains(key)
        : !App.Config.CapsulWindow.HiddenItems.Contains(key);

    public static void SetShown(string key, bool shown)
    {
        CapsulWindowConfig cfg = App.Config.CapsulWindow;
        bool extra = IsExtra(key);
        List<string> list = extra ? cfg.ExtraItems : cfg.HiddenItems;
        list.RemoveAll(k => k == key);
        if (shown == extra) list.Add(key);
        App.Config.Save();
    }

    public static List<SideItem> Visible() => All().Where(i => IsShown(i.Key)).ToList();

    /// <summary>Группа значка: между группами на панели черта.</summary>
    public static int Group(SideItem item) => item.Key == Settings ? 2 : item.Plugin != null ? 1 : 0;

    /// <summary>Нажали значок на панели: открыть под ним, повторное нажатие — закрыть.</summary>
    public static void Toggle(SideItem item, FrameworkElement icon, MonitorInfo monitor)
    {
        Point p = icon.PointToScreen(new Point(icon.ActualWidth / 2, 0));
        Open(item, p.X, monitor);
    }

    public static void OpenAtCursor(SideItem item)
    {
        Native.GetCursorPos(out Native.POINT c);
        Open(item, c.X, Monitors.UnderCursor());
    }

    private static void Open(SideItem item, double x, MonitorInfo monitor)
    {
        if (item.Key == Settings)
        {
            BarPanel.CloseIfOpen();
            CenterWindow.Open("control");
        }
        else BarPanel.Toggle(item, x, monitor);
    }

    public static ContextMenu Menu(SideItem item)
    {
        var menu = new ContextMenu();
        if (item.Key is not (Pc or Settings))
            foreach ((string kind, string title) in SideItems.DesktopKinds(item))
                menu.Items.Add(DockWindow.Item($"«{title}» на рабочий стол", () => App.AddDesktopWidget(kind)));
        menu.Items.Add(DockWindow.Item("Все виджеты…", App.ShowWidgetGallery));
        menu.Items.Add(new Separator());
        menu.Items.Add(DockWindow.Item("Убрать значок", () =>
        {
            SetShown(item.Key, false);
            // панель пересобирается, когда меню уже закрылось
            Application.Current.Dispatcher.BeginInvoke(new Action(App.ReconcileTopBars), DispatcherPriority.Background);
        }));
        menu.Items.Add(DockWindow.Item("Какие значки показывать…", () => CenterWindow.Open("caps")));
        return menu;
    }
}

/// <summary>
/// Окошко под значком верхней панели. Настоящее окно, а не всплывающий слой: в чате и в виджетах плагинов нужно печатать.
/// Открыто всегда не больше одного; закрывается щелчком мимо, Esc или повторным нажатием на значок.
/// </summary>
internal sealed class BarPanel : Window, ITypingHost
{
    private const double Shadow = 14, ContentWidth = 340, ChatHeight = 520;

    private static BarPanel? _instance;
    private static ChatPanel? _chat; // один на всё время работы: черновик и вложения не теряются
    private static string _closedKey = "";
    private static DateTime _closedAt;

    public static bool IsOpen => _instance != null;
    public static void CloseIfOpen() => _instance?.Close();

    public static void Toggle(SideItem item, double x, MonitorInfo monitor)
    {
        // окошко только что закрылось этим же нажатием — не открываем снова
        if (_instance == null && _closedKey == item.Key && (DateTime.Now - _closedAt).TotalMilliseconds < 300) return;
        bool same = _instance?._key == item.Key;
        _instance?.Close();
        if (same) return;
        _instance = new BarPanel(item, x, monitor);
        _instance.Show();
        _instance.Activate();
        if (item.Key == "chat") _chat?.FocusInput();
    }

    private readonly string _key;
    private readonly double _x;
    private readonly MonitorInfo _monitor;
    private readonly ContentControl _content = new() { Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
    private MetricsPanel? _metrics;
    private bool _closing;

    private BarPanel(SideItem item, double x, MonitorInfo monitor)
    {
        _key = item.Key;
        _x = x;
        _monitor = monitor;
        Title = item.Title;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        Foreground = (Brush)Application.Current.Resources["TextBrush"];

        double room = Math.Max(200, monitor.Work.Height / monitor.Scale - 120);
        _content.Width = item.Key == BarIcons.Pc ? 250 : ContentWidth;
        _content.MaxHeight = room;
        try
        {
            _content.Content = Build(item, Math.Min(room, ChatHeight));
        }
        catch (Exception ex)
        {
            Log.Error(new InvalidOperationException($"Панель «{item.Title}» не открылась", ex));
            _content.Content = LivePanel.Text("Панель не открылась: " + ex.Message, 12.5, sub: true);
        }

        TextBlock title = LivePanel.Text(item.Title, 15, weight: FontWeights.SemiBold);
        title.VerticalAlignment = VerticalAlignment.Center;
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        if (item.Key != BarIcons.Pc && SideItems.DesktopKinds(item) is { Count: > 0 } kinds)
        {
            Button pin = LivePanel.Glyph("\uE718", () =>
            {
                foreach ((string kind, _) in kinds) App.AddDesktopWidget(kind);
            }, 13);
            pin.ToolTip = "Добавить на рабочий стол";
            DockPanel.SetDock(pin, Dock.Right);
            head.Children.Add(pin);
        }
        head.Children.Add(title);
        Content = new Border
        {
            Background = (Brush)Application.Current.Resources["PopupBrush"],
            BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"],
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(16),
            Padding = new Thickness(16, 12, 12, 16),
            Margin = new Thickness(Shadow),
            Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["SoftShadow"],
            Child = new StackPanel { Children = { head, _content } },
        };

        SizeChanged += (_, _) => Position();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            Close();
        };
        Deactivated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (_closing || IsActive) return;
            // выбор файла в чате и другие системные окна самого Дока окошко не закрывают
            IntPtr front = Native.GetForegroundWindow();
            if (App.IsOwnWindow(front) && Native.ClassName(front) == "#32770") return;
            Close();
        }, DispatcherPriority.Input);
    }

    private FrameworkElement Build(SideItem item, double chatHeight)
    {
        if (item.Key == BarIcons.Pc)
        {
            _metrics = new MetricsPanel { Margin = new Thickness(0, 0, 4, 0) };
            _metrics.Active = true;
            return _metrics;
        }
        if (item.Key != "chat") return SideItems.Build(item);
        _chat ??= new ChatPanel { Width = double.NaN, VerticalAlignment = VerticalAlignment.Top };
        (_chat.Parent as Panel)?.Children.Remove(_chat);
        var host = new Grid { Height = chatHeight, ClipToBounds = true, Children = { _chat } };
        ChatPanel chat = _chat;
        host.SizeChanged += (_, e) => chat.FitHeight(e.NewSize.Height);
        return host;
    }

    public void BeginTyping() => Activate();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        Native.MakeToolWindow(new WindowInteropHelper(this).Handle);
        Position();
    }

    /// <summary>Под верхней панелью, по центру значка, не выходя за край монитора.</summary>
    private void Position()
    {
        IntPtr h = new WindowInteropHelper(this).Handle;
        if (h == IntPtr.Zero || !Native.GetWindowRect(h, out Native.RECT r)) return;
        double scale = _monitor.Scale, bar = App.Config.TopBar.Enabled ? TopBarWindow.BarHeight * scale : 0;
        double top = Math.Max(_monitor.Work.Top, _monitor.Bounds.Top + bar) - (Shadow - 6) * scale;
        double x = Math.Clamp(_x - r.Width / 2.0, _monitor.Work.Left, Math.Max(_monitor.Work.Left, _monitor.Work.Right - r.Width));
        Native.SetWindowPos(h, Native.HWND_TOPMOST, (int)x, (int)top, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        _closing = true;
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        bool focused = Native.GetForegroundWindow() is var front && (front == IntPtr.Zero || front == new WindowInteropHelper(this).Handle);
        if (_metrics != null) _metrics.Active = false; // датчики больше не нужны
        (_chat?.Parent as Panel)?.Children.Remove(_chat);
        _closedKey = _key;
        _closedAt = DateTime.Now;
        if (ReferenceEquals(_instance, this)) _instance = null;
        // закрыли клавишей или значком — фокус обратно программе
        if (focused && Native.IsWindow(ForegroundTracker.Last) && !Native.IsIconic(ForegroundTracker.Last)) Native.SetForegroundWindow(ForegroundTracker.Last);
        base.OnClosed(e);
    }
}
