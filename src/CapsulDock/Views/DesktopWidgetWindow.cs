using System;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Glass;
using CapsulDock.Services;

namespace CapsulDock.Views;

/// <summary>
/// Виджет на рабочем столе: стеклянная карточка, которая лежит под окнами программ (как гаджеты),
/// не пропадает по Win+D, перетаскивается мышью на любой монитор. Положение запоминается.
/// </summary>
public sealed class DesktopWidgetWindow : Window, ITypingHost
{
    public DesktopWidgetConfig Config { get; }
    private IntPtr _hwnd;
    private bool _dragging;
    private FrameworkElement _sized;
    private readonly Border _card;
    private readonly Border _inner;
    private LivePanel? _live;

    /// <summary>Только что добавлен: лежит поверх окон, пока его не перетащили или не прошло несколько секунд.</summary>
    private bool _fresh;

    /// <summary>В виджете печатают (чат): окно держит фокус и не уходит вниз, пока не потеряет его.</summary>
    private bool _typing;

    public static (string Kind, string Title)[] Kinds => WidgetFactory.Kinds;

    public DesktopWidgetWindow(DesktopWidgetConfig config)
    {
        Config = config;
        Title = "Capsul Dock — виджет";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        ResizeMode = ResizeMode.NoResize;
        SizeToContent = SizeToContent.WidthAndHeight;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        TextElement.SetForeground(this, (Brush)Application.Current.Resources["TextBrush"]);

        // ручки размера: правый край — ширина, нижний — высота, угол — весь виджет (сохраняется в настройках)
        _sized = Build();
        var card = new Border
        {
            Margin = new Thickness(14),
            CornerRadius = new CornerRadius(20),
            Background = (Brush)Application.Current.Resources["GlassBrush"],
            BorderBrush = (Brush)Application.Current.Resources["GlassBorderBrush"],
            BorderThickness = new Thickness(1),
            Effect = (System.Windows.Media.Effects.Effect)Application.Current.Resources["SoftShadow"],
        };
        _inner = new Border { Padding = new Thickness(18), Child = _sized };
        card.Child = new Grid { Children = { new GlassPane(card, GlassPlace.Widget, () => 20), _inner } };
        _card = card;
        Content = card;
        ContextMenu = Menu();

        // перетаскивание за любое место карточки (кроме кнопок и ползунков)
        card.MouseLeftButtonDown += (_, e) =>
        {
            if (Config.Locked || e.ButtonState != MouseButtonState.Pressed || TypingHost.IsInteractive(e.OriginalSource)) return;
            _dragging = true;
            try { DragMove(); } catch { /* кнопку отпустили раньше */ }
            _dragging = false;
            _fresh = false;
            SavePosition();
            SendToBottom();
        };
        Activated += (_, _) =>
        {
            if (!_dragging && !_typing && !_fresh) SendToBottom();
        };
        Deactivated += (_, _) =>
        {
            if (!_typing) return;
            _typing = false;
            SendToBottom();
        };
        // плагины загружаются позже виджетов, их включают и выключают — содержимое собираем заново
        if (config.Kind.StartsWith("plugin:", StringComparison.Ordinal))
        {
            PluginHost.Changed += OnPluginsChanged;
            Closed += (_, _) => PluginHost.Changed -= OnPluginsChanged;
        }
    }

    private FrameworkElement Build()
    {
        var content = (FrameworkElement)WidgetFactory.Build(Config.Kind);
        _live = content as LivePanel;
        return WidgetSizer.Wrap(content, Config, () => Config.Locked, () => App.Config.Save(), 16);
    }

    /// <summary>Виджет видно на экране хотя бы краем. Невидимый не обновляется и не рисует.</summary>
    internal void SetAwake(bool awake) => _live?.SetAwake(awake);

    internal IntPtr Handle => _hwnd;

    private void OnPluginsChanged() => Dispatcher.BeginInvoke(() =>
    {
        if (_card.Parent == null) return;
        try
        {
            _sized = Build();
            _inner.Child = _sized;
        }
        catch (Exception ex)
        {
            Log.Error(ex);
        }
    });

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        _hwnd = new WindowInteropHelper(this).Handle;
        Native.MakeToolWindow(_hwnd);
        // владелец — рабочий стол (Progman): виджет не сворачивается по Win+D и не прыгает поверх окон
        IntPtr desktop = Native.FindWindow("Progman", null);
        if (desktop != IntPtr.Zero) Native.SetWindowLongPtr(_hwnd, Native.GWLP_HWNDPARENT, desktop);
        HwndSource.FromHwnd(_hwnd)?.AddHook(WndProc);
    }

    /// <summary>Поставить на сохранённое место (физические пиксели — верно на мониторах с разным масштабом).</summary>
    /// <param name="fresh">Виджет только что добавили: показать поверх окон и через несколько секунд опустить.</param>
    public void PlaceAndShow(bool fresh = false)
    {
        new WindowInteropHelper(this).EnsureHandle();
        Show();
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, Config.X, Config.Y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        EnsureOnScreen();
        if (!fresh) return;
        _fresh = true;
        Native.SetWindowPos(_hwnd, Native.HWND_TOPMOST, 0, 0, 0, 0,
            Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE | Native.SWP_NOOWNERZORDER);
        var settle = new DispatcherTimer { Interval = TimeSpan.FromSeconds(8) };
        settle.Tick += (_, _) =>
        {
            if (_dragging) return; // отпустят — ляжет под окна сам
            settle.Stop();
            if (!_fresh) return;
            _fresh = false;
            if (!_typing) SendToBottom();
        };
        settle.Start();
        Closed += (_, _) => settle.Stop();
    }

    /// <summary>Монитор отключили — виджет переезжает на основной, чтобы не потеряться за краем.</summary>
    private void EnsureOnScreen()
    {
        if (!Native.GetWindowRect(_hwnd, out Native.RECT r)) return;
        foreach (MonitorInfo m in Monitors.All())
        {
            if (r.Left + 40 < m.Work.Right && r.Right - 40 > m.Work.Left && r.Top + 20 < m.Work.Bottom && r.Top >= m.Bounds.Top - 10)
                return;
        }
        Native.RECT w = Monitors.Primary().Work;
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, w.Left + 60, w.Top + 60, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        SavePosition();
    }

    private void SavePosition()
    {
        if (!Native.GetWindowRect(_hwnd, out Native.RECT r)) return;
        Config.X = r.Left;
        Config.Y = r.Top;
        App.Config.Save();
    }

    /// <summary>Начать печатать в виджете: окно берёт фокус клавиатуры (обычно виджет его не держит).</summary>
    public void BeginTyping()
    {
        _typing = true;
        Activate();
    }

    private void SendToBottom() =>
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOMOVE | Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        // WM_WINDOWPOSCHANGING: кто бы ни поднимал окно — оставляем его внизу, над рабочим столом
        if (msg == 0x0046 && !_dragging && !_typing && !_fresh)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            if ((pos.flags & Native.SWP_NOZORDER) == 0)
            {
                pos.hwndInsertAfter = Native.HWND_BOTTOM;
                Marshal.StructureToPtr(pos, lParam, false);
            }
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy;
        public uint flags;
    }

    /// <summary>Закрепить на месте (перетаскивание выключено) или разрешить перемещение.</summary>
    public void SetLocked(bool locked)
    {
        Config.Locked = locked;
        App.Config.Save();
    }

    /// <summary>Размер «как задумано».</summary>
    public void ResetSize()
    {
        WidgetSizer.Reset(_sized, Config);
        App.Config.Save();
    }

    /// <summary>Масштаб виджета целиком (0.5–2).</summary>
    public void SetScale(double scale)
    {
        WidgetSizer.SetScale(_sized, Config, Math.Clamp(scale, 0.5, 2));
        App.Config.Save();
    }

    /// <summary>Перенести в левый верхний угол основного монитора (если виджет потерялся).</summary>
    public void MoveToPrimary()
    {
        if (_hwnd == IntPtr.Zero) return;
        Native.RECT w = Monitors.Primary().Work;
        Native.SetWindowPos(_hwnd, Native.HWND_BOTTOM, w.Left + 60, w.Top + 60, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOACTIVATE);
        SavePosition();
    }

    private ContextMenu Menu()
    {
        var menu = new ContextMenu();
        var lockItem = DockWindow.Item("Закрепить на месте", () => { });
        lockItem.Click += (_, _) => SetLocked(!Config.Locked);
        // закрепить можно и в «Центре Капсулы» → «Виджеты» — подпись берём при открытии меню
        menu.Opened += (_, _) => lockItem.Header = Config.Locked ? "Разрешить перемещение" : "Закрепить на месте";
        menu.Items.Add(lockItem);
        menu.Items.Add(DockWindow.Item("Обычный размер", ResetSize));
        menu.Items.Add(DockWindow.Item("Добавить виджет…", App.ShowWidgetGallery));
        menu.Items.Add(new Separator());
        menu.Items.Add(DockWindow.Item("Убрать с рабочего стола", () => App.RemoveDesktopWidget(this)));
        return menu;
    }
}
