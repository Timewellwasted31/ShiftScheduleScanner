using System.Globalization;
using System.Text.RegularExpressions;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Parsing;

/// <summary>Combines header, day cells and net hours into a checked <see cref="WeekResult"/>.</summary>
public sealed partial class WeekParser(UserProfile profile, ShiftScanner.Core.Setup.ScheduleTemplate? template = null)
{
    private readonly bool _dayFirst = template?.DayFirst ?? true;
    private readonly DayOfWeek _weekStartsOn = template?.WeekStartsOn ?? DayOfWeek.Sunday;

    private readonly CellParser _cells = new(profile, template);

    /// <param name="referenceDate">Used only to pick the year if the week-begin line is unreadable.</param>
    public WeekResult Parse(WeekReading reading, DateOnly? referenceDate = null)
    {
        var flags = new List<Flag>();
        var weekStart = ResolveWeekStart(reading, referenceDate ?? DateOnly.FromDateTime(DateTime.Today), flags);

        var days = new List<DayResult>(7);
        for (var i = 0; i < 7; i++)
        {
            var date = weekStart.AddDays(i);
            var cell = i < reading.Cells.Length ? reading.Cells[i] : CellReading.Empty;
            var (day, f) = _cells.Parse(date, i, cell, reading.ColumnNotes.ElementAtOrDefault(i), reading.OutsideNotes.ElementAtOrDefault(i));
            days.Add(day);
            flags.AddRange(f);
        }

        // Net hours are whole quarter hours. A value that isn't one is a misread; a second read can stand in,
        // and two valid reads that differ are flagged.
        var mainHours = Quarter(ParseHours(reading.NetHoursCell?.Text));
        var altHours = Quarter(ParseHours(reading.NetHoursCell?.AltText));
        var printed = mainHours ?? altHours;
        if (mainHours is not null && altHours is not null && mainHours != altHours)
            flags.Add(new(FlagCode.ReadsDisagree, FlagSeverity.NeedsDecision,
                $"Total Net Hours read as {mainHours:0.00} and {altHours:0.00}."));
        var (calculated, mismatch) = CheckHours(days, printed, profile, template);
        if (printed is null)
        {
            flags.Add(new(FlagCode.NetHoursUnreadable, FlagSeverity.NeedsDecision,
                $"Total Net Hours could not be read (\"{reading.NetHoursCell?.Text}\" / \"{reading.NetHoursCell?.AltText}\"); calculated {calculated:0.00}."));
        }
        else if (mismatch is not null) flags.Add(mismatch);
        // When the printed total agrees with the independently calculated one, that agreement is the
        // confidence check; the reader's own confidence score adds nothing.

        return new WeekResult
        {
            WeekStart = weekStart,
            Days = days,
            PrintedNetHours = printed,
            CalculatedNetHours = calculated,
            Flags = flags,
        };
    }

    /// <summary>
    /// Paid hours of the days read as shifts, and the flag to raise when a printed total disagrees.
    /// Also used after the user decides a day, so the total is always checked the same way.
    /// </summary>
    public static (decimal Calculated, Flag? Mismatch) CheckHours(IReadOnlyList<DayResult> days, decimal? printed,
        UserProfile profile, ShiftScanner.Core.Setup.ScheduleTemplate? template)
    {
        // Hours-only schedules print the hours worked: no break rule applies.
        decimal Paid(DayResult d) => template?.CellKind == ShiftScanner.Core.Setup.CellKind.Hours
            ? (decimal)Math.Round(d.LengthHours, 2) : profile.BreakRule.PaidHours(d.LengthHours);
        var calculated = days.Where(d => d.Kind == DayKind.Shift).Sum(Paid);
        if (printed is null || printed == calculated) return (calculated, null);
        var pending = days.Where(d => d.Kind == DayKind.Unresolved && d.Start is not null).Sum(Paid);
        var hint = pending > 0 && printed == calculated + pending
            ? $" Counting the {pending:0.00}h awaiting a decision would match."
            : "";
        return (calculated, new(FlagCode.NetHoursMismatch, FlagSeverity.NeedsDecision,
            $"Printed net hours {printed:0.00} ≠ calculated {calculated:0.00}. Whole week needs checking.{hint}"));
    }

    private DateOnly ResolveWeekStart(WeekReading reading, DateOnly reference, List<Flag> flags)
    {
        var fromLine = HeaderParser.ParseWeekBegin(reading.WeekBeginText)
                       ?? HeaderParser.ParseWeekBeginNumeric(reading.WeekBeginText, _dayFirst, reference, _weekStartsOn);
        var headers = reading.DayHeaders.Select(h => HeaderParser.ParseDayHeader(h, _dayFirst)).ToArray();

        DateOnly start;
        if (fromLine is { } w)
        {
            start = w;
        }
        else
        {
            // Rebuild from the column headers: each readable header votes for a week start.
            // A header that prints its year ("05/03/2055") is taken as written; otherwise the nearest year.
            var votes = headers.Select((h, i) => h is null ? (DateOnly?)null
                    : h.Year is { } yr && h.Day <= DateTime.DaysInMonth(yr, h.Month) ? new DateOnly(yr, h.Month, h.Day).AddDays(-i)
                    : NearestDate(h.Day, h.Month, reference.AddDays(i))?.AddDays(-i))
                               .Where(d => d is not null).Select(d => d!.Value)
                               .GroupBy(d => d).OrderByDescending(g => g.Count()).FirstOrDefault();
            if (votes is null)
            {
                flags.Add(new(FlagCode.HeaderUnreadable, FlagSeverity.NeedsDecision,
                    reading.DayHeaders.Any(h => HeaderParser.ParseDayName(h) is not null)
                        ? $"This schedule names the days but prints no dates; assuming the week starting {reference.AddDays(-(((int)reference.DayOfWeek - (int)_weekStartsOn + 7) % 7)):ddd MMM d, yyyy}. Check the week."
                        : "Neither the week-begin line nor any day header could be read."));
                start = reference.AddDays(-(((int)reference.DayOfWeek - (int)_weekStartsOn + 7) % 7));
                return start;
            }
            start = votes.Key;
            flags.Add(new(FlagCode.HeaderUnreadable, FlagSeverity.Warning,
                $"Week-begin line unreadable; week start {start:MMM d, yyyy} rebuilt from the day headers."));
        }

        // A week far from when the photo was taken usually means a misread year or month.
        if (Math.Abs(start.DayNumber - reference.DayNumber) > 120)
            flags.Add(new(FlagCode.DateMismatch, FlagSeverity.NeedsDecision,
                $"The week of {start:MMM d, yyyy} is {Math.Abs(start.DayNumber - reference.DayNumber)} days from when the photo was taken; check the date."));
        if (start.DayOfWeek != _weekStartsOn)
            flags.Add(new(FlagCode.DateMismatch, FlagSeverity.NeedsDecision,
                $"Week start {start:ddd MMM d} is not a {_weekStartsOn}."));

        for (var i = 0; i < 7; i++)
        {
            var expected = start.AddDays(i);
            var h = headers.ElementAtOrDefault(i);
            if (h is null)
            {
                flags.Add(new(FlagCode.DateRebuilt, FlagSeverity.Info,
                        $"Header for {expected:ddd} unreadable; date {expected:MMM d} rebuilt from the week start.", i));
                continue;
            }
            if (h.Day != expected.Day || h.Month != expected.Month || (h.DayOfWeek is { } dw && dw != expected.DayOfWeek))
                flags.Add(new(FlagCode.DateMismatch, FlagSeverity.NeedsDecision,
                    $"Column {i + 1} header reads {h.DayOfWeek?.ToString()[..3]} {h.Day:00}/{h.Month:00}, but the week start gives {expected:ddd dd/MM}.", i));
        }
        return start;
    }

    /// <summary>The date with this day/month closest to <paramref name="near"/> (handles Dec→Jan).</summary>
    private static DateOnly? NearestDate(int day, int month, DateOnly near)
    {
        DateOnly? best = null;
        foreach (var y in new[] { near.Year - 1, near.Year, near.Year + 1 })
        {
            if (day > DateTime.DaysInMonth(y, month)) continue;
            var d = new DateOnly(y, month, day);
            if (best is null || Math.Abs(d.DayNumber - near.DayNumber) < Math.Abs(best.Value.DayNumber - near.DayNumber)) best = d;
        }
        return best;
    }

    [GeneratedRegex(@"(?<n>[0-9OoIlSs|]{1,3})\s*[.,:]\s*(?<f>[0-9OoIlSs|]{2})")]
    private static partial Regex HoursRegex();

    [GeneratedRegex(@"\b(?<n>[0-9OoIlSs|]{1,3})\b")]
    private static partial Regex WholeHoursRegex();

    private static decimal? Quarter(decimal? v) => v is { } x && x * 4 == Math.Floor(x * 4) ? x : null;

    /// <summary>Hours read from text, only if they are a whole quarter hour (the only values the schedule prints).</summary>
    public static decimal? ParseQuarterHours(string? text) => Quarter(ParseHours(text));

    public static decimal? ParseHours(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = HoursRegex().Match(text);
        if (m.Success)
        {
            var s = TextFuzz.ToDigits(m.Groups["n"].Value) + "." + TextFuzz.ToDigits(m.Groups["f"].Value);
            if (decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var v) && v <= 80) return v;
        }
        var w = WholeHoursRegex().Match(text);
        if (w.Success && decimal.TryParse(TextFuzz.ToDigits(w.Groups["n"].Value), NumberStyles.Integer, CultureInfo.InvariantCulture, out var whole) && whole <= 80)
            return whole;
        return null;
    }
}
