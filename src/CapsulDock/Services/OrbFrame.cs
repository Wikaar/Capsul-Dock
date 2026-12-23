using System;

namespace CapsulDock.Services;

/// <summary>
/// Готовый кадр шарика в пикселях, без WPF: тело с кругами под шеей (считается один раз на размер), голова
/// (<see cref="OrbRaster"/>), линия речи и полоска по краю. Формы, цвета и ширины — из макета (drawOrb).
/// Прозрачное окно WPF пересобирало бы кадр в десятки раз дороже.
/// </summary>
public sealed class OrbFrame
{
    /// <summary>Поле вокруг круга под тень, в долях радиуса.</summary>
    public const double ShadowHalo = .17;

    private static readonly (double X, double Y)[] Specks =
    {
        (-.66, -.33), (.6, -.44), (.68, -.05), (.52, .1), (.38, -.46), (-.5, .02), (-.42, -.6),
        (.74, .22), (-.74, .12), (.45, .02), (-.36, .1), (.3, .74), (-.3, .78), (.05, .84),
    };

    private readonly record struct Stop(double At, double R, double G, double B, double A = 1);
    private static readonly Stop[] StripColors = { new(0, 64, 156, 255), new(.55, 122, 120, 255), new(1, 196, 104, 255) };
    private static readonly Stop[] LineColors =
        { new(0, 120, 190, 255, 0), new(.18, 150, 205, 255), new(.5, 240, 244, 255), new(.82, 214, 170, 255), new(1, 200, 140, 255, 0) };

    private readonly OrbRaster _raster = new();
    private byte[] _still = Array.Empty<byte>();
    private double _radius;

    /// <summary>Пиксели BGRA с умноженной прозрачностью, <see cref="Size"/>×<see cref="Size"/>, центр круга — в середине.</summary>
    public byte[] Pixels { get; private set; } = Array.Empty<byte>();
    public int Size { get; private set; }

    /// <summary>Сторона квадрата для круга: сам круг и поле под свечение полоски.</summary>
    public static int SizeFor(double diameter) => 2 * (int)Math.Ceiling(diameter / 2 * 1.045 + 1);

    public void Draw(double diameter, OrbMotion motion)
    {
        double r = diameter / 2;
        int size = SizeFor(diameter);
        if (size != Size || r != _radius)
        {
            Size = size;
            _radius = r;
            if (Pixels.Length != size * size * 4)
            {
                Pixels = new byte[size * size * 4];
                _still = new byte[size * size * 4];
            }
            else Array.Clear(_still);
            DrawStill(_still, size, r);
        }
        Buffer.BlockCopy(_still, 0, Pixels, 0, _still.Length);
        _raster.DrawOver(Pixels, size, r, motion);
        DrawLine(Pixels, size, r, motion);
        DrawStrip(Pixels, size, r, motion);
    }

    /// <summary>Мягкая тень отдельным кадром: её окно пропускает щелчки, поэтому за кругом шарик мыши не мешает.</summary>
    public static byte[] Shadow(double diameter, out int size)
    {
        double r = diameter / 2, sigma = r * .05;
        size = 2 * (int)Math.Ceiling(r * (1 + ShadowHalo) + 1);
        var px = new byte[size * size * 4];
        double mid = size / 2.0;
        for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
            {
                double dx = i + .5 - mid, dy = j + .5 - mid - r * .02, d = Math.Sqrt(dx * dx + dy * dy);
                if (d > r * (1 + ShadowHalo - .02)) continue;
                // край круга после размытия по Гауссу
                double edge = 1 / (1 + Math.Exp(1.7 * (d - r) / sigma));
                px[(j * size + i) * 4 + 3] = (byte)(.55 * edge * 255 + .5);
            }
        return px;
    }

    private static void DrawStill(byte[] px, int size, double r)
    {
        double mid = size / 2.0;
        for (int j = 0; j < size; j++)
            for (int i = 0; i < size; i++)
            {
                double x = i + .5 - mid, y = j + .5 - mid, d = Math.Sqrt(x * x + y * y);
                if (d > r + .5) continue;
                int at = (j * size + i) * 4;
                double t = Math.Clamp((x + y + 2 * r) / (4 * r), 0, 1);
                Blend(px, at, 24 - 9 * t, 25 - 10 * t, 33 - 8 * t, .97 * Math.Min(1, r + .5 - d));
                Blend(px, at, 130, 134, 170, .28 * Math.Clamp(1 - Math.Abs(d - r + .5), 0, 1));
            }
        // круги под шеей
        Ring(px, size, r, .196, .036, .95, .0085);
        Ring(px, size, r, .312, .056, .75, .0065);
        Ring(px, size, r, .416, .074, .4, .0065);
        double dot = Math.Max(.5, r * .004);
        foreach ((double x, double y) in Specks) OrbRaster.Dot(px, size, mid + x * r, mid + y * r, dot, (150, 150, 215), .35);
    }

    private static void Ring(byte[] px, int size, double r, double rx, double ry, double alpha, double thick)
    {
        rx *= r;
        ry *= r;
        double mid = size / 2.0, cx = mid + r * .012, cy = mid + r * .567, width = Math.Max(.8, r * thick);
        for (int j = (int)(cy - ry - 2); j <= (int)(cy + ry + 2); j++)
            for (int i = (int)(cx - rx - 2); i <= (int)(cx + rx + 2); i++)
            {
                double x = i + .5 - cx, y = j + .5 - cy;
                double f = Math.Sqrt(x * x / (rx * rx) + y * y / (ry * ry));
                if (f < .5) continue;
                double slope = Math.Sqrt(x * x / (rx * rx * rx * rx) + y * y / (ry * ry * ry * ry)) / f;
                double cover = Math.Min(Math.Min(1, width), width / 2 + .5 - Math.Abs(f - 1) / slope);
                if (cover <= 0) continue;
                double t = Math.Clamp((i + .5 - mid + r * .42) / (r * .84), 0, 1);
                Blend(px, (j * size + i) * 4, 60 + 112 * t, 130 - 34 * t, 255, alpha * cover);
            }
    }

    /// <summary>Светящаяся линия при речи: идёт от макушки к основанию шеи по изгибу головы.</summary>
    private static void DrawLine(byte[] px, int size, double r, OrbMotion m)
    {
        if (m.Line < .01) return;
        double mid = size / 2.0, left = (OrbHead.Left(m.LineY) + .006) * r, right = (OrbHead.Right(m.LineY) - .006) * r, y = m.LineY * r, bow = .07 * r;
        if (right - left < 1) return;
        double w1 = Math.Max(1, .075 * r) / 2, w2 = Math.Max(1, .04 * r) / 2, w3 = Math.Max(1, .011 * r) / 2;
        int i0 = Math.Max(0, (int)(mid + left)), i1 = Math.Min(size - 1, (int)(mid + right));
        for (int i = i0; i <= i1; i++)
        {
            double t = Math.Clamp((i + .5 - mid - left) / (right - left), 0, 1), at = y + 2 * t * (1 - t) * bow;
            double slope = 2 * (1 - 2 * t) * bow / (right - left), flat = 1 / Math.Sqrt(1 + slope * slope), reach = (w1 + .5) / flat;
            Stop c = At(LineColors, t);
            int j0 = Math.Max(0, (int)(mid + at - reach)), j1 = Math.Min(size - 1, (int)(mid + at + reach));
            for (int j = j0; j <= j1; j++)
            {
                double d = Math.Abs(j + .5 - mid - at) * flat;
                double a = Layers(d, w1, .1 * m.Line * c.A, w2, .2 * m.Line * c.A, w3, .95 * m.Line * c.A);
                if (a > 0) Blend(px, (j * size + i) * 4, c.R, c.G, c.B, a);
            }
        }
    }

    /// <summary>Ровная полоска по верхнему краю: при речи около полукруга, длина следует за громкостью.</summary>
    private static void DrawStrip(byte[] px, int size, double r, OrbMotion m)
    {
        if (m.Strip < .01) return;
        double half = m.StripHalfAngle, width = r * .04, arc = r - width * .25, glow = Math.Min(1, m.Strip * 1.5), mid = size / 2.0;
        double w1 = width * 1.3, w2 = width * .85, w3 = width * .5, inner = arc - w1 - .5, outer = arc + w1 + .5;
        for (int j = 0; j < size; j++)
        {
            double y = j + .5 - mid;
            if (Math.Abs(y) >= outer) continue;
            // в строке нужны только края круга
            double far = Math.Sqrt(outer * outer - y * y), near = Math.Abs(y) < inner ? Math.Sqrt(inner * inner - y * y) : 0;
            Span((int)(mid - far), (int)(mid - near));
            Span(Math.Max((int)(mid + near), (int)(mid - near) + 1), (int)(mid + far));

            void Span(int from, int to)
            {
                for (int i = Math.Max(0, from); i <= Math.Min(size - 1, to); i++)
                {
                    double x = i + .5 - mid, d = Math.Sqrt(x * x + y * y);
                    double end = (half - Math.Abs(Math.Atan2(x, -y))) * d + .5; // торцы ровные
                    if (end <= 0) continue;
                    double a = Layers(Math.Abs(d - arc), w1, .1 * glow, w2, .2 * glow, w3, glow) * Math.Min(1, end);
                    if (a <= 0) continue;
                    Stop c = At(StripColors, Math.Clamp((x + r) / (2 * r), 0, 1));
                    Blend(px, (j * size + i) * 4, c.R, c.G, c.B, a);
                }
            }
        }
    }

    /// <summary>Прозрачность трёх наложенных обводок одного цвета на расстоянии d от середины.</summary>
    private static double Layers(double d, double w1, double a1, double w2, double a2, double w3, double a3)
    {
        double Clear(double w, double a) => 1 - a * Math.Clamp(w + .5 - d, 0, 1);
        return 1 - Clear(w1, a1) * Clear(w2, a2) * Clear(w3, a3);
    }

    private static Stop At(Stop[] stops, double t)
    {
        int n = 1;
        while (n < stops.Length - 1 && t > stops[n].At) n++;
        Stop a = stops[n - 1], b = stops[n];
        double k = Math.Clamp((t - a.At) / (b.At - a.At), 0, 1);
        return new Stop(t, a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k, a.A + (b.A - a.A) * k);
    }

    private static void Blend(byte[] px, int at, double r, double g, double b, double alpha)
    {
        double rest = 1 - alpha;
        px[at] = (byte)(b * alpha + px[at] * rest + .5);
        px[at + 1] = (byte)(g * alpha + px[at + 1] * rest + .5);
        px[at + 2] = (byte)(r * alpha + px[at + 2] * rest + .5);
        px[at + 3] = (byte)(255 * alpha + px[at + 3] * rest + .5);
    }
}
