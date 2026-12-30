using System;

namespace CapsulDock.Services;

/// <summary>Прямоугольник экрана в физических пикселях (без WPF, чтобы правила проверялись тестами).</summary>
public readonly record struct ScreenBox(double Left, double Top, double Width, double Height)
{
    public double Right => Left + Width;
    public double Bottom => Top + Height;
}

/// <summary>Где встаёт панель Капсулы относительно дока.</summary>
public static class DockPanelRules
{
    /// <summary>
    /// По центру глаз, над полкой дока. Док вверху монитора — под полкой. За рабочую область панель не выходит.
    /// </summary>
    public static (double X, double Y) Place(ScreenBox anchor, ScreenBox work, double width, double height, double gap)
    {
        double x = anchor.Left + anchor.Width / 2 - width / 2;
        x = Math.Clamp(x, work.Left + gap, Math.Max(work.Left + gap, work.Right - width - gap));
        bool below = anchor.Top + anchor.Height / 2 < work.Top + work.Height / 2;
        double y = below ? anchor.Bottom + gap : anchor.Top - gap - height;
        y = Math.Clamp(y, work.Top + gap, Math.Max(work.Top + gap, work.Bottom - height - gap));
        return (x, y);
    }
}
