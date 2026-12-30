using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using CapsulDock.Services;
using Microsoft.Win32;

namespace CapsulDock.Glass;

internal enum GlassPlace { Dock, Widget }

/// <summary>Общее для всех стёкол: настройка, пауза на время полноэкранной программы, смена обоев.</summary>
internal static class GlassState
{
    private static readonly HashSet<GlassPane> Panes = new();
    private static readonly DispatcherTimer Watch = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(2) };
    private static int _tick;

    private static GlassConfig Cfg => App.Config.Glass;

    /// <summary>Идёт игра или видео на весь экран: стекло на это время — простой вид без шейдера.</summary>
    public static bool Paused { get; private set; }

    static GlassState()
    {
        Watch.Tick += (_, _) => Check();
        DesktopWallpaper.Changed += Update;
        GlassEffect.SupportChanged += () => Application.Current?.Dispatcher.BeginInvoke(Update);
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category == UserPreferenceCategory.Desktop) Application.Current?.Dispatcher.BeginInvoke(AskWallpaper);
        };
        SystemEvents.DisplaySettingsChanged += (_, _) => Application.Current?.Dispatcher.BeginInvoke(AskWallpaper);
    }

    public static bool Wanted(GlassPlace place) => Cfg.Enabled && (place == GlassPlace.Dock ? Cfg.Dock : Cfg.Widgets);

    public static void Add(GlassPane pane)
    {
        Panes.Add(pane);
        Sync();
    }

    public static void Remove(GlassPane pane)
    {
        Panes.Remove(pane);
        Sync();
    }

    /// <summary>Настройки стекла поменяли.</summary>
    public static void Apply()
    {
        Sync();
        Update();
    }

    /// <summary>Без стёкол на экране ни таймера, ни картинки обоев в памяти.</summary>
    private static void Sync()
    {
        bool on = Panes.Any(p => Wanted(p.Place));
        if (on == Watch.IsEnabled) return;
        if (on)
        {
            _tick = 0;
            Watch.Start();
            Check();
            return;
        }
        Watch.Stop();
        Paused = false;
        DesktopWallpaper.Forget();
    }

    private static void Update()
    {
        foreach (GlassPane p in Panes.ToList()) p.Update();
    }

    private static void AskWallpaper()
    {
        if (Watch.IsEnabled && !Paused && GlassEffect.Supported) DesktopWallpaper.Refresh();
    }

    private static void Check()
    {
        IntPtr front = Native.GetForegroundWindow();
        bool paused = !App.IsOwnWindow(front) && Monitors.All().Any(m => Native.IsFullscreenForeground(IntPtr.Zero, m.Bounds));
        if (paused != Paused)
        {
            Paused = paused;
            Update();
        }
        // показ слайдов меняет обои сам и не всегда сообщает об этом
        if (_tick++ % 15 == 0) AskWallpaper();
    }
}

/// <summary>
/// Стеклянная подложка карточки или полки дока. Рисует обои, которые лежат под ней, а шейдер их преломляет.
/// Док всегда стоит над обоями, виджеты лежат под окнами, поэтому за стеклом и правда обои.
/// </summary>
internal sealed class GlassPane : FrameworkElement
{
    private readonly Border _host;
    private readonly Func<double> _radius;
    private Window? _window;
    private Point _origin;
    private Brush? _hostBrush;

    public GlassPlace Place { get; }

    /// <param name="host">Рамка, на которой лежит стекло: её фон и край меняются вместе с ним.</param>
    public GlassPane(Border host, GlassPlace place, Func<double> radius)
    {
        _host = host;
        _radius = radius;
        Place = place;
        IsHitTestVisible = false;
        Loaded += (_, _) =>
        {
            _window = Window.GetWindow(this);
            if (_window != null) _window.LocationChanged += OnMoved;
            LayoutUpdated += OnMoved;
            GlassState.Add(this);
            Update();
        };
        Unloaded += (_, _) =>
        {
            if (_window != null) _window.LocationChanged -= OnMoved;
            LayoutUpdated -= OnMoved;
            _window = null;
            GlassState.Remove(this);
        };
    }

    private bool Shining => GlassState.Wanted(Place) && !GlassState.Paused && GlassEffect.Supported && View != null;

    private WallpaperView? View => _window != null && Monitors.OfWindow(new WindowInteropHelper(_window).Handle) is { } m
        ? DesktopWallpaper.For(m.Device) : null;

    /// <summary>Настройки, обои или размер поменялись: собрать вид заново.</summary>
    public void Update()
    {
        ResourceDictionary res = Application.Current.Resources;
        bool shining = Shining;
        if (shining)
        {
            GlassConfig cfg = App.Config.Glass;
            var effect = Effect as GlassEffect ?? new GlassEffect();
            effect.Tint = new Point4D(0.09, 0.09, 0.12, GlassRules.TintAlpha(cfg.Tint));
            effect.Frost = GlassRules.FrostRadius(cfg.Frost);
            effect.Glare = Math.Clamp(cfg.Glare, 0, 1);
            Effect = effect;
            Shape();
            _hostBrush = Grab;
        }
        else
        {
            Effect = null;
            _hostBrush = GlassState.Wanted(Place) ? Plain : (Brush)res["GlassBrush"];
        }
        _host.Background = _hostBrush;
        // край у стекла свой; рамка остаётся запасному виду и откреплённому доку (там она подсвечена)
        bool marked = ReferenceEquals(_host.BorderBrush, res["AccentBrush"]);
        if (!marked)
        {
            _host.BorderThickness = new Thickness(shining ? 0 : 1);
            _host.BorderBrush = !shining && GlassState.Wanted(Place) ? PlainRim : (Brush)res["GlassBorderBrush"];
        }
        InvalidateVisual();
    }

    /// <summary>Почти невидимый фон: за стекло можно взяться мышью.</summary>
    private static readonly Brush Grab = Freeze(new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)));

    /// <summary>Запасной вид без шейдера: полупрозрачная пластина, светлее сверху.</summary>
    private static readonly Brush Plain = Freeze(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromArgb(0xB8, 0x3A, 0x3A, 0x48), 0),
        new(Color.FromArgb(0xB0, 0x22, 0x22, 0x2C), 0.35),
        new(Color.FromArgb(0xB8, 0x18, 0x18, 0x20), 1),
    }, 90));

    private static readonly Brush PlainRim = Freeze(new LinearGradientBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x24, 0xFF, 0xFF, 0xFF), 90));

    private static Brush Freeze(Brush b)
    {
        b.Freeze();
        return b;
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo info)
    {
        base.OnRenderSizeChanged(info);
        Shape();
    }

    private void Shape()
    {
        if (Effect is not GlassEffect effect || ActualWidth <= 0 || ActualHeight <= 0) return;
        (double rim, double bend) = GlassRules.Lens(ActualWidth, ActualHeight, App.Config.Glass.Bend);
        effect.Size = new Point(ActualWidth, ActualHeight);
        effect.Radius = Math.Min(_radius(), Math.Min(ActualWidth, ActualHeight) / 2);
        effect.Rim = rim;
        effect.Bend = bend;
    }

    /// <summary>Окно или сам элемент сдвинулись — под стеклом другой кусок обоев.</summary>
    private void OnMoved(object? sender, EventArgs e)
    {
        if (Effect == null || !IsVisible || PresentationSource.FromVisual(this) == null) return;
        Point at = PointToScreen(new Point());
        if (Math.Abs(at.X - _origin.X) < 0.5 && Math.Abs(at.Y - _origin.Y) < 0.5) return;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (Effect == null || View is not { } view || PresentationSource.FromVisual(this) == null) return;
        _origin = PointToScreen(new Point());
        var area = new Rect(RenderSize);
        dc.DrawRectangle(new SolidColorBrush(view.Background), null, area);
        if (view.Image == null) return;
        double k = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var image = new ImageBrush(view.Image)
        {
            Stretch = Stretch.Fill,
            TileMode = view.Tiled ? TileMode.Tile : TileMode.None,
            ViewportUnits = BrushMappingMode.Absolute,
            Viewport = new Rect((view.Place.Left - _origin.X) / k, (view.Place.Top - _origin.Y) / k, view.Place.Width / k, view.Place.Height / k),
        };
        image.Freeze();
        dc.DrawRectangle(image, null, area);
    }
}
