using System;
using System.Text.RegularExpressions;

namespace CapsulDock.Services;

/// <summary>Настройки шарика: размер и место.</summary>
public sealed class OrbConfig
{
    /// <summary>Диаметр в дюймах.</summary>
    public double Inches { get; set; } = OrbRules.DefaultInches;
    /// <summary>Угол или центр, где стоит шарик; None — поставили мышью, место в <see cref="X"/> и <see cref="Y"/>.</summary>
    public OrbSpot Spot { get; set; } = OrbSpot.BottomRight;
    /// <summary>Центр шарика в долях рабочей области монитора.</summary>
    public double X { get; set; } = .5;
    public double Y { get; set; } = .5;
    /// <summary>Монитор (аппаратный ID), пусто — основной.</summary>
    public string Monitor { get; set; } = "";
}

/// <summary>Куда «прилип» шарик.</summary>
public enum OrbSpot { None, TopLeft, TopRight, BottomLeft, BottomRight, Center }

/// <summary>О чём попросили шарик.</summary>
public enum OrbAskKind { Smaller, Larger, Normal, Move }

public readonly record struct OrbAsk(OrbAskKind Kind, OrbSpot Spot = OrbSpot.None);

/// <summary>Прямоугольник в физических пикселях.</summary>
public readonly record struct OrbArea(double Left, double Top, double Right, double Bottom)
{
    public double Width => Right - Left;
    public double Height => Bottom - Top;
}

/// <summary>Квадрат, в который вписан шарик: левый верхний угол и диаметр, физические пиксели.</summary>
public readonly record struct OrbPlace(double X, double Y, double Size)
{
    public double CenterX => X + Size / 2;
    public double CenterY => Y + Size / 2;

    public static OrbPlace Mix(OrbPlace a, OrbPlace b, double t) =>
        new(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, a.Size + (b.Size - a.Size) * t);
}

/// <summary>Размеры, углы и голосовые просьбы шарика — чистая логика без WPF и Windows.</summary>
public static class OrbRules
{
    public const double DefaultInches = 4, MinInches = 1, MaxInches = 6;
    /// <summary>Зазор до краёв экрана при масштабе 100%: в нём помещается свечение полоски.</summary>
    public const double Margin = 10;
    /// <summary>Отпустили ближе этого к углу — шарик в нём остаётся.</summary>
    public const double Snap = 24;

    /// <summary>Уменьшить — на 50% меньше текущего, увеличить — на 50% больше, обычный — 4 дюйма; пределы 1–6.</summary>
    public static double Resize(double inches, OrbAskKind ask) => ClampInches(ask switch
    {
        OrbAskKind.Smaller => ClampInches(inches) * .5,
        OrbAskKind.Larger => ClampInches(inches) * 1.5,
        OrbAskKind.Normal => DefaultInches,
        _ => inches,
    });

    public static double ClampInches(double inches) => double.IsFinite(inches) && inches > 0 ? Math.Clamp(inches, MinInches, MaxInches) : DefaultInches;

    /// <summary>
    /// Точек на настоящий дюйм. <paramref name="rawDpi"/> — плотность монитора по его паспорту; если Windows её не знает
    /// или она неправдоподобна (телевизоры и виртуальные экраны), берётся 96 с учётом масштаба.
    /// </summary>
    public static double PixelsPerInch(double rawDpi, double scale) =>
        double.IsFinite(rawDpi) && rawDpi is >= 50 and <= 400 ? rawDpi : 96 * (double.IsFinite(scale) && scale > 0 ? scale : 1);

    /// <summary>Диаметр в пикселях; больше экрана шарик не бывает.</summary>
    public static double Diameter(double inches, double pixelsPerInch, OrbArea area) =>
        Math.Round(Math.Max(16, Math.Min(ClampInches(inches) * pixelsPerInch, Math.Min(area.Width, area.Height))));

    /// <summary>Где шарику можно быть: рабочая область монитора без верхней панели и с зазором по краям.</summary>
    public static OrbArea Area(OrbArea work, double barBottom, double scale)
    {
        double gap = Math.Round(Margin * scale);
        return new OrbArea(work.Left + gap, Math.Max(work.Top, barBottom) + gap, work.Right - gap, work.Bottom - gap);
    }

    public static OrbPlace Put(OrbSpot spot, double size, OrbArea area)
    {
        double right = Math.Max(area.Left, area.Right - size), bottom = Math.Max(area.Top, area.Bottom - size);
        return spot switch
        {
            OrbSpot.TopLeft => new(area.Left, area.Top, size),
            OrbSpot.TopRight => new(right, area.Top, size),
            OrbSpot.BottomLeft => new(area.Left, bottom, size),
            OrbSpot.BottomRight => new(right, bottom, size),
            _ => new(Math.Round((area.Left + right) / 2), Math.Round((area.Top + bottom) / 2), size),
        };
    }

    /// <summary>Шарик с центром в точке; за край экрана не выходит.</summary>
    public static OrbPlace Around(double centerX, double centerY, double size, OrbArea area) => new(
        Math.Clamp(Math.Round(centerX - size / 2), area.Left, Math.Max(area.Left, area.Right - size)),
        Math.Clamp(Math.Round(centerY - size / 2), area.Top, Math.Max(area.Top, area.Bottom - size)), size);

    /// <summary>В каком углу шарик, если его отпустили рядом с ним.</summary>
    public static OrbSpot SpotAt(OrbPlace p, OrbArea area, double scale)
    {
        double snap = Snap * scale;
        bool left = p.X - area.Left <= snap, right = area.Right - p.X - p.Size <= snap;
        bool top = p.Y - area.Top <= snap, bottom = area.Bottom - p.Y - p.Size <= snap;
        return (left, right, top, bottom) switch
        {
            (_, true, _, true) => OrbSpot.BottomRight,
            (true, _, _, true) => OrbSpot.BottomLeft,
            (_, true, true, _) => OrbSpot.TopRight,
            (true, _, true, _) => OrbSpot.TopLeft,
            _ => OrbSpot.None,
        };
    }

    /// <summary>
    /// Через сколько миллисекунд следующий кадр; 0 — кадры не нужны. Разговор и переезд — около 60 в секунду,
    /// покой — 10. <paramref name="settled"/> — полоска, волна и линия уже погасли.
    /// </summary>
    public static int FrameInterval(CorePhase phase, bool settled, bool moving, bool idleMotion)
    {
        if (moving || !settled || phase is CorePhase.Listening or CorePhase.Thinking or CorePhase.Speaking) return 10; // таймер Windows округляет вверх до 15,6 мс: 16 дали бы вдвое реже
        return idleMotion ? 100 : 0;
    }

    /// <summary>Плавный ход: быстро начинает и мягко останавливается.</summary>
    public static double Ease(double t) => 1 - Math.Pow(1 - Math.Clamp(t, 0, 1), 3);

    // ---------- просьбы ----------

    private const string Lead = @"^(?:(?:пожалуйста|давай|ну|а) )*(?:(?:шарик|капс|капсулка|капсула) )?";
    private const string Tail = @"(?: (?:немного|немножко|чуть чуть|еще|пожалуйста))*$";
    private const string Orb = @"(?:шарик|себя|свой размер|размер шарика|капса|капсулку|капсулу)";
    private const string Be = @"(?:стань|становись|будь|сделайся|сделай " + Orb + @")";

    private static readonly Regex Smaller = new(Lead + @"(?:уменьш(?:ись|иться|ится|ился|илась|айся|итесь)|уменьши(?:ть)? " + Orb + "|" + Be + @" (?:еще )?(?:по)?меньше)" + Tail);
    private static readonly Regex Larger = new(Lead + @"(?:увелич(?:ься|иться|ится|ился|илась|ивайся|ьтесь)|увелич(?:ь|ить) " + Orb + "|" + Be + @" (?:еще )?(?:по)?больше)" + Tail);
    private static readonly Regex Normal = new(Lead + @"(?:(?:верни(?:сь)?|прими|сделай|поставь|стань|вернись)? ?(?:к |в )?(?:свой |свои |своего )?(?:обычн|стандартн|нормальн|исходн)(?:ый|ого|ому) размер(?:а|у)?(?: шарика)?|" + Be + @" (?:обычн|стандартн|нормальн)(?:ым|ой|ого)(?: размера)?)" + Tail);

    private const string Go = @"(?:(?:перейди|перейти|переместись|переместиться|перемещайся|передвинься|передвинуться|переедь|переезжай|переехать|подвинься|сдвинься|" +
        @"отодвинься|встань|стань|вернись|иди|уйди|отойди|спрячься|лети|перелети|отправляйся|(?:перемести|передвинь|поставь|убери|верни|сдвинь) " + Orb + @") )?";
    private const string Side = @"(?:(?:сам(?:ый|ом) )?(?<a>лев|прав|верхн|нижн)(?:ый|ий|ом|ем) )";
    private static readonly Regex Corner = new(Lead + Go + @"в[о]? " + Side + "?" + Side.Replace("<a>", "<b>") + @"?угол(?:ок)?(?: (?<c>слева|справа|сверху|снизу))?(?: (?<d>слева|справа|сверху|снизу))?(?: экрана| монитора)?" + Tail);
    private static readonly Regex Middle = new(Lead + Go + @"(?:в|на|по) (?:центр|центру|середину|середине)(?: экрана| монитора)?" + Tail);

    /// <summary>Понять просьбу к шарику; null — фраза не про него («увеличь громкость», «перейди в центр управления»).</summary>
    public static OrbAsk? Parse(string? phrase)
    {
        string t = Regex.Replace((phrase ?? "").ToLowerInvariant().Replace('ё', 'е'), @"[^\w]+", " ").Trim();
        if (t.Length == 0) return null;
        if (Smaller.IsMatch(t)) return new OrbAsk(OrbAskKind.Smaller);
        if (Larger.IsMatch(t)) return new OrbAsk(OrbAskKind.Larger);
        if (Normal.IsMatch(t)) return new OrbAsk(OrbAskKind.Normal);
        if (Middle.IsMatch(t)) return new OrbAsk(OrbAskKind.Move, OrbSpot.Center);
        Match m = Corner.Match(t);
        if (!m.Success) return null;
        // без уточнения — правый нижний
        string where = m.Groups["a"].Value + " " + m.Groups["b"].Value + " " + m.Groups["c"].Value + " " + m.Groups["d"].Value;
        bool left = where.Contains("лев") || where.Contains("слева"), top = where.Contains("верх");
        return new OrbAsk(OrbAskKind.Move, (left, top) switch
        {
            (true, true) => OrbSpot.TopLeft,
            (true, false) => OrbSpot.BottomLeft,
            (false, true) => OrbSpot.TopRight,
            _ => OrbSpot.BottomRight,
        });
    }

    /// <summary>Просьба из инструмента мозга: smaller, larger, normal, center, corner, top_left…</summary>
    public static OrbAsk? FromTool(string? action) => (action ?? "").Trim().ToLowerInvariant() switch
    {
        "smaller" => new OrbAsk(OrbAskKind.Smaller),
        "larger" or "bigger" => new OrbAsk(OrbAskKind.Larger),
        "normal" => new OrbAsk(OrbAskKind.Normal),
        "center" => new OrbAsk(OrbAskKind.Move, OrbSpot.Center),
        "corner" or "bottom_right" => new OrbAsk(OrbAskKind.Move, OrbSpot.BottomRight),
        "bottom_left" => new OrbAsk(OrbAskKind.Move, OrbSpot.BottomLeft),
        "top_left" => new OrbAsk(OrbAskKind.Move, OrbSpot.TopLeft),
        "top_right" => new OrbAsk(OrbAskKind.Move, OrbSpot.TopRight),
        _ => Parse(action),
    };
}
