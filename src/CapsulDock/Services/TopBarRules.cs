using System;
using System.Globalization;

namespace CapsulDock.Services;

/// <summary>Куда поставить окно из меню «Окно».</summary>
public enum WindowPlace { Fill, Left, Right, Top, Bottom, TopLeft, TopRight, BottomLeft, BottomRight, Center }

/// <summary>Правила верхней панели без окон и Windows: подписи меню, часы, батарея, расположение окон.</summary>
public static class TopBarRules
{
    private static readonly CultureInfo Ru = CultureInfo.GetCultureInfo("ru-RU");

    /// <summary>«&amp;Сохранить\tCtrl+S» → «Сохранить» и «Ctrl+S». «&amp;&amp;» — настоящий амперсанд.</summary>
    public static (string text, string gesture) MenuText(string? raw)
    {
        raw ??= "";
        string gesture = "";
        int tab = raw.IndexOfAny(new[] { '\t', '\b' });
        if (tab >= 0)
        {
            gesture = raw[(tab + 1)..].Trim();
            raw = raw[..tab];
        }
        var sb = new System.Text.StringBuilder(raw.Length);
        for (int i = 0; i < raw.Length; i++)
        {
            if (raw[i] == '&')
            {
                if (i + 1 >= raw.Length || raw[i + 1] != '&') continue;
                i++;
            }
            sb.Append(raw[i]);
        }
        string text = sb.ToString().Trim();
        // «Файл(F)» в азиатских и некоторых других программах: буква в скобках — это подчёркнутая клавиша
        if (text.Length > 3 && text[^1] == ')' && text[^3] == '(' && raw.Contains("(&")) text = text[..^3].TrimEnd();
        return (text, gesture);
    }

    /// <summary>В меню WPF «_» подчёркивает букву; чтобы увидеть сам знак, его удваивают.</summary>
    public static string Escape(string text) => text.Replace("_", "__");

    public static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    /// <summary>«Вт 22 дек  16:46», как в macOS.</summary>
    public static string Clock(DateTime now, bool date, bool seconds)
    {
        string time = now.ToString(seconds ? "HH:mm:ss" : "HH:mm", Ru);
        if (!date) return time;
        string day = Ru.DateTimeFormat.GetAbbreviatedDayName(now.DayOfWeek);
        // у «мая» сокращение совпадает с полным, у остальных бывает точка в конце
        string month = Ru.DateTimeFormat.AbbreviatedMonthGenitiveNames[now.Month - 1].TrimEnd('.');
        return $"{char.ToUpper(day[0], Ru)}{day[1..]} {now.Day} {month}  {time}";
    }

    /// <summary>Значок батареи Segoe MDL2: пустая … полная, отдельный ряд — на зарядке.</summary>
    public static string BatteryGlyph(int percent, bool charging)
    {
        int step = Math.Clamp((int)Math.Round(percent / 10.0), 0, 10);
        int code = charging
            ? step == 10 ? 0xEA93 : step == 9 ? 0xE83E : 0xE85A + step
            : step == 10 ? 0xE83F : 0xE850 + step;
        return ((char)code).ToString();
    }

    public static string VolumeGlyph(double? volume, bool muted) =>
        volume == null || muted || volume == 0 ? "\uE74F" : volume < 34 ? "\uE993" : volume < 67 ? "\uE994" : "\uE995";

    /// <summary>Место окна в рабочей области монитора.</summary>
    public static (int x, int y, int w, int h) Place(WindowPlace place, int left, int top, int width, int height, int ownWidth, int ownHeight)
    {
        int halfW = width / 2, halfH = height / 2;
        return place switch
        {
            WindowPlace.Left => (left, top, halfW, height),
            WindowPlace.Right => (left + halfW, top, width - halfW, height),
            WindowPlace.Top => (left, top, width, halfH),
            WindowPlace.Bottom => (left, top + halfH, width, height - halfH),
            WindowPlace.TopLeft => (left, top, halfW, halfH),
            WindowPlace.TopRight => (left + halfW, top, width - halfW, halfH),
            WindowPlace.BottomLeft => (left, top + halfH, halfW, height - halfH),
            WindowPlace.BottomRight => (left + halfW, top + halfH, width - halfW, height - halfH),
            WindowPlace.Center => Center(left, top, width, height, Math.Min(ownWidth, width), Math.Min(ownHeight, height)),
            _ => (left, top, width, height),
        };
    }

    private static (int, int, int, int) Center(int left, int top, int width, int height, int w, int h) =>
        (left + (width - w) / 2, top + (height - h) / 2, w, h);

    /// <summary>У программы уже есть своё меню «Окно» — своё второе не добавляем.</summary>
    public static bool IsWindowMenu(string text) =>
        text.Equals("Окно", StringComparison.OrdinalIgnoreCase) || text.Equals("Окна", StringComparison.OrdinalIgnoreCase)
        || text.Equals("Window", StringComparison.OrdinalIgnoreCase) || text.Equals("Fenster", StringComparison.OrdinalIgnoreCase);
}
