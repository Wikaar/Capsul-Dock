using System;

namespace CapsulDock.Services;

/// <summary>Режим киберпанк-оформления Капс-экрана — по фазе ядра Капсуля.</summary>
public enum CapsHudMode
{
    Idle,
    Listening,
    Thinking,
    Speaking,
    Error,
}

/// <summary>Цвет без WPF (тесты гоняются без окна).</summary>
public readonly record struct HudRgb(byte R, byte G, byte B);

/// <summary>Как выглядит режим: два неоновых цвета, видео ядра, подпись и скорость анимаций.</summary>
public readonly record struct HudLook(HudRgb Accent, HudRgb Accent2, string Video, string Label, double Speed);

/// <summary>
/// Киберпанк-оформление Капс-экрана — чистая логика без WPF: какое видео ядра крутить, в какой цвет
/// перекрасить интерфейс и что написать в статусе. Ожидание — синий неон, слушаю — бело-голубой,
/// говорю — красный неон.
/// </summary>
public static class CapsHudLook
{
    public const string StyleCyber = "cyber";
    public const string StyleSpace = "space";

    public const string VideoIdle = "idle.mp4";
    public const string VideoListen = "listen.mp4";
    public const string VideoSpeak = "speak.mp4";

    /// <summary>
    /// Откуда повторять ролик (секунды). Ролики склеены так, что конец плавно перетекает в эту точку, — ядро не
    /// гаснет и не дёргается на стыке. Начало «слушаю» и «говорю» — переход из ожидания, он играет один раз.
    /// </summary>
    public static double LoopStart(string video) => video switch
    {
        VideoListen => 3.2,
        VideoSpeak => 1.7,
        _ => 0.6,
    };

    /// <summary>Перескакивать к началу петли чуть раньше конца файла — до того, как плеер дойдёт до пустого кадра.</summary>
    public const double LoopLead = 0.08;

    /// <summary>Видео ядра лежат рядом с программой в этой папке.</summary>
    public static readonly string[] VideoFolder = { "Assets", "CapsCore" };

    /// <summary>Пустое или незнакомое значение — новое оформление (киберпанк); «space» — прежний космос.</summary>
    public static bool IsCyber(string? style) =>
        !string.Equals(style?.Trim(), StyleSpace, StringComparison.OrdinalIgnoreCase);

    public static HudLook For(CapsHudMode mode) => mode switch
    {
        CapsHudMode.Listening => new(new(0xDF, 0xF9, 0xFF), new(0x3F, 0xB6, 0xFF), VideoListen, "КАПСУЛЬ: СЛУШАЮ", 2.2),
        CapsHudMode.Thinking => new(new(0xC8, 0xEE, 0xFF), new(0x5A, 0x8C, 0xFF), VideoListen, "КАПСУЛЬ: ДУМАЮ", 1.6),
        CapsHudMode.Speaking => new(new(0xFF, 0x1F, 0x4B), new(0xFF, 0x6A, 0x00), VideoSpeak, "КАПСУЛЬ: ГОВОРЮ", 2.8),
        CapsHudMode.Error => new(new(0xFF, 0x1F, 0x4B), new(0x7A, 0x00, 0x18), VideoIdle, "КАПСУЛЬ: СБОЙ", 0.6),
        _ => new(new(0x00, 0xE5, 0xFF), new(0x00, 0x66, 0xFF), VideoIdle, "КАПСУЛЬ: ОЖИДАНИЕ", 1.0),
    };

    /// <summary>
    /// Буквы с тонкими пробелами между ними — разрядка, как у неоновых вывесок
    /// (в WPF нет межбуквенного интервала). Обычный пробел становится шире.
    /// </summary>
    public static string Spaced(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var sb = new System.Text.StringBuilder(text.Length * 2);
        for (int i = 0; i < text.Length; i++)
        {
            if (i > 0) sb.Append('\u2009');
            sb.Append(text[i] == ' ' ? "\u2002" : text[i].ToString());
        }
        return sb.ToString();
    }
}
