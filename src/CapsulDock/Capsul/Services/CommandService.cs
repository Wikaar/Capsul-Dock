using System;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

/// <summary>
/// Быстрая строка: «таймер 5 мин», «напомни в 18:30 позвонить», «выключи через час», «скрин», «переведи …».
/// Всё, что не похоже на команду, уходит вопросом в ИИ-чат.
/// </summary>
public static class CommandService
{
    public static readonly (string example, string description)[] Examples =
    {
        ("таймер 10 мин чай", "таймер с подписью"),
        ("сколько на таймере", "сколько осталось"),
        ("отмени таймер", "ещё: пауза, продолжи таймер"),
        ("помидор", "Pomodoro: 25 мин работы, 5 отдыха"),
        ("напомни в 18:30 позвонить маме", "напоминание на время"),
        ("напомни через 20 мин выключить духовку", "напоминание через…"),
        ("напомни каждый день в 9:00 таблетки", "повторяющееся"),
        ("мои напоминания", "список с номерами"),
        ("перенеси напоминание 1 на завтра в 9", "изменить время или текст"),
        ("удали напоминание 1", "по номеру или словам"),
        ("выключи через 1 ч", "таймер выключения ПК"),
        ("скрин / скрин весь", "скриншот области или экрана"),
        ("заметка купить молоко", "новая заметка"),
        ("громкость 30", "громкость системы"),
        ("не беспокоить", "включить / выключить"),
        ("открой discord", "ярлык или программа"),
        ("переведи hello world", "DeepL"),
        ("найди погода в Берлине", "поиск в браузере"),
        ("любой вопрос", "спросить ИИ"),
    };

    /// <summary>Выполнить команду. Возвращает текст-результат для подсказки в строке (или null, если строку можно закрыть).</summary>
    public static string? Execute(string input)
    {
        string text = input.Trim();
        if (text.Length == 0) return null;
        string lower = text.ToLowerInvariant();
        Match m;

        // --- таймер и напоминания: проверить, отменить, изменить (ответ остаётся в строке) ---
        if (CustomCommands.GroupEnabled("timers"))
        {
            string said = RuNumbers.Digitize(lower);
            if (TimerVoice.Parse(said) is { } timer) return AssistantService.TimerDo(timer);
            if (ReminderRules.Parse(said) is { } reminders)
                return reminders.Action == ReminderAction.RemoveAll
                    ? "Удалить все сразу можно голосом: Капсулка переспросит. Здесь — по одному: «удали напоминание 1»"
                    : AssistantService.ReminderDo(reminders);
        }

        // --- таймеры ---
        if ((m = Regex.Match(lower, @"^(таймер|timer)\s+(.+)$")).Success)
        {
            if (!TryParseDuration(m.Groups[2].Value, out TimeSpan d, out string rest)) return "Не понял время. Пример: таймер 10 мин";
            App.FocusTimer.Start(d, Capitalize(rest));
            return null;
        }
        if (Regex.IsMatch(lower, @"^(помидор|pomodoro|фокус)$"))
        {
            App.FocusTimer.StartPomodoro();
            return null;
        }
        if (Regex.IsMatch(lower, @"^(стоп|stop|отмена)( таймер)?$"))
        {
            App.FocusTimer.Stop();
            return null;
        }
        if (Regex.IsMatch(lower, @"^(пауза|pause)$"))
        {
            App.FocusTimer.TogglePause();
            return null;
        }

        // --- напоминания ---
        if ((m = Regex.Match(text, @"^напомн\w*\s+(.+)$", RegexOptions.IgnoreCase)).Success)
        {
            if (!TryParseReminder(m.Groups[1].Value, out DateTime due, out string what, out string repeat))
                return "Не понял время. Примеры: «напомни в 18:30 …», «напомни через 20 мин …», «напомни завтра в 9 …»";
            if (due <= DateTime.Now) return "Это время уже прошло: " + FormatDue(due);
            App.Reminders.Add(what.Length > 0 ? Capitalize(what) : "Напоминание", due, repeat);
            App.Pill.ShowNotification(new NotificationItem
            {
                AppId = "wikar.reminder",
                AppName = "Напоминание",
                Title = "Напомню " + FormatDue(due),
                Body = what.Length > 0 ? Capitalize(what) : "Напоминание",
                Time = DateTime.Now,
            });
            return null;
        }

        // --- питание ---
        if (Regex.IsMatch(lower, @"^(отмена выключения|не выключай|отмени выключение)$"))
        {
            App.PowerTimer.Cancel();
            return null;
        }
        if ((m = Regex.Match(lower, @"^(выключи\w*|перезагру\w*|сон|спящий режим|гибернац\w*)(?:\s+(?:пк|компьютер))?\s+через\s+(.+)$")).Success)
        {
            if (!TryParseDuration(m.Groups[2].Value, out TimeSpan d, out _)) return "Не понял время. Пример: выключи через 30 мин";
            string verb = m.Groups[1].Value;
            PowerAction action = verb.StartsWith("перезагру") ? PowerAction.Restart
                : verb.StartsWith("гибернац") ? PowerAction.Hibernate
                : verb.StartsWith("сон") || verb.StartsWith("спящ") ? PowerAction.Sleep
                : PowerAction.Shutdown;
            App.PowerTimer.StartIn(d, action);
            return null;
        }

        // --- скриншоты ---
        if ((m = Regex.Match(lower, @"^(скрин|скриншот|screenshot)(\s+.+)?$")).Success)
        {
            App.Panel.Screenshot(full: m.Groups[2].Success && Regex.IsMatch(m.Groups[2].Value, "вес|экран|полн|full"));
            return null;
        }

        // --- переключатели ---
        if ((m = Regex.Match(lower, @"^(не беспокоить|dnd)(\s+(вкл|выкл|on|off))?$")).Success)
        {
            bool? want = OnOff(m.Groups[3].Value);
            App.SetDnd(want ?? !App.Settings.DndManual);
            return null;
        }

        // --- громкость ---
        if ((m = Regex.Match(lower, @"^(громкость|звук|volume)\s+(\d{1,3})%?$")).Success)
        {
            App.Audio.Volume = Math.Clamp(int.Parse(m.Groups[2].Value), 0, 100) / 100f;
            App.Panel.RefreshSound();
            return null;
        }

        // --- заметка ---
        if ((m = Regex.Match(text, @"^(заметка|запиши|note)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)).Success)
        {
            Note note = App.Notes.Create();
            note.Text = m.Groups[2].Value.Trim();
            note.Updated = DateTime.Now;
            App.Notes.Save();
            App.Pill.ShowNotification(new NotificationItem
            {
                AppId = "wikar.note",
                AppName = "Заметки",
                Title = "Заметка сохранена",
                Body = note.Text,
                Time = DateTime.Now,
            });
            return null;
        }

        // --- программы и сайты ---
        if ((m = Regex.Match(text, @"^(открой|запусти|open)\s+(.+)$", RegexOptions.IgnoreCase)).Success)
        {
            string name = m.Groups[2].Value.Trim();
            LauncherItem? item = App.Settings.Launcher.FirstOrDefault(l => l.Name.Contains(name, StringComparison.OrdinalIgnoreCase));
            if (item != null) ShellHelper.Open(item.Path);
            else if (Regex.IsMatch(name, @"^[\w-]+(\.[\w-]+)+(/.*)?$")) OpenUrl("https://" + name);
            else
            {
                try { global::CapsulDock.Services.ProcessLaunch.Start(new ProcessStartInfo(name) { UseShellExecute = true }); }
                catch { return $"Не нашёл «{name}». Добавь программу в ярлыки на «Главной»"; }
            }
            return null;
        }
        if ((m = Regex.Match(text, @"^(найди|гугл|google|поиск)\s+(.+)$", RegexOptions.IgnoreCase)).Success)
        {
            OpenUrl("https://www.google.com/search?q=" + Uri.EscapeDataString(m.Groups[2].Value.Trim()));
            return null;
        }

        // --- ИИ ---
        if ((m = Regex.Match(text, @"^(переведи|перевод|translate)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)).Success)
        {
            App.Panel.AskAi("deepl", m.Groups[2].Value.Trim());
            return null;
        }
        if ((m = Regex.Match(text, @"^(gpt|chatgpt|чатгпт)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)).Success)
        {
            App.Panel.AskAi("chatgpt", m.Groups[2].Value.Trim());
            return null;
        }
        if ((m = Regex.Match(text, @"^(claude|клод)\s+(.+)$", RegexOptions.IgnoreCase | RegexOptions.Singleline)).Success)
        {
            App.Panel.AskAi("claude", m.Groups[2].Value.Trim());
            return null;
        }

        App.Panel.AskAi(App.Settings.CommandAi, text);
        return null;
    }

    private static void OpenUrl(string url)
    {
        try { global::CapsulDock.Services.ProcessLaunch.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { App.LogError(ex); }
    }

    private static bool? OnOff(string s) => s switch
    {
        "вкл" or "on" => true,
        "выкл" or "off" => false,
        _ => null,
    };

    private static string Capitalize(string s)
    {
        s = s.Trim();
        return s.Length == 0 ? s : char.ToUpper(s[0]) + s[1..];
    }

    // ---------- разбор времени (сама логика — в TimeParse) ----------

    public static bool TryParseDuration(string input, out TimeSpan duration, out string rest) =>
        TimeParse.TryParseDuration(input, out duration, out rest);

    public static bool TryParseReminder(string input, out DateTime due, out string text, out string repeat) =>
        TimeParse.TryParseReminder(input, DateTime.Now, out due, out text, out repeat);

    public static string FormatDue(DateTime due) => TimeParse.FormatDue(due, DateTime.Now);
}
