using System;
using System.Collections.Generic;
using System.Linq;
using WikarIsland.Services;
using Xunit;

namespace CapsulDock.Tests;

public class TimerReminderTests
{
    private static readonly DateTime Now = new(2026, 12, 22, 13, 0, 0); // вторник

    [Theory]
    [InlineData("сколько осталось на таймере", TimerAction.Status, 0)]
    [InlineData("сколько там осталось до конца таймера", TimerAction.Status, 0)]
    [InlineData("проверь таймер", TimerAction.Status, 0)]
    [InlineData("идёт ли таймер", TimerAction.Status, 0)]
    [InlineData("какой-то", null, 0)]
    [InlineData("отмени таймер", TimerAction.Cancel, 0)]
    [InlineData("выключи мой таймер", TimerAction.Cancel, 0)]
    [InlineData("останови помидор", TimerAction.Cancel, 0)]
    [InlineData("поставь таймер на паузу", TimerAction.Pause, 0)]
    [InlineData("поставь на паузу таймер", TimerAction.Pause, 0)]
    [InlineData("продолжи таймер", TimerAction.Resume, 0)]
    [InlineData("сними таймер с паузы", TimerAction.Resume, 0)]
    [InlineData("добавь к таймеру 5 минут", TimerAction.Add, 5)]
    [InlineData("добавь 5 минут к таймеру", TimerAction.Add, 5)]
    [InlineData("продли таймер на 1 час", TimerAction.Add, 60)]
    [InlineData("поставь таймер на 10 минут", null, 0)]
    [InlineData("таймер на 5 минут", null, 0)]
    [InlineData("таймер 10 мин чай", null, 0)]
    [InlineData("отмени таймер выключения", null, 0)]
    [InlineData("сколько времени", null, 0)]
    public void TimerPhrases(string text, TimerAction? action, int minutes)
    {
        TimerIntent? i = TimerVoice.Parse(text);
        Assert.Equal(action, i?.Action);
        Assert.Equal(minutes, i?.Minutes ?? 0);
    }

    [Fact]
    public void TimerStatusText()
    {
        Assert.Equal("Таймер сейчас не запущен.", TimerVoice.Status(false, false, "", default));
        Assert.Equal("Таймер «Чай» идёт, осталось 4 минуты 10 секунд.", TimerVoice.Status(true, false, "Чай", new TimeSpan(0, 4, 10)));
        Assert.Equal("Таймер на паузе, осталось 1 час 21 минута.", TimerVoice.Status(true, true, "Таймер", new TimeSpan(1, 21, 0)));
    }

    [Theory]
    [InlineData("какие у меня напоминания", ReminderAction.List, "", "")]
    [InlineData("покажи напоминания", ReminderAction.List, "", "")]
    [InlineData("мои напоминания", ReminderAction.List, "", "")]
    [InlineData("удали напоминание 2", ReminderAction.Remove, "2", "")]
    [InlineData("удали второе напоминание", ReminderAction.Remove, "второе", "")]
    [InlineData("отмени напоминание про врача", ReminderAction.Remove, "врача", "")]
    [InlineData("удали напоминание", ReminderAction.Remove, "", "")]
    [InlineData("не напоминай мне про врача", ReminderAction.Remove, "врача", "")]
    [InlineData("удали все напоминания", ReminderAction.RemoveAll, "", "")]
    [InlineData("перенеси напоминание про врача на завтра в 9", ReminderAction.Edit, "врача", "завтра в 9")]
    [InlineData("измени напоминание 1 на 18:30", ReminderAction.Edit, "1", "18:30")]
    [InlineData("перенеси второе напоминание на 10 минут", ReminderAction.Edit, "второе", "10 минут")]
    [InlineData("перенеси напоминание на завтра", ReminderAction.Edit, "", "завтра")]
    [InlineData("перенеси напоминание заявка на паспорт на пятницу в 10", ReminderAction.Edit, "заявка на паспорт", "пятницу в 10")]
    [InlineData("измени напоминание 1 на купить молоко", ReminderAction.Edit, "1", "купить молоко")]
    public void ReminderPhrases(string text, ReminderAction action, string which, string change) =>
        Assert.Equal(new ReminderIntent(action, which, change), ReminderRules.Parse(text));

    [Theory]
    [InlineData("напомни завтра в 9 врач")]
    [InlineData("удали задачу купить хлеб")]
    [InlineData("какая погода")]
    [InlineData("отмени выключение")]
    public void NotAboutReminders(string text) => Assert.Null(ReminderRules.Parse(text));

    private static List<Reminder> Items() => new()
    {
        new() { Text = "Позвонить врачу", Due = Now.Date.AddHours(18.5) },
        new() { Text = "Выпить таблетки", Due = Now.Date.AddDays(1).AddHours(9), Repeat = "daily" },
        new() { Text = "Позвонить маме", Due = Now.Date.AddDays(2).AddHours(10) },
    };

    [Theory]
    [InlineData("1", "Позвонить врачу")]
    [InlineData("номер 2", "Выпить таблетки")]
    [InlineData("последнее", "Позвонить маме")]
    [InlineData("врача", "Позвонить врачу")]
    [InlineData("таблетку", "Выпить таблетки")]
    [InlineData("18:30", "Позвонить врачу")]
    [InlineData("позвонить", "Позвонить врачу|Позвонить маме")]
    [InlineData("позвонить папе", "")]
    [InlineData("7", "")]
    public void Find(string which, string expected) =>
        Assert.Equal(expected, string.Join("|", ReminderRules.Find(Items(), which).Select(r => r.Text)));

    [Theory]
    [InlineData("завтра в 9", "2026-12-23 09:00")]
    [InlineData("завтра", "2026-12-23 18:30")]       // только день — время прежнее
    [InlineData("19:15", "2026-12-22 19:15")]
    [InlineData("9", "2026-12-23 09:00")]            // сегодня 9:00 уже прошло
    [InlineData("7 вечера", "2026-12-22 19:00")]
    [InlineData("10 минут", "2026-12-22 18:40")]
    [InlineData("час раньше", "2026-12-22 17:30")]
    [InlineData("через 20 минут", "2026-12-22 13:20")]
    [InlineData("пятницу в 10", "2026-12-25 10:00")]
    [InlineData("5 января в 8", "2027-01-05 08:00")]
    public void ChangeTime(string change, string due)
    {
        ReminderChange? c = ReminderRules.ParseChange(change, Items()[0], Now);
        Assert.Null(c!.Text);
        Assert.Equal(due, c.Due!.Value.ToString("yyyy-MM-dd HH:mm"));
    }

    [Fact]
    public void ChangeKeepsTheDayAndRepeat()
    {
        // напоминание послезавтра: «на 11» — тот же день, а не сегодня
        Assert.Equal(new DateTime(2026, 12, 24, 11, 0, 0), ReminderRules.ParseChange("11", Items()[2], Now)!.Due);
        Assert.Equal(new ReminderChange(Repeat: "weekdays"), ReminderRules.ParseChange("по будням", Items()[0], Now));
        Assert.Equal(new ReminderChange(Text: "Купить молоко"), ReminderRules.ParseChange("купить молоко", Items()[0], Now));
        Assert.Equal(new ReminderChange(Text: "2 батона хлеба"), ReminderRules.ParseChange("2 батона хлеба", Items()[0], Now));
        Assert.Equal(DayOfWeek.Monday, ReminderRules.OnAllowedDay(new DateTime(2026, 12, 26, 9, 0, 0), "weekdays").DayOfWeek);
    }

    [Theory]
    [InlineData("18:30", null, "", "2026-12-22 18:30")]
    [InlineData("9:00", null, "", "2026-12-23 09:00")]
    [InlineData("9:00", null, "tomorrow", "2026-12-23 09:00")]
    [InlineData("10:00", null, "2027-01-05", "2027-01-05 10:00")]
    [InlineData("", 15.0, "", "2026-12-22 13:15")]
    [InlineData("9:00", null, "today", null)]      // уже прошло
    [InlineData("25:00", null, "", null)]
    [InlineData("", null, "tomorrow", null)]       // нет времени
    [InlineData("", null, "", null)]
    [InlineData("", -5.0, "", null)]
    public void ToolTime(string at, double? minutes, string date, string? due)
    {
        DateTime? d = ReminderRules.DueFromArgs(at, minutes, date, Now, null, out string? error);
        Assert.Equal(due, d?.ToString("yyyy-MM-dd HH:mm"));
        Assert.Equal(due == null, error != null);
    }

    [Fact]
    public void ToolEditKeepsWhatIsNotNamed()
    {
        DateTime current = Items()[2].Due;
        Assert.Equal(current.Date.AddHours(12), ReminderRules.DueFromArgs("12:00", null, "", Now, current, out _));
        Assert.Equal(Now.Date.AddDays(1).AddHours(10), ReminderRules.DueFromArgs("", null, "tomorrow", Now, current, out _));
        Assert.Null(ReminderRules.DueFromArgs("", null, "", Now, current, out string? error));
        Assert.Null(error);
    }

    [Fact]
    public void Answers()
    {
        List<Reminder> all = Items();
        Assert.Equal("Напоминаний нет.", ReminderRules.List(new List<Reminder>(), Now));
        Assert.Equal("Напоминаний: 3. 1. «Позвонить врачу» сегодня в 18:30; 2. «Выпить таблетки» завтра в 09:00, каждый день; " +
                     "3. «Позвонить маме» 24 декабря в 10:00.", ReminderRules.List(all, Now));
        string which = ReminderRules.NotOne(all, ReminderRules.Find(all, "позвонить"), "позвонить", Now);
        Assert.StartsWith(ToolOutcomes.Failed, which);
        Assert.Contains("1. «Позвонить врачу»", which);
        Assert.Contains("3. «Позвонить маме»", which);
    }

    [Theory]
    [InlineData("в 18:30 позвонить маме", "2026-12-22 18:30", "позвонить маме", "none")]
    [InlineData("через 20 мин Духовка", "2026-12-22 13:20", "Духовка", "none")]
    [InlineData("завтра в 9 врач", "2026-12-23 09:00", "врач", "none")]
    [InlineData("каждый день в 9:00 таблетки", "2026-12-23 09:00", "таблетки", "daily")]
    [InlineData("по будням в 8 зарядка", "2026-12-23 08:00", "зарядка", "weekdays")]
    [InlineData("в пятницу в 7 вечера кино", "2026-12-25 19:00", "кино", "none")]
    [InlineData("в 10 часов выйти", "2026-12-23 10:00", "выйти", "none")]
    public void NewReminder(string input, string due, string text, string repeat)
    {
        Assert.True(TimeParse.TryParseReminder(input, Now, out DateTime d, out string what, out string rep));
        Assert.Equal((due, text, repeat), (d.ToString("yyyy-MM-dd HH:mm"), what, rep));
    }

    [Theory]
    [InlineData("врач")]
    [InlineData("завтра врач")]
    [InlineData("в 25 врач")]
    public void NoTime(string input) => Assert.False(TimeParse.TryParseReminder(input, Now, out _, out _, out _));

    [Theory]
    [InlineData("10", 600, "")]
    [InlineData("1 ч 30 мин чай", 5400, "чай")]
    [InlineData("1:30", 90, "")]
    [InlineData("1,5 часа", 5400, "")]
    [InlineData("полчаса", 1800, "")]
    public void Duration(string input, double seconds, string rest)
    {
        Assert.True(TimeParse.TryParseDuration(input, out TimeSpan d, out string r));
        Assert.Equal((seconds, rest), (d.TotalSeconds, r));
    }
}
