using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using CapsulDock.Services;
using WikarIsland.Controls;
using WikarIsland.Services;

namespace CapsulDock.Controls;

/// <summary>
/// Неоновая палитра киберпанк-оформления. Всё, что светится (кисти, точки градиентов, свечения), регистрируется
/// здесь — смена режима плавно перекрашивает весь Капс-экран одной анимацией цвета.
/// </summary>
public sealed class CyberPalette
{
    private static readonly Duration Fade = new(TimeSpan.FromMilliseconds(600));
    private readonly List<(Animatable Target, DependencyProperty Prop, byte Alpha, bool Second)> _targets = new();
    private HudLook _look = CapsHudLook.For(CapsHudMode.Idle);

    public HudLook Look => _look;

    public Color Pick(byte alpha, bool second = false)
    {
        HudRgb c = second ? _look.Accent2 : _look.Accent;
        return Color.FromArgb(alpha, c.R, c.G, c.B);
    }

    public SolidColorBrush Brush(byte alpha, bool second = false)
    {
        var b = new SolidColorBrush();
        Register(b, SolidColorBrush.ColorProperty, alpha, second);
        return b;
    }

    public GradientStop Stop(byte alpha, double offset, bool second = false)
    {
        var s = new GradientStop { Offset = offset };
        Register(s, GradientStop.ColorProperty, alpha, second);
        return s;
    }

    /// <summary>Неоновое свечение вокруг элемента (можно ставить на несколько элементов сразу).</summary>
    public DropShadowEffect Glow(double blur, double opacity, bool second = false)
    {
        var e = new DropShadowEffect { BlurRadius = blur, ShadowDepth = 0, Opacity = opacity };
        Register(e, DropShadowEffect.ColorProperty, 255, second);
        return e;
    }

    /// <summary>Горизонтальная полоска-блик: прозрачный → неон → прозрачный.</summary>
    public LinearGradientBrush Streak(byte alpha) => new(new GradientStopCollection
    {
        new GradientStop(Colors.Transparent, 0),
        Stop(alpha, 0.5),
        new GradientStop(Colors.Transparent, 1),
    }, 0);

    private void Register(Animatable target, DependencyProperty prop, byte alpha, bool second)
    {
        _targets.Add((target, prop, alpha, second));
        target.SetValue(prop, Pick(alpha, second));
    }

    public void Apply(HudLook look, bool animate)
    {
        _look = look;
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        foreach (var (t, p, a, s) in _targets)
        {
            Color to = Pick(a, s);
            if (animate) t.BeginAnimation(p, new ColorAnimation(to, Fade) { EasingFunction = ease });
            else
            {
                t.BeginAnimation(p, null);
                t.SetValue(p, to);
            }
        }
    }
}

/// <summary>
/// Киберпанк-оформление Капс-экрана: неоновый фон с перспективной сеткой и силуэтом города, видео-ядро
/// (idle / listen / speak.mp4 без звука) с вращающимися HUD-кольцами и платформой, логотип с волнами,
/// статус в шестигранной рамке с эквалайзерами. Цвет и скорость — по фазе ядра: ожидание — синий неон,
/// слушаю — бело-голубой, говорю — красный. Нет видео (файлов нет или Windows не может их играть) —
/// по центру остаётся прежнее нарисованное ядро Капсуля.
/// <see cref="Paused"/> останавливает всё: видео, кольца, кадры фона.
/// </summary>
public sealed class CyberHud : IDisposable
{
    private static readonly Duration VideoFade = new(TimeSpan.FromMilliseconds(450));
    private static readonly FontFamily HudFont = new("Bahnschrift, Segoe UI");

    private readonly CyberPalette _pal;
    private readonly FrameworkElement _fallbackCore;
    private readonly Grid _fallbackHost = new() { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    private readonly Dictionary<string, MediaElement> _videos = new();
    private readonly Grid _videoHost = new() { IsHitTestVisible = false };
    private MediaElement? _active;
    private readonly Dictionary<MediaElement, double> _loopStarts = new();
    private bool _useFallback;

    private readonly Canvas _coreBox = new() { IsHitTestVisible = false, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
    private readonly Ellipse _halo = new();
    private readonly ScaleTransform _haloScale = new(1, 1);
    private readonly Grid _platform = new();
    private readonly List<(Shape Shape, double Frac, double Thickness, (double Start, double Sweep)[]? Arcs)> _rings = new();
    private readonly List<(RotateTransform Rotate, double Seconds, bool Reverse)> _spins = new();

    private readonly CyberFloor _floor;
    private readonly StackPanel _logo;
    private readonly TextBlock _logoText, _logoSub, _clock;
    private readonly Path _waveL, _waveR;
    private readonly StackPanel _statusRow;
    private readonly TextBlock _label;
    private readonly Ellipse _mic = new() { Width = 32, Height = 32, StrokeThickness = 1.5 };
    private readonly DropShadowEffect _micGlow;
    private readonly List<(Rectangle Bar, ScaleTransform Scale, double Base)> _bars = new();
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly Random _rnd = new();

    // оригинальный дизайн: неоновый фон-картинка в трёх цветах, видео ядра стоит на нарисованной стойке
    private readonly bool _plateMode;
    private readonly Dictionary<string, Image> _plates = new();
    private readonly Canvas _plateCanvas = new() { IsHitTestVisible = false };
    private readonly Grid _videoFade = new() { IsHitTestVisible = false };
    private readonly Grid _labelBox = new() { IsHitTestVisible = false };
    private readonly Viewbox _barsBoxL = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private readonly Viewbox _barsBoxR = new() { Stretch = Stretch.Uniform, IsHitTestVisible = false };
    private StackPanel _barsL = null!, _barsR = null!;

    private CapsHudMode _mode = CapsHudMode.Idle;
    private bool _paused, _frames, _disposed;
    private TimeSpan _lastFrame;
    private double _wavePhase;

    /// <summary>Под ядром и Матрицей: фон, город, сетка, сканлайны.</summary>
    public Grid Back { get; } = new() { IsHitTestVisible = false };
    /// <summary>Поверх Матрицы: ядро, логотип, статус.</summary>
    public Grid Front { get; } = new() { IsHitTestVisible = false };

    /// <summary>Размер сферы ядра (DIP) и центр по вертикали — по ним окно ставит область клика «прервать».</summary>
    public double CoreSize { get; private set; }
    public double CoreCenterY { get; private set; }

    public CyberHud(CyberPalette palette, FrameworkElement fallbackCore)
    {
        _pal = palette;
        _fallbackCore = fallbackCore;

        // ---------- фон ----------
        var baseFill = new LinearGradientBrush(Color.FromRgb(2, 10, 24), Color.FromRgb(0, 0, 0), 90);
        baseFill.GradientStops.Insert(1, new GradientStop(Color.FromRgb(1, 5, 13), 0.6));
        baseFill.Freeze();
        Back.Children.Add(new Rectangle { Fill = baseFill });
        Back.Children.Add(new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                Center = new Point(0.5, 0.45), GradientOrigin = new Point(0.5, 0.45), RadiusX = 0.55, RadiusY = 0.5,
                GradientStops = { _pal.Stop(0x55, 0, true), _pal.Stop(0x00, 0.75, true) },
            },
        });
        Back.Children.Add(new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                Center = new Point(0.12, 1), GradientOrigin = new Point(0.12, 1), RadiusX = 0.45, RadiusY = 0.4,
                GradientStops = { _pal.Stop(0x26, 0), _pal.Stop(0x00, 1) },
            },
        });
        Back.Children.Add(new Rectangle
        {
            Fill = new RadialGradientBrush
            {
                Center = new Point(0.88, 1), GradientOrigin = new Point(0.88, 1), RadiusX = 0.45, RadiusY = 0.4,
                GradientStops = { _pal.Stop(0x20, 0, true), _pal.Stop(0x00, 1, true) },
            },
        });
        Back.Children.Add(new CyberCity(_pal.Brush(0xB0)) { CacheMode = new BitmapCache() });
        _floor = new CyberFloor(new Pen(_pal.Brush(0x40), 1))
        {
            OpacityMask = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colors.Transparent, 0.6),
                new GradientStop(Color.FromArgb(0xC0, 0, 0, 0), 0.72),
                new GradientStop(Colors.Black, 0.88),
                new GradientStop(Color.FromArgb(0x40, 0, 0, 0), 1),
            }, 90),
        };
        Back.Children.Add(_floor);
        Back.Children.Add(new Rectangle { Fill = Scanlines(), CacheMode = new BitmapCache() });
        var vignette = new RadialGradientBrush
        {
            GradientStops = { new GradientStop(Colors.Transparent, 0.55), new GradientStop(Color.FromArgb(0xC0, 0, 0, 0), 1) },
            RadiusX = 0.75, RadiusY = 0.75,
        };
        vignette.Freeze();
        Back.Children.Add(new Rectangle { Fill = vignette });

        // ---------- ядро ----------
        _halo.Fill = new RadialGradientBrush { GradientStops = { _pal.Stop(0x66, 0), _pal.Stop(0x22, 0.45, true), _pal.Stop(0x00, 1) } };
        _halo.RenderTransformOrigin = new Point(0.5, 0.5);
        _halo.RenderTransform = _haloScale;
        _coreBox.Children.Add(_halo);

        // маска гасит края кадра — прямоугольника видео не видно, тёмный фон ролика уходит в фон экрана
        _videoHost.OpacityMask = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Colors.Black, 0.7),
                new GradientStop(Color.FromArgb(0x80, 0, 0, 0), 0.8),
                new GradientStop(Colors.Transparent, 0.9),
            },
        };
        _coreBox.Children.Add(_videoHost);
        _coreBox.Children.Add(_fallbackHost);
        LoadVideos();

        AddRing(1.20, 7, _pal.Brush(0x70), dash: new DoubleCollection { 0.18, 1.6 }, arcs: null, seconds: 60, reverse: false, glow: null);
        AddRing(1.16, 1, _pal.Brush(0x30), dash: null, arcs: null, seconds: 0, reverse: false, glow: null);
        AddRing(1.08, 3, _pal.Brush(0xFF), dash: null, arcs: new[] { (0.0, 14.0), (126.0, 8.0), (216.0, 32.0) }, seconds: 24, reverse: false, glow: _pal.Glow(10, 0.9));
        AddRing(0.98, 1.5, _pal.Brush(0x70), dash: new DoubleCollection { 4, 6 }, arcs: null, seconds: 40, reverse: true, glow: null);
        AddRing(1.34, 2, _pal.Brush(0xFF, true), dash: null, arcs: new[] { (80.0, 22.0), (260.0, 22.0) }, seconds: 16, reverse: true, glow: _pal.Glow(12, 0.9, true));

        var plate = new Ellipse
        {
            Stroke = _pal.Brush(0xC0),
            StrokeThickness = 2,
            Fill = new RadialGradientBrush { GradientStops = { _pal.Stop(0x66, 0), _pal.Stop(0x00, 1) } },
            Effect = _pal.Glow(24, 0.9),
        };
        var plateInner = new Ellipse
        {
            Stroke = _pal.Brush(0x90),
            StrokeThickness = 1,
            StrokeDashArray = new DoubleCollection { 3, 4 },
            Margin = new Thickness(0),
        };
        _platform.Children.Add(plate);
        _platform.Children.Add(plateInner);
        _coreBox.Children.Add(_platform);
        Front.Children.Add(_coreBox);

        // ---------- логотип ----------
        _logoText = new TextBlock
        {
            Text = CapsHudLook.Spaced("CAPSULE"),
            FontFamily = HudFont,
            FontWeight = FontWeights.Bold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new LinearGradientBrush(new GradientStopCollection
            {
                new GradientStop(Colors.White, 0),
                new GradientStop(Colors.White, 0.35),
                _pal.Stop(0xFF, 0.68),
                _pal.Stop(0xFF, 1, true),
            }, 90),
            Effect = _pal.Glow(22, 0.85),
        };
        _logoSub = new TextBlock
        {
            Text = CapsHudLook.Spaced("DIGITAL CORE").Replace("\u2009", "\u2009\u2009"),
            FontFamily = HudFont,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = _pal.Brush(0xFF),
            Effect = _pal.Glow(8, 0.8),
            Margin = new Thickness(0, 2, 0, 0),
        };
        _waveL = WavePath();
        _waveR = WavePath();
        _waveR.RenderTransformOrigin = new Point(0.5, 0.5);
        _waveR.RenderTransform = new ScaleTransform(-1, 1);
        var title = new StackPanel { Children = { _logoText, _logoSub } };
        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        titleRow.Children.Add(_waveL);
        titleRow.Children.Add(title);
        titleRow.Children.Add(_waveR);
        _clock = new TextBlock
        {
            FontFamily = HudFont,
            FontSize = 13,
            HorizontalAlignment = HorizontalAlignment.Center,
            Foreground = new SolidColorBrush(Color.FromArgb(0xB0, 0x9F, 0xC4, 0xDE)),
            Margin = new Thickness(0, 6, 0, 0),
        };
        _logo = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top, Children = { titleRow, _clock } };
        Front.Children.Add(_logo);

        // ---------- статус ----------
        _micGlow = _pal.Glow(10, 0.9);
        _mic.Stroke = _pal.Brush(0xFF);
        _mic.Effect = _micGlow;
        var micIcon = new Path
        {
            Data = Geometry.Parse("M12,2 A3,3 0 0 1 15,5 V11 A3,3 0 0 1 9,11 V5 A3,3 0 0 1 12,2 Z M5,11 A7,7 0 0 0 19,11 M12,18 V22"),
            Stroke = _pal.Brush(0xFF),
            StrokeThickness = 1.8,
            StrokeStartLineCap = PenLineCap.Round,
            StrokeEndLineCap = PenLineCap.Round,
            Stretch = Stretch.Uniform,
            Width = 13,
            Height = 15,
        };
        var micBox = new Grid { Width = 32, Height = 32, VerticalAlignment = VerticalAlignment.Center, Children = { _mic, micIcon } };
        _label = new TextBlock
        {
            FontFamily = HudFont,
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            Foreground = _pal.Brush(0xFF),
            Effect = _pal.Glow(12, 0.9),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
        };
        var pillContent = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(34, 10, 34, 10),
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { micBox, _label },
        };
        var hex = new Path { Stroke = _pal.Brush(0xFF), StrokeThickness = 1.5, Fill = _pal.Streak(0x30), Effect = _pal.Glow(10, 0.6) };
        var pill = new Grid { MinWidth = 320, Children = { hex, pillContent } };
        pill.SizeChanged += (_, e) => hex.Data = HexGeometry(e.NewSize.Width, e.NewSize.Height);
        _statusRow = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Top };
        _barsL = Bars();
        _barsR = Bars();
        _statusRow.Children.Add(_barsL);
        _statusRow.Children.Add(new Border { Width = 18 });
        _statusRow.Children.Add(pill);
        _statusRow.Children.Add(new Border { Width = 18 });
        _statusRow.Children.Add(_barsR);
        Front.Children.Add(_statusRow);

        _clockTimer.Tick += (_, _) => UpdateClock();
        UpdateClock();
        _clockTimer.Start();

        _plateMode = TryBuildPlate();

        SetMode(CapsHudMode.Idle, animate: false);
        StartMotion();
    }

    /// <summary>
    /// Оригинальный дизайн: вместо нарисованного кодом фона — картинка (неоновый город, мокрая улица, стойка),
    /// видео ядра ровно на стойке, подпись — в рамке статуса с картинки, эквалайзеры — по бокам от неё.
    /// Нет картинок — остаётся оформление, нарисованное кодом.
    /// </summary>
    private bool TryBuildPlate()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, System.IO.Path.Combine(CapsHudLook.VideoFolder));
        var loaded = new Dictionary<string, Image>();
        try
        {
            foreach (string name in CapsHudLook.PlateFiles)
            {
                string path = System.IO.Path.Combine(folder, name);
                if (!System.IO.File.Exists(path))
                {
                    Log.Write("Капс-экран: нет фона " + path + " — оформление рисуется кодом");
                    return false;
                }
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(path, UriKind.Absolute);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.EndInit();
                bmp.Freeze();
                loaded[name] = new Image
                {
                    Source = bmp,
                    Stretch = Stretch.UniformToFill,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Opacity = 0,
                    IsHitTestVisible = false,
                };
            }
        }
        catch (Exception ex)
        {
            Log.Write("Капс-экран: фон не загрузился: " + ex.Message);
            return false;
        }

        // нарисованное кодом не нужно: фон, город, кольца и логотип уже на картинке
        Back.Children.Clear();
        Front.Children.Clear();
        _spins.Clear();
        foreach (string name in CapsHudLook.PlateFiles)
        {
            _plates[name] = loaded[name];
            Back.Children.Add(loaded[name]);
        }
        Back.Children.Add(new Rectangle { Fill = Scanlines(), CacheMode = new BitmapCache(), Opacity = 0.6 });

        // видео: края гаснут по кругу и сверху — за ними та же сцена с картинки, стык не виден
        _coreBox.Children.Remove(_videoHost);
        _coreBox.Children.Remove(_fallbackHost);
        _videoHost.Width = double.NaN;
        _videoHost.Height = double.NaN;
        _videoHost.OpacityMask = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Colors.Black, 0),
                new GradientStop(Colors.Black, 0.68),
                new GradientStop(Color.FromArgb(0x80, 0, 0, 0), 0.8),
                new GradientStop(Colors.Transparent, 0.93),
            },
        };
        _videoFade.OpacityMask = new LinearGradientBrush(new GradientStopCollection
        {
            new GradientStop(Colors.Transparent, 0),
            new GradientStop(Colors.Transparent, 0.1),
            new GradientStop(Colors.Black, 0.22),
            new GradientStop(Colors.Black, 1),
        }, 90);
        _videoFade.Children.Add(_videoHost);

        if (_label.Parent is Panel lp) lp.Children.Remove(_label);
        _label.Margin = new Thickness(0);
        _label.HorizontalAlignment = HorizontalAlignment.Center;
        _labelBox.Children.Add(_label);
        _statusRow.Children.Remove(_barsL);
        _statusRow.Children.Remove(_barsR);
        _barsBoxL.Child = _barsL;
        _barsBoxR.Child = _barsR;

        _plateCanvas.Children.Add(_videoFade);
        _plateCanvas.Children.Add(_fallbackHost);
        _plateCanvas.Children.Add(_barsBoxL);
        _plateCanvas.Children.Add(_barsBoxR);
        _plateCanvas.Children.Add(_labelBox);
        Front.Children.Add(_plateCanvas);
        return true;
    }

    /// <summary>Раскладка поверх картинки: всё в её точках, пересчитанных на экран.</summary>
    private void LayoutPlate(double w, double h)
    {
        var (k, ox, oy) = CapsHudLook.PlateFit(w, h);
        double X(double x) => ox + x * k;
        double Y(double y) => oy + y * k;
        _plateCanvas.Width = w;
        _plateCanvas.Height = h;

        CoreSize = CapsHudLook.PlateCoreSize * 0.85 * k;
        CoreCenterY = Y(CapsHudLook.PlateCoreY);
        double v = CapsHudLook.PlateCoreSize * k;
        Place(_videoFade, v, v, X(CapsHudLook.PlateCoreX), CoreCenterY);
        double f = v * 0.78;
        Place(_fallbackHost, f, f, X(CapsHudLook.PlateCoreX), CoreCenterY);
        _fallbackCore.Width = _fallbackCore.Height = f;

        _label.FontSize = Math.Max(11, 19 * k);
        Place(_labelBox, 300 * k, 46 * k, X(CapsHudLook.PlateStatusX), Y(CapsHudLook.PlateStatusY));
        Place(_barsBoxL, 112 * k, 56 * k, X(CapsHudLook.PlateBarsLeftX), Y(CapsHudLook.PlateStatusY));
        Place(_barsBoxR, 112 * k, 56 * k, X(CapsHudLook.PlateBarsRightX), Y(CapsHudLook.PlateStatusY));
    }

    /// <summary>Фон плавно перетекает в картинку нужного цвета.</summary>
    private void ShowPlate(CapsHudMode mode, bool animate)
    {
        string want = CapsHudLook.PlateFile(mode);
        foreach (var (name, img) in _plates)
        {
            double to = name == want ? 1 : 0;
            if (animate) img.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(to, new Duration(TimeSpan.FromMilliseconds(600))));
            else
            {
                img.BeginAnimation(UIElement.OpacityProperty, null);
                img.Opacity = to;
            }
        }
    }

    // ---------- режим ----------

    public static CapsHudMode Map(NeuralCoreState s) => s switch
    {
        NeuralCoreState.Listening => CapsHudMode.Listening,
        NeuralCoreState.Thinking => CapsHudMode.Thinking,
        NeuralCoreState.Speaking => CapsHudMode.Speaking,
        NeuralCoreState.Error => CapsHudMode.Error,
        _ => CapsHudMode.Idle,
    };

    public void SetMode(CapsHudMode mode) => SetMode(mode, animate: true);

    private void SetMode(CapsHudMode mode, bool animate)
    {
        bool changed = mode != _mode || !animate;
        _mode = mode;
        HudLook look = CapsHudLook.For(mode);
        if (!changed) return;
        _pal.Apply(look, animate);

        // подпись — с коротким «морганием»
        string text = CapsHudLook.Spaced(look.Label);
        if (!animate) _label.Text = text;
        else
        {
            var hide = new DoubleAnimation(0, new Duration(TimeSpan.FromMilliseconds(160)));
            hide.Completed += (_, _) =>
            {
                _label.Text = text;
                _label.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, new Duration(TimeSpan.FromMilliseconds(200))));
            };
            _label.BeginAnimation(UIElement.OpacityProperty, hide);
        }

        SwitchVideo(look.Video, animate);
        if (_plateMode) ShowPlate(mode, animate);
        if (!_paused) StartMotion();
    }

    // ---------- видео ----------

    private void LoadVideos()
    {
        string folder = System.IO.Path.Combine(AppContext.BaseDirectory, System.IO.Path.Combine(CapsHudLook.VideoFolder));
        foreach (string name in new[] { CapsHudLook.VideoIdle, CapsHudLook.VideoListen, CapsHudLook.VideoSpeak })
        {
            string path = System.IO.Path.Combine(folder, name);
            if (!System.IO.File.Exists(path))
            {
                Log.Write("Капс-экран: нет видео ядра " + path + " — показываю нарисованное ядро");
                UseFallback();
                return;
            }
            var me = new MediaElement
            {
                LoadedBehavior = MediaState.Manual,
                UnloadedBehavior = MediaState.Manual,
                // звук роликов не используется никогда (и дорожки в файлах нет)
                IsMuted = true,
                Volume = 0,
                Stretch = Stretch.UniformToFill,
                Opacity = 0,
                IsHitTestVisible = false,
                Source = new Uri(path, UriKind.Absolute),
            };
            double loopStart = CapsHudLook.LoopStart(name);
            _loopStarts[me] = loopStart;
            // запасной путь: обычно петля замыкается раньше, в WrapLoop
            me.MediaEnded += (_, _) =>
            {
                me.Position = TimeSpan.FromSeconds(loopStart);
                if (ReferenceEquals(me, _active) && !_paused) me.Play();
            };
            me.MediaFailed += (_, e) =>
            {
                Log.Write("Капс-экран: видео ядра не играет (" + name + "): " + e.ErrorException?.Message);
                UseFallback();
            };
            // открыть ролик, как только элемент на экране: активный играет, остальные стоят на первом кадре
            me.Loaded += (_, _) =>
            {
                if (ReferenceEquals(me, _active) && !_paused) me.Play();
                else me.Pause();
            };
            _videos[name] = me;
            _videoHost.Children.Add(me);
        }
    }

    private void UseFallback()
    {
        if (_useFallback) return;
        _useFallback = true;
        foreach (MediaElement me in _videos.Values)
        {
            me.Stop();
            me.Close();
        }
        _videos.Clear();
        _active = null;
        _videoHost.Children.Clear();
        _videoHost.Visibility = Visibility.Collapsed;
        if (_fallbackCore.Parent is Panel p) p.Children.Remove(_fallbackCore);
        _fallbackHost.Children.Add(_fallbackCore);
        _fallbackHost.Visibility = Visibility.Visible;
    }

    private void SwitchVideo(string name, bool animate)
    {
        if (_useFallback || !_videos.TryGetValue(name, out MediaElement? next)) return;
        if (ReferenceEquals(next, _active)) return;
        MediaElement? old = _active;
        _active = next;
        if (next.IsLoaded)
        {
            next.Position = TimeSpan.Zero;
            if (!_paused) next.Play();
        }
        if (animate) next.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(1, VideoFade));
        else
        {
            next.BeginAnimation(UIElement.OpacityProperty, null);
            next.Opacity = 1;
        }
        if (old == null) return;
        var hide = new DoubleAnimation(0, animate ? VideoFade : new Duration(TimeSpan.Zero));
        hide.Completed += (_, _) => { if (!ReferenceEquals(old, _active) && old.IsLoaded) old.Pause(); };
        old.BeginAnimation(UIElement.OpacityProperty, hide);
    }

    // ---------- раскладка ----------

    /// <summary>Сфера — 46% меньшей стороны, центр на 45% высоты; логотип сверху, статус под платформой.</summary>
    public void Layout(double w, double h)
    {
        if (w <= 0 || h <= 0) return;
        if (_plateMode)
        {
            LayoutPlate(w, h);
            return;
        }
        double s = Math.Min(w, h) * 0.46;
        CoreSize = s;
        CoreCenterY = h * 0.45;
        double box = s * 1.45;
        double c = box / 2;
        _coreBox.Width = _coreBox.Height = box;
        _coreBox.Margin = new Thickness(w / 2 - c, CoreCenterY - c, 0, 0);

        Place(_halo, s * 1.05, s * 1.05, c, c);
        // ролики квадратные, сфера в них ровно по центру и занимает ~82% кадра — по центру колец, внутри пунктирного
        Place(_videoHost, s * 1.12, s * 1.12, c, c);
        Place(_fallbackHost, s, s, c, c);
        _fallbackCore.Width = _fallbackCore.Height = s;
        foreach (var (shape, frac, th, arcs) in _rings)
        {
            double d = s * frac;
            Place(shape, d, d, c, c);
            if (shape is Path path && arcs != null) path.Data = ArcsGeometry(d, th, arcs);
        }
        Place(_platform, s * 0.9, s * 0.16, c, c + s * 0.47);
        if (_platform.Children.Count > 1 && _platform.Children[1] is Ellipse inner)
            inner.Margin = new Thickness(s * 0.15, s * 0.035, s * 0.15, s * 0.035);

        double logoSize = Math.Clamp(h * 0.05, 30, 64);
        _logoText.FontSize = logoSize;
        _logoSub.FontSize = Math.Max(11, logoSize * 0.26);
        _logo.Margin = new Thickness(0, h * 0.025, 0, 0);
        _statusRow.Margin = new Thickness(0, CoreCenterY + s * 0.6, 0, 0);
    }

    private static void Place(FrameworkElement el, double width, double height, double cx, double cy)
    {
        el.Width = width;
        el.Height = height;
        Canvas.SetLeft(el, cx - width / 2);
        Canvas.SetTop(el, cy - height / 2);
    }

    // ---------- кольца ----------

    private void AddRing(double frac, double thickness, Brush stroke, DoubleCollection? dash, (double, double)[]? arcs, double seconds, bool reverse, Effect? glow)
    {
        Shape shape = arcs == null
            ? new Ellipse { StrokeDashArray = dash }
            : new Path { StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
        shape.Stroke = stroke;
        shape.StrokeThickness = thickness;
        shape.Effect = glow;
        shape.RenderTransformOrigin = new Point(0.5, 0.5);
        if (glow != null) shape.CacheMode = new BitmapCache(); // вращается готовая картинка — свечение не пересчитывается
        if (seconds > 0)
        {
            var rotate = new RotateTransform();
            shape.RenderTransform = rotate;
            _spins.Add((rotate, seconds, reverse));
        }
        _rings.Add((shape, frac, thickness, arcs));
        _coreBox.Children.Add(shape);
    }

    /// <summary>Дуги на окружности (углы в градусах, 0 — сверху, по часовой) в квадрате size×size.</summary>
    private static Geometry ArcsGeometry(double size, double thickness, (double Start, double Sweep)[] arcs)
    {
        double r = Math.Max(1, size / 2 - thickness);
        var c = new Point(size / 2, size / 2);
        Point At(double deg)
        {
            double a = (deg - 90) * Math.PI / 180;
            return new Point(c.X + r * Math.Cos(a), c.Y + r * Math.Sin(a));
        }
        var g = new PathGeometry();
        foreach (var (start, sweep) in arcs)
        {
            var f = new PathFigure { StartPoint = At(start), IsClosed = false, IsFilled = false };
            f.Segments.Add(new ArcSegment(At(start + sweep), new Size(r, r), 0, sweep > 180, SweepDirection.Clockwise, true));
            g.Figures.Add(f);
        }
        g.Freeze();
        return g;
    }

    // ---------- движение ----------

    private void StartMotion()
    {
        double speed = CapsHudLook.For(_mode).Speed;
        foreach (var (rot, seconds, reverse) in _spins)
        {
            double from = rot.Angle % 360;
            rot.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(from, from + (reverse ? -360 : 360),
                new Duration(TimeSpan.FromSeconds(seconds / speed))) { RepeatBehavior = RepeatBehavior.Forever });
        }
        var breathe = new DoubleAnimation(1, 1.08, new Duration(TimeSpan.FromSeconds(3 / speed)))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
        };
        _haloScale.BeginAnimation(ScaleTransform.ScaleXProperty, breathe);
        _haloScale.BeginAnimation(ScaleTransform.ScaleYProperty, breathe);

        double barTime = _mode == CapsHudMode.Idle ? 2.2 : 1.0 / speed * 1.4;
        foreach (var (bar, scale, b) in _bars)
        {
            bar.Opacity = _mode == CapsHudMode.Idle ? 0.55 : 1;
            scale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(0.2 + _rnd.NextDouble() * 0.2, 1,
                new Duration(TimeSpan.FromSeconds(barTime * (0.6 + _rnd.NextDouble() * 0.6)))) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        }

        if (_mode == CapsHudMode.Listening)
            _micGlow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, new DoubleAnimation(8, 26, new Duration(TimeSpan.FromSeconds(0.45))) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever });
        else _micGlow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);

        if (!_frames)
        {
            _frames = true;
            CompositionTarget.Rendering += OnRendering;
        }
    }

    private void StopMotion()
    {
        foreach (var (rot, _, _) in _spins)
        {
            double a = rot.Angle;
            rot.BeginAnimation(RotateTransform.AngleProperty, null);
            rot.Angle = a;
        }
        _haloScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
        _haloScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        foreach (var (_, scale, _) in _bars) scale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
        _micGlow.BeginAnimation(DropShadowEffect.BlurRadiusProperty, null);
        if (_frames)
        {
            _frames = false;
            CompositionTarget.Rendering -= OnRendering;
        }
    }

    /// <summary>~30 кадров в секунду: бегущая сетка пола и волны у логотипа (громче, когда Капсулка говорит).</summary>
    private void OnRendering(object? sender, EventArgs e)
    {
        if (_paused || _disposed) return;
        WrapLoop();
        TimeSpan now = e is RenderingEventArgs r ? r.RenderingTime : TimeSpan.FromMilliseconds(Environment.TickCount64);
        double dt = (now - _lastFrame).TotalSeconds;
        if (dt < 0.033) return;
        if (dt > 0.2) dt = 0.033;
        _lastFrame = now;
        if (_plateMode) return; // сетка и волны нарисованы на картинке фона
        double speed = CapsHudLook.For(_mode).Speed;
        _floor.Phase = (_floor.Phase + dt * 0.5 * speed) % 1.0;
        _floor.InvalidateVisual();

        _wavePhase += dt * 2.4 * speed;
        double amp = _mode switch
        {
            CapsHudMode.Speaking => 8 + AssistantAudioMeter.Level * 16,
            CapsHudMode.Listening or CapsHudMode.Thinking => 10,
            _ => 5,
        };
        Geometry wave = WaveGeometry(_wavePhase, amp);
        _waveL.Data = wave;
        _waveR.Data = wave;
    }

    /// <summary>
    /// Петля без провала: у конца ролика перескакиваем к точке, куда склеен его хвост, не дожидаясь конца файла
    /// (на конце плеер на мгновение показывает пустой кадр — ядро «исчезало»).
    /// </summary>
    private void WrapLoop()
    {
        MediaElement? me = _active;
        if (me == null || !me.NaturalDuration.HasTimeSpan) return;
        double end = me.NaturalDuration.TimeSpan.TotalSeconds - CapsHudLook.LoopLead;
        if (me.Position.TotalSeconds >= end && _loopStarts.TryGetValue(me, out double start))
            me.Position = TimeSpan.FromSeconds(start);
    }

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value || _disposed) return;
            _paused = value;
            if (value)
            {
                StopMotion();
                _active?.Pause();
                _clockTimer.Stop();
            }
            else
            {
                if (_active?.IsLoaded == true) _active.Play();
                StartMotion();
                UpdateClock();
                _clockTimer.Start();
            }
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        StopMotion();
        _disposed = true;
        _clockTimer.Stop();
        foreach (MediaElement me in _videos.Values)
        {
            me.Stop();
            me.Close();
        }
        _videos.Clear();
        _active = null;
    }

    // ---------- части ----------

    private void UpdateClock()
    {
        DateTime d = DateTime.Now;
        var ru = new System.Globalization.CultureInfo("ru-RU");
        _clock.Text = CapsHudLook.Spaced(d.ToString("HH:mm:ss", ru) + "  ·  " + d.ToString("dddd, d MMMM", ru).ToUpper(ru));
    }

    private StackPanel Bars()
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Height = 44 };
        const int n = 16;
        for (int i = 0; i < n; i++)
        {
            double env = 0.25 + Math.Sin(i / (double)(n - 1) * Math.PI) * 0.75;
            var scale = new ScaleTransform(1, 0.5);
            var bar = new Rectangle
            {
                Width = 3,
                Height = 42 * env,
                RadiusX = 1.5,
                RadiusY = 1.5,
                Margin = new Thickness(1.5, 0, 1.5, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Fill = _barBrush ??= _pal.Brush(0xFF),
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = scale,
            };
            _bars.Add((bar, scale, env));
            panel.Children.Add(bar);
        }
        panel.Effect = _barGlow ??= _pal.Glow(8, 0.8);
        return panel;
    }

    private SolidColorBrush? _barBrush;
    private DropShadowEffect? _barGlow;

    private Path WavePath() => new()
    {
        Width = 150,
        Height = 40,
        Margin = new Thickness(18, 0, 18, 0),
        VerticalAlignment = VerticalAlignment.Center,
        Stroke = _pal.Brush(0xFF),
        StrokeThickness = 2,
        Effect = _pal.Glow(8, 0.9),
        Data = WaveGeometry(0, 5),
    };

    private static Geometry WaveGeometry(double t, double amp)
    {
        var g = new StreamGeometry();
        using (StreamGeometryContext ctx = g.Open())
        {
            const double w = 150, mid = 20;
            ctx.BeginFigure(new Point(0, mid), false, false);
            for (double x = 3; x <= w; x += 3)
            {
                double env = Math.Sin(x / w * Math.PI);
                double y = mid + Math.Sin(x * 0.33 + t * 3) * amp * env * (0.6 + 0.4 * Math.Sin(x * 0.11 + t));
                ctx.LineTo(new Point(x, y), true, true);
            }
        }
        g.Freeze();
        return g;
    }

    private static Geometry HexGeometry(double w, double h)
    {
        if (w <= 0 || h <= 0) return Geometry.Empty;
        double k = Math.Min(16, h / 2);
        var f = new PathFigure { StartPoint = new Point(k, 0.75), IsClosed = true };
        f.Segments.Add(new PolyLineSegment(new[]
        {
            new Point(w - k, 0.75), new Point(w - 0.75, h / 2), new Point(w - k, h - 0.75),
            new Point(k, h - 0.75), new Point(0.75, h / 2),
        }, true));
        var g = new PathGeometry { Figures = { f } };
        g.Freeze();
        return g;
    }

    private static Brush Scanlines()
    {
        var group = new DrawingGroup();
        group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 1, 3))));
        group.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(0x08, 0xFF, 0xFF, 0xFF)), null, new RectangleGeometry(new Rect(0, 0, 1, 1))));
        var brush = new DrawingBrush(group)
        {
            TileMode = TileMode.Tile,
            Viewport = new Rect(0, 0, 4, 3),
            ViewportUnits = BrushMappingMode.Absolute,
            Stretch = Stretch.Fill,
        };
        brush.Freeze();
        return brush;
    }
}

/// <summary>Неоновый пол в перспективе: линии сходятся к горизонту, поперечные бегут к зрителю.</summary>
internal sealed class CyberFloor : FrameworkElement
{
    private readonly Pen _pen;
    public double Phase { get; set; }

    public CyberFloor(Pen pen)
    {
        _pen = pen;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        if (w < 1 || h < 1) return;
        double y0 = h * 0.62, cx = w / 2, step = w / 12;
        for (int i = -16; i <= 16; i++)
            dc.DrawLine(_pen, new Point(cx + i * step * 0.08, y0), new Point(cx + i * step * 1.6, h));
        const int rows = 16;
        for (int k = 0; k < rows; k++)
        {
            double t = (k + Phase) / rows;
            double y = y0 + (h - y0) * t * t;
            dc.DrawLine(_pen, new Point(0, y), new Point(w, y));
        }
    }
}

/// <summary>Силуэт города на горизонте с неоновыми окнами. Рисуется один раз на размер (дальше — из кэша).</summary>
internal sealed class CyberCity : FrameworkElement
{
    private static readonly Brush Building = MakeBuilding();
    private readonly Brush _windows;

    public CyberCity(Brush windows)
    {
        _windows = windows;
        IsHitTestVisible = false;
    }

    private static Brush MakeBuilding()
    {
        var b = new LinearGradientBrush(Color.FromRgb(8, 18, 36), Color.FromRgb(2, 6, 14), 90);
        b.Freeze();
        return b;
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = RenderSize.Width, h = RenderSize.Height;
        if (w < 1 || h < 1) return;
        var rnd = new Random(7); // один и тот же город при каждой перерисовке
        double baseY = h * 0.625;
        double x = -10;
        while (x < w)
        {
            double bw = w * (0.018 + rnd.NextDouble() * 0.03);
            // у центра дома ниже — ядро на фоне неба
            double centerDist = Math.Abs(x + bw / 2 - w / 2) / (w / 2);
            double bh = h * (0.03 + rnd.NextDouble() * 0.16) * (0.35 + 0.65 * centerDist);
            var rect = new Rect(x, baseY - bh, bw, bh);
            dc.DrawRectangle(Building, null, rect);
            for (double wy = rect.Top + 6; wy < baseY - 4; wy += 7)
                for (double wx = rect.Left + 4; wx < rect.Right - 4; wx += 6)
                    if (rnd.NextDouble() < 0.12) dc.DrawRectangle(_windows, null, new Rect(wx, wy, 2, 3));
            x += bw + w * rnd.NextDouble() * 0.006;
        }
    }
}
