using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Calendar;

/// <summary>One calendar event to create for a shift.</summary>
public sealed record PlannedEvent(DateOnly Date, string Title, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<int> ReminderMinutes, string Description);

/// <summary>
/// Turns a read week into the calendar events to write. Only days read as a shift become events;
/// a day that still needs a decision is never guessed into the calendar, it is listed as held back.
/// </summary>
public static class CalendarPlanner
{
    /// <summary>The longest reminder lead Android calendars accept (four weeks, in minutes).</summary>
    public const int MaxReminderMinutes = 28 * 24 * 60;

    public static IReadOnlyList<PlannedEvent> Plan(WeekResult week, UserProfile profile)
    {
        var events = new List<PlannedEvent>();
        foreach (var day in week.Days)
        {
            if (day.Kind != DayKind.Shift || ShiftTimes.Instants(day, profile) is not { } when) continue;
            var title = string.IsNullOrWhiteSpace(day.PrintedRole)
                ? $"{profile.EmployerLabel} Shift" + (day.HolidayName is null ? "" : $" [{day.HolidayName}]")
                : profile.EventTitle(day.PrintedRole, day.HolidayName);
            var reminders = ShiftTimes.ReminderInstants(day, profile)
                .Select(t => (int)Math.Round((when.Start - t).TotalMinutes))
                .Where(m => m is >= 0 and <= MaxReminderMinutes).Distinct().OrderDescending().Take(5).ToList();
            events.Add(new PlannedEvent(day.Date, title.Trim(), when.Start, when.End, reminders, "Added by Shift Scanner from your schedule photo."));
        }
        return events;
    }

    /// <summary>Days left out of the calendar because they still need the user's decision.</summary>
    public static IReadOnlyList<DateOnly> HeldBack(WeekResult week) =>
        week.Days.Where(d => d.Kind == DayKind.Unresolved).Select(d => d.Date).ToList();
}
