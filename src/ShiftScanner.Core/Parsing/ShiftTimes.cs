using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Parsing;

/// <summary>
/// Shifts are stored as local wall-clock date + time; the UTC offset is applied per date from the
/// profile's time zone, so daylight-saving changes fall on the right days.
/// </summary>
public static class ShiftTimes
{
    public static DateTimeOffset ToInstant(DateOnly date, TimeOnly time, TimeZoneInfo tz)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        if (tz.IsInvalidTime(local)) local = local.AddHours(1);       // skipped hour in spring
        var offset = tz.IsAmbiguousTime(local)
            ? tz.GetAmbiguousTimeOffsets(local).Max()                  // first occurrence in autumn
            : tz.GetUtcOffset(local);
        return new DateTimeOffset(local, offset);
    }

    public static (DateTimeOffset Start, DateTimeOffset End)? Instants(DayResult day, UserProfile profile)
    {
        if (day.Start is not { } s || day.End is not { } e) return null;
        var tz = profile.TimeZone;
        return (ToInstant(day.Date, s, tz), ToInstant(day.EndsNextDay ? day.Date.AddDays(1) : day.Date, e, tz));
    }

    /// <summary>
    /// When each of the profile's reminders goes off for a shift, earliest first: the "before the shift"
    /// amounts, and the clock-time ones in the profile's time zone. A clock reminder that would fall
    /// after the shift has started is left out.
    /// </summary>
    public static IReadOnlyList<DateTimeOffset> ReminderInstants(DayResult day, UserProfile profile)
    {
        if (Instants(day, profile) is not { } shift) return [];
        var tz = profile.TimeZone;
        var all = profile.Reminders.Select(r => shift.Start - r)
            .Concat(profile.ClockReminders.Select(c => ToInstant(day.Date.AddDays(-c.DaysBefore), c.Time, tz)))
            .Where(t => t <= shift.Start);
        return all.Distinct().Order().ToList();
    }
}
