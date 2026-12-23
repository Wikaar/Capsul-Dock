using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CapsulDock.Services;

namespace CapsulDock.Controls;

/// <summary>
/// Рисует шарик по макету (orb.js): тёмный круг с тенью, круги под шеей, точечная голова (<see cref="OrbRaster"/>),
/// светящаяся линия речи и полоска по краю. Все размеры — в физических пикселях, поэтому точки не мылятся при любом масштабе.
/// </summary>
public sealed class OrbView : FrameworkElement
{
    /// <summary>Поле вокруг круга в долях радиуса: сюда попадают тень и свечение полоски.</summary>
    public const double Halo = .17;

    private static readonly (double X, double Y)[] Specks =
    {
        (-.66, -.33), (.6, -.44), (.68, -.05), (.52, .1), (.38, -.46), (-.5, .02), (-.42, -.6),
        (.74, .22), (-.74, .12), (.45, .02), (-.36, .1), (.3, .74), (-.3, .78), (.05, .84),
    };
    private static readonly Brush Body = Frozen(new LinearGradientBrush(Color.FromArgb(247, 24, 25, 33), Color.FromArgb(247, 15, 15, 25), 45));
    private static readonly Brush Rim = Frozen(new SolidColorBrush(Color.FromArgb(71, 130, 134, 170)));
    private static readonly Brush Speck = Frozen(new SolidColorBrush(Color.FromArgb(89, 150, 150, 215)));
    private static readonly Brush Shadow = BuildShadow();

    private readonly OrbRaster _raster = new();
    private WriteableBitmap? _head;
    private byte[] _pixels = Array.Empty<byte>();
    private double _cx, _cy, _r, _scale = 1;
    private OrbMotion? _motion;

    public OrbView()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.NearestNeighbor);
    }

    /// <summary>Новый кадр: круг диаметром <paramref name="size"/> с левым верхним углом в (x, y) внутри окна.</summary>
    public void Show(OrbMotion motion, double x, double y, double size, double scale)
    {
        _motion = motion;
        _scale = scale;
        _r = size / 2;
        int side = Math.Max(2, (int)Math.Ceiling(size));
        x = Math.Round(x);
        y = Math.Round(y);
        _cx = x + side / 2.0;
        _cy = y + side / 2.0;
        if (_head == null || _head.PixelWidth != side)
        {
            _head = new WriteableBitmap(side, side, 96, 96, PixelFormats.Pbgra32, null);
            if (_pixels.Length < side * side * 4) _pixels = new byte[side * side * 4];
        }
        _raster.Draw(_pixels, side, _r, motion);
        _head.WritePixels(new Int32Rect(0, 0, side, side), _pixels, side * 4, 0);
        InvalidateVisual();
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters p)
    {
        double dx = p.HitPoint.X * _scale - _cx, dy = p.HitPoint.Y * _scale - _cy;
        return dx * dx + dy * dy <= _r * _r ? new PointHitTestResult(this, p.HitPoint) : null;
    }

    protected override void OnRender(DrawingContext dc)
    {
        if (_motion is not { } m || _head == null || _r < 1) return;
        double r = _r;
        dc.PushTransform(new ScaleTransform(1 / _scale, 1 / _scale));
        dc.PushTransform(new TranslateTransform(_cx, _cy));
        var zero = new Point();

        dc.DrawEllipse(Shadow, null, new Point(0, r * .02), r * (1 + Halo - .02), r * (1 + Halo - .02));
        dc.DrawEllipse(Body, null, zero, r, r);
        dc.DrawEllipse(null, new Pen(Rim, 1), zero, r - .5, r - .5);
        DrawBase(dc, r);
        double half = _head.PixelWidth / 2.0;
        dc.DrawImage(_head, new Rect(-half, -half, _head.PixelWidth, _head.PixelWidth));
        DrawLine(dc, r, m);
        DrawStrip(dc, r, m);

        dc.Pop();
        dc.Pop();
    }

    /// <summary>Тонкие круги под шеей и редкие точки фона.</summary>
    private static void DrawBase(DrawingContext dc, double r)
    {
        LinearGradientBrush color = Across(-r * .42, r * .42, (0, Color.FromRgb(60, 130, 255)), (1, Color.FromRgb(172, 96, 255)));
        var center = new Point(r * .012, r * .567);
        void Ring(double rx, double ry, double alpha, double width)
        {
            dc.PushOpacity(alpha);
            dc.DrawEllipse(null, new Pen(color, Math.Max(.8, r * width)), center, r * rx, r * ry);
            dc.Pop();
        }
        Ring(.196, .036, .95, .0085);
        Ring(.312, .056, .75, .0065);
        Ring(.416, .074, .4, .0065);
        double dot = Math.Max(.5, r * .004);
        foreach ((double x, double y) in Specks) dc.DrawEllipse(Speck, null, new Point(x * r, y * r), dot, dot);
    }

    /// <summary>Светящаяся линия при речи: идёт от макушки к основанию шеи по изгибу головы.</summary>
    private static void DrawLine(DrawingContext dc, double r, OrbMotion m)
    {
        if (m.Line < .01) return;
        double y = m.LineY, left = OrbHead.Left(y) + .006, right = OrbHead.Right(y) - .006;
        if (right <= left) return;
        LinearGradientBrush color = Across(left * r, right * r, (0, Color.FromArgb(0, 120, 190, 255)), (.18, Color.FromRgb(150, 205, 255)),
            (.5, Color.FromRgb(240, 244, 255)), (.82, Color.FromRgb(214, 170, 255)), (1, Color.FromArgb(0, 200, 140, 255)));
        var path = new StreamGeometry();
        using (StreamGeometryContext g = path.Open())
        {
            g.BeginFigure(new Point(left * r, y * r), false, false);
            g.QuadraticBezierTo(new Point((left + right) / 2 * r, (y + .07) * r), new Point(right * r, y * r), true, false);
        }
        path.Freeze();
        foreach ((double width, double alpha) in new[] { (.075, .1), (.04, .2), (.011, .95) })
        {
            dc.PushOpacity(alpha * m.Line);
            dc.DrawGeometry(null, new Pen(color, Math.Max(1, width * r)) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round }, path);
            dc.Pop();
        }
    }

    /// <summary>Ровная полоска по верхнему краю: при речи около полукруга, длина следует за громкостью.</summary>
    private static void DrawStrip(DrawingContext dc, double r, OrbMotion m)
    {
        if (m.Strip < .01) return;
        double half = m.StripHalfAngle, width = r * .04, at = r - width * .25, glow = Math.Min(1, m.Strip * 1.5);
        LinearGradientBrush color = Across(-r, r, (0, Color.FromRgb(64, 156, 255)), (.55, Color.FromRgb(122, 120, 255)), (1, Color.FromRgb(196, 104, 255)));
        double x = Math.Sin(half) * at, y = -Math.Cos(half) * at;
        var arc = new StreamGeometry();
        using (StreamGeometryContext g = arc.Open())
        {
            g.BeginFigure(new Point(-x, y), false, false);
            g.ArcTo(new Point(x, y), new Size(at, at), 0, half > Math.PI / 2, SweepDirection.Clockwise, true, false);
        }
        arc.Freeze();
        foreach ((double k, double alpha) in new[] { (2.6, .1), (1.7, .2), (1.0, 1.0) })
        {
            dc.PushOpacity(glow * alpha);
            dc.DrawGeometry(null, new Pen(color, width * k), arc);
            dc.Pop();
        }
    }

    private static LinearGradientBrush Across(double from, double to, params (double At, Color Color)[] stops)
    {
        var b = new LinearGradientBrush { MappingMode = BrushMappingMode.Absolute, StartPoint = new Point(from, 0), EndPoint = new Point(to, 0) };
        foreach ((double at, Color c) in stops) b.GradientStops.Add(new GradientStop(c, at));
        b.Freeze();
        return b;
    }

    /// <summary>Мягкая тень без эффекта размытия: он пересчитывался бы на каждом кадре.</summary>
    private static Brush BuildShadow()
    {
        const double outer = 1 + Halo - .02, sigma = .05;
        var b = new RadialGradientBrush();
        for (int i = 0; i <= 16; i++)
        {
            double at = .85 + (outer - .85) * i / 16, z = (at - 1) / sigma;
            double edge = 1 / (1 + Math.Exp(1.7 * z)); // близко к размытому краю
            if (i == 16) edge = 0;
            b.GradientStops.Add(new GradientStop(Color.FromArgb((byte)(.55 * edge * 255), 0, 0, 0), at / outer));
        }
        return Frozen(b);
    }

    private static Brush Frozen(Brush b)
    {
        b.Freeze();
        return b;
    }
}
