using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using CapsulDock.Services;

namespace WikarIsland.Controls;

/// <summary>
/// Ядро Капсуля — светящийся мозг (вид сбоку), от которого линии идут к точкам вокруг.
/// Точки движутся по фазе помощника (<see cref="BrainMotion"/>): ожидание — медленно плавают,
/// слушаю — замирают, думаю — стоят, по линиям бегут искры, говорю — быстро и хаотично пульсируют
/// в такт голосу, сбой — красная вспышка. Набор команд тот же, что был у сферы, — <see cref="CoreDriver"/> не меняется.
/// Мозг — заранее собранный векторный рисунок в долях (−1…1), на кадре только трансформация и прозрачность.
/// </summary>
public sealed class BrainCoreControl : FrameworkElement, IDisposable
{
    private const int CloudCount = 150;
    private const int AlphaLevels = 24;

    private static readonly Color Ice = Color.FromRgb(0xE8, 0xF6, 0xFF);
    private static readonly Color Light = Color.FromRgb(0xBF, 0xE6, 0xFF);
    private static readonly Color Blue = Color.FromRgb(0x5A, 0xB4, 0xFF);
    private static readonly Color Deep = Color.FromRgb(0x2A, 0x7B, 0xFF);
    private static readonly Color Red = Color.FromRgb(0xFF, 0x3B, 0x4B);

    // общая геометрия — строится один раз на процесс
    private static readonly BrainShape Shape = BrainShape.Build();

    private readonly BrainMotion _motion = new();
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private double _lastFrame;
    private double _audio, _bass, _mid, _high;
    private double _errorMix, _thinkMix;
    private NeuralCoreState _state = NeuralCoreState.Standby;
    private bool _subscribed, _disposed, _paused;
    private readonly Point[] _cloud = new Point[CloudCount];
    private Point[] _nodePx = Array.Empty<Point>();

    public BrainCoreControl()
    {
        Focusable = false;
        IsHitTestVisible = false;
        ClipToBounds = false; // облако точек шире квадрата ядра на Капс-экране — не обрезаем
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
        _state = state;
    }

    /// <summary>Пауза: отписка от кадров целиком (окно свёрнуто, монитор закрыт игрой).</summary>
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

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_subscribed || _disposed || _paused) return;
        _lastFrame = _clock.Elapsed.TotalSeconds; // после паузы — без скачка времени
        CompositionTarget.Rendering += OnRendering;
        _subscribed = true;
    }

    private void OnUnloaded(object sender, RoutedEventArgs e) => StopRendering();

    private void StopRendering()
    {
        if (!_subscribed) return;
        CompositionTarget.Rendering -= OnRendering;
        _subscribed = false;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (_disposed || !IsVisible) return;
        InvalidateVisual();
    }

    private static BrainPhase Phase(NeuralCoreState s) => s switch
    {
        NeuralCoreState.Listening => BrainPhase.Listening,
        NeuralCoreState.Thinking => BrainPhase.Thinking,
        NeuralCoreState.Speaking => BrainPhase.Speaking,
        NeuralCoreState.Error => BrainPhase.Error,
        _ => BrainPhase.Idle,
    };

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        double w = ActualWidth, h = ActualHeight;
        if (w < 8 || h < 8) return;

        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _lastFrame;
        _lastFrame = now;
        bool speaking = _state == NeuralCoreState.Speaking;
        _motion.Step(dt, Phase(_state), _audio, _bass, _high);
        double k = Math.Exp(-8 * Math.Clamp(dt, 0, BrainMotion.MaxStep));
        _errorMix = (_state == NeuralCoreState.Error ? 1 : 0) + (_errorMix - (_state == NeuralCoreState.Error ? 1 : 0)) * k;
        _thinkMix = (_state == NeuralCoreState.Thinking ? 1 : 0) + (_thinkMix - (_state == NeuralCoreState.Thinking ? 1 : 0)) * k;
        bool red = _errorMix > 0.5;

        double s = Math.Min(w, h) * 0.31;
        double cx = w * 0.5, cy = h * 0.5;
        double voice = speaking ? _audio : 0;
        double breathe = 1 + Math.Sin(now * 0.8) * 0.008 + voice * 0.035 + (speaking ? _bass * 0.02 : 0);
        double glow = _motion.Glow;

        // ореол за мозгом
        Color haloColor = Lerp(Deep, Red, _errorMix);
        double haloA = 0.10 + glow * 0.16 + voice * 0.12;
        dc.DrawEllipse(new RadialGradientBrush(
                Color.FromArgb((byte)(Math.Min(1, haloA) * 255), haloColor.R, haloColor.G, haloColor.B),
                Color.FromArgb(0, haloColor.R, haloColor.G, haloColor.B)),
            null, new Point(cx, cy), s * 1.6 * breathe, s * 1.35 * breathe);

        // облако точек: база + плавный хаос × размах + толчок от голоса наружу
        double amp = _motion.Amplitude * s;
        for (int i = 0; i < CloudCount; i++)
        {
            Point b = Shape.Cloud[i];
            (double ox, double oy) = BrainMotion.Offset(i, _motion.Time);
            double len = Math.Sqrt(b.X * b.X + b.Y * b.Y) + 1e-6;
            double push = voice * (0.07 + _mid * 0.06) * s * (0.5 + 0.5 * Math.Sin(i * 2.3 + now * 9));
            _cloud[i] = new Point(cx + b.X * s * breathe + ox * amp + b.X / len * push,
                                  cy + b.Y * s * breathe + oy * amp + b.Y / len * push);
        }

        // узлы мозга в пикселях
        var nodes = Shape.Nodes;
        if (_nodePx.Length != nodes.Length) _nodePx = new Point[nodes.Length];
        Point[] nodePx = _nodePx;
        for (int i = 0; i < nodes.Length; i++)
            nodePx[i] = new Point(cx + nodes[i].X * s * breathe, cy + nodes[i].Y * s * breathe);

        // линии: чем длиннее, тем бледнее
        Pen[] linePens = red ? RedLinePens : BlueLinePens;
        double maxLen = s * 1.1;
        double lineGain = 0.55 + glow * 0.45 + voice * 0.3;
        foreach ((int a, int bIdx) in Shape.BrainLinks)
            DrawLink(dc, linePens, nodePx[bIdx], _cloud[a], maxLen, lineGain * 0.9);
        foreach ((int a, int bIdx) in Shape.CloudLinks)
            DrawLink(dc, linePens, _cloud[a], _cloud[bIdx], maxLen * 0.6, lineGain * 0.7);

        // мозг: собранный рисунок с трансформацией, при сбое — красная копия поверх
        dc.PushTransform(new MatrixTransform(s * breathe, 0, 0, s * breathe, cx, cy));
        dc.PushOpacity(0.55 + glow * 0.45);
        dc.DrawDrawing(Shape.BlueBrain);
        dc.Pop();
        if (_errorMix > 0.01)
        {
            dc.PushOpacity(_errorMix);
            dc.DrawDrawing(Shape.RedBrain);
            dc.Pop();
        }
        dc.Pop();

        // узлы на поверхности мозга
        Brush[] dots = red ? RedDots : BlueDots;
        double nodeR = Math.Max(1, s * 0.011);
        for (int i = 0; i < nodePx.Length; i++)
        {
            double tw = 0.55 + 0.45 * Math.Sin(now * 1.3 + i * 0.77);
            dc.DrawEllipse(dots[Level((0.35 + glow * 0.5) * tw)], null, nodePx[i], nodeR, nodeR);
        }

        // искры «думаю»: бегут от мозга к точкам
        if (_thinkMix > 0.02)
        {
            double sparkR = Math.Max(1.2, s * 0.012);
            int n = 0;
            foreach ((int a, int bIdx) in Shape.BrainLinks)
            {
                if (++n % 2 == 0) continue;
                double p = Frac(now * 0.8 + a * 0.137);
                Point from = nodePx[bIdx], to = _cloud[a];
                var pos = new Point(from.X + (to.X - from.X) * p, from.Y + (to.Y - from.Y) * p);
                dc.DrawEllipse(IceDots[Level(_thinkMix * Math.Sin(p * Math.PI))], null, pos, sparkR, sparkR);
            }
        }

        // точки облака: у части — мягкое свечение; в «говорю» мерцают от верхних частот
        double pr = Math.Max(1.1, s * 0.010);
        for (int i = 0; i < CloudCount; i++)
        {
            double size = pr * (0.8 + Shape.Size[i]) * (1 + voice * 0.6);
            double tw = 0.7 + 0.3 * Math.Sin(now * (0.9 + Shape.Size[i]) + i * 0.71);
            double flick = 1 - _motion.Flicker * 0.55 * (0.5 + 0.5 * Math.Sin(now * 23 + i * 5.1));
            double alpha = Math.Clamp((0.55 + glow * 0.4) * tw * flick, 0.08, 1);
            if (i % 4 == 0)
                dc.DrawEllipse(red ? RedHalo : BlueHalo, null, _cloud[i], size * 4, size * 4);
            dc.DrawEllipse(dots[Level(alpha)], null, _cloud[i], size, size);
        }
    }

    private static void DrawLink(DrawingContext dc, Pen[] pens, Point a, Point b, double maxLen, double gain)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double alpha = (1 - len / maxLen) * gain;
        if (alpha <= 0.03) return;
        dc.DrawLine(pens[Level(alpha * 0.6)], a, b);
    }

    private static int Level(double alpha) => (int)Math.Clamp(Math.Round(alpha * (AlphaLevels - 1)), 0, AlphaLevels - 1);

    private static double Frac(double v) => v - Math.Floor(v);

    private static Color Lerp(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0, 1);
        return Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));
    }

    // заранее замороженные кисти и перья по уровням прозрачности — без выделений памяти на кадре
    private static readonly Pen[] BlueLinePens = Pens(Light, 0.8);
    private static readonly Pen[] RedLinePens = Pens(Red, 0.8);
    private static readonly Brush[] BlueDots = Brushes_(Ice);
    private static readonly Brush[] RedDots = Brushes_(Color.FromRgb(0xFF, 0xB0, 0xB8));
    private static readonly Brush[] IceDots = Brushes_(Colors.White);
    private static readonly Brush BlueHalo = Halo(Blue);
    private static readonly Brush RedHalo = Halo(Red);

    private static Pen[] Pens(Color c, double thickness)
    {
        var r = new Pen[AlphaLevels];
        for (int i = 0; i < AlphaLevels; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(255 * i / (AlphaLevels - 1)), c.R, c.G, c.B));
            b.Freeze();
            var p = new Pen(b, thickness);
            p.Freeze();
            r[i] = p;
        }
        return r;
    }

    private static Brush[] Brushes_(Color c)
    {
        var r = new Brush[AlphaLevels];
        for (int i = 0; i < AlphaLevels; i++)
        {
            var b = new SolidColorBrush(Color.FromArgb((byte)(255 * i / (AlphaLevels - 1)), c.R, c.G, c.B));
            b.Freeze();
            r[i] = b;
        }
        return r;
    }

    private static Brush Halo(Color c)
    {
        var b = new RadialGradientBrush(Color.FromArgb(70, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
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

    /// <summary>
    /// Геометрия мозга в долях (центр — 0,0; ширина ≈2): силуэт полушария, мозжечок, ствол, извилины,
    /// узлы на поверхности, облако точек и связи. Всё детерминированно (фиксированный seed).
    /// </summary>
    private sealed class BrainShape
    {
        public Drawing BlueBrain = null!;
        public Drawing RedBrain = null!;
        public Point[] Nodes = Array.Empty<Point>();
        public Point[] Cloud = new Point[CloudCount];
        public double[] Size = new double[CloudCount];
        public List<(int Cloud, int Node)> BrainLinks = new();
        public List<(int A, int B)> CloudLinks = new();

        // вид сбоку, лоб слева; y вниз
        private static readonly Point[] CerebrumKeys =
        {
            new(-0.92, 0.18), new(-1.00, -0.12), new(-0.90, -0.42), new(-0.62, -0.66), new(-0.22, -0.78),
            new(0.20, -0.76), new(0.56, -0.62), new(0.84, -0.36), new(0.95, -0.06), new(0.86, 0.16),
            new(0.58, 0.20), new(0.34, 0.30), new(0.02, 0.40), new(-0.30, 0.42), new(-0.62, 0.36),
        };
        private static readonly Point[] CerebellumKeys =
        {
            new(0.36, 0.30), new(0.62, 0.17), new(0.88, 0.22), new(0.94, 0.40), new(0.78, 0.56), new(0.50, 0.56), new(0.34, 0.44),
        };
        private static readonly Point[] StemKeys =
        {
            new(0.10, 0.36), new(0.32, 0.34), new(0.36, 0.56), new(0.34, 0.84), new(0.20, 0.86), new(0.16, 0.62),
        };

        public static BrainShape Build()
        {
            var shape = new BrainShape();
            var rng = new Random(20261207);

            List<Point> cerebrum = CatmullRom(CerebrumKeys, true, 14);
            List<Point> cerebellum = CatmullRom(CerebellumKeys, true, 10);
            List<Point> stem = CatmullRom(StemKeys, true, 8);

            // извилины: Сильвиева борозда, центральная и волнистые изгибы внутри полушария
            var sulci = new List<List<Point>>
            {
                CatmullRom(new Point[] { new(-0.62, 0.18), new(-0.30, 0.06), new(0.02, -0.02), new(0.30, -0.10), new(0.50, -0.22) }, false, 10),
                CatmullRom(new Point[] { new(0.04, -0.77), new(-0.02, -0.52), new(0.06, -0.30), new(-0.04, -0.06) }, false, 10),
            };
            for (int g = 0; g < 14; g++)
            {
                double x = -0.85 + rng.NextDouble() * 1.6, y = -0.65 + rng.NextDouble() * 0.95;
                double ang = rng.NextDouble() * Math.PI * 2;
                var keys = new Point[5];
                for (int j = 0; j < 5; j++)
                {
                    keys[j] = new Point(x, y);
                    ang += (rng.NextDouble() - 0.5) * 1.8;
                    x += Math.Cos(ang) * 0.13;
                    y += Math.Sin(ang) * 0.13;
                }
                sulci.Add(CatmullRom(keys, false, 8));
            }
            // складки мозжечка — параллельные дуги
            var folia = new List<List<Point>>();
            for (int f = 0; f < 5; f++)
            {
                double yy = 0.26 + f * 0.065;
                folia.Add(CatmullRom(new Point[] { new(0.36, yy + 0.04), new(0.62, yy - 0.03), new(0.95, yy + 0.02) }, false, 10));
            }

            shape.BlueBrain = Draw(cerebrum, cerebellum, stem, sulci, folia, Light, Blue, Deep);
            shape.RedBrain = Draw(cerebrum, cerebellum, stem, sulci, folia, Color.FromRgb(0xFF, 0xC0, 0xC6), Red, Color.FromRgb(0x9A, 0x10, 0x22));

            // узлы: по контуру и по извилинам
            var nodes = new List<Point>();
            nodes.AddRange(Sample(cerebrum, 56));
            nodes.AddRange(Sample(cerebellum, 12));
            foreach (var sc in sulci) nodes.AddRange(Sample(sc, 3));
            shape.Nodes = nodes.ToArray();

            // облако: в эллипсе вокруг мозга, но не внутри него
            int made = 0;
            while (made < CloudCount)
            {
                double a = rng.NextDouble() * Math.PI * 2;
                double r = 0.55 + Math.Sqrt(rng.NextDouble()) * 0.75;
                var p = new Point(Math.Cos(a) * r * 1.35, Math.Sin(a) * r * 1.05);
                if (Inside(cerebrum, p, 0.08) || Inside(cerebellum, p, 0.08) || Inside(stem, p, 0.06)) continue;
                shape.Cloud[made] = p;
                shape.Size[made] = rng.NextDouble();
                made++;
            }

            // связи: к ближайшему узлу мозга (у части — ко второму), и к двум ближайшим соседям
            for (int i = 0; i < CloudCount; i++)
            {
                (int n1, int n2) = NearestTwo(shape.Nodes, shape.Cloud[i], -1);
                shape.BrainLinks.Add((i, n1));
                if (rng.NextDouble() < 0.6) shape.BrainLinks.Add((i, n2));
                (int c1, int c2) = NearestTwo(shape.Cloud, shape.Cloud[i], i);
                foreach (int c in new[] { c1, c2 })
                {
                    if (c < 0 || (c < i && Contains(shape.CloudLinks, c, i))) continue;
                    if (Dist(shape.Cloud[i], shape.Cloud[c]) < 0.45) shape.CloudLinks.Add((i, c));
                }
            }
            return shape;
        }

        private static bool Contains(List<(int A, int B)> links, int a, int b)
        {
            foreach (var l in links) if ((l.A == a && l.B == b) || (l.A == b && l.B == a)) return true;
            return false;
        }

        private static Drawing Draw(List<Point> cerebrum, List<Point> cerebellum, List<Point> stem,
            List<List<Point>> sulci, List<List<Point>> folia, Color line, Color mid, Color deep)
        {
            var group = new DrawingGroup();
            using (DrawingContext dc = group.Open())
            {
                var fill = new RadialGradientBrush
                {
                    Center = new Point(0.45, 0.4), GradientOrigin = new Point(0.45, 0.4), RadiusX = 0.7, RadiusY = 0.7,
                    GradientStops =
                    {
                        new GradientStop(Color.FromArgb(95, line.R, line.G, line.B), 0),
                        new GradientStop(Color.FromArgb(55, mid.R, mid.G, mid.B), 0.55),
                        new GradientStop(Color.FromArgb(30, deep.R, deep.G, deep.B), 1),
                    },
                };
                fill.Freeze();
                var glowPen = new Pen(new SolidColorBrush(Color.FromArgb(45, mid.R, mid.G, mid.B)), 0.045) { LineJoin = PenLineJoin.Round };
                var edgePen = new Pen(new SolidColorBrush(Color.FromArgb(210, line.R, line.G, line.B)), 0.011) { LineJoin = PenLineJoin.Round };
                var sulcusPen = new Pen(new SolidColorBrush(Color.FromArgb(125, line.R, line.G, line.B)), 0.007) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };

                foreach (var part in new[] { stem, cerebellum })
                {
                    Geometry g = Poly(part, true);
                    dc.DrawGeometry(fill, glowPen, g);
                    dc.DrawGeometry(null, edgePen, g);
                }
                Geometry cg = Poly(cerebellum, true);
                dc.PushClip(cg);
                foreach (var f in folia) dc.DrawGeometry(null, sulcusPen, Poly(f, false));
                dc.Pop();

                Geometry brain = Poly(cerebrum, true);
                dc.DrawGeometry(fill, glowPen, brain);
                dc.PushClip(brain);
                foreach (var sc in sulci) dc.DrawGeometry(null, sulcusPen, Poly(sc, false));
                dc.Pop();
                dc.DrawGeometry(null, edgePen, brain);
            }
            group.Freeze();
            return group;
        }

        private static Geometry Poly(List<Point> pts, bool closed)
        {
            var g = new StreamGeometry();
            using (StreamGeometryContext ctx = g.Open())
            {
                ctx.BeginFigure(pts[0], closed, closed);
                ctx.PolyLineTo(pts.GetRange(1, pts.Count - 1), true, true);
            }
            g.Freeze();
            return g;
        }

        /// <summary>Гладкая кривая Catmull-Rom через ключевые точки.</summary>
        private static List<Point> CatmullRom(Point[] keys, bool closed, int perSegment)
        {
            var result = new List<Point>();
            int n = keys.Length;
            int segments = closed ? n : n - 1;
            for (int i = 0; i < segments; i++)
            {
                Point p0 = keys[closed ? (i - 1 + n) % n : Math.Max(i - 1, 0)];
                Point p1 = keys[i];
                Point p2 = keys[(i + 1) % n];
                Point p3 = keys[closed ? (i + 2) % n : Math.Min(i + 2, n - 1)];
                for (int j = 0; j < perSegment; j++)
                {
                    double t = j / (double)perSegment, t2 = t * t, t3 = t2 * t;
                    result.Add(new Point(
                        0.5 * (2 * p1.X + (-p0.X + p2.X) * t + (2 * p0.X - 5 * p1.X + 4 * p2.X - p3.X) * t2 + (-p0.X + 3 * p1.X - 3 * p2.X + p3.X) * t3),
                        0.5 * (2 * p1.Y + (-p0.Y + p2.Y) * t + (2 * p0.Y - 5 * p1.Y + 4 * p2.Y - p3.Y) * t2 + (-p0.Y + 3 * p1.Y - 3 * p2.Y + p3.Y) * t3)));
                }
            }
            if (!closed) result.Add(keys[n - 1]);
            return result;
        }

        /// <summary>count точек, равномерно по длине ломаной.</summary>
        private static IEnumerable<Point> Sample(List<Point> pts, int count)
        {
            double total = 0;
            for (int i = 1; i < pts.Count; i++) total += Dist(pts[i - 1], pts[i]);
            double step = total / count, next = step / 2, acc = 0;
            for (int i = 1; i < pts.Count && count > 0; i++)
            {
                double seg = Dist(pts[i - 1], pts[i]);
                while (acc + seg >= next && count > 0)
                {
                    double t = seg <= 0 ? 0 : (next - acc) / seg;
                    yield return new Point(pts[i - 1].X + (pts[i].X - pts[i - 1].X) * t, pts[i - 1].Y + (pts[i].Y - pts[i - 1].Y) * t);
                    next += step;
                    count--;
                }
                acc += seg;
            }
        }

        /// <summary>Точка внутри многоугольника или ближе margin к его краю.</summary>
        private static bool Inside(List<Point> poly, Point p, double margin)
        {
            bool inside = false;
            for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            {
                if ((poly[i].Y > p.Y) != (poly[j].Y > p.Y) &&
                    p.X < (poly[j].X - poly[i].X) * (p.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X)
                    inside = !inside;
            }
            if (inside) return true;
            foreach (Point q in poly) if (Dist(q, p) < margin) return true;
            return false;
        }

        private static (int, int) NearestTwo(Point[] pts, Point p, int skip)
        {
            int b1 = -1, b2 = -1;
            double d1 = double.MaxValue, d2 = double.MaxValue;
            for (int i = 0; i < pts.Length; i++)
            {
                if (i == skip) continue;
                double d = Dist(pts[i], p);
                if (d < d1) { b2 = b1; d2 = d1; b1 = i; d1 = d; }
                else if (d < d2) { b2 = i; d2 = d; }
            }
            return (b1, b2);
        }

        private static double Dist(Point a, Point b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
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
