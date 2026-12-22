using System;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using CapsulDock.Services;

namespace WikarIsland.Controls;

/// <summary>
/// Нейроядро — шар из светящейся сетки (<see cref="CoreSphere"/>): слева бирюзовый, справа фиолетовый,
/// часть узлов горит ярче, в центре голубая звезда. Движется по фазе помощника (<see cref="CoreMotion"/>):
/// покой — еле заметно поворачивается, слушаю — замирает и светлеет, думаю — плавно плывёт в белой подсветке,
/// говорю — пульсирует в такт голосу, узлы со своими линиями вспыхивают красным (<see cref="CoreFlashes"/>),
/// сбой — весь шар краснеет. Кадры — по таймеру: 30 в секунду в разговоре, 10 в покое, на паузе ни одного.
/// Линии собраны в несколько общих фигур по глубине, поэтому кадр — десяток команд, а не сотни.
/// </summary>
public sealed class SphereCoreControl : FrameworkElement, IDisposable
{
    private const int Depths = 5;       // слоёв прозрачности от дальней стороны к ближней
    private const int Tints = 12;       // ступеней цвета слева направо
    private const int NodeStep = 7;     // каждый седьмой узел светится
    private const int FlashStep = 3;    // краснеет только каждый третий узел: видны точки, а не сплошная сетка
    private const double Tilt = 0.42;   // наклон оси к зрителю

    private static readonly Color Teal = Color.FromRgb(0x2F, 0xE3, 0xDC);
    private static readonly Color Violet = Color.FromRgb(0x9A, 0x7C, 0xFF);
    private static readonly Color Blue = Color.FromRgb(0x2A, 0xB6, 0xFF);
    private static readonly Color White = Color.FromRgb(0xF4, 0xFB, 0xFF);
    private static readonly Color Red = Color.FromRgb(0xFF, 0x3B, 0x4B);

    private static readonly CoreSphere Mesh = CoreSphere.Build(6);
    private static readonly Brush FlashHalo = Glow(Red, 0xD0);
    private static readonly Brush FlashDot = Solid(Color.FromRgb(0xFF, 0x8A, 0x92));

    private readonly CoreMotion _motion = new();
    private readonly CoreFlashes _flashes = new(Mesh.Points.Length, new Random(7));
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render);
    private readonly Point[] _px = new Point[Mesh.Points.Length];
    private readonly double[] _z = new double[Mesh.Points.Length];
    private double _lastFrame, _now;
    private double _audio, _bass, _mid, _high;
    private double _errorMix, _thinkMix, _listenMix;
    private double _idleFor; // сколько секунд ядро в покое
    private bool _idleMotion = true;
    private NeuralCoreState _state = NeuralCoreState.Standby;
    private bool _subscribed, _disposed, _paused;
    private double _r, _cx, _cy; // кадр: радиус и центр шара

    // цвета кадра; пересобираются, только когда меняется подсветка
    private int _paletteKey = -1;
    private readonly Brush[] _dots = new Brush[Tints], _halos = new Brush[Tints];
    private Color _left = Teal, _right = Violet;

    public SphereCoreControl()
    {
        Focusable = false;
        IsHitTestVisible = false;
        ClipToBounds = false;
        _timer.Tick += (_, _) => OnFrame();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    public NeuralCoreState State => _state;

    /// <summary>Громкость голоса Капсулки 0..1. Можно звать не из потока окна.</summary>
    public void SetAudioLevel(float level)
    {
        double v = Math.Clamp(level, 0f, 1f);
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(() => SetAudioLevel((float)v)); return; }
        _audio = v;
    }

    /// <summary>Энергия полос: бас, середина, верх — каждая 0..1.</summary>
    public void SetFrequencyBands(float bass, float mid, float high)
    {
        double b = Math.Clamp(bass, 0f, 1f), m = Math.Clamp(mid, 0f, 1f), h = Math.Clamp(high, 0f, 1f);
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(() => SetFrequencyBands((float)b, (float)m, (float)h)); return; }
        _bass = b; _mid = m; _high = h;
    }

    public void SetState(NeuralCoreState state)
    {
        if (!Dispatcher.CheckAccess()) { _ = Dispatcher.BeginInvoke(() => SetState(state)); return; }
        if (_state == state) return;
        _state = state;
        Wake(); // в покое кадры редкие или стоят — на смену состояния отвечаем сразу
    }

    /// <summary>Перед каждым кадром: драйвер передаёт сюда громкость голоса, своего таймера ему не нужно.</summary>
    public event Action? FrameStarting;

    /// <summary>Еле заметное движение в покое. Выключено — вернувшись в покой, ядро замирает и не рисуется.</summary>
    public bool IdleMotion
    {
        get => _idleMotion;
        set
        {
            _idleMotion = value;
            Wake();
        }
    }

    /// <summary>Пауза: ни одного кадра (окно свёрнуто или закрыто другим).</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (value) StopRendering();
            else if (IsLoaded) OnLoaded(this, new RoutedEventArgs());
        }
    }

    /// <summary>Размер сменился — перерисовать, даже если в покое кадры стоят.</summary>
    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        Wake();
    }

    private void Wake()
    {
        _idleFor = 0;
        if (!_subscribed) return;
        if (!_timer.IsEnabled) _lastFrame = _clock.Elapsed.TotalSeconds; // стояли — без скачка времени
        SetInterval(CapsulWindowRules.FrameInterval(Phase(_state), settled: false, _idleMotion));
    }

    private void SetInterval(int ms)
    {
        if (ms <= 0)
        {
            _timer.Stop();
            return;
        }
        var span = TimeSpan.FromMilliseconds(ms);
        if (_timer.Interval != span) _timer.Interval = span;
        if (!_timer.IsEnabled) _timer.Start();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed || _disposed || _paused) return;
        _lastFrame = _clock.Elapsed.TotalSeconds; // после паузы — без скачка времени
        _subscribed = true;
        Wake();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopRendering();

    private void StopRendering()
    {
        _timer.Stop();
        _subscribed = false;
    }

    private static CorePhase Phase(NeuralCoreState s) => s switch
    {
        NeuralCoreState.Listening => CorePhase.Listening,
        NeuralCoreState.Thinking => CorePhase.Thinking,
        NeuralCoreState.Speaking => CorePhase.Speaking,
        NeuralCoreState.Error => CorePhase.Error,
        _ => CorePhase.Idle,
    };

    /// <summary>Шаг кадра: движение, вспышки, смешивание состояний, места узлов на экране.</summary>
    private void OnFrame()
    {
        if (_disposed || !IsVisible) return;
        FrameStarting?.Invoke();
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8) return;

        double now = _clock.Elapsed.TotalSeconds;
        double dt = Math.Clamp(now - _lastFrame, 0, CoreMotion.MaxStep);
        _lastFrame = now;
        _now = now;

        // вернулись в покой и всё плавно погасло — кадры реже (или вовсе не нужны)
        _idleFor = _state == NeuralCoreState.Standby ? _idleFor + dt : 0;
        SetInterval(CapsulWindowRules.FrameInterval(Phase(_state), _idleFor > 1.5, _idleMotion || _idleFor < 8)); // символы за ядром гаснут около шести секунд
        bool speaking = _state == NeuralCoreState.Speaking;
        _motion.Step(dt, Phase(_state), _audio, _bass, _high);
        _flashes.Step(dt, speaking, _audio);
        double k = Math.Exp(-8 * dt);
        _errorMix = Mix(_errorMix, _state == NeuralCoreState.Error, k);
        _thinkMix = Mix(_thinkMix, _state == NeuralCoreState.Thinking, k);
        _listenMix = Mix(_listenMix, _state == NeuralCoreState.Listening, k);

        double voice = speaking ? _audio : 0;
        double size = Math.Min(w, h) * 0.39;
        // «думаю»: шар целиком плавно покачивается
        _cx = w * 0.5 + Math.Sin(now * 1.1) * 0.05 * size * _thinkMix;
        _cy = h * 0.5 + Math.Sin(now * 1.7 + 0.6) * 0.035 * size * _thinkMix;
        _r = size * (1 + Math.Sin(now * 0.8) * 0.006 + voice * 0.05 + (speaking ? _bass * 0.02 : 0));

        double turn = _motion.Time * 0.28, ct = Math.Cos(turn), st = Math.Sin(turn);
        double lean = Tilt + Math.Sin(now * 0.9) * 0.10 * _thinkMix, cl = Math.Cos(lean), sl = Math.Sin(lean);
        double ripple = _motion.Amplitude * (0.35 + _mid * 0.3);
        for (int i = 0; i < _px.Length; i++)
        {
            (double x, double y, double z) = Mesh.Points[i];
            double push = 1 + CoreMotion.Offset(i, _motion.Time).X * ripple;
            double x1 = x * ct + z * st, z1 = z * ct - x * st;
            double y2 = y * cl - z1 * sl, z2 = z1 * cl + y * sl;
            double near = push * (1 + z2 * 0.05); // лёгкая перспектива
            _px[i] = new Point(_cx + x1 * near * _r, _cy + y2 * near * _r);
            _z[i] = z2;
        }
        UpdatePalette();
        InvalidateVisual();
    }

    /// <summary>Белая подсветка «думаю» с мягким дыханием, 0..1.</summary>
    private double WhitePulse => _motion.Whiteness * (0.85 + 0.15 * Math.Sin(_now * 2.4));

    private static double Mix(double v, bool on, double k) => (on ? 1 : 0) + (v - (on ? 1 : 0)) * k;

    private void UpdatePalette()
    {
        int white = (int)Math.Round((WhitePulse * 0.8 + _listenMix * 0.2) * 40), red = (int)Math.Round(_errorMix * 40);
        int key = white * 100 + red;
        if (key == _paletteKey) return;
        _paletteKey = key;
        Color Shade(Color c) => Lerp(Lerp(c, White, white / 40.0), Red, red / 40.0);
        _left = Shade(Teal);
        _right = Shade(Violet);
        for (int i = 0; i < Tints; i++)
        {
            Color c = Lerp(_left, _right, Slope(i / (Tints - 1.0)));
            _dots[i] = Solid(Lerp(c, White, 0.45));
            _halos[i] = Glow(c, 0xE0);
        }
    }

    /// <summary>Переход цвета: по краям чистые бирюзовый и фиолетовый, смешиваются в середине.</summary>
    private static double Slope(double t) => Math.Clamp((t - 0.36) / 0.28, 0, 1);

    private int TintAt(Point p) =>
        (int)Math.Clamp(((p.X - _cx) * 0.94 + (p.Y - _cy) * 0.34 + _r) / (2 * _r) * (Tints - 1) + 0.5, 0, Tints - 1);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        if (_r <= 0) return;
        double r = _r, glow = _motion.Glow, white = WhitePulse;
        var center = new Point(_cx, _cy);

        // мягкий ореол за шаром: синеватый, при «думаю» белый
        Color back = Lerp(Lerp(Blue, White, white), Red, _errorMix);
        dc.DrawEllipse(Glow(back, (byte)(255 * (0.05 + glow * 0.10 + white * 0.26))), null, center, r * 1.55, r * 1.55);

        // тонкая орбита
        dc.PushTransform(new RotateTransform(3, _cx, _cy));
        dc.DrawEllipse(null, new Pen(Solid(Color.FromArgb(0x38, back.R, back.G, back.B)), 1), center, r * 1.15, r * 0.24);
        dc.Pop();

        // линии: по одной фигуре на слой глубины, цвет — общий градиент слева направо
        var layers = new StreamGeometry[Depths];
        var pens = new StreamGeometryContext[Depths];
        for (int d = 0; d < Depths; d++) pens[d] = (layers[d] = new StreamGeometry()).Open();
        var hot = new StreamGeometry();
        bool anyHot = false;
        using (StreamGeometryContext hotPen = hot.Open())
            foreach ((int a, int b) in Mesh.Edges)
            {
                bool red = Flash(a) > 0.25 || Flash(b) > 0.25;
                anyHot |= red;
                StreamGeometryContext g = red ? hotPen : pens[(int)Math.Clamp(((_z[a] + _z[b]) / 2 + 1) / 2 * Depths, 0, Depths - 1)];
                g.BeginFigure(_px[a], false, false);
                g.LineTo(_px[b], true, false);
            }
        for (int d = 0; d < Depths; d++)
        {
            ((IDisposable)pens[d]).Dispose();
            layers[d].Freeze();
            double alpha = (0.16 + 0.54 * d / (Depths - 1)) * (0.8 + glow * 0.45) + white * 0.12;
            dc.DrawGeometry(null, LinePen(Math.Min(1, alpha), center, r), layers[d]);
        }
        if (anyHot)
        {
            hot.Freeze();
            dc.DrawGeometry(null, new Pen(Solid(Color.FromArgb(0x78, Red.R, Red.G, Red.B)), 1.2), hot);
        }

        // звезда в центре
        double beat = 1 + Math.Sin(_now * 1.3) * 0.04 + _audio * (_state == NeuralCoreState.Speaking ? 0.35 : 0);
        Color star = Lerp(Lerp(Blue, White, white * 0.7), Red, _errorMix);
        dc.DrawEllipse(Glow(star, (byte)(255 * Math.Min(1, 0.55 + glow * 0.4))), null, center, r * 0.34 * beat, r * 0.34 * beat);
        dc.DrawEllipse(Glow(White, 0xF0), null, center, r * 0.11 * beat, r * 0.11 * beat);
        var spark = new Point(_cx + r * 0.17, _cy - r * 0.01);
        dc.DrawEllipse(_halos[Tints - 1], null, spark, r * 0.08, r * 0.08);
        dc.DrawEllipse(_dots[Tints - 1], null, spark, r * 0.014, r * 0.014);

        // узлы: мелкие точки сетки, светящиеся узлы, красные вспышки
        double dot = Math.Max(0.7, r * 0.0055), haloR = r * 0.125 * (0.85 + glow * 0.3 + white * 0.2);
        for (int i = 0; i < _px.Length; i++)
        {
            Point p = _px[i];
            double flash = Flash(i), depth = (_z[i] + 1) / 2;
            if (flash > 0.02)
            {
                dc.PushOpacity(flash);
                dc.DrawEllipse(FlashHalo, null, p, r * 0.12, r * 0.12);
                dc.DrawEllipse(FlashDot, null, p, r * 0.02, r * 0.02);
                dc.Pop();
                if (flash > 0.4) continue;
            }
            int tint = TintAt(p);
            if (i % NodeStep == 0)
            {
                double twinkle = 0.85 + 0.15 * Math.Sin(_now * 0.9 + i) - _motion.Flicker * 0.3 * (0.5 + 0.5 * Math.Sin(_now * 23 + i));
                double s = haloR * (0.6 + 0.4 * depth) * twinkle;
                dc.DrawEllipse(_halos[tint], null, p, s, s);
                dc.DrawEllipse(_dots[tint], null, p, dot * 2.6, dot * 2.6);
            }
            else if (depth > 0.3) dc.DrawEllipse(_dots[tint], null, p, dot * (0.6 + depth), dot * (0.6 + depth));
        }
    }

    private double Flash(int i) => i % FlashStep == 0 ? _flashes[i] : 0;

    private Pen LinePen(double alpha, Point c, double r)
    {
        byte a = (byte)(255 * alpha);
        var brush = new LinearGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute,
            StartPoint = new Point(c.X - r * 0.94, c.Y - r * 0.34),
            EndPoint = new Point(c.X + r * 0.94, c.Y + r * 0.34),
            GradientStops =
            {
                new GradientStop(Color.FromArgb(a, _left.R, _left.G, _left.B), 0.36),
                new GradientStop(Color.FromArgb(a, _right.R, _right.G, _right.B), 0.64),
            },
        };
        brush.Freeze();
        var pen = new Pen(brush, Math.Clamp(r * 0.005, 0.8, 1.4));
        pen.Freeze();
        return pen;
    }

    private static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    private static Brush Solid(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Brush Glow(Color c, byte alpha)
    {
        var b = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(alpha, c.R, c.G, c.B), 0),
                new GradientStop(Color.FromArgb((byte)(alpha * 0.35), c.R, c.G, c.B), 0.4),
                new GradientStop(Color.FromArgb(0, c.R, c.G, c.B), 1),
            },
        };
        b.Freeze();
        return b;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopRendering();
        Loaded -= OnLoaded;
        Unloaded -= OnUnloaded;
    }
}

public enum NeuralCoreState
{
    Standby,
    Listening,
    Thinking,
    Speaking,
    Error
}
