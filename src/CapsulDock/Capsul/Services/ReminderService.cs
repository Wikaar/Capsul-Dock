using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace WikarIsland.Services;

/// <summary>Свои напоминания: «в 18:30», «через 20 минут», «каждый день в 9:00». Хранятся в reminders.json.</summary>
public sealed class ReminderService
{
    private static string FilePath => Path.Combine(AppSettings.DataDir, "reminders.json");

    public List<Reminder> Items { get; private set; } = new();

    public event Action? Changed;
    public event Action<Reminder>? Fired;

    public ReminderService()
    {
        try
        {
            if (File.Exists(FilePath))
                Items = JsonSerializer.Deserialize<List<Reminder>>(File.ReadAllText(FilePath)) ?? new();
        }
        catch
        {
            Items = new();
        }
    }

    /// <summary>Новое напоминание от пользователя (не «отложить»): для синхронизации с Google Задачами.</summary>
    public event Action<Reminder>? Added;

    public Reminder Add(string text, DateTime due, string repeat = "none", bool snooze = false)
    {
        var r = new Reminder { Text = text, Due = ReminderRules.OnAllowedDay(due, repeat), Repeat = repeat };
        Items.Add(r);
        Save();
        if (!snooze) Added?.Invoke(r);
        return r;
    }

    /// <summary>Удалено пользователем (не «сработало»): убрать и созданную для него задачу Google.</summary>
    public event Action<Reminder>? Removed;

    /// <summary>Изменены текст, время или повтор: поправить и задачу Google.</summary>
    public event Action<Reminder>? Edited;

    /// <summary>Почему последняя запись на диск не удалась; null — всё сохранено.</summary>
    public string? SaveError { get; private set; }

    /// <summary>Удалить. false — такого напоминания уже нет.</summary>
    public bool Remove(Reminder r)
    {
        if (!Items.Remove(r)) return false;
        Save();
        Removed?.Invoke(r);
        return true;
    }

    /// <summary>Изменить текст, время или повтор (null — не менять). false — напоминания уже нет (сработало или удалено).</summary>
    public bool Edit(Reminder r, ReminderChange change)
    {
        if (!Items.Contains(r)) return false;
        if (change.Text is { Length: > 0 } text) r.Text = text;
        if (change.Due is { } due) r.Due = due;
        if (change.Repeat is { } repeat) r.Repeat = repeat;
        r.Due = ReminderRules.OnAllowedDay(r.Due, r.Repeat);
        Save();
        Edited?.Invoke(r);
        return true;
    }

    /// <summary>Запомнить задачу Google, созданную для напоминания.</summary>
    public void LinkGoogleTask(Reminder r, string taskId)
    {
        r.GoogleTaskId = taskId;
        Save();
    }

    public void Snooze(Reminder r, int minutes)
    {
        if (!Items.Contains(r)) Items.Add(r);
        r.Due = DateTime.Now.AddMinutes(minutes);
        Save();
    }

    public IEnumerable<Reminder> Upcoming => Items.OrderBy(r => r.Due);

    /// <summary>Раз в секунду: срабатывают наступившие (в том числе пропущенные, пока ПК был выключен).</summary>
    public void Tick()
    {
        DateTime now = DateTime.Now;
        List<Reminder> due = Items.Where(r => r.Due <= now).ToList();
        if (due.Count == 0) return;

        foreach (Reminder r in due)
        {
            Fired?.Invoke(r);
            if (r.Repeat == "none")
            {
                Items.Remove(r);
                continue;
            }
            // повторяющееся — переносим на следующий подходящий день
            while (r.Due <= now)
                r.Due = Next(r.Due, r.Repeat);
        }
        Save();
    }

    private static DateTime Next(DateTime from, string repeat)
    {
        switch (repeat)
        {
            case "weekly":
                return from.AddDays(7);
            case "weekdays":
                DateTime d = from.AddDays(1);
                while (d.DayOfWeek is DayOfWeek.Saturday or DayOfWeek.Sunday) d = d.AddDays(1);
                return d;
            default:
                return from.AddDays(1);
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.DataDir);
            if (!AppSettings.Frozen)
                File.WriteAllText(FilePath, JsonSerializer.Serialize(Items, new JsonSerializerOptions { WriteIndented = true }));
            SaveError = null;
        }
        catch (Exception ex)
        {
            SaveError = ex.Message; // не записалось — попробуем в следующий раз, а в ответе скажем честно
            App.LogError(new InvalidOperationException("Напоминания не сохранились", ex));
        }
        Changed?.Invoke();
    }
}
