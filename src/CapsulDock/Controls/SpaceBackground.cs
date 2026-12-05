using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace CapsulDock.Controls;

/// <summary>
/// Космос Капс-экрана: тёмно-синее небо, мерцающие звёзды, изредка метеор, дуга планеты со свечением внизу.
/// Палитра — цвета ядра Капсуля (голубой/синий). Небо и планета — неподвижные слои, растрируются один раз
/// (BitmapCache); ~30 кадров в секунду рисуются только звёзды и метеор. <see cref="Paused"/> останавливает
/// таймер целиком (монитор закрыт игрой — ноль работы).
/// </summary>
public sealed class SpaceBackground : Grid
{
    private readonly StarField _stars = new();

    public SpaceBackground()
    {
        IsHitTestVisible = false;
        Children.Add(new StaticLayer(sky: true) { CacheMode = new BitmapCache() });
        Children.Add(_stars);
        Children.Add(new StaticLayer(sky: false) { CacheMode = new BitmapCache() });
    }

    /// <summary>Пауза анимации: кадры не рисуются, таймер стоит.</summary>
    public bool Paused
    {
        get => _stars.Paused;
        set => _stars.Paused = value;
    }
}

/// <summary>Неподвижный слой: небо или планета со свечением. Перерисовывается только при смене размера.</summary>
internal sealed class StaticLayer : FrameworkElement
{
    private static readonly Color Cyan = Color.FromRgb(54, 203, 255);
    private static readonly Color Blue = Color.FromRgb(28, 102, 255);
    private readonly bool _sky;

    public StaticLayer(bool sky)
    {
        _sky = sky;
        IsHitTestVisible = false;
    }

    protected override void OnRender(DrawingContext dc)
    {
        Size s = RenderSize;
        if (s.Width < 1 || s.Height < 1) return;
        if (_sky)
        {
            var sky = new LinearGradientBrush(Color.FromRgb(3, 6, 18), Color.FromRgb(8, 18, 48), 90);
            sky.GradientStops.Insert(1, new GradientStop(Color.FromRgb(5, 10, 30), 0.55));
            sky.Freeze();
            dc.DrawRectangle(sky, null, new Rect(s));
            return;
        }
        var planet = new RadialGradientBrush
        {
            GradientOrigin = new Point(0.5, 0.0),
            Center = new Point(0.5, 0.0),
            RadiusX = 0.9,
            RadiusY = 0.9,
            GradientStops =
            {
                new GradientStop(Color.FromRgb(14, 40, 96), 0.0),
                new GradientStop(Color.FromRgb(6, 16, 44), 0.25),
                new GradientStop(Color.FromRgb(2, 5, 14), 0.7),
            },
        };
        planet.Freeze();
        var rim = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb(0, Cyan.R, Cyan.G, Cyan.B), 0.86),
                new GradientStop(Color.FromArgb(150, Cyan.R, Cyan.G, Cyan.B), 0.905),
                new GradientStop(Color.FromArgb(60, Blue.R, Blue.G, Blue.B), 0.93),
                new GradientStop(Color.FromArgb(0, Blue.R, Blue.G, Blue.B), 1.0),
            },
        };
        rim.Freeze();
        var edge = new Pen(new SolidColorBrush(Color.FromArgb(170, Cyan.R, Cyan.G, Cyan.B)), 1.4);
        edge.Freeze();
        // огромный круг, центр ниже края экрана — видна только верхняя дуга
        double radius = s.Width * 0.95;
        var center = new Point(s.Width * 0.5, s.Height + radius - s.Height * 0.16);
        double glow = radius * 1.1;
        dc.PushClip(new RectangleGeometry(new Rect(s)));
        dc.DrawEllipse(rim, null, center, glow, glow);
        dc.DrawEllipse(planet, edge, center, radius, radius);
        dc.Pop();
    }
}

/// <summary>Звёзды и метеор — единственное, что анимируется.</summary>
internal sealed class StarField : FrameworkElement
{
    private const int StarCount = 240;

    private readonly struct Star
    {
        public Star(double x, double y, double r, double phase, double speed, double baseA)
        { X = x; Y = y; R = r; Phase = phase; Speed = speed; BaseA = baseA; }
        public readonly double X, Y, R, Phase, Speed, BaseA;
    }

    private readonly Star[] _stars = new Star[StarCount];
    private readonly Random _rnd = new(7);
    private readonly DispatcherTimer _timer = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    private readonly DateTime _start = DateTime.UtcNow;
    private readonly SolidColorBrush[] _starBrushes = new SolidColorBrush[16];
    private bool _paused;

    // метеор: старт, направление, время начала
    private Point _meteorFrom;
    private Vector _meteorDir;
    private double _meteorAt = -1, _nextMeteor = 4;

    public StarField()
    {
        IsHitTestVisible = false;
        for (int i = 0; i < StarCount; i++)
        {
            double r = _rnd.NextDouble();
            _stars[i] = new Star(_rnd.NextDouble(), Math.Pow(_rnd.NextDouble(), 1.3) * 0.85,
                0.5 + r * r * 1.6, _rnd.NextDouble() * Math.PI * 2, 0.4 + _rnd.NextDouble() * 1.4, 0.35 + _rnd.NextDouble() * 0.6);
        }
        for (int i = 0; i < _starBrushes.Length; i++)
        {
            byte a = (byte)(40 + 215 * i / (_starBrushes.Length - 1));
            var b = new SolidColorBrush(Color.FromArgb(a, 225, 240, 255));
            b.Freeze();
            _starBrushes[i] = b;
        }
        _timer.Tick += (_, _) => InvalidateVisual();
        Loaded += (_, _) => { if (!_paused) _timer.Start(); };
        Unloaded += (_, _) => _timer.Stop();
    }

    /// <summary>Пауза анимации: кадры не рисуются, таймер стоит.</summary>
    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (value) _timer.Stop();
            else if (IsLoaded) _timer.Start();
        }
    }

    protected override void OnRender(DrawingContext dc)
    {
        Size s = RenderSize;
        if (s.Width < 1 || s.Height < 1) return;
        double t = (DateTime.UtcNow - _start).TotalSeconds;

        // звёзды
        foreach (Star st in _stars)
        {
            double tw = _paused ? 0.75 : 0.55 + 0.45 * Math.Sin(t * st.Speed + st.Phase);
            double a = st.BaseA * tw;
            int idx = Math.Clamp((int)(a * (_starBrushes.Length - 1)), 0, _starBrushes.Length - 1);
            dc.DrawEllipse(_starBrushes[idx], null, new Point(st.X * s.Width, st.Y * s.Height), st.R, st.R);
        }

        // метеор: короткий светящийся след раз в несколько секунд
        if (!_paused) DrawMeteor(dc, s, t);
    }

    private void DrawMeteor(DrawingContext dc, Size s, double t)
    {
        if (_meteorAt < 0 && t >= _nextMeteor)
        {
            _meteorAt = t;
            _meteorFrom = new Point(s.Width * (0.15 + _rnd.NextDouble() * 0.7), s.Height * _rnd.NextDouble() * 0.3);
            double ang = (_rnd.Next(2) == 0 ? 0.6 : Math.PI - 0.6) + (_rnd.NextDouble() - 0.5) * 0.3;
            _meteorDir = new Vector(Math.Cos(ang), Math.Sin(ang));
        }
        if (_meteorAt < 0) return;
        double k = (t - _meteorAt) / 0.9; // полёт 0.9 с
        if (k >= 1)
        {
            _meteorAt = -1;
            _nextMeteor = t + 6 + _rnd.NextDouble() * 10;
            return;
        }
        double len = s.Width * 0.12;
        Point head = _meteorFrom + _meteorDir * (s.Width * 0.35 * k);
        Point tail = head - _meteorDir * len;
        byte alpha = (byte)(230 * Math.Sin(Math.PI * k));
        var brush = new LinearGradientBrush(Color.FromArgb(0, 200, 235, 255), Color.FromArgb(alpha, 230, 248, 255),
            new Point(0, 0), new Point(1, 0)) { MappingMode = BrushMappingMode.Absolute, StartPoint = tail, EndPoint = head };
        dc.DrawLine(new Pen(brush, 1.6), tail, head);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(alpha, 240, 250, 255)), null, head, 1.6, 1.6);
    }
}
