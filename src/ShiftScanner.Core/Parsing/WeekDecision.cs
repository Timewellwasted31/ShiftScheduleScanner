using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Setup;

namespace ShiftScanner.Core.Parsing;

/// <summary>
/// The user's own answer for a day the reader would not decide. The reader never turns such a day into
/// a shift by itself; this is the one place it becomes a shift or a day off, and the week's totals and
/// flags are worked out again afterwards.
/// </summary>
public static class WeekDecision
{
    /// <summary>Days still waiting for the user, as indexes into <see cref="WeekResult.Days"/>.</summary>
    public static IReadOnlyList<int> Pending(WeekResult week) =>
        Enumerable.Range(0, week.Days.Count).Where(i => week.Days[i].Kind == DayKind.Unresolved).ToList();

    /// <summary>The role text printed in the day's cell, where the cell holds a time range followed by text.</summary>
    public static string? PrintedRoleText(DayResult day) =>
        CellParser.RoleText(day.RawText) is { Length: > 0 } text ? text : null;

    /// <summary>The user says they work that day. An end at or before the start means the shift ends the next day.</summary>
    public static WeekResult Shift(WeekResult week, int dayIndex, TimeOnly start, TimeOnly end, string? role,
        UserProfile profile, ScheduleTemplate? template)
    {
        var printed = string.IsNullOrWhiteSpace(role) ? null : role.Trim();
        var old = week.Days[dayIndex];
        var day = old with
        {
            Kind = DayKind.Shift, Start = start, End = end, EndsNextDay = end <= start,
            PrintedRole = printed, RoleLabel = printed is null ? null : profile.LabelFor(printed),
            Notes = [.. old.Notes.Where(n => n != DecidedNote), DecidedNote],
        };
        return Rebuild(week, dayIndex, day, profile, template);
    }

    /// <summary>The user says there is no shift that day.</summary>
    public static WeekResult Off(WeekResult week, int dayIndex, UserProfile profile, ScheduleTemplate? template)
    {
        var old = week.Days[dayIndex];
        var day = old with
        {
            Kind = DayKind.Off, Start = null, End = null, EndsNextDay = false, PrintedRole = null, RoleLabel = null,
            Notes = [.. old.Notes.Where(n => n != DecidedNote), DecidedNote],
        };
        return Rebuild(week, dayIndex, day, profile, template);
    }

    public const string DecidedNote = "Decided by you.";

    /// <summary>
    /// Other days held back for nothing but the same printed role, once the user has said what that role
    /// is: their times were read cleanly, so the one answer settles them too.
    /// </summary>
    public static IReadOnlyList<int> SameRoleOnly(WeekResult week, int dayIndex)
    {
        var role = PrintedRoleText(week.Days[dayIndex]);
        if (role is null) return [];
        return Pending(week).Where(i => i != dayIndex
            && week.Days[i] is { Start: not null, End: not null } d && d.End > d.Start
            && string.Equals(PrintedRoleText(d), role, StringComparison.OrdinalIgnoreCase)
            && week.Flags.Where(f => f.DayIndex == i && f.Severity == FlagSeverity.NeedsDecision).All(f => f.Code == FlagCode.UnknownRole)).ToList();
    }

    /// <summary>Turns the days from <see cref="SameRoleOnly"/> into shifts with the times read and the role now known.</summary>
    public static WeekResult SettleSameRole(WeekResult week, IReadOnlyList<int> days, string role, UserProfile profile, ScheduleTemplate? template)
    {
        foreach (var i in days)
            week = Shift(week, i, week.Days[i].Start!.Value, week.Days[i].End!.Value, role, profile, template);
        return week;
    }

    private static WeekResult Rebuild(WeekResult week, int dayIndex, DayResult day, UserProfile profile, ScheduleTemplate? template)
    {
        var days = week.Days.ToList();
        days[dayIndex] = day;
        // The questions about this day are answered; the week's total is checked again from scratch.
        var flags = week.Flags.Where(f => !(f.DayIndex == dayIndex && f.Severity == FlagSeverity.NeedsDecision)
                                          && f.Code != FlagCode.NetHoursMismatch).ToList();
        var (calculated, mismatch) = WeekParser.CheckHours(days, week.PrintedNetHours, profile, template);
        if (mismatch is not null) flags.Add(mismatch);
        return week with { Days = days, Flags = flags, CalculatedNetHours = calculated };
    }
}
