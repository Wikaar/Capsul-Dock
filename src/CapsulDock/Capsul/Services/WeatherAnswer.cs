using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

/// <summary>Ответ Капсулки о погоде: сейчас, на один день или на несколько. Чистая логика.</summary>
public static class WeatherAnswer
{
    public const int MaxDays = 7;

    private static readonly CultureInfo Ru = new("ru-RU");

    private static readonly Regex Ask = new(
        @"^(а )?((какая|какой|что с|как) )?((будет|сейчас|там) )?((сегодня|завтра|послезавтра|в [а-я]+|на [а-я]+) )?(будет )?(прогноз )?погод",
        RegexOptions.CultureInvariant);

    /// <summary>«Какая погода», «погода на завтра», «какая завтра погода», «прогноз погоды на неделю».</summary>
    public static bool IsRequest(string text) => Ask.IsMatch(text);

    /// <summary>О каком времени спросили: день и сколько дней подряд; null — о погоде сейчас.</summary>
    public static (DateTime From, int Days)? Period(string text, DateTime today)
    {
        string t = text.ToLowerInvariant().Replace('ё', 'е');
        today = today.Date;
        if (Regex.IsMatch(t, @"\bвыходны"))
        {
            // в воскресенье «на выходных» — это уже сегодня
            if (today.DayOfWeek == DayOfWeek.Sunday) return (today, 1);
            return (today.AddDays(((int)DayOfWeek.Saturday - (int)today.DayOfWeek + 7) % 7), 2);
        }
        if (Regex.IsMatch(t, @"\b(на|за|по) (эту |всю |ближайшую )?недел|\bпо дням\b")) return (today, MaxDays);
        Match m = Regex.Match(t, @"\bна (ближайшие )?(?<n>\d{1,2}|два|три|четыре|пять|шесть|семь|несколько|ближайшие)?\s*(дня|дней|дни)\b");
        if (m.Success)
        {
            int days = m.Groups["n"].Value switch
            {
                "два" => 2, "три" => 3, "четыре" => 4, "пять" => 5, "шесть" => 6, "семь" => 7,
                "" or "несколько" or "ближайшие" => 3,
                string n => Math.Max(1, int.Parse(n, CultureInfo.InvariantCulture)),
            };
            return (today, days);
        }
        if (CalendarDay.Parse(t, today) is DateTime day && day != today) return (day, 1);
        return null;
    }

    /// <summary>Погода сейчас и сколько будет днём.</summary>
    public static string Now(WeatherData w)
    {
        string text = $"{w.City}: {w.TempText}, {w.Text.ToLowerInvariant()}";
        if (Math.Abs(w.Feels - w.Temp) >= 3) text += $", ощущается как {Math.Round(w.Feels):0}°";
        if (w.Days.FirstOrDefault() is { } today) text += $". Днём до {Math.Round(today.Max):0}°";
        return text + ".";
    }

    /// <summary>Прогноз на дни подряд; null — на эти дни прогноза ещё (или уже) нет.</summary>
    public static string? Forecast(WeatherData w, DateTime from, int days, DateTime today)
    {
        List<DayForecast> list = w.Days.Where(d => d.Date >= from.Date && d.Date < from.Date.AddDays(Math.Max(1, days))).ToList();
        return list.Count == 0 ? null : $"{w.City}. " + string.Join(" ", list.Select(d => Line(d, today)));
    }

    /// <summary>Почему прогноза нет — причина для ответа.</summary>
    public static string NoForecast(WeatherData w) => w.Days.Count == 0
        ? "прогноз по дням не загружен."
        : $"на этот день прогноза нет, он есть по {w.Days[^1].Date.ToString("d MMMM", Ru)}.";

    private static string Line(DayForecast d, DateTime today) =>
        $"{DayName(d.Date, today)}: от {Math.Round(d.Min):0}° до {Math.Round(d.Max):0}°, {WeatherSymbols.Text(d.Symbol).ToLowerInvariant()}.";

    /// <summary>«Сегодня», «Завтра», «Пт, 25 дек».</summary>
    public static string DayName(DateTime day, DateTime today)
    {
        if (day.Date == today.Date) return "Сегодня";
        if (day.Date == today.Date.AddDays(1)) return "Завтра";
        string s = day.ToString("ddd, d MMM", Ru).TrimEnd('.');
        return char.ToUpper(s[0], Ru) + s[1..];
    }
}
