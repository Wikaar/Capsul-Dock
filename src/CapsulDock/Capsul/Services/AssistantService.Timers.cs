using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace WikarIsland.Services;

/// <summary>Таймер и обычные напоминания: проверить, отменить, изменить — одинаково для голоса, чата, быстрой строки и мозга.</summary>
public sealed partial class AssistantService
{
    /// <summary>«Сколько осталось на таймере», «отмени таймер», «какие у меня напоминания», «перенеси напоминание …». null — не про это.</summary>
    private AssistantReply? TimerReminderCommand(string text)
    {
        string t = RuNumbers.Digitize(text);
        if (TimerVoice.Parse(t) is { } timer) return new AssistantReply(ForVoice(TimerDo(timer)));
        if (ReminderRules.Parse(t) is not { } r) return null;
        if (r.Action == ReminderAction.RemoveAll)
            return App.Reminders.Items.Count == 0
                ? new AssistantReply("Напоминаний нет, сэр.")
                : Confirm($"Удалить все напоминания ({App.Reminders.Items.Count}), сэр?", RemoveAllReminders);
        return new AssistantReply(ForVoice(ReminderDo(r)));
    }

    private static string ForVoice(string result) =>
        result.StartsWith(ToolOutcomes.Failed, StringComparison.Ordinal) ? "Не получилось, сэр: " + result[ToolOutcomes.Failed.Length..] : result;

    // ---------- таймер ----------

    public static string TimerStatus()
    {
        FocusTimerService f = App.FocusTimer;
        string text = TimerVoice.Status(f.Active, f.Paused, f.Label, f.Remaining);
        return App.PowerTimer.Active ? text + " " + PowerStatus() : text;
    }

    /// <summary>Действие с запущенным таймером; ответ — его настоящее состояние после действия.</summary>
    public static string TimerDo(TimerIntent intent)
    {
        FocusTimerService f = App.FocusTimer;
        if (intent.Action == TimerAction.Status) return TimerStatus();
        if (!f.Active) return ToolOutcomes.Failed + "таймер сейчас не запущен.";
        switch (intent.Action)
        {
            case TimerAction.Cancel:
                string was = f.Pomodoro ? "Pomodoro остановлен" : f.Label is "" or "Таймер" ? "Таймер отменён" : $"Таймер «{f.Label}» отменён";
                string left = TimeParse.Speak(f.Remaining);
                f.Stop();
                return f.Active ? ToolOutcomes.Failed + "таймер всё ещё идёт." : $"{was}, оставалось {left}.";
            case TimerAction.Pause:
                if (!f.Paused) f.TogglePause();
                break;
            case TimerAction.Resume:
                if (f.Paused) f.TogglePause();
                break;
            case TimerAction.Add:
                f.AddMinutes(intent.Minutes);
                break;
        }
        return TimerVoice.Status(f.Active, f.Paused, f.Label, f.Remaining);
    }

    private static string TimerStart(TimeSpan duration, string label)
    {
        FocusTimerService f = App.FocusTimer;
        // таймер один: новый заменяет прежний — об этом говорим, а не теряем молча
        string replaced = f.Active ? $" Прежний заменён, на нём оставалось {TimeParse.Speak(f.Remaining)}." : "";
        f.Start(duration, ReminderRules.Capitalize(label));
        if (!f.Active) return ToolOutcomes.Failed + "таймер не запустился.";
        string name = f.Label is "" or "Таймер" ? "Таймер" : $"Таймер «{f.Label}»";
        return $"{name} на {TimeParse.Speak(duration)} запущен.{replaced}";
    }

    private static string TimerTool(JsonObject args)
    {
        double? minutes = Number(args, "minutes");
        string action = Arg(args, "action");
        if (action.Length == 0) action = minutes != null ? "start" : "status";
        switch (action)
        {
            case "start":
                if (minutes is not (>= 0.05 and <= 24 * 60)) return ToolOutcomes.Failed + "не указано время: minutes от 0.05 до 1440.";
                return TimerStart(TimeSpan.FromSeconds(Math.Round(minutes.Value * 60)), Arg(args, "label"));
            case "pomodoro":
                App.FocusTimer.StartPomodoro();
                return TimerStatus();
            case "status": return TimerStatus();
            case "cancel": return TimerDo(new TimerIntent(TimerAction.Cancel));
            case "pause": return TimerDo(new TimerIntent(TimerAction.Pause));
            case "resume": return TimerDo(new TimerIntent(TimerAction.Resume));
            case "add":
                return minutes is >= 1 and <= 24 * 60
                    ? TimerDo(new TimerIntent(TimerAction.Add, (int)Math.Round(minutes.Value)))
                    : ToolOutcomes.Failed + "не указано, сколько минут добавить (minutes от 1).";
            default: return ToolOutcomes.Failed + $"действие «{action}» неизвестно.";
        }
    }

    // ---------- таймер выключения ----------

    private static string PowerStatus()
    {
        PowerTimerService p = App.PowerTimer;
        if (!p.Active) return "Таймер выключения не запущен.";
        string name = PowerTimerService.ActionName(p.Action);
        return p.AfterTrack ? $"{name} — после текущего трека." : $"{name} через {TimeParse.Speak(p.Remaining)}.";
    }

    private static string PowerCancel()
    {
        if (!App.PowerTimer.Active) return ToolOutcomes.Failed + "отменять нечего, таймер выключения не запущен.";
        string name = PowerTimerService.ActionName(App.PowerTimer.Action);
        App.PowerTimer.Cancel();
        return App.PowerTimer.Active ? ToolOutcomes.Failed + "таймер выключения всё ещё идёт." : $"Отменено: {name.ToLowerInvariant()}.";
    }

    // ---------- напоминания ----------

    private static List<Reminder> OrderedReminders() => App.Reminders.Upcoming.ToList();

    /// <summary>Записалось ли на диск: иначе после перезапуска напоминание пропадёт — предупреждаем.</summary>
    private static string Saved(string ok) =>
        App.Reminders.SaveError is { } err ? $"{ToolOutcomes.Failed}в памяти изменено, но на диск не записалось ({err}). {ok}" : ok;

    public static string ReminderDo(ReminderIntent intent)
    {
        DateTime now = DateTime.Now;
        List<Reminder> all = OrderedReminders();
        if (intent.Action == ReminderAction.List) return ReminderRules.List(all, now);
        List<Reminder> found = ReminderRules.Find(all, intent.Which);
        if (found.Count != 1) return ReminderRules.NotOne(all, found, intent.Which, now);
        Reminder r = found[0];
        if (intent.Action == ReminderAction.Remove)
        {
            string what = ReminderRules.Describe(r, now);
            return App.Reminders.Remove(r) ? Saved($"Удалено напоминание {what}.") : ToolOutcomes.Failed + "напоминания уже нет.";
        }
        if (intent.Change.Trim().Length == 0)
            return ToolOutcomes.Failed + $"не сказано, на что изменить {ReminderRules.Describe(r, now)}.";
        return ReminderRules.ParseChange(intent.Change, r, now) is { } change ? EditReminder(r, change, now) : ToolOutcomes.Failed + "не понял, на что изменить.";
    }

    private static string EditReminder(Reminder r, ReminderChange change, DateTime now)
    {
        if (change.Due is { } due && due <= now) return $"{ToolOutcomes.Failed}это время уже прошло ({TimeParse.FormatDue(due, now)}).";
        return App.Reminders.Edit(r, change)
            ? Saved($"Изменено: {ReminderRules.Describe(r, now)}.")
            : ToolOutcomes.Failed + "напоминания уже нет: оно сработало или удалено.";
    }

    private static string RemoveAllReminders()
    {
        List<Reminder> all = OrderedReminders();
        foreach (Reminder r in all) App.Reminders.Remove(r);
        return App.Reminders.Items.Count == 0 ? Saved($"Удалено напоминаний: {all.Count}.") : ToolOutcomes.Failed + "удалились не все напоминания.";
    }

    private string ReminderTool(JsonObject args)
    {
        DateTime now = DateTime.Now;
        string action = Arg(args, "action"), text = Arg(args, "text").Trim(), which = Arg(args, "which");
        string repeat = Arg(args, "repeat");
        if (repeat is not ("none" or "daily" or "weekdays" or "weekly")) repeat = "";
        if (action.Length == 0) action = "add";
        switch (action)
        {
            case "list": return ReminderDo(new ReminderIntent(ReminderAction.List));
            case "add":
            {
                if (text.Length == 0) return ToolOutcomes.Failed + "не указано, о чём напомнить (text).";
                if (ReminderRules.DueFromArgs(Arg(args, "at"), Number(args, "in_minutes"), Arg(args, "date"), now, null, out string? error) is not { } due)
                    return ToolOutcomes.Failed + error + ".";
                Reminder r = App.Reminders.Add(ReminderRules.Capitalize(text), due, repeat.Length > 0 ? repeat : "none");
                return Saved($"Напомню: {ReminderRules.Describe(r, now)}.");
            }
            case "remove":
            case "edit":
            {
                List<Reminder> all = OrderedReminders();
                if (action == "remove" && which.Length == 0) which = text; // модель иногда кладёт слова не в то поле
                List<Reminder> found = ReminderRules.Find(all, which);
                if (found.Count != 1) return ReminderRules.NotOne(all, found, which, now);
                if (action == "remove") return ReminderDo(new ReminderIntent(ReminderAction.Remove, which));
                DateTime? due = ReminderRules.DueFromArgs(Arg(args, "at"), Number(args, "in_minutes"), Arg(args, "date"), now, found[0].Due, out string? error);
                if (error != null) return ToolOutcomes.Failed + error + ".";
                if (due == null && text.Length == 0 && repeat.Length == 0) return ToolOutcomes.Failed + "не указано, что изменить: text, at, date, in_minutes или repeat.";
                return EditReminder(found[0], new ReminderChange(text.Length > 0 ? ReminderRules.Capitalize(text) : null, due, repeat.Length > 0 ? repeat : null), now);
            }
            case "remove_all":
                if (App.Reminders.Items.Count == 0) return ToolOutcomes.Failed + "напоминаний нет.";
                _pending = RemoveAllReminders;
                _pendingUntil = DateTime.Now.AddSeconds(40);
                _askedConfirmation = true;
                return $"Ещё НЕ удалено. Нужно подтверждение: спроси «Удалить все напоминания ({App.Reminders.Items.Count})?» и только после «да» вызови confirm_pending.";
            default: return ToolOutcomes.Failed + $"действие «{action}» неизвестно.";
        }
    }

    private static string Arg(JsonObject args, string key) => args[key]?.ToString() ?? "";

    private static double? Number(JsonObject args, string key) =>
        double.TryParse(Arg(args, key), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : null;
}
