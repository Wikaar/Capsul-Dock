using System;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

public enum TimerAction
{
    Status,
    Cancel,
    Pause,
    Resume,
    Add,
}

/// <summary>Что сделать с уже запущенным таймером; Minutes — только для Add.</summary>
public sealed record TimerIntent(TimerAction Action, int Minutes = 0);

/// <summary>«Сколько осталось на таймере», «отмени таймер», «поставь таймер на паузу», «добавь к таймеру 5 минут». Чистая логика.</summary>
public static class TimerVoice
{
    private const string T = @"(?:таймер|помидор|pomodoro)";
    private const string Mine = @"(?:(?:мой|этот|текущий|мне)\s+)?";

    /// <summary>Фраза в нижнем регистре, числа цифрами. null — не про управление таймером (в том числе «таймер на 5 минут»).</summary>
    public static TimerIntent? Parse(string t)
    {
        t = t.Trim().TrimEnd('.', '!', '?').Replace('ё', 'е');
        if (!Regex.IsMatch(t, @"\b(?:таймер\w*|помидор\w*|pomodoro)\b") || t.Contains("выключени")) return null;

        if (Regex.IsMatch(t, $@"^(?:отмени|отменить|отмена|останови|остановить|сбрось|выключи|отключи|убери|удали|стоп|заверши|прекрати)\s+{Mine}{T}а?$|^{T}\s+(?:стоп|отмена)$"))
            return new TimerIntent(TimerAction.Cancel);
        if (Regex.IsMatch(t, $@"^(?:поставь\s+)?{Mine}{T}\s+на\s+паузу$|^(?:поставь\s+на\s+паузу|приостанови|пауза)\s+{Mine}{T}$|^{T}\s+пауза$"))
            return new TimerIntent(TimerAction.Pause);
        if (Regex.IsMatch(t, $@"^(?:продолжи|возобнови|сними\s+с\s+паузы)\s+{Mine}{T}$|^сними\s+{Mine}{T}\s+с\s+паузы$|^{T}\s+дальше$"))
            return new TimerIntent(TimerAction.Resume);

        Match m = Regex.Match(t, $@"^(?:добавь|прибавь|накинь)\s+(?:к\s+{T}у\s+|на\s+{T}\s+|{T}у\s+)?(?:(\d+)\s+)?(минут\w*|мин|час\w*)(?:\s+(?:к\s+{T}у|на\s+{T}|{T}у))?$");
        if (!m.Success) m = Regex.Match(t, $@"^(?:продли|увеличь)\s+{Mine}{T}\s+на\s+(?:(\d+)\s+)?(минут\w*|мин|час\w*)$");
        if (m.Success)
        {
            int n = m.Groups[1].Success && int.TryParse(m.Groups[1].Value, out int x) ? x : 1;
            if (m.Groups[2].Value.StartsWith("час", StringComparison.Ordinal)) n = Math.Min(n, 24) * 60;
            return n is > 0 and <= 24 * 60 ? new TimerIntent(TimerAction.Add, n) : null;
        }

        if (Regex.IsMatch(t, $@"^(?:сколько|проверь|что\s+с|что\s+там\s+с|как\s+там|статус|состояние|идет\s+ли|запущен\s+ли|включен\s+ли|работает\s+ли|есть\s+ли|покажи)\b.*\b{T}\w*(?:\s+(?:идет|запущен|осталось))?$"))
            return new TimerIntent(TimerAction.Status);
        return null;
    }

    /// <summary>Состояние словами: «Таймер «Чай»: осталось 4 минуты 10 секунд».</summary>
    public static string Status(bool active, bool paused, string label, TimeSpan remaining)
    {
        if (!active) return "Таймер сейчас не запущен.";
        string name = label.Length > 0 && label != "Таймер" ? $"Таймер «{label}»" : "Таймер";
        return paused
            ? $"{name} на паузе, осталось {TimeParse.Speak(remaining)}."
            : $"{name} идёт, осталось {TimeParse.Speak(remaining)}.";
    }
}
