using System;

namespace CapsulDock.Services;

/// <summary>«Жидкое стекло» дока и виджетов. Доли — от 0 до 1.</summary>
public sealed class GlassConfig
{
    public bool Enabled { get; set; }
    public bool Dock { get; set; } = true;
    public bool Widgets { get; set; } = true;
    /// <summary>Насколько край гнёт картинку.</summary>
    public double Bend { get; set; } = 0.5;
    /// <summary>Насколько стекло тёмное: чем больше, тем легче читать текст.</summary>
    public double Tint { get; set; } = 0.45;
    /// <summary>Матовость.</summary>
    public double Frost { get; set; } = 0.3;
    public double Glare { get; set; } = 0.55;
}

/// <summary>Как лежат обои (числа — из Windows).</summary>
public enum WallpaperFit
{
    Center = 0,
    Tile = 1,
    Stretch = 2,
    Fit = 3,
    Fill = 4,
    /// <summary>Одна картинка на все мониторы.</summary>
    Span = 5,
}

/// <summary>Чистые расчёты стекла: где на экране обои и какие числа уходят в шейдер.</summary>
public static class GlassRules
{
    /// <summary>Прямоугольник экрана, который занимает картинка обоев (у мозаики — первая плитка).</summary>
    /// <param name="monitor">Монитор; для <see cref="WallpaperFit.Span"/> — все мониторы вместе.</param>
    public static ScreenBox Image(WallpaperFit fit, ScreenBox monitor, double width, double height)
    {
        if (width <= 0 || height <= 0 || fit == WallpaperFit.Stretch) return monitor;
        if (fit == WallpaperFit.Tile) return new ScreenBox(monitor.Left, monitor.Top, width, height);
        double kx = monitor.Width / width, ky = monitor.Height / height;
        double k = fit switch
        {
            WallpaperFit.Center => 1,
            WallpaperFit.Fit => Math.Min(kx, ky),
            _ => Math.Max(kx, ky),
        };
        double w = width * k, h = height * k;
        return new ScreenBox(monitor.Left + (monitor.Width - w) / 2, monitor.Top + (monitor.Height - h) / 2, w, h);
    }

    /// <summary>Ширина закруглённого края и сдвиг картинки на нём: у низкого элемента край уже, чтобы середина осталась плоской.</summary>
    public static (double Rim, double Bend) Lens(double width, double height, double bend)
    {
        double rim = Math.Clamp(Math.Min(width, height) * 0.3, 4, 26);
        return (rim, rim * 2.4 * Share(bend));
    }

    public static double FrostRadius(double frost) => 7 * Share(frost);

    /// <summary>Совсем прозрачным стекло не бывает: белый текст на светлых обоях пропал бы.</summary>
    public static double TintAlpha(double tint) => 0.12 + 0.76 * Share(tint);

    private static double Share(double v) => double.IsFinite(v) ? Math.Clamp(v, 0, 1) : 0.5;
}
