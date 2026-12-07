using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CapsulDock.Services;

namespace WikarIsland.Controls;

/// <summary>
/// Ядро Капсуля — светящийся мозг (вид сбоку), от которого линии идут к точкам вокруг.
/// Точки движутся по фазе помощника (<see cref="BrainMotion"/>): ожидание — медленно плавают,
/// слушаю — замирают, думаю — стоят, по линиям бегут искры, говорю — быстро и хаотично пульсируют
/// в такт голосу, сбой — красная вспышка. Набор команд тот же, что был у сферы, — <see cref="CoreDriver"/> не меняется.
/// Мозг — картинка (сгенерирована ChatGPT, прозрачный фон) из ресурса Capsul.Brain.png; узлы для линий —
/// самые яркие места извилин. Во время ответа отдельные точки с линиями вспыхивают красным (<see cref="BrainFlashes"/>).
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
    private readonly BrainFlashes _flashes = new(CloudCount, new Random(7));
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
        _flashes.Step(dt, speaking, _audio);
        double k = Math.Exp(-8 * Math.Clamp(dt, 0, BrainMotion.MaxStep));
        _errorMix = (_state == NeuralCoreState.Error ? 1 : 0) + (_errorMix - (_state == NeuralCoreState.Error ? 1 : 0)) * k;
        _thinkMix = (_state == NeuralCoreState.Thinking ? 1 : 0) + (_thinkMix - (_state == NeuralCoreState.Thinking ? 1 : 0)) * k;
        bool red = _errorMix > 0.5;

        double aspect = Shape.Aspect;
        double s = Math.Min(w / (aspect * 2.6), h / 2.9);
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
            null, new Point(cx, cy), s * aspect * 1.25 * breathe, s * 1.15 * breathe);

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
        double maxLen = s * 1.2;
        double lineGain = 0.55 + glow * 0.45 + voice * 0.3;
        // красная вспышка точки красит и её линии
        foreach ((int a, int bIdx) in Shape.BrainLinks)
            DrawLink(dc, linePens, nodePx[bIdx], _cloud[a], maxLen, lineGain * 0.9, _flashes[a]);
        foreach ((int a, int bIdx) in Shape.CloudLinks)
            DrawLink(dc, linePens, _cloud[a], _cloud[bIdx], s * 0.7, lineGain * 0.7, Math.Max(_flashes[a], _flashes[bIdx]));

        // мозг: картинка с прозрачным фоном, при сбое плавно сменяется красной копией
        if (Shape.Blue != null)
        {
            var rect = new Rect(cx - s * aspect * breathe, cy - s * breathe, s * aspect * 2 * breathe, s * 2 * breathe);
            if (_errorMix < 0.99)
            {
                dc.PushOpacity((0.55 + glow * 0.45) * (1 - _errorMix));
                dc.DrawImage(Shape.Blue, rect);
                dc.Pop();
            }
            if (_errorMix > 0.01 && Shape.Red != null)
            {
                dc.PushOpacity(_errorMix);
                dc.DrawImage(Shape.Red, rect);
                dc.Pop();
            }
        }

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
            double f = _flashes[i];
            if (i % 4 == 0)
                dc.DrawEllipse(red ? RedHalo : BlueHalo, null, _cloud[i], size * 4, size * 4);
            if (f > 0.02)
            {
                dc.PushOpacity(f);
                dc.DrawEllipse(FlashHalo, null, _cloud[i], size * 6, size * 6);
                dc.Pop();
            }
            Brush[] pointDots = f > 0.3 ? FlashDots : dots;
            dc.DrawEllipse(pointDots[Level(Math.Min(1, alpha + f * 0.5))], null, _cloud[i], size * (1 + f * 0.6), size * (1 + f * 0.6));
        }
    }

    private static void DrawLink(DrawingContext dc, Pen[] pens, Point a, Point b, double maxLen, double gain, double flash)
    {
        double dx = a.X - b.X, dy = a.Y - b.Y;
        double len = Math.Sqrt(dx * dx + dy * dy);
        double alpha = (1 - len / maxLen) * gain;
        if (flash > 0.02)
        {
            dc.DrawLine(FlashPens[Level(Math.Min(1, Math.Max(alpha, 0.25) * (1 + flash) * 0.6))], a, b);
            return;
        }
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
    private static readonly Pen[] FlashPens = Pens(Red, 1.4);
    private static readonly Brush[] FlashDots = Brushes_(Color.FromRgb(0xFF, 0x74, 0x7D));
    private static readonly Brush FlashHalo = Halo(Red, 128);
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

    private static Brush Halo(Color c, byte alpha = 70)
    {
        var b = new RadialGradientBrush(Color.FromArgb(alpha, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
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
    /// Мозг из картинки: в долях по высоте (y −1…1, x −Aspect…Aspect). Узлы — яркие места извилин,
    /// облако точек — вокруг силуэта, связи — к ближайшим узлам и соседям. Всё детерминированно.
    /// Нет ресурса — мозг не рисуется, точки остаются вокруг пустого места (программа не падает).
    /// </summary>
    private sealed class BrainShape
    {
        public BitmapSource? Blue;
        public BitmapSource? Red;
        public double Aspect = 1.16;
        public Point[] Nodes = Array.Empty<Point>();
        public Point[] Cloud = new Point[CloudCount];
        public double[] Size = new double[CloudCount];
        public List<(int Cloud, int Node)> BrainLinks = new();
        public List<(int A, int B)> CloudLinks = new();

        public static BrainShape Build()
        {
            var shape = new BrainShape();
            var rng = new Random(20261207);
            int sw = 180, sh = 155;
            byte[]? mask = null;
            try
            {
                using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("Capsul.Brain.png");
                if (stream != null)
                {
                    var decoder = new PngBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    BitmapSource src = new FormatConvertedBitmap(decoder.Frames[0], PixelFormats.Bgra32, null, 0);
                    src.Freeze();
                    shape.Blue = src;
                    shape.Red = Tint(src);
                    shape.Aspect = src.PixelWidth / (double)src.PixelHeight;
                    sh = Math.Max(1, (int)Math.Round(sw / shape.Aspect));
                    // уменьшенная копия: яркость с учётом прозрачности
                    var small = new TransformedBitmap(src, new ScaleTransform(sw / (double)src.PixelWidth, sh / (double)src.PixelHeight));
                    int stride = small.PixelWidth * 4;
                    var px = new byte[stride * small.PixelHeight];
                    small.CopyPixels(px, stride, 0);
                    int smW = small.PixelWidth, smH = small.PixelHeight;
                    var lum = new double[smW * smH];
                    for (int i = 0; i < lum.Length; i++)
                        lum[i] = (px[i * 4 + 2] * 0.3 + px[i * 4 + 1] * 0.59 + px[i * 4] * 0.11) / 255.0 * (px[i * 4 + 3] / 255.0);

                    mask = new byte[smW * smH];
                    for (int y = 0; y < smH; y++)
                        for (int x = 0; x < smW; x++)
                        {
                            bool hit = false;
                            for (int dy = -3; dy <= 3 && !hit; dy++)
                                for (int dx = -3; dx <= 3; dx++)
                                {
                                    int X = x + dx, Y = y + dy;
                                    if (X >= 0 && Y >= 0 && X < smW && Y < smH && lum[Y * smW + X] > 0.1) { hit = true; break; }
                                }
                            mask[y * smW + x] = (byte)(hit ? 1 : 0);
                        }

                    var cand = new List<(int X, int Y, double L)>();
                    for (int y = 0; y < smH; y++)
                        for (int x = 0; x < smW; x++)
                            if (lum[y * smW + x] > 0.42) cand.Add((x, y, lum[y * smW + x]));
                    cand.Sort((a, b) => b.L.CompareTo(a.L));
                    var nodes = new List<Point>();
                    foreach (var c in cand)
                    {
                        var p = new Point((c.X / (double)smW - 0.5) * 2 * shape.Aspect, (c.Y / (double)smH - 0.5) * 2);
                        bool far = true;
                        foreach (var q in nodes) if (Dist(q, p) <= 0.11) { far = false; break; }
                        if (far) nodes.Add(p);
                        if (nodes.Count >= 120) break;
                    }
                    shape.Nodes = nodes.ToArray();
                    sw = smW;
                    sh = smH;
                }
            }
            catch
            {
                shape.Blue = shape.Red = null;
                mask = null;
            }

            bool Inside(Point p)
            {
                if (mask == null) return Math.Abs(p.X) < shape.Aspect * 0.9 && Math.Abs(p.Y) < 0.9;
                int X = (int)Math.Round((p.X / shape.Aspect / 2 + 0.5) * sw), Y = (int)Math.Round((p.Y / 2 + 0.5) * sh);
                return X >= 0 && Y >= 0 && X < sw && Y < sh && mask[Y * sw + X] == 1;
            }

            int made = 0, guard = 0;
            while (made < CloudCount && guard++ < 50000)
            {
                double a = rng.NextDouble() * Math.PI * 2;
                double r = 0.7 + Math.Sqrt(rng.NextDouble()) * 0.75;
                var p = new Point(Math.Cos(a) * r * shape.Aspect * 1.15, Math.Sin(a) * r * 1.05);
                if (Inside(p)) continue;
                shape.Cloud[made] = p;
                shape.Size[made] = rng.NextDouble();
                made++;
            }

            for (int i = 0; i < CloudCount; i++)
            {
                if (shape.Nodes.Length > 0)
                {
                    (int n1, int n2) = NearestTwo(shape.Nodes, shape.Cloud[i], -1);
                    shape.BrainLinks.Add((i, n1));
                    if (n2 >= 0 && rng.NextDouble() < 0.6) shape.BrainLinks.Add((i, n2));
                }
                (int c1, int c2) = NearestTwo(shape.Cloud, shape.Cloud[i], i);
                foreach (int c in new[] { c1, c2 })
                {
                    if (c < 0 || (c < i && Contains(shape.CloudLinks, c, i))) continue;
                    if (Dist(shape.Cloud[i], shape.Cloud[c]) < 0.5) shape.CloudLinks.Add((i, c));
                }
            }
            return shape;
        }

        /// <summary>Красная копия картинки для сбоя (прозрачность та же).</summary>
        private static BitmapSource Tint(BitmapSource src)
        {
            int w = src.PixelWidth, h = src.PixelHeight, stride = w * 4;
            var px = new byte[stride * h];
            src.CopyPixels(px, stride, 0);
            for (int i = 0; i < px.Length; i += 4)
            {
                double l = px[i + 2] * 0.3 + px[i + 1] * 0.59 + px[i] * 0.11;
                px[i + 2] = (byte)Math.Min(255, l * 1.6);
                px[i + 1] = (byte)(l * 0.35);
                px[i] = (byte)(l * 0.45);
            }
            var red = BitmapSource.Create(w, h, src.DpiX, src.DpiY, PixelFormats.Bgra32, null, px, stride);
            red.Freeze();
            return red;
        }

        private static bool Contains(List<(int A, int B)> links, int a, int b)
        {
            foreach (var l in links) if ((l.A == a && l.B == b) || (l.A == b && l.B == a)) return true;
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
