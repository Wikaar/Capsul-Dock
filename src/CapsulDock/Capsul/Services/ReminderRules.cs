using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

public sealed class Reminder
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Text { get; set; } = "";
    public DateTime Due { get; set; }

    /// <summary>none, daily, weekdays, weekly.</summary>
    public string Repeat { get; set; } = "none";

    /// <summary>Задача Google, которую Капсула создала для этого напоминания, — чтобы изменить или убрать её вместе с ним.</summary>
    public string GoogleTaskId { get; set; } = "";

    [System.Text.Json.Serialization.JsonIgnore]
    public string RepeatName => ReminderRules.RepeatName(Repeat);
}

public enum ReminderAction
{
    List,
    Remove,
    RemoveAll,
    Edit,
}

/// <summary>Что сделать с напоминаниями: Which — какое (номер, слова или время), Change — на что поменять.</summary>
public sealed record ReminderIntent(ReminderAction Action, string Which = "", string Change = "");

/// <summary>Правка напоминания; null — поле не меняется.</summary>
public sealed record ReminderChange(string? Text = null, DateTime? Due = null, string? Repeat = null);

/// <summary>Список, поиск, правка и удаление обычных напоминаний: разбор фраз и ответы. Чистая логика, проверяется тестами.</summary>
public static class ReminderRules
{
    private const string Rem = @"напоминани\w+";

    public static string RepeatName(string repeat) => repeat switch
    {
        "daily" => "каждый день",
        "weekdays" => "по будням",
        "weekly" => "каждую неделю",
        _ => "",
    };

    /// <summary>«По будням»: выходной переносится на понедельник.</summary>
    public static DateTime OnAllowedDay(DateTime due, string repeat)
    {
        if (repeat == "weekdays")
            while (due.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) due = due.AddDays(1);
        return due;
    }

    // ---------- фразы ----------

    /// <summary>Разобрать фразу; числа уже цифрами. null — не про управление напоминаниями («напомни …» сюда не относится).</summary>
    public static ReminderIntent? Parse(string t)
    {
        t = Regex.Replace(t.Trim().TrimEnd('.', '!', '?').ToLowerInvariant().Replace('ё', 'е'), @"\s+", " ");
        Match m;
        if ((m = Regex.Match(t, @"^не напоминай(?: мне)? (?:(?:про|о|об) )?(.+)$")).Success)
            return new ReminderIntent(ReminderAction.Remove, m.Groups[1].Value);
        if (Regex.IsMatch(t, @"^(?:о чем|что) ты (?:мне )?(?:должна |должен )?напомни\w*$")) return new ReminderIntent(ReminderAction.List);
        if (!Regex.IsMatch(t, @"\b" + Rem)) return null;

        if (Regex.IsMatch(t, $@"^(?:удали|отмени|убери|сотри|очисти) все (?:мои )?{Rem}$")) return new ReminderIntent(ReminderAction.RemoveAll);

        const string about = @"(?:(?:про|о|об|номер|с|на|в) )?";
        // «удали второе напоминание», «отмени напоминание про врача», «удали напоминание 2»
        if ((m = Regex.Match(t, $@"^(?:удали|отмени|убери|сотри) (?:мое )?(?:(\S+) )?{Rem}(?: {about}(.+))?$")).Success)
            return new ReminderIntent(ReminderAction.Remove, m.Groups[2].Success ? m.Groups[2].Value : m.Groups[1].Value);

        const string edit = @"^(?:перенеси|измени|поменяй|передвинь|исправь|сдвинь|отложи|переименуй)";
        if ((m = Regex.Match(t, $@"{edit} (?:мое )?(\S+) {Rem} на (.+)$")).Success)
            return new ReminderIntent(ReminderAction.Edit, m.Groups[1].Value, m.Groups[2].Value);
        if ((m = Regex.Match(t, $@"{edit} (?:мое )?{Rem} на (.+)$")).Success && !m.Groups[1].Value.Contains(" на "))
            return new ReminderIntent(ReminderAction.Edit, "", m.Groups[1].Value);
        if ((m = Regex.Match(t, $@"{edit} (?:мое )?{Rem} {about}(.+)$")).Success)
        {
            string body = m.Groups[1].Value;
            // «… заявка на паспорт на завтра в 9»: делим по тому «на», после которого стоит время
            int first = body.IndexOf(" на ", StringComparison.Ordinal);
            if (first < 0) return new ReminderIntent(ReminderAction.Edit, body);
            for (int i = first; i >= 0; i = body.IndexOf(" на ", i + 1, StringComparison.Ordinal))
                if (LooksLikeTime(body[(i + 4)..])) return new ReminderIntent(ReminderAction.Edit, body[..i], body[(i + 4)..]);
            return new ReminderIntent(ReminderAction.Edit, body[..first], body[(first + 4)..]);
        }

        if (Regex.IsMatch(t, $@"^(?:какие|покажи|прочитай|перечисли|назови|список|мои|сколько|есть ли|проверь|что (?:у меня )?(?:в|за|с))\b.*{Rem}")
            || Regex.IsMatch(t, $@"^{Rem}$"))
            return new ReminderIntent(ReminderAction.List);
        return null;
    }

    private static bool LooksLikeTime(string s) =>
        ParseChange(s, new Reminder { Due = new DateTime(2030, 1, 1, 9, 0, 0) }, new DateTime(2029, 12, 31, 12, 0, 0)) is { Text: null };

    /// <summary>
    /// На что поменять: «завтра в 9», «18:30», «10 минут позже», «каждый день в 8» — время и повтор; остальное — новый текст.
    /// Названо только время — день напоминания сохраняется, только день — сохраняется время.
    /// </summary>
    public static ReminderChange? ParseChange(string change, Reminder r, DateTime now)
    {
        string source = change.Trim();
        if (source.Length == 0) return null;
        string s = Regex.Replace(source, @"\b(\d{1,2}) (\d{2})$", "$1:$2");

        Match m = Regex.Match(s, @"^(?:(\d{1,4}) )?(минут\w*|мин|час\w*|ч|день|дня|дней|недел\w+)(?: (позже|вперед|раньше|назад))?$", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            int n = m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : 1;
            string unit = m.Groups[2].Value.ToLowerInvariant();
            TimeSpan shift = unit.StartsWith('м') ? TimeSpan.FromMinutes(n) : unit.StartsWith('ч') ? TimeSpan.FromHours(n)
                : unit.StartsWith('н') ? TimeSpan.FromDays(7 * n) : TimeSpan.FromDays(n);
            bool back = m.Groups[3].Value.ToLowerInvariant() is "раньше" or "назад";
            return new ReminderChange(Due: r.Due + (back ? -shift : shift));
        }
        if (Regex.IsMatch(s, "^через ", RegexOptions.IgnoreCase))
            return TimeParse.TryParseReminder(s, now, out DateTime later, out string extra, out _) && extra.Length == 0
                ? new ReminderChange(Due: later)
                : new ReminderChange(Text: Capitalize(source));

        string rest = s;
        string? repeat = TimeParse.TakeRepeat(ref rest);
        DateTime? day = TimeParse.TakeDay(ref rest, now);
        TimeSpan? time = TimeParse.TakeTime(ref rest);
        if (rest.Length > 0 || (repeat == null && day == null && time == null)) return new ReminderChange(Text: Capitalize(source));
        if (day == null && time == null) return new ReminderChange(Repeat: repeat);

        DateTime due = (day ?? r.Due.Date) + (time ?? r.Due.TimeOfDay);
        if (day == null && due <= now)
        {
            due = now.Date + time!.Value;
            if (due <= now) due = due.AddDays(1);
        }
        return new ReminderChange(Due: OnAllowedDay(due, repeat ?? r.Repeat), Repeat: repeat);
    }

    /// <summary>
    /// Когда напомнить по аргументам инструмента: at «ЧЧ:ММ», in_minutes, date «ГГГГ-ММ-ДД», today или tomorrow.
    /// Для правки current — прежнее время: незаданная часть берётся из него. error — чего не хватило.
    /// </summary>
    public static DateTime? DueFromArgs(string at, double? inMinutes, string date, DateTime now, DateTime? current, out string? error)
    {
        error = null;
        if (inMinutes is { } mins)
        {
            if (mins is > 0 and <= 60 * 24 * 366) return now.AddMinutes(mins);
            error = "in_minutes должно быть больше нуля и не больше года";
            return null;
        }
        TimeSpan? time = null;
        if (at.Trim().Length > 0)
        {
            if (!DateTime.TryParseExact(at.Trim(), new[] { "H:mm", "HH:mm", "H:mm:ss" }, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime tt))
            {
                error = $"время «{at}» не понял, нужно ЧЧ:ММ";
                return null;
            }
            time = tt.TimeOfDay;
        }
        DateTime? day = null;
        string d = date.Trim().ToLowerInvariant();
        if (d.Length > 0)
        {
            if (d is "today" or "сегодня") day = now.Date;
            else if (d is "tomorrow" or "завтра") day = now.Date.AddDays(1);
            else if (DateTime.TryParseExact(d, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime dd)) day = dd;
            else
            {
                error = $"дату «{date}» не понял, нужно ГГГГ-ММ-ДД";
                return null;
            }
        }
        if (time == null && day == null)
        {
            if (current == null) error = "не указано, когда напомнить (at или in_minutes)";
            return null;
        }
        if (time == null && current == null)
        {
            error = "указан день, но не указано время (at)";
            return null;
        }
        DateTime due = (day ?? current?.Date ?? now.Date) + (time ?? current!.Value.TimeOfDay);
        if (day == null && due <= now)
        {
            due = now.Date + time!.Value;
            if (due <= now) due = due.AddDays(1);
        }
        if (due > now) return due;
        error = $"это время уже прошло ({TimeParse.FormatDue(due, now)})";
        return null;
    }

    // ---------- поиск ----------

    /// <summary>
    /// Напоминания по номеру из списка («2», «второе», «последнее»), времени («18:30») или словам («про врача»).
    /// Пустой запрос — все. Слова должны совпасть все: удалять похожее наугад нельзя.
    /// </summary>
    public static List<Reminder> Find(IReadOnlyList<Reminder> ordered, string which)
    {
        string w = Regex.Replace(which.Trim().TrimEnd('.', '!', '?').ToLowerInvariant().Replace('ё', 'е'), @"^(?:номер|№|про|о|об) ?(?=\S)", m => m.Value.EndsWith(' ') || m.Value == "№" ? "" : m.Value);
        if (w.Length == 0) return ordered.ToList();

        int? index = w switch
        {
            "первое" or "первый" => 1, "второе" or "второй" => 2, "третье" or "третий" => 3, "четвертое" => 4, "пятое" => 5,
            "последнее" => ordered.Count,
            _ => Regex.Match(w, @"^(\d{1,3})(?:-?(?:е|ое|й|ый))?$") is { Success: true } n ? int.Parse(n.Groups[1].Value) : null,
        };
        if (index is { } i) return i >= 1 && i <= ordered.Count ? new List<Reminder> { ordered[i - 1] } : new List<Reminder>();

        if (Regex.Match(w, @"^(?:на |в )?(\d{1,2}):(\d{2})$") is { Success: true } tm)
            return ordered.Where(r => r.Due.Hour == int.Parse(tm.Groups[1].Value) && r.Due.Minute == int.Parse(tm.Groups[2].Value)).ToList();

        List<Reminder> same = ordered.Where(r => Fold(r.Text) == Fold(w)).ToList();
        if (same.Count > 0) return same;
        string[] words = Words(w).Where(x => x.Length > 2).ToArray();
        if (words.Length == 0) return new List<Reminder>();
        return ordered.Where(r =>
        {
            string[] have = Words(r.Text);
            return words.All(x => have.Any(y => SameWord(x, y)));
        }).ToList();
    }

    private static string Fold(string s) => string.Join(' ', Words(s));

    private static string[] Words(string s) =>
        Regex.Split(s.ToLowerInvariant().Replace('ё', 'е'), @"[^\p{L}\p{Nd}]+").Where(x => x.Length > 0).ToArray();

    /// <summary>Одно слово в разных падежах: «врача» и «врачу», «таблетки» и «таблетку».</summary>
    private static bool SameWord(string a, string b)
    {
        if (a == b) return true;
        int min = Math.Min(a.Length, b.Length), common = 0;
        while (common < min && a[common] == b[common]) common++;
        return min >= 4 && common >= Math.Max(3, min - 2) && Math.Abs(a.Length - b.Length) <= 3;
    }

    // ---------- ответы ----------

    /// <summary>«Врач, завтра в 09:00, каждый день».</summary>
    public static string Describe(Reminder r, DateTime now) =>
        $"«{r.Text}» {TimeParse.FormatDue(r.Due, now)}" + (r.Repeat != "none" ? $", {r.RepeatName}" : "");

    public static string List(IReadOnlyList<Reminder> ordered, DateTime now, int max = 10)
    {
        if (ordered.Count == 0) return "Напоминаний нет.";
        string head = ordered.Count == 1 ? "Одно напоминание: " : $"Напоминаний: {ordered.Count}. ";
        string body = string.Join("; ", ordered.Take(max).Select((r, i) => (ordered.Count == 1 ? "" : $"{i + 1}. ") + Describe(r, now)));
        return head + body + "." + (ordered.Count > max ? $" И ещё {ordered.Count - max}." : "");
    }

    /// <summary>Не нашлось ровно одного: что ответить, чтобы человек уточнил.</summary>
    public static string NotOne(IReadOnlyList<Reminder> ordered, IReadOnlyList<Reminder> found, string which, DateTime now)
    {
        if (ordered.Count == 0) return "НЕ получилось: напоминаний нет.";
        if (found.Count == 0) return $"НЕ получилось: не нашёл напоминание «{which}». {List(ordered, now)}";
        string options = string.Join("; ", found.Take(6).Select(r => $"{Index(ordered, r)}. {Describe(r, now)}"));
        return $"НЕ получилось: подходит несколько. {options}. Назовите номер.";
    }

    private static int Index(IReadOnlyList<Reminder> list, Reminder r)
    {
        for (int i = 0; i < list.Count; i++)
            if (ReferenceEquals(list[i], r)) return i + 1;
        return 0;
    }

    public static string Capitalize(string s)
    {
        s = s.Trim();
        return s.Length == 0 ? s : char.ToUpper(s[0], CultureInfo.InvariantCulture) + s[1..];
    }
}
