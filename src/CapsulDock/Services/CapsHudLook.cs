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

    /// <summary>
    /// Неоновый фон Капс-экрана (город, мокрая улица, стойка под ядро) — картинка оригинального дизайна в трёх
    /// цветах. Ожидание — синий, слушаю и думаю — бело-голубой, говорю и сбой — красный.
    /// </summary>
    public static string PlateFile(CapsHudMode mode) => mode switch
    {
        CapsHudMode.Listening or CapsHudMode.Thinking => "plate-listen.jpg",
        CapsHudMode.Speaking or CapsHudMode.Error => "plate-speak.jpg",
        _ => "plate-idle.jpg",
    };

    public static readonly string[] PlateFiles = { "plate-idle.jpg", "plate-listen.jpg", "plate-speak.jpg" };

    /// <summary>Размер картинки фона: по нему считаются стойка, ядро и рамка статуса.</summary>
    public const double PlateWidth = 1280, PlateHeight = 720;
    /// <summary>Центр ядра над стойкой и размер квадрата видео — в точках картинки фона.</summary>
    public const double PlateCoreX = 640, PlateCoreY = 285, PlateCoreSize = 540;
    /// <summary>Рамка статуса под стойкой (центр) и эквалайзеры по бокам от неё — в точках картинки фона.</summary>
    public const double PlateStatusX = 632, PlateStatusY = 625, PlateBarsLeftX = 403, PlateBarsRightX = 858;

    /// <summary>Картинка растягивается на экран с обрезкой краёв (как обои «Заполнение»): масштаб и сдвиг.</summary>
    public static (double Scale, double OffsetX, double OffsetY) PlateFit(double screenW, double screenH)
    {
        double k = Math.Max(screenW / PlateWidth, screenH / PlateHeight);
        return (k, (screenW - PlateWidth * k) / 2, (screenH - PlateHeight * k) / 2);
    }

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
