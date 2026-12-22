using System;

namespace CapsulDock.Services;

/// <summary>Прямоугольник в физических пикселях для расчёта эффекта сворачивания.</summary>
public readonly record struct GenieBox(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>Одна строка сетки окна: где её левый и правый края и на какой она высоте.</summary>
public readonly record struct GenieRow(double Left, double Right, double Y);

/// <summary>
/// Форма окна в каждый момент сворачивания в значок дока. Окно режется на горизонтальные строки;
/// t = 0 — окно на своём месте, t = 1 — целиком в значке. Разворачивание — то же самое от 1 к 0.
/// </summary>
public static class GenieMath
{
    /// <summary>«Джинн», как в macOS: сначала низ окна сужается к значку, потом окно стекает в него.</summary>
    public const string Genie = "genie";
    /// <summary>«Уменьшение»: окно просто уменьшается к значку.</summary>
    public const string Scale = "scale";
    /// <summary>Обычная анимация Windows.</summary>
    public const string None = "none";

    public static bool Enabled(string? effect) => effect is Genie or Scale;

    /// <param name="v">Место строки в окне: 0 — верх, 1 — низ.</param>
    public static GenieRow Row(string effect, double t, double v, GenieBox window, GenieBox icon)
    {
        t = Math.Clamp(t, 0, 1);
        v = Math.Clamp(v, 0, 1);
        return effect == Scale ? ScaleRow(t, v, window, icon) : GenieRowAt(t, v, window, icon);
    }

    private static GenieRow ScaleRow(double t, double v, GenieBox w, GenieBox i)
    {
        double e = Smooth(t);
        double top = Lerp(w.Top, i.Top, e), bottom = Lerp(w.Bottom, i.Bottom, e);
        return new GenieRow(Lerp(w.Left, i.Left, e), Lerp(w.Right, i.Right, e), Lerp(top, bottom, v));
    }

    private static GenieRow GenieRowAt(double t, double v, GenieBox w, GenieBox i)
    {
        // док над окном (панель передвинули наверх) — та же картина, отражённая по вертикали
        if ((i.Top + i.Bottom) / 2 < (w.Top + w.Bottom) / 2)
        {
            GenieRow m = GenieRowAt(t, 1 - v, Flip(w), Flip(i));
            return m with { Y = -m.Y };
        }
        double bend = Smooth(t / 0.45);          // бока изгибаются к значку
        double slide = Smooth((t - 0.2) / 0.8);  // окно стекает вниз
        double target = (i.Top + i.Bottom) / 2;
        double y = Lerp(w.Top, w.Bottom, v) + slide * (target - w.Top);
        // ниже значка ничего не рисуем: дошедшие до него строки уже «внутри»
        double floor = Math.Max(target, Lerp(w.Bottom, target, bend));
        y = Math.Min(y, floor);
        double span = Math.Max(1, target - w.Top);
        double p = Smooth((y - w.Top) / span) * bend;
        return new GenieRow(Lerp(w.Left, i.Left, p), Lerp(w.Right, i.Right, p), y);
    }

    private static GenieBox Flip(GenieBox b) => new(b.Left, -b.Bottom, b.Right, -b.Top);

    private static double Lerp(double a, double b, double t) => a + (b - a) * t;

    /// <summary>Плавный разгон и торможение; вне 0…1 — края.</summary>
    public static double Smooth(double t)
    {
        t = Math.Clamp(t, 0, 1);
        return t * t * (3 - 2 * t);
    }
}
