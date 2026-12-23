using System;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using CapsulDock.Services;
using WikarIsland.Services;

namespace CapsulDock.Views;

/// <summary>
/// Карточка знаний («кто такой…») рядом с шариком. Висит минуту после конца разговора, потом закрывается сама;
/// раньше закрывают крестик и «хватит». Фокус не забирает.
/// </summary>
internal sealed class OrbCard : IDisposable
{
    private const double CardWidth = 420, Gap = 8;

    private readonly Func<(OrbPlace Place, MonitorInfo Monitor)> _orb;
    private readonly DispatcherTimer _idle = new() { Interval = TimeSpan.FromSeconds(60) };
    private Window? _window;
    private KnowledgeCardView? _view;

    public OrbCard(Func<(OrbPlace, MonitorInfo)> orb)
    {
        _orb = orb;
        KnowledgeCards.Shown += OnShown;
        KnowledgeCards.Updated += OnUpdated;
        KnowledgeCards.Closed += OnClosed;
        WikarIsland.App.Voice.Changed += OnVoice;
        _idle.Tick += (_, _) =>
        {
            _idle.Stop();
            KnowledgeCards.Close(); // разговор давно закончился
        };
    }

    public void Dispose()
    {
        KnowledgeCards.Close(); // пока подписаны: закроет и окно
        KnowledgeCards.Shown -= OnShown;
        KnowledgeCards.Updated -= OnUpdated;
        KnowledgeCards.Closed -= OnClosed;
        WikarIsland.App.Voice.Changed -= OnVoice;
        _idle.Stop();
    }

    private void OnShown(KnowledgeCard card)
    {
        CloseWindow();
        MonitorInfo monitor = _orb().Monitor;
        double scale = monitor.Scale;
        _view = new KnowledgeCardView(card) { Margin = new Thickness(28), Width = CardWidth };
        _view.MaxHeight = Math.Max(200, Math.Min(620, monitor.Work.Height / scale - 80));
        var w = new Window
        {
            Title = "Карточка Капсулы",
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            ShowActivated = false,
            Topmost = true,
            SizeToContent = SizeToContent.WidthAndHeight,
            FontFamily = (FontFamily)Application.Current.Resources["UiFont"],
            Foreground = (Brush)Application.Current.Resources["TextBrush"],
            Content = _view,
            Opacity = 0,
        };
        w.SourceInitialized += (_, _) =>
        {
            IntPtr h = new WindowInteropHelper(w).Handle;
            Native.MakeToolWindow(h);
            NativeMethods.AddExStyle(h, NativeMethods.WS_EX_NOACTIVATE);
        };
        w.SizeChanged += (_, _) => Position(w); // загрузилась картинка, раскрыли «Подробнее»
        _window = w;
        w.Show();
        Position(w);
        w.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, new Duration(TimeSpan.FromMilliseconds(250))));
        UpdateIdle();
    }

    /// <summary>Сбоку от шарика, с той стороны, где больше места.</summary>
    private void Position(Window w)
    {
        IntPtr h = new WindowInteropHelper(w).Handle;
        if (h == IntPtr.Zero || !Native.GetWindowRect(h, out Native.RECT r)) return;
        (OrbPlace orb, MonitorInfo m) = _orb();
        double gap = Gap * m.Scale;
        double x = orb.CenterX > (m.Work.Left + m.Work.Right) / 2.0 ? orb.X - gap - r.Width : orb.X + orb.Size + gap;
        double y = orb.CenterY - r.Height / 2.0;
        x = Math.Clamp(x, m.Work.Left, Math.Max(m.Work.Left, m.Work.Right - r.Width));
        y = Math.Clamp(y, m.Work.Top, Math.Max(m.Work.Top, m.Work.Bottom - r.Height));
        Native.SetWindowPos(h, IntPtr.Zero, (int)x, (int)y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
    }

    private void OnUpdated(KnowledgeCard card) => _view?.Refresh();

    private void OnClosed() => CloseWindow();

    private void CloseWindow()
    {
        _idle.Stop();
        _window?.Close();
        _window = null;
        _view = null;
    }

    private void OnVoice() => Application.Current?.Dispatcher.BeginInvoke(new Action(UpdateIdle));

    private void UpdateIdle()
    {
        bool idle = _window != null && WikarIsland.App.Voice.State is VoiceState.Waiting or VoiceState.Off;
        if (_window == null || !idle) _idle.Stop();
        else if (!_idle.IsEnabled) _idle.Start();
    }
}
