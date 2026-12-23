using System;

namespace CapsulDock.Services;

/// <summary>
/// Рисует точки головы прямо в пиксели. Точек около шести тысяч на кадр: через фигуры WPF это заметно грузит процессор,
/// а так кадр занимает доли миллисекунды. Цвета и яркость — из макета (drawHead).
/// </summary>
public sealed class OrbRaster
{
    private const int Steps = 6, Whites = 5;
    private static readonly (int R, int G, int B)[] Hues =
        { (44, 120, 255), (66, 108, 255), (88, 100, 255), (112, 92, 255), (138, 86, 255), (164, 84, 250) };
    private static readonly (byte R, byte G, byte B)[] Palette = BuildPalette();

    private readonly int[] _first = new int[Palette.Length];
    private readonly int[] _next = new int[Math.Max(OrbHead.Fine.Length, OrbHead.Coarse.Length)];
    private readonly (double X, double Y, double R)[] _dots = new (double, double, double)[Math.Max(OrbHead.Fine.Length, OrbHead.Coarse.Length)];

    /// <summary>Доля плотной головы: до радиуса 105 точек рисуется редкая, после 150 — плотная.</summary>
    public static double FineShare(double radius) => Math.Clamp((radius - 105) / 45, 0, 1);

    private static (byte, byte, byte)[] BuildPalette()
    {
        var colors = new (byte, byte, byte)[Hues.Length * Whites * Steps];
        int n = 0;
        foreach ((int r, int g, int b) in Hues)
            for (int w = 0; w < Whites; w++)
                for (int i = 0; i < Steps; i++)
                {
                    double k = .22 + .78 * i / (Steps - 1), m = w / (Whites - 1.0) * .86;
                    byte Mix(int c, int pale) => (byte)Math.Floor((c * (1 - m) + pale * m) * k + .5);
                    colors[n++] = (Mix(r, 232), Mix(g, 228), Mix(b, 255));
                }
        return colors;
    }

    /// <summary>
    /// Стереть кадр и нарисовать голову: центр шарика — в середине квадрата <paramref name="size"/>×<paramref name="size"/>,
    /// пиксели BGRA с умноженной прозрачностью.
    /// </summary>
    public void Draw(byte[] pixels, int size, double radius, OrbMotion motion)
    {
        Array.Clear(pixels, 0, size * size * 4);
        DrawOver(pixels, size, radius, motion);
    }

    /// <summary>То же поверх готового кадра.</summary>
    public void DrawOver(byte[] pixels, int size, double radius, OrbMotion motion)
    {
        double fine = FineShare(radius);
        if (fine > 0) DrawHead(pixels, size, OrbHead.Fine, radius, motion, fine, radius * .0056);
        if (fine < 1) DrawHead(pixels, size, OrbHead.Coarse, radius, motion, 1 - fine, radius * .0102);
    }

    private static double Bell(double v, double c, double s) => Math.Exp(-((v - c) * (v - c)) / (2 * s * s));

    private void DrawHead(byte[] px, int size, OrbDot[] head, double radius, OrbMotion m, double alpha, double dot)
    {
        double cy = Math.Cos(m.Yaw), sy = Math.Sin(m.Yaw), sp = Math.Sin(m.Pitch), mid = size / 2.0;
        Array.Fill(_first, -1);
        for (int i = head.Length - 1; i >= 0; i--)
        {
            ref readonly OrbDot p = ref head[i];
            double hit = 0;
            if (m.Line >= .001)
            {
                double k = (p.X - .008) / .3, ly = m.LineY + .035 * (1 - Math.Min(1, k * k));
                hit = m.Line * Bell(p.Y, ly, .016);
            }
            double wave = m.Scan >= .001 ? .75 * m.Scan * Bell(p.Y, m.ScanY, .06) * p.Size : 0;
            double b = Math.Min(1, p.Light * (1 - .5 * m.Scan) * (1 - .3 * m.Talk) + hit + wave);
            if (b < .05) continue;
            int hue = Math.Clamp((int)Math.Floor((p.X + .32) / .64 * (Hues.Length - 1) + .5), 0, Hues.Length - 1);
            int white = (int)Math.Floor(Math.Min(1, p.White + hit) * (Whites - 1) + .5);
            int bin = (hue * Whites + white) * Steps + (int)Math.Floor(b * (Steps - 1) + .5);
            _dots[i] = (mid + ((p.X - .008) * cy + p.Z * sy + .008) * radius, mid + (p.Y + p.Z * sp) * radius, dot * p.Size * (.7 + .5 * b));
            _next[i] = _first[bin];
            _first[bin] = i;
        }
        for (int bin = 0; bin < _first.Length; bin++)
            for (int i = _first[bin]; i >= 0; i = _next[i])
                Dot(px, size, _dots[i].X, _dots[i].Y, _dots[i].R, Palette[bin], alpha);
    }

    internal static void Dot(byte[] px, int size, double x, double y, double r, (byte R, byte G, byte B) c, double alpha)
    {
        // край сглажен на пиксель; множитель сохраняет площадь у точек мельче пикселя
        double reach = r + .5, scale = alpha * r * r / (r * r + 1 / 12.0);
        if (r < .5) scale = alpha * 3 * r * r / (reach * reach * reach);
        int x0 = Math.Max(0, (int)Math.Floor(x - reach)), x1 = Math.Min(size - 1, (int)Math.Floor(x + reach));
        int y0 = Math.Max(0, (int)Math.Floor(y - reach)), y1 = Math.Min(size - 1, (int)Math.Floor(y + reach));
        for (int j = y0; j <= y1; j++)
            for (int i = x0; i <= x1; i++)
            {
                double dx = i + .5 - x, dy = j + .5 - y, cover = reach - Math.Sqrt(dx * dx + dy * dy);
                if (cover <= 0) continue;
                int a = (int)(Math.Min(1, cover) * scale * 256), rest = 256 - a, at = (j * size + i) * 4;
                px[at] = (byte)((c.B * a + px[at] * rest) >> 8);
                px[at + 1] = (byte)((c.G * a + px[at + 1] * rest) >> 8);
                px[at + 2] = (byte)((c.R * a + px[at + 2] * rest) >> 8);
                px[at + 3] = (byte)((255 * a + px[at + 3] * rest) >> 8);
            }
    }
}
