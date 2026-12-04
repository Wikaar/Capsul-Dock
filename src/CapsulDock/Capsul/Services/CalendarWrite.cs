using System;
using System.Collections.Generic;

namespace WikarIsland.Services;

public sealed record CalendarDraft(string Title, DateTime Start, DateTime End, bool AllDay);

public static class CalendarWrite
{
    public static CalendarDraft? Parse(string? title, string? start, string? end, int? durationMinutes) => throw new NotImplementedException();
    public static string? MatchCalendar(IEnumerable<(string Id, string Name, string Role)> calendars, string wanted) => throw new NotImplementedException();
    public static string Confirmation(string calendarName, CalendarDraft d, DateTime today) => throw new NotImplementedException();
    public static bool HasWriteScope(string? scopes) => throw new NotImplementedException();
}
