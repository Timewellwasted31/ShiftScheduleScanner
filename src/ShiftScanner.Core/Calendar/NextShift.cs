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

    /// <summary>
    /// How long until the shift: "In 40 min", "In 5 h 20 min" under a day; from 24 hours on, whole days
    /// by the calendar and weeks ("In 4 days", "In 1 week 2 days"). During the shift: "Ends in 3 h 10 min".
    /// </summary>
    public static string When(UpcomingShift shift, DateTimeOffset now)
    {
        if (shift.OnNow(now)) return "Ends in " + Span(shift.End - now);
        var wait = shift.Start - now;
        if (wait.TotalHours < 24) return "In " + Span(wait);
        var days = shift.Day.Date.DayNumber - DateOnly.FromDateTime(now.ToOffset(shift.Start.Offset).DateTime).DayNumber;
        string N(int n, string unit) => $"{n} {unit}{(n == 1 ? "" : "s")}";
        return days < 7 ? "In " + N(days, "day")
            : "In " + N(days / 7, "week") + (days % 7 == 0 ? "" : " " + N(days % 7, "day"));
    }

    private static string Span(TimeSpan t)
    {
        var minutes = Math.Max(1, (int)Math.Ceiling(t.TotalMinutes));
        return minutes < 60 ? $"{minutes} min" : minutes % 60 == 0 ? $"{minutes / 60} h" : $"{minutes / 60} h {minutes % 60} min";
    }
}
