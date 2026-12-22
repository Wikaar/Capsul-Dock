using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Shell;
using System.Windows.Threading;
using CapsulDock.Controls;
using CapsulDock.Services;
using WikarIsland.Controls;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Окно Капсулы — основной интерфейс помощника: слева значки чата, встроенных панелей и плагинов (раскрыт один,
/// повторное нажатие сворачивает), в центре нейроядро, справа показатели компьютера. Обычное окно: двигается за шапку,
/// размер меняется за края, ширина панелей — перетаскиванием границ; на весь экран не разворачивается.
/// Свёрнуто или закрыто другим окном — ни кадров ядра, ни опроса датчиков.
/// </summary>
public sealed class CapsulWindow : Window
{
    private static CapsulWindow? _instance;
    private static volatile bool _visibleOnScreen;

    private static CapsulWindowConfig Cfg => App.Config.CapsulWindow;

    public static bool IsOpen => _instance != null;

    /// <summary>Окно открыто, не свёрнуто и не закрыто другим окном. Можно читать из любого потока.</summary>
    public static bool IsVisibleOnScreen => _visibleOnScreen;

    // ---------- открыть и закрыть ----------

    /// <summary>
    /// Открыть окно или вывести уже открытое на передний план. <paramref name="activate"/> = false — показать,
    /// не забирая фокус (окно открывается само на «Капсулка», пока вы печатаете или играете).
    /// </summary>
    public static void Open(bool activate = true)
    {
        if (!WikarIsland.App.Started) return; // ядру нужен голос Капсулы
        if (_instance == null)
        {
            try
            {
                _instance = new CapsulWindow { ShowActivated = activate };
                _instance.Show();
                OpenChanged?.Invoke();
            }
            catch (Exception ex)
            {
                Log.Error(ex);
                CapsulWindow? broken = _instance;
                _instance = null;
                broken?.Close();
                return;
            }
        }
        else if (_instance.WindowState == WindowState.Minimized)
        {
            if (activate) _instance.WindowState = WindowState.Normal;
            else Native.ShowWindow(_instance._hwnd, 4 /* SW_SHOWNOACTIVATE: развернуть, не забирая фокус */);
        }
        if (activate) _instance.Activate();
    }

    public static void CloseIfOpen() => _instance?.Close();

    public static void Toggle()
    {
        if (_instance != null) _instance.Close();
        else Open();
    }

    /// <summary>Активный угол: окна не видно (свёрнуто, закрыто другим) — показать, видно — закрыть.</summary>
    public static void Reveal()
    {
        if (_visibleOnScreen) CloseIfOpen();
        else Open();
    }

    /// <summary>Кнопка в доке: окно впереди — свернуть, иначе открыть или вывести вперёд.</summary>
    /// <param name="foreground">Окно, которое было впереди до щелчка по доку.</param>
    public static void DockClick(IntPtr foreground)
    {
        if (_instance is { } w && w.WindowState != WindowState.Minimized && foreground == w._hwnd) w.WindowState = WindowState.Minimized;
        else Open();
    }

    /// <summary>Окно открыли или закрыли — точка под кнопкой в доке.</summary>
    public static event Action? OpenChanged;

    /// <summary>Открыть вместе с Доком (если включено): ждём, пока запустится Капсула.</summary>
    public static void OpenOnStart()
    {
        if (!Cfg.OpenOnStart) return;
        var wait = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        wait.Tick += (_, _) =>
        {
            if (!WikarIsland.App.Started) return;
            wait.Stop();
            if (Cfg.OpenOnStart) Open(activate: false);
        };
        wait.Start();
    }

    /// <summary>Настройки окна или ядра изменились — применить к открытому окну.</summary>
    public static void ApplySettings()
    {
        if (_instance is not { } w) return;
        w._matrix.Mode = WikarIsland.App.Settings.NeuralCoreEffect;
        w._core.IdleMotion = Cfg.IdleMotion;
        w.RebuildRail();
        w.LayoutPanels();
        w.UpdateVisibility();
        w.UpdateBrain();
    }

    /// <summary>Вернуть исходный размер окна и панелей.</summary>
    public static void ResetLayout()
    {
        Cfg.SideWidth = CapsulWindowRules.SideDefault;
        Cfg.MetricsWidth = CapsulWindowRules.MetricsDefault;
        Cfg.Width = Cfg.Height = 0;
        if (_instance is { } w)
        {
            w.Width = CapsulWindowRules.DefaultWidth;
            w.Height = CapsulWindowRules.DefaultHeight;
            w.LayoutPanels();
        }
        App.Config.Save();
    }

    // ---------- части окна ----------

    private readonly SphereCoreControl _core = new() { HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch };
    private readonly MatrixOverlay _matrix = new();
    private readonly TextBlock _status = LivePanel.Text("", 13);
    private readonly TextBlock _brain = LivePanel.Text("", 12, sub: true);
    private readonly Ellipse _brainDot = new() { Width = 8, Height = 8, Margin = new Thickness(14, 2, 7, 0), VerticalAlignment = VerticalAlignment.Center };
    private readonly CoreDriver _driver;
    private readonly MetricsPanel _metrics = new();
    private readonly Grid _scene, _body, _cardLayer;
    private readonly StackPanel _rail = new() { Margin = new Thickness(0, 6, 0, 6) };
    private readonly Dictionary<string, ToggleButton> _railButtons = new();
    private readonly ColumnDefinition _sideColumn = new(), _metricsColumn = new();
    private readonly FrameworkElement _sidePanel, _sideSplitter, _metricsSplitter;
    private readonly ScrollViewer _metricsBox;
    private readonly TextBlock _sideTitle = LivePanel.Text("", 15, weight: FontWeights.SemiBold);
    private readonly ContentControl _sideContent = new() { Focusable = false };
    private readonly Button _metricsButton, _toDesktop;
    private readonly DispatcherTimer _coverTimer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private ChatPanel? _chat;
    private string _shownItem = "";
    private IntPtr _hwnd;
    private bool _covered, _closed;

    private CapsulWindow()
    {
        Title = "Капсула";
        Width = CapsulWindowRules.DefaultWidth;
        Height = CapsulWindowRules.DefaultHeight;
        MinWidth = CapsulWindowRules.MinWidth + 2; // и рамка в пиксель с каждой стороны
        MinHeight = CapsulWindowRules.MinHeight;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.CanResize;
        UseLayoutRounding = true;
        Background = new SolidColorBrush(Color.FromRgb(2, 4, 12));
        // Windows 11 скругляет окно и рисует рамку сама; на Windows 10 углы обрезает WindowChrome, рамка своя
        BorderThickness = new Thickness(SystemCorners ? 0 : 1);
        BorderBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x34, 0x58));
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        TextElement.SetForeground(this, (Brush)Application.Current.Resources["TextBrush"]);
        // своя шапка вместо системной; окно непрозрачное — его рисует видеокарта, а не процессор
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            ResizeBorderThickness = new Thickness(6),
            // нулевая рамка заставляет WindowChrome задать окну область (region), а такие окна Windows 11 не скругляет
            GlassFrameThickness = new Thickness(SystemCorners ? 1 : 0),
            CornerRadius = new CornerRadius(SystemCorners ? 0 : 10),
            UseAeroCaptionButtons = false,
        });
        RestorePlacement();

        _matrix.Mode = WikarIsland.App.Settings.NeuralCoreEffect;
        _core.IdleMotion = Cfg.IdleMotion;
        _driver = new CoreDriver(_core, _matrix, _status);

        // ---------- шапка ----------
        _metricsButton = HeadButton("\uE9D9", "", ToggleMetrics);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        buttons.Children.Add(_metricsButton);
        buttons.Children.Add(HeadButton("\uE713", "Центр Капсулы — настройки", () => CenterWindow.Open("control")));
        buttons.Children.Add(HeadButton("\uE921", "Свернуть", () => WindowState = WindowState.Minimized));
        buttons.Children.Add(HeadButton("\uE8BB", "Закрыть", Close));
        var logo = new Border
        {
            Width = 34,
            Height = 18,
            CornerRadius = new CornerRadius(9),
            BorderThickness = new Thickness(4),
            BorderBrush = new LinearGradientBrush(Color.FromRgb(0x3F, 0xE0, 0xD0), Color.FromRgb(0x5A, 0xB4, 0xFF), 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        TextBlock name = LivePanel.Text("Капсула", 17, weight: FontWeights.SemiBold);
        name.Margin = new Thickness(10, 0, 0, 0);
        name.VerticalAlignment = VerticalAlignment.Center;
        _brain.VerticalAlignment = VerticalAlignment.Center;
        var caption = new DockPanel { Margin = new Thickness(16, 0, 0, 0) };
        foreach (UIElement e in new UIElement[] { logo, name, _brainDot })
        {
            DockPanel.SetDock(e, Dock.Left);
            caption.Children.Add(e);
        }
        caption.Children.Add(_brain);
        var head = new DockPanel { Height = 52, Background = Brushes.Transparent };
        DockPanel.SetDock(buttons, Dock.Right);
        head.Children.Add(buttons);
        head.Children.Add(caption);
        head.MouseLeftButtonDown += (_, e) =>
        {
            if (e.ButtonState == MouseButtonState.Pressed) DragWindow(e.GetPosition(this));
        };

        // ---------- боковая панель ----------
        var rail = new Border
        {
            BorderBrush = (Brush)Application.Current.Resources["DividerBrush"],
            BorderThickness = new Thickness(0, 0, 1, 0),
            Child = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, Content = _rail, Focusable = false },
        };
        Button collapse = HeadButton("\uE76B", "Свернуть панель", () => ShowItem(""));
        var sideHead = new DockPanel { Margin = new Thickness(16, 10, 6, 10) };
        DockPanel.SetDock(collapse, Dock.Right);
        sideHead.Children.Add(collapse);
        _toDesktop = HeadButton("\uE718", "Добавить на рабочий стол", AddShownToDesktop);
        DockPanel.SetDock(_toDesktop, Dock.Right);
        sideHead.Children.Add(_toDesktop);
        _sideTitle.VerticalAlignment = VerticalAlignment.Center;
        sideHead.Children.Add(_sideTitle);
        _sideContent.Margin = new Thickness(16, 0, 6, 12);
        _sideContent.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        _sideContent.VerticalContentAlignment = VerticalAlignment.Stretch;
        var side = new DockPanel { Background = new SolidColorBrush(Color.FromArgb(0x50, 0x10, 0x1C, 0x3C)), ClipToBounds = true };
        DockPanel.SetDock(sideHead, Dock.Top);
        side.Children.Add(sideHead);
        side.Children.Add(_sideContent);
        _sidePanel = side;

        // ---------- ядро ----------
        TextBlock coreName = LivePanel.Text("Нейроядро", 17, weight: FontWeights.SemiBold);
        _status.VerticalAlignment = VerticalAlignment.Bottom;
        _status.Foreground = (Brush)Application.Current.Resources["CapsulTealBrush"];
        var coreFoot = new DockPanel { Margin = new Thickness(20, 0, 20, 16), IsHitTestVisible = false };
        DockPanel.SetDock(_status, Dock.Right);
        coreFoot.Children.Add(_status);
        coreFoot.Children.Add(coreName);
        var coreHit = new Ellipse { Fill = Brushes.Transparent, Cursor = Cursors.Hand, ToolTip = "Нажмите, чтобы прервать Капсулку", HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        coreHit.MouseLeftButtonUp += (_, _) => CoreDriver.InterruptVoice("Окно Капсулы");
        var coreBox = new Grid { ClipToBounds = true, Children = { _matrix, _core, coreHit } };
        coreBox.SizeChanged += (_, e) => coreHit.Width = coreHit.Height = Math.Min(e.NewSize.Width, e.NewSize.Height) * 0.6;
        _scene = new Grid();
        _scene.RowDefinitions.Add(new RowDefinition());
        _scene.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(coreFoot, 1);
        Grid.SetRowSpan(coreBox, 2); // подпись лежит поверх нижнего края: облако точек не обрезается
        _scene.Children.Add(coreBox);
        _scene.Children.Add(coreFoot);

        // ---------- показатели ----------
        _metrics.Margin = new Thickness(14, 14, 16, 14);
        _metricsBox = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _metrics, Focusable = false };

        // ---------- колонки ----------
        _sideSplitter = Splitter("Ширина панели", fromLeft: true);
        _metricsSplitter = Splitter("Ширина показателей", fromLeft: false);
        _body = new Grid();
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(CapsulWindowRules.RailWidth) });
        _body.ColumnDefinitions.Add(_sideColumn);
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(new ColumnDefinition());
        _body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        _body.ColumnDefinitions.Add(_metricsColumn);
        FrameworkElement[] columns = { rail, _sidePanel, _sideSplitter, _scene, _metricsSplitter, _metricsBox };
        for (int i = 0; i < columns.Length; i++)
        {
            Grid.SetColumn(columns[i], i);
            _body.Children.Add(columns[i]);
        }
        _body.SizeChanged += (_, _) => LayoutPanels();

        // карточка знаний поверх всего; клик мимо неё закрывает
        _cardLayer = new Grid { Visibility = Visibility.Collapsed, Background = new SolidColorBrush(Color.FromArgb(0x90, 2, 4, 12)) };
        _cardLayer.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            KnowledgeCards.Close();
        };

        var line = new Border { Height = 1, Background = (Brush)Application.Current.Resources["DividerBrush"] };
        var main = new DockPanel();
        DockPanel.SetDock(head, Dock.Top);
        DockPanel.SetDock(line, Dock.Top);
        main.Children.Add(head);
        main.Children.Add(line);
        main.Children.Add(new Grid { Children = { _body, _cardLayer } });
        // небо неподвижно: звёзды нарисованы один раз и не тратят кадры
        Content = new Grid { Children = { new SpaceBackground { Paused = true }, main } };

        RebuildRail();
        ShowItem(Cfg.OpenItem);
        LayoutPanels();
        UpdateBrain();

        PluginHost.Changed += OnPluginsChanged;
        KnowledgeCards.ScreenVisible = () => IsVisibleOnScreen;
        KnowledgeCards.Shown += OnCardShown;
        KnowledgeCards.Updated += OnCardUpdated;
        KnowledgeCards.Closed += OnCardClosed;
        WikarIsland.App.Voice.Changed += OnVoiceChanged;
        _cardIdle.Tick += (_, _) =>
        {
            _cardIdle.Stop();
            KnowledgeCards.Close(); // разговор давно закончился
        };
        _coverTimer.Tick += (_, _) =>
        {
            CheckCovered();
            UpdateBrain(); // мозг меняют в Центре и голосом
        };
        Loaded += (_, _) =>
        {
            _driver.Attach();
            _coverTimer.Start();
            UpdateVisibility();
        };
        StateChanged += (_, _) =>
        {
            // развернуть могут Win+↑ и перетаскивание к верхнему краю — полноэкранного режима у окна нет
            if (WindowState == WindowState.Maximized)
            {
                _snappedToTop = true;
                WindowState = WindowState.Normal;
            }
            else
            {
                CheckCovered();
                UpdateVisibility();
            }
        };
        Activated += (_, _) => CheckCovered();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape || KnowledgeCards.Current == null) return;
            e.Handled = true;
            KnowledgeCards.Close();
        };
    }

    private bool _snappedToTop;

    /// <summary>Перетаскивание за шапку. Отпустили у верхнего края — Windows разворачивает окно, а при возврате
    /// размера ставит его на старое место; поэтому сами кладём его к верхнему краю под указатель.</summary>
    private void DragWindow(Point grab)
    {
        _snappedToTop = false;
        DragMove();
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_snappedToTop || WindowState != WindowState.Normal) return;
            // Mouse.GetPosition после системного перетаскивания отдаёт устаревшую точку
            Native.GetCursorPos(out Native.POINT cursor);
            Point p = PointFromScreen(new Point(cursor.X, cursor.Y));
            Left += p.X - grab.X;
            Top += p.Y;
        }, DispatcherPriority.Background);
    }

    private static Button HeadButton(string glyph, string tip, Action click)
    {
        Button b = LivePanel.Glyph(glyph, click, 13);
        if (tip.Length > 0) SetTip(b, tip);
        return b;
    }

    private static void SetTip(FrameworkElement e, string tip)
    {
        e.ToolTip = tip;
        AutomationProperties.SetName(e, tip);
    }

    // ---------- боковая панель ----------

    private void OnPluginsChanged()
    {
        if (_closed) return;
        Dispatcher.BeginInvoke(() =>
        {
            if (_closed) return;
            RebuildRail();
            // раскрытый плагин могли перезапустить: его виджеты и команды уже другие
            if (_shownItem.StartsWith("plugin:", StringComparison.Ordinal)) ShowItem(_shownItem, rebuild: true);
            // окно открылось раньше, чем загрузились плагины, — раскрываем тот, что был раскрыт в прошлый раз
            else if (_shownItem.Length == 0 && _railButtons.ContainsKey(Cfg.OpenItem)) ShowItem(Cfg.OpenItem);
        });
    }

    private void RebuildRail()
    {
        List<SideItem> items = SideItems.Visible();
        _rail.Children.Clear();
        _railButtons.Clear();
        bool plugins = false;
        foreach (SideItem item in items)
        {
            if (item.Plugin != null && !plugins)
            {
                plugins = true;
                if (_rail.Children.Count > 0)
                    _rail.Children.Add(new Border { Height = 1, Margin = new Thickness(16, 6, 16, 6), Background = (Brush)Application.Current.Resources["DividerBrush"] });
            }
            var button = new ToggleButton
            {
                Content = item.Glyph,
                Style = (Style)Application.Current.Resources["RailButton"],
                IsChecked = item.Key == _shownItem,
            };
            SetTip(button, item.Title);
            string key = item.Key;
            button.Click += (_, _) => ShowItem(CapsulWindowRules.Toggle(_shownItem, key));
            var menu = new ContextMenu();
            var hide = new MenuItem { Header = "Убрать значок" };
            hide.Click += (_, _) =>
            {
                Cfg.HiddenItems.Add(key);
                App.Config.Save();
                RebuildRail();
            };
            foreach ((string kind, string title) in SideItems.DesktopKinds(item))
                menu.Items.Add(DockWindow.Item($"«{title}» на рабочий стол", () => App.AddDesktopWidget(kind)));
            menu.Items.Add(DockWindow.Item("Все виджеты…", App.ShowWidgetGallery));
            menu.Items.Add(new Separator());
            menu.Items.Add(hide);
            button.ContextMenu = menu;
            _railButtons[key] = button;
            _rail.Children.Add(button);
        }
        // раскрытый значок убрали или плагин остановился; остановленный помним: заработает снова — раскроется сам
        if (_shownItem.Length > 0 && !_railButtons.ContainsKey(_shownItem)) ShowItem("", remember: Cfg.HiddenItems.Contains(_shownItem));
    }

    /// <summary>Раскрыть панель значка; пустой ключ — свернуть. Раскрыт всегда не больше чем один.</summary>
    private void ShowItem(string key, bool rebuild = false, bool remember = true)
    {
        SideItem? item = key.Length == 0 ? null : SideItems.Visible().FirstOrDefault(i => i.Key == key);
        key = item?.Key ?? "";
        if (rebuild || key != _shownItem)
        {
            _shownItem = key;
            _sideTitle.Text = item?.Title ?? "";
            _toDesktop.Visibility = item != null && SideItems.DesktopKinds(item).Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            _sideContent.Content = null;
            if (item != null)
            {
                try
                {
                    _sideContent.Content = item.Key == "chat" ? ChatHost() : SideItems.Build(item);
                }
                catch (Exception ex)
                {
                    Log.Error(new InvalidOperationException($"Панель «{item.Title}» не открылась", ex));
                    _sideContent.Content = LivePanel.Text("Панель не открылась: " + ex.Message, 12.5, sub: true);
                }
                _sideContent.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(160))));
            }
            LayoutPanels();
        }
        // ToggleButton переключился сам — приводим все значки к тому, что показано
        foreach ((string k, ToggleButton b) in _railButtons) b.IsChecked = k == _shownItem;
        // плагины запускаются позже окна: их ключ из настроек не затираем, пока его не сменили нажатием
        if (remember && IsLoaded && Cfg.OpenItem != _shownItem)
        {
            Cfg.OpenItem = _shownItem;
            App.Config.Save();
        }
    }

    /// <summary>Кнопка в шапке панели: её виджет (у плагина — все его виджеты) на рабочий стол.</summary>
    private void AddShownToDesktop()
    {
        if (SideItems.Visible().FirstOrDefault(i => i.Key == _shownItem) is not { } item) return;
        foreach ((string kind, _) in SideItems.DesktopKinds(item)) App.AddDesktopWidget(kind);
    }

    /// <summary>Чат на всю высоту панели. Он один на окно: свернули и раскрыли — черновик и вложения на месте.</summary>
    private FrameworkElement ChatHost()
    {
        _chat ??= new ChatPanel { Width = double.NaN, VerticalAlignment = VerticalAlignment.Top };
        (_chat.Parent as Panel)?.Children.Remove(_chat);
        var host = new Grid { ClipToBounds = true, Margin = new Thickness(0, 0, 10, 0), Children = { _chat } };
        ChatPanel chat = _chat;
        host.SizeChanged += (_, e) => chat.FitHeight(e.NewSize.Height);
        return host;
    }

    // ---------- размеры ----------

    private void LayoutPanels()
    {
        bool side = _shownItem.Length > 0, metrics = Cfg.ShowMetrics;
        double total = _body.ActualWidth > 0 ? _body.ActualWidth : Width - 2;
        (double s, double m) = CapsulWindowRules.Fit(total, Cfg.SideWidth, Cfg.MetricsWidth, side, metrics);
        _sideColumn.Width = new GridLength(s);
        _metricsColumn.Width = new GridLength(m);
        _sidePanel.Visibility = _sideSplitter.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        _metricsBox.Visibility = _metricsSplitter.Visibility = metrics ? Visibility.Visible : Visibility.Collapsed;
        SetTip(_metricsButton, metrics ? "Скрыть показатели компьютера" : "Показать показатели компьютера");
        _metricsButton.Opacity = metrics ? 1 : 0.55;
    }

    private void ToggleMetrics()
    {
        Cfg.ShowMetrics = !Cfg.ShowMetrics;
        App.Config.Save();
        LayoutPanels();
        UpdateVisibility();
    }

    /// <summary>Граница панели: тянуть — менять ширину, двойной щелчок — исходная ширина.</summary>
    private FrameworkElement Splitter(string tip, bool fromLeft)
    {
        Brush idle = (Brush)Application.Current.Resources["DividerBrush"], hot = (Brush)Application.Current.Resources["CapsulTealBrush"];
        var line = new Border { Width = 1, HorizontalAlignment = HorizontalAlignment.Center, Background = idle };
        var grip = new Border { Width = CapsulWindowRules.SplitterWidth, Background = Brushes.Transparent, Cursor = Cursors.SizeWE, Child = line, ToolTip = tip };
        void SetWidth(double w)
        {
            if (fromLeft) Cfg.SideWidth = Math.Clamp(w, CapsulWindowRules.SideMin, CapsulWindowRules.SideMax);
            else Cfg.MetricsWidth = Math.Clamp(w, CapsulWindowRules.MetricsMin, CapsulWindowRules.MetricsMax);
            LayoutPanels();
        }
        grip.MouseEnter += (_, _) => line.Background = hot;
        grip.MouseLeave += (_, _) => { if (!grip.IsMouseCaptured) line.Background = idle; };
        grip.MouseLeftButtonDown += (_, e) =>
        {
            e.Handled = true;
            if (e.ClickCount == 2)
            {
                SetWidth(fromLeft ? CapsulWindowRules.SideDefault : CapsulWindowRules.MetricsDefault);
                App.Config.Save();
                return;
            }
            grip.CaptureMouse();
        };
        grip.MouseMove += (_, e) =>
        {
            if (!grip.IsMouseCaptured) return;
            double x = e.GetPosition(_body).X;
            SetWidth((fromLeft ? x - CapsulWindowRules.RailWidth : _body.ActualWidth - x) - CapsulWindowRules.SplitterWidth / 2);
        };
        grip.MouseLeftButtonUp += (_, _) => grip.ReleaseMouseCapture();
        grip.LostMouseCapture += (_, _) =>
        {
            if (!grip.IsMouseOver) line.Background = idle;
            App.Config.Save();
        };
        return grip;
    }

    private void RestorePlacement()
    {
        if (Cfg.Width < MinWidth || Cfg.Height < MinHeight) return;
        Width = Math.Min(Cfg.Width, SystemParameters.VirtualScreenWidth);
        Height = Math.Min(Cfg.Height, SystemParameters.VirtualScreenHeight);
        // шапка должна попасть на один из мониторов, иначе окно откроется по центру основного
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.Contains(new Rect(Cfg.Left + 60, Cfg.Top + 10, Math.Max(1, Width - 120), 40))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = Cfg.Left;
        Top = Cfg.Top;
    }

    private void SavePlacement()
    {
        Rect r = WindowState == WindowState.Normal ? new Rect(Left, Top, ActualWidth, ActualHeight) : RestoreBounds;
        if (r.IsEmpty || r.Width < 100 || !double.IsFinite(r.Left) || !double.IsFinite(r.Top)) return;
        (Cfg.Left, Cfg.Top, Cfg.Width, Cfg.Height) = (r.Left, r.Top, r.Width, r.Height);
        App.Config.Save();
    }

    // ---------- мозг в шапке ----------

    private void UpdateBrain()
    {
        bool ready = AssistantService.AiConfigured;
        string text = ready ? AssistantService.Preset.Name : "мозг не подключён";
        if (_brain.Text == text) return;
        _brain.Text = text;
        _brainDot.Fill = new SolidColorBrush(ready ? Color.FromRgb(0x5C, 0xE0, 0x7A) : Color.FromRgb(0x8A, 0x90, 0xA0));
    }

    // ---------- видно ли окно ----------

    /// <summary>Свёрнуто или закрыто — ядро, звук и датчики стоят; снова видно — продолжают.</summary>
    private void UpdateVisibility()
    {
        bool visible = !_closed && IsVisible && WindowState != WindowState.Minimized && !_covered;
        _driver.Paused = !visible;
        _metrics.Active = visible && Cfg.ShowMetrics;
        _visibleOnScreen = visible;
    }

    private void CheckCovered()
    {
        if (_hwnd == IntPtr.Zero || WindowState == WindowState.Minimized || !Native.GetWindowRect(_hwnd, out Native.RECT own)) return;
        // окна перечисляются сверху вниз: те, что ниже нашего, его не закрывают
        var above = new List<WinInfo>();
        Native.EnumWindows((h, _) =>
        {
            if (h == _hwnd) return false;
            above.Add(Describe(h));
            return true;
        }, IntPtr.Zero);
        bool covered = CapsCoverage.IsCovered(new Rect32(own.Left, own.Top, own.Right, own.Bottom), above);
        if (covered == _covered) return;
        _covered = covered;
        UpdateVisibility();
    }

    private WinInfo Describe(IntPtr h)
    {
        if (!Native.IsWindowVisible(h)) return default;
        Native.GetWindowThreadProcessId(h, out uint pid);
        int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
        // прозрачные для мыши оверлеи и служебные окна ничего не закрывают
        bool ignore = (ex & Native.WS_EX_TRANSPARENT) != 0 || (ex & Native.WS_EX_TOOLWINDOW) != 0;
        bool cloaked = Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int c, sizeof(int)) == 0 && c != 0;
        Native.GetWindowRect(h, out Native.RECT r);
        return new WinInfo(new Rect32(r.Left, r.Top, r.Right, r.Bottom), !ignore, Native.IsIconic(h), cloaked, pid == _ownPid);
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        NativeMethods.SetDwmInt(_hwnd, NativeMethods.DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
        if (!SystemCorners) return;
        NativeMethods.SetDwmInt(_hwnd, NativeMethods.DWMWA_WINDOW_CORNER_PREFERENCE, NativeMethods.DWMWCP_ROUND);
        NativeMethods.SetDwmInt(_hwnd, 34 /* DWMWA_BORDER_COLOR, 0x00BBGGRR */, 0x00583424);
    }

    /// <summary>Windows 11: скругление и рамку окна делает система.</summary>
    private static readonly bool SystemCorners = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel) SavePlacement();
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        _coverTimer.Stop();
        _cardIdle.Stop();
        PluginHost.Changed -= OnPluginsChanged;
        KnowledgeCards.Shown -= OnCardShown;
        KnowledgeCards.Updated -= OnCardUpdated;
        KnowledgeCards.Closed -= OnCardClosed;
        WikarIsland.App.Voice.Changed -= OnVoiceChanged;
        UpdateVisibility();
        _driver.Detach();
        _core.Dispose();
        if (ReferenceEquals(_instance, this)) _instance = null;
        OpenChanged?.Invoke();
        KnowledgeCards.Close(); // окна больше нет — карточку некуда выводить
        base.OnClosed(e);
    }

    // ---------- карточка знаний ----------

    private static readonly Duration Fade = new(TimeSpan.FromMilliseconds(250));
    private KnowledgeCardView? _cardView;

    /// <summary>Карточка висит минуту после конца разговора, потом закрывается сама.</summary>
    private readonly DispatcherTimer _cardIdle = new() { Interval = TimeSpan.FromSeconds(60) };

    private void OnCardShown(KnowledgeCard card)
    {
        var view = new KnowledgeCardView(card) { Margin = new Thickness(16) };
        _cardLayer.Children.Clear();
        _cardLayer.Children.Add(view);
        _cardLayer.Visibility = Visibility.Visible;
        _cardView = view;
        UpdateCardIdle();
        _cardLayer.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, Fade));
    }

    private void OnCardUpdated(KnowledgeCard card) => _cardView?.Refresh();

    private void OnCardClosed()
    {
        _cardView = null;
        _cardIdle.Stop();
        var hide = new DoubleAnimation(0, Fade);
        hide.Completed += (_, _) =>
        {
            if (_cardView != null) return; // уже открыли новую
            _cardLayer.Children.Clear();
            _cardLayer.Visibility = Visibility.Collapsed;
        };
        _cardLayer.BeginAnimation(OpacityProperty, hide);
    }

    private void OnVoiceChanged()
    {
        if (!Dispatcher.CheckAccess()) Dispatcher.BeginInvoke(new Action(UpdateCardIdle));
        else UpdateCardIdle();
    }

    private void UpdateCardIdle()
    {
        bool idle = _cardView != null && WikarIsland.App.Voice.State is VoiceState.Waiting or VoiceState.Off;
        if (!idle || _cardView == null) _cardIdle.Stop();
        else if (!_cardIdle.IsEnabled) _cardIdle.Start();
    }
}
