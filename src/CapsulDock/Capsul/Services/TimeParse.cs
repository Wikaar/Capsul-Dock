using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

/// <summary>Разбор длительности и времени напоминаний: «1 ч 20 мин», «завтра в 9», «по будням в 8». Чистая логика, проверяется тестами.</summary>
public static class TimeParse
{
    private static readonly CultureInfo Ru = new("ru-RU");

    private const string UnitPattern = @"(секунд\w*|сек|с|s|минут\w*|мин|м|m|час\w*|ч|h)";

    private static readonly Dictionary<string, DayOfWeek> WeekDays = new()
    {
        ["понедельник"] = DayOfWeek.Monday, ["вторник"] = DayOfWeek.Tuesday, ["среду"] = DayOfWeek.Wednesday,
        ["четверг"] = DayOfWeek.Thursday, ["пятницу"] = DayOfWeek.Friday, ["субботу"] = DayOfWeek.Saturday,
        ["воскресенье"] = DayOfWeek.Sunday,
    };

    private static readonly string[] Months =
    {
        "января", "февраля", "марта", "апреля", "мая", "июня", "июля", "августа", "сентября", "октября", "ноября", "декабря",
    };

    /// <summary>«10», «10 мин», «1,5 часа», «полчаса», «час», «1:30» (мин:сек). Остаток строки — подпись.</summary>
    public static bool TryParseDuration(string input, out TimeSpan duration, out string rest)
    {
        string s = input.Trim().ToLowerInvariant();
        duration = TimeSpan.Zero;
        rest = "";
        Match m;
        if ((m = Regex.Match(s, @"^полчаса\b\s*(.*)$")).Success)
        {
            duration = TimeSpan.FromMinutes(30);
            rest = m.Groups[1].Value;
            return true;
        }
        if ((m = Regex.Match(s, @"^час\b\s*(.*)$")).Success)
        {
            duration = TimeSpan.FromHours(1);
            rest = m.Groups[1].Value;
            return true;
        }
        if ((m = Regex.Match(s, @"^(\d{1,3}):(\d{2})\b\s*(.*)$")).Success)
        {
            duration = TimeSpan.FromMinutes(int.Parse(m.Groups[1].Value)) + TimeSpan.FromSeconds(int.Parse(m.Groups[2].Value));
            rest = m.Groups[3].Value;
            return duration > TimeSpan.Zero;
        }
        // одна или несколько пар «число единица»: «1 ч 30 мин»
        var total = TimeSpan.Zero;
        int pos = 0;
        var pair = new Regex(@"\G\s*(\d{1,6}(?:[.,]\d{1,4})?)\s*" + UnitPattern + @"?(?=\s|$)");
        while ((m = pair.Match(s, pos)).Success && m.Length > 0)
        {
            double n = double.Parse(m.Groups[1].Value.Replace(',', '.'), CultureInfo.InvariantCulture);
            string unit = m.Groups[2].Value;
            total += unit.StartsWith('с') || unit == "s" ? TimeSpan.FromSeconds(n)
                : unit.StartsWith('ч') || unit == "h" ? TimeSpan.FromHours(n)
                : TimeSpan.FromMinutes(n); // без единицы — минуты
            pos = m.Index + m.Length;
        }
        if (total <= TimeSpan.Zero) return false;
        duration = total;
        rest = s[pos..].Trim();
        return true;
    }

    /// <summary>
    /// «в 18:30 …», «через 20 мин …», «завтра в 9 …», «в пятницу в 7 вечера …», «25 декабря в 10 …», «каждый день в 9:00 …», «по будням в 8 …».
    /// </summary>
    public static bool TryParseReminder(string input, DateTime now, out DateTime due, out string text, out string repeat)
    {
        string s = input.Trim();
        due = default;
        text = "";
        repeat = TakeRepeat(ref s) ?? "none";

        Match m = Regex.Match(s, @"^через\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (m.Success)
        {
            // текст берём из исходной строки (с регистром), отрезав часть со временем
            string original = m.Groups[1].Value;
            if (!TryParseDuration(original, out TimeSpan d, out string restLower)) return false;
            text = original.Length >= restLower.Length ? original[^restLower.Length..].Trim() : restLower;
            due = now + d;
            return true;
        }

        DateTime? day = TakeDay(ref s, now);
        if (TakeTime(ref s) is not { } time) return false;
        due = (day ?? now.Date) + time;
        if (day == null && due <= now) due = due.AddDays(1);
        if (repeat == "weekdays")
            while (due.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) due = due.AddDays(1);
        text = s;
        return true;
    }

    /// <summary>Повтор в начале строки: «каждый день», «по будням», «каждую неделю», «один раз». null — не назван.</summary>
    internal static string? TakeRepeat(ref string s)
    {
        Match m = Regex.Match(s, @"^(каждый день|ежедневно|по будням|каждую неделю|еженедельно|один раз|без повтора)(?=\s|$)\s*", RegexOptions.IgnoreCase);
        if (!m.Success) return null;
        s = s[m.Length..];
        string r = m.Groups[1].Value.ToLowerInvariant();
        return r.Contains("будн") ? "weekdays" : r.Contains("недел") ? "weekly" : r.Contains("раз") || r.Contains("повтор") ? "none" : "daily";
    }

    /// <summary>День в начале строки: «сегодня», «завтра», «в пятницу», «25 декабря». null — не назван (строка не меняется).</summary>
    internal static DateTime? TakeDay(ref string s, DateTime now)
    {
        Match m = Regex.Match(s, @"^(сегодня|завтра|послезавтра)(?=\s|$)\s*", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            s = s[m.Length..];
            return m.Groups[1].Value.ToLowerInvariant() switch
            {
                "завтра" => now.Date.AddDays(1),
                "послезавтра" => now.Date.AddDays(2),
                _ => now.Date,
            };
        }
        m = Regex.Match(s, @"^(?:во?\s+)?(понедельник|вторник|среду|четверг|пятницу|субботу|воскресенье)(?=\s|$)\s*", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            s = s[m.Length..];
            int ahead = ((int)WeekDays[m.Groups[1].Value.ToLowerInvariant()] - (int)now.DayOfWeek + 7) % 7;
            return now.Date.AddDays(ahead == 0 ? 7 : ahead); // «в пятницу», сказанное в пятницу, — следующая
        }
        m = Regex.Match(s, @"^(\d{1,2})\s+(" + string.Join('|', Months) + @")(?=\s|$)\s*", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int month = Array.IndexOf(Months, m.Groups[2].Value.ToLowerInvariant()) + 1, d = int.Parse(m.Groups[1].Value);
            for (int year = now.Year; year <= now.Year + 1; year++)
            {
                if (d < 1 || d > DateTime.DaysInMonth(year, month)) continue;
                var date = new DateTime(year, month, d);
                if (date < now.Date) continue;
                s = s[m.Length..];
                return date;
            }
        }
        return null;
    }

    /// <summary>Время в начале строки: «в 18:30», «9», «в 7 вечера». null — времени нет (строка не меняется).</summary>
    internal static TimeSpan? TakeTime(ref string s)
    {
        Match m = Regex.Match(s, @"^(?:в\s+)?(\d{1,2})(?:[:.](\d{2}))?(?:\s*(?:ч|часов|часа|час)(?=\s|$))?(?:\s+(утра|дня|вечера|ночи))?(?=\s|$)\s*(.*)$",
            RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        int h = int.Parse(m.Groups[1].Value);
        int min = m.Groups[2].Success ? int.Parse(m.Groups[2].Value) : 0;
        if (h > 23 || min > 59) return null;
        switch (m.Groups[3].Value.ToLowerInvariant())
        {
            case "вечера" or "дня" when h is > 0 and < 12: h += 12; break;
            case "ночи" or "утра" when h == 12: h = 0; break;
        }
        s = m.Groups[4].Value.Trim();
        return new TimeSpan(h, min, 0);
    }

    public static string FormatDue(DateTime due, DateTime now)
    {
        string time = due.ToString("HH:mm", CultureInfo.InvariantCulture);
        if (due.Date == now.Date) return $"сегодня в {time}";
        if (due.Date == now.Date.AddDays(1)) return $"завтра в {time}";
        return due.ToString(due.Year == now.Year ? "d MMMM в HH:mm" : "d MMMM yyyy в HH:mm", Ru);
    }

    /// <summary>«4 минуты 10 секунд», «1 час 5 минут» — для ответа голосом.</summary>
    public static string Speak(TimeSpan t)
    {
        long total = Math.Max(0, (long)Math.Ceiling(t.TotalSeconds));
        long h = total / 3600, m = total % 3600 / 60, sec = total % 60;
        var parts = new List<string>();
        if (h > 0) parts.Add($"{h} {Plural(h, "час", "часа", "часов")}");
        if (m > 0) parts.Add($"{m} {Plural(m, "минута", "минуты", "минут")}");
        if (h == 0 && sec > 0) parts.Add($"{sec} {Plural(sec, "секунда", "секунды", "секунд")}");
        return parts.Count == 0 ? "0 секунд" : string.Join(' ', parts);
    }

    public static string Plural(long n, string one, string few, string many)
    {
        long d = n % 100;
        if (d is > 10 and < 20) return many;
        return (n % 10) switch { 1 => one, 2 or 3 or 4 => few, _ => many };
    }
}
