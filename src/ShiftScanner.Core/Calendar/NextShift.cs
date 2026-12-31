using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Calendar;

/// <summary>The shift to show first when the app opens.</summary>
public sealed record UpcomingShift(DayResult Day, DateTimeOffset Start, DateTimeOffset End)
{
    public bool OnNow(DateTimeOffset now) => Start <= now && now < End;
}

public static class NextShift
{
    /// <summary>
    /// The shift that is on now, or else the next one to start, among the scanned weeks. Null when no
    /// scanned shift ends after <paramref name="now"/>.
    /// </summary>
    public static UpcomingShift? Find(IEnumerable<WeekResult> weeks, UserProfile profile, DateTimeOffset now) =>
        weeks.SelectMany(w => w.Days)
             .Where(d => d.Kind == DayKind.Shift)
             .Select(d => ShiftTimes.Instants(d, profile) is { } t ? new UpcomingShift(d, t.Start, t.End) : null)
             .Where(s => s is not null && s.End > now)
             .OrderBy(s => s!.Start)
             .FirstOrDefault();

    /// <summary>"On now", "In 40 min", "In 3 h", "Tomorrow", "In 4 days".</summary>
    public static string When(UpcomingShift shift, DateTimeOffset now)
    {
        if (shift.OnNow(now)) return "On now";
        var wait = shift.Start - now;
        if (wait.TotalMinutes < 60) return $"In {Math.Max(1, (int)Math.Ceiling(wait.TotalMinutes))} min";
        var days = shift.Day.Date.DayNumber - DateOnly.FromDateTime(now.ToOffset(shift.Start.Offset).DateTime).DayNumber;
        return days switch
        {
            <= 0 => $"In {(int)Math.Round(wait.TotalHours)} h",
            1 => wait.TotalHours < 12 ? $"In {(int)Math.Round(wait.TotalHours)} h" : "Tomorrow",
            _ => $"In {days} days",
        };
    }
}
