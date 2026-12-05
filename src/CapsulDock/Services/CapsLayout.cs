using System;
using System.Collections.Generic;

namespace CapsulDock.Services;

/// <summary>Настройки Капс-экрана: включён ли, на каком мониторе, где стоят виджеты.</summary>
public sealed class CapsScreenConfig
{
    public bool Enabled { get; set; }
    /// <summary>Имя устройства монитора (MonitorInfo.Device), напр. \\.\DISPLAY2.</summary>
    public string? Device { get; set; }
    /// <summary>Аппаратный ID монитора — не меняется, если Windows перенумерует выходы DISPLAYn.</summary>
    public string? DeviceId { get; set; }
    public List<CapsWidgetPlacement> Widgets { get; set; } = CapsLayout.Default();
}

/// <summary>Виджет на Капс-экране. X/Y — левый верхний угол в долях экрана (0…1).</summary>
public sealed class CapsWidgetPlacement
{
    public string Kind { get; set; } = "";
    public double X { get; set; }
    public double Y { get; set; }
    public bool Locked { get; set; }
}

/// <summary>Раскладка виджетов Капс-экрана — чистая логика без WPF.</summary>
public static class CapsLayout
{
    public const double CenterX = 0.42, CenterY = 0.40;

    /// <summary>Стартовая раскладка: погода слева сверху, система справа, музыка снизу.</summary>
    public static List<CapsWidgetPlacement> Default() => new()
    {
        new CapsWidgetPlacement { Kind = "weather", X = 0.03, Y = 0.06 },
        new CapsWidgetPlacement { Kind = "system", X = 0.78, Y = 0.06 },
        new CapsWidgetPlacement { Kind = "music", X = 0.40, Y = 0.78 },
    };

    /// <summary>Добавить вид в центр. Один вид — один раз: если уже стоит, false.</summary>
    public static bool TryAdd(List<CapsWidgetPlacement> list, string kind, out CapsWidgetPlacement placed)
    {
        placed = list.Find(p => p.Kind == kind)!;
        if (placed != null) return false;
        placed = new CapsWidgetPlacement { Kind = kind, X = CenterX, Y = CenterY };
        list.Add(placed);
        return true;
    }

    public static bool Remove(List<CapsWidgetPlacement> list, string kind) =>
        list.RemoveAll(p => p.Kind == kind) > 0;

    /// <summary>Сдвинуть виджет (размер в долях экрана) так, чтобы он целиком был в 0…1.</summary>
    public static (double X, double Y) Clamp(double x, double y, double wFrac, double hFrac)
    {
        static double C(double v, double size)
        {
            double max = Math.Max(0, 1 - size);
            if (double.IsNaN(v)) return 0;
            return Math.Min(Math.Max(v, 0), max);
        }
        return (C(x, wFrac), C(y, hFrac));
    }
}

/// <summary>Виджеты рабочего стола и Капс-экран: прятать ли виджет — чистая логика.</summary>
public static class CapsDesktopWidgets
{
    /// <summary>
    /// true — спрятать, false — показать, null — не трогать: режим включён, но монитор экрана
    /// отключён или уснул (иначе виджеты переедут на рабочий монитор и потеряют свои места).
    /// </summary>
    public static bool? ShouldHide(bool enabled, bool monitorPresent, bool onCapsMonitor)
    {
        if (!enabled) return false;
        if (!monitorPresent) return null;
        return onCapsMonitor;
    }
}

/// <summary>Поиск монитора Капс-экрана: сначала по аппаратному ID, иначе по имени устройства.</summary>
public static class CapsMonitorMatch
{
    /// <summary>
    /// Имя устройства нужного монитора или null. Если ID сохранён и ID мониторов известны, а такого нет —
    /// монитор отключён: null, даже если его старое имя DISPLAYn досталось другому (рабочему) монитору.
    /// </summary>
    public static string? Find(IReadOnlyList<(string Device, string? Id)> monitors, string? device, string? deviceId)
    {
        if (string.IsNullOrEmpty(device) && string.IsNullOrEmpty(deviceId)) return null;
        bool idsKnown = false;
        foreach (var m in monitors) idsKnown |= !string.IsNullOrEmpty(m.Id);
        if (!string.IsNullOrEmpty(deviceId) && idsKnown)
        {
            foreach (var m in monitors)
                if (string.Equals(m.Id, deviceId, StringComparison.OrdinalIgnoreCase)) return m.Device;
            return null;
        }
        foreach (var m in monitors)
            if (m.Device == device) return m.Device;
        return null;
    }
}
