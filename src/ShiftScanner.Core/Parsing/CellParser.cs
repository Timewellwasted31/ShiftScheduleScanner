using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Parsing;

/// <summary>Turns one day cell (text + image hints) into a <see cref="DayResult"/> using fixed rules.</summary>
public sealed class CellParser(UserProfile profile, ShiftScanner.Core.Setup.ScheduleTemplate? template = null)
{
    private const double RoleMatchThreshold = 0.72;

    public (DayResult Day, List<Flag> Flags) Parse(DateOnly date, int dayIndex, CellReading cell, string? columnNote, string? outsideNote)
    {
        var flags = new List<Flag>();
        var text = (cell.Text ?? "").Trim();
        var holiday = profile.HolidayOn(date);
        var notes = new List<string>();
        if (!string.IsNullOrWhiteSpace(outsideNote))
        {
            notes.Add(outsideNote.Trim());
            flags.Add(new(FlagCode.NoteOutsideGrid, FlagSeverity.Info, $"Note outside the grid: \"{outsideNote.Trim()}\"", dayIndex));
        }
        if (cell.Hints.CutOff)
            flags.Add(new(FlagCode.CutOff, FlagSeverity.NeedsDecision, "This cell is cut off at the edge of the photo.", dayIndex));

        DayResult Make(DayKind kind) => new()
        {
            Date = date, Kind = kind, RawText = text, Confidence = cell.Confidence,
            HolidayName = holiday, Notes = notes,
        };

        var range = TimeRangeParser.TryParse(text)
                    ?? (template?.TimesWithoutAmPm == true ? TimeRangeParser.TryParseNoMeridiem(text) : null);
        var altRange = TimeRangeParser.TryParse(cell.AltText ?? "");
        if (range is null && altRange is not null && cell.AltText is { } alt)
        {
            // The second read found a time the first missed: use it.
            text = alt.Trim();
            range = altRange;
        }

        // Holiday name / "closed" written down the whole column: the store is closed.
        // A printed shift that survives in the cell (not struck) is still a conflict worth asking about.
        if (!string.IsNullOrWhiteSpace(columnNote))
        {
            var name = holiday is not null && TextFuzz.BestWindowSimilarity(columnNote, holiday) >= 0.6
                ? holiday
                : MatchHoliday(columnNote) ?? holiday ?? columnNote.Trim();
            var readable = profile.Holidays.Any(h => TextFuzz.BestWindowSimilarity(columnNote, h.Name) >= 0.6)
                           || TextFuzz.BestWindowSimilarity(columnNote, "Closed") >= 0.7;
            if (!readable)
                flags.Add(new(FlagCode.LowConfidence, FlagSeverity.Warning,
                    $"Writing down the whole column could not be read; treated as closed{(holiday is null ? "" : $" ({holiday})")}.", dayIndex));
            var closed = Make(DayKind.Closed) with { HolidayName = name };
            closed.Notes.Add($"Column note: {columnNote.Trim()}");
            if (range is not null && !cell.Hints.StrikeThrough && !LooksAllDayBlock(text, range, cell.Hints))
                flags.Add(new(FlagCode.UnrecognizedMark, FlagSeverity.NeedsDecision,
                    $"Column is marked \"{columnNote.Trim()}\" but a shift is printed in the cell.", dayIndex));
            return (closed, flags);
        }

        // No-shift marks.
        if (text.Length == 0 && !cell.Hints.HasInk) return (Make(DayKind.Blank), flags);
        if (IsNoShiftMark(text)) return (Make(DayKind.Off), flags);
        // Only dashes ("---", "--"): the spreadsheet's way of saying no shift.
        if (range is null && TextFuzz.Squash(text).Length == 0 && cell.Hints.DashesOnly && !cell.Hints.StrikeThrough)
            return (Make(DayKind.Blank), flags);
        if (range is null && TextFuzz.Squash(text).Length == 0 && text.Count(c => c is '-' or '–' or '—' or '_') >= 2 && !cell.Hints.Handwritten && !cell.Hints.StrikeThrough)
            return (Make(DayKind.Blank), flags);

        // Schedules whose cells hold a shift name or a number of hours instead of times.
        if (template is { CellKind: not ShiftScanner.Core.Setup.CellKind.TimeRange } && range is null && text.Length == 0 && !cell.Hints.Handwritten)
            return (Make(DayKind.Blank), flags);
        if (template?.CellKind == ShiftScanner.Core.Setup.CellKind.ShiftName && range is null)
            return ParseShiftName(text, dayIndex, flags, Make);
        if (template?.CellKind == ShiftScanner.Core.Setup.CellKind.Hours && range is null)
            return ParseHoursCell(text, dayIndex, flags, Make);
        if (range is not null && LooksAllDayBlock(text, range, cell.Hints)) return (Make(DayKind.Off), flags);

        // A handwritten two-part mark split by a slash can only be N/A (times use ':' and '-').
        if (range is null && cell.Hints.Handwritten &&
            System.Text.RegularExpressions.Regex.IsMatch(text, @"^\s*[A-Za-z0-9]{1,2}\s*/\s*[A-Za-z0-9]{1,2}\s*$"))
        {
            var off = Make(DayKind.Off);
            off.Notes.Add($"Handwritten \"{text}\" read as N/A.");
            return (off, flags);
        }

        // Handwritten marks recognised by shape come before the strike check: a long T bar is not a strike.
        // They step aside when the text reader saw something time-like ("10-4", "4:30", "pm"): that may be a
        // handwritten time, which must be flagged, not taken as off.
        var timeLike = LooksTimeLike(text) || LooksTimeLike(cell.AltText ?? "");
        if (range is null && !timeLike && cell.Hints.TMark && profile.NoShiftMarks.Any(m => TextFuzz.Squash(m) == "t"))
        {
            var off = Make(DayKind.Off);
            off.Notes.Add($"Handwritten T recognised by shape (text read as \"{OneLine(text)}\").");
            return (off, flags);
        }
        if (range is null && !timeLike && cell.Hints.NaMark && profile.NoShiftMarks.Any(m => TextFuzz.Squash(m) == "na"))
        {
            var off = Make(DayKind.Off);
            off.Notes.Add($"Handwritten N/A recognised by shape (text read as \"{OneLine(text)}\").");
            return (off, flags);
        }

        if (range is null && cell.Hints.StrikeThrough)
        {
            flags.Add(new(FlagCode.StrikeThrough, FlagSeverity.NeedsDecision,
                $"Cell has a line through it and the time could not be read (\"{OneLine(text)}\"): keep or drop?", dayIndex));
            return (Make(DayKind.Unresolved), flags);
        }

        if (range is null)
        {
            if (text.Length == 0 || TextFuzz.Squash(text).Length <= 2 && cell.Hints.Handwritten)
            {
                // Ink but nothing readable: maybe a large handwritten T that OCR missed.
                flags.Add(new(FlagCode.UnrecognizedMark, FlagSeverity.NeedsDecision,
                    $"Mark in cell could not be read (\"{text}\"). Off or shift?", dayIndex));
                return (Make(DayKind.Unresolved), flags);
            }
            flags.Add(new(FlagCode.UnrecognizedMark, FlagSeverity.NeedsDecision,
                $"No time range found in \"{OneLine(text)}\".", dayIndex));
            return (Make(DayKind.Unresolved), flags);
        }

        var day = Make(DayKind.Shift) with { Start = range.Start, End = range.End };

        if (range.End <= range.Start)
        {
            flags.Add(new(FlagCode.InvalidTimeRange, FlagSeverity.NeedsDecision,
                $"End {range.End:h:mmtt} is not after start {range.Start:h:mmtt}.", dayIndex));
            day = day with { Kind = DayKind.Unresolved };
        }

        // Role is the text after the time range (may wrap over two lines).
        var after = text[Math.Min(text.Length, range.Index + range.Length)..];
        var role = MatchRole(after);
        // Layouts whose cells hold only the times (no role) give a shift with no role, not a question.
        var roleless = after.Count(char.IsLetter) < 3 && (template?.CellsHaveRole == false || profile.Roles.Count == 0);
        if (role is null && roleless && !cell.Hints.Handwritten)
        {
            // fall through to the remaining checks with no role
        }
        else if (role is null)
        {
            if (cell.Hints.Handwritten)
            {
                // Handwritten time in an otherwise empty cell: propose, never accept.
                flags.Add(new(FlagCode.HandwrittenTime, FlagSeverity.NeedsDecision,
                    $"Handwritten time {range.Start:h:mmtt}–{range.End:h:mmtt}: confirm or edit.", dayIndex));
                return (day with { Kind = DayKind.Unresolved }, flags);
            }
            flags.Add(new(FlagCode.UnknownRole, FlagSeverity.NeedsDecision,
                $"Role not recognised: \"{OneLine(after)}\".", dayIndex));
            day = day with { Kind = DayKind.Unresolved };
        }
        else
        {
            day = day with { PrintedRole = role.Printed, RoleLabel = role.Label };
        }

        if (cell.Hints.Handwritten && role is not null)
        {
            flags.Add(new(FlagCode.HandwrittenTime, FlagSeverity.NeedsDecision,
                "Cell looks handwritten: confirm the time.", dayIndex));
            day = day with { Kind = DayKind.Unresolved };
        }

        if (cell.Hints.StrikeThrough)
        {
            flags.Add(new(FlagCode.StrikeThrough, FlagSeverity.NeedsDecision,
                "Printed shift has a line through it: keep or drop?", dayIndex));
            day = day with { Kind = DayKind.Unresolved };
        }

        if (cell.Hints.GreenHighlight && role is not null &&
            !string.Equals(role.Printed, profile.HighlightRole, StringComparison.OrdinalIgnoreCase))
        {
            flags.Add(new(FlagCode.HighlightRoleMismatch, FlagSeverity.Warning,
                $"Green highlight, but printed role is {role.Label}; keeping the printed role.", dayIndex));
        }

        if (altRange is not null && (altRange.Start != range.Start || altRange.End != range.End))
        {
            flags.Add(new(FlagCode.ReadsDisagree, FlagSeverity.NeedsDecision,
                $"Two reads disagree: {range.Start:h:mmtt}–{range.End:h:mmtt} or {altRange.Start:h:mmtt}–{altRange.End:h:mmtt}?", dayIndex));
            day = day with { Kind = DayKind.Unresolved };
        }

        if (range.Repaired)
            flags.Add(new(FlagCode.LowConfidence, FlagSeverity.Warning,
                $"Time read as {range.Start:h:mmtt}–{range.End:h:mmtt} after dropping a stray character (\"{range.Matched}\").", dayIndex));

        if (cell.Confidence < profile.MinConfidence)
            flags.Add(new(FlagCode.LowConfidence, FlagSeverity.NeedsDecision,
                $"Low reading confidence ({cell.Confidence:P0}).", dayIndex));

        return (day, flags);
    }

    private bool IsNoShiftMark(string text)
    {
        var sq = TextFuzz.Squash(text);
        foreach (var mark in profile.NoShiftMarks)
        {
            var m = TextFuzz.Squash(mark);
            if (m.Length == 0) continue;
            if (m.Length <= 2) { if (sq == m) return true; continue; }   // "t", "na": exact only
            if (TextFuzz.BestWindowSimilarity(sq, m) >= 0.8 && TimeRangeParser.TryParse(text) is null) return true;
        }
        // Handwritten "T" often reads as 7, 1, I, l, or "|".
        return sq is "t" or "tt" or "7" or "na" or "nia" or "wa";
    }

    /// <summary>Coloured block with a code letter and an all-day range starting at 12:00am.</summary>
    private static bool LooksAllDayBlock(string text, TimeRange range, CellHints hints) =>
        range.Start == TimeOnly.MinValue && (range.End >= new TimeOnly(23, 0) || range.End == TimeOnly.MinValue || hints.ColouredBlock);

    private RoleMapping? MatchRole(string text)
    {
        if (string.IsNullOrWhiteSpace(text) || profile.Roles.Count == 0) return null;
        var best = profile.Roles
            .Select(r => (r, s: Math.Max(TextFuzz.Similarity(r.Printed, text), TextFuzz.BestWindowSimilarity(text, r.Printed))))
            .MaxBy(x => x.s);
        return best.s >= RoleMatchThreshold ? best.r : null;
    }

    private string? MatchHoliday(string note)
    {
        var best = profile.Holidays.Select(h => (h.Name, s: TextFuzz.BestWindowSimilarity(note, h.Name))).MaxBy(x => x.s);
        return best.s >= 0.7 ? best.Name : null;
    }

    private static bool LooksTimeLike(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"\d\s*[-–—:.]\s*\d|\d\s*[ap]\.?m\b", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    private (DayResult, List<Flag>) ParseShiftName(string text, int dayIndex, List<Flag> flags, Func<DayKind, DayResult> make)
    {
        var name = OneLine(text);
        var known = template!.ShiftTimes.Keys
            .Select(k => (k, s: TextFuzz.Similarity(k, name))).OrderByDescending(x => x.s).FirstOrDefault();
        if (known.k is null || known.s < 0.8)
        {
            flags.Add(new(FlagCode.UnknownRole, FlagSeverity.NeedsDecision,
                $"Shift \"{name}\" has no times yet: what times is it?", dayIndex));
            return (make(DayKind.Unresolved) with { PrintedRole = name, RoleLabel = name }, flags);
        }
        var value = template.ShiftTimes[known.k];
        if (TextFuzz.Squash(value) == "off") return (make(DayKind.Off), flags);
        var r = TimeRangeParser.TryParse(value);
        if (r is null)
        {
            flags.Add(new(FlagCode.UnknownRole, FlagSeverity.NeedsDecision, $"Times for shift \"{known.k}\" (\"{value}\") can't be read.", dayIndex));
            return (make(DayKind.Unresolved), flags);
        }
        var overnight = r.End <= r.Start;
        var shift = make(DayKind.Shift) with { Start = r.Start, End = r.End, PrintedRole = known.k, RoleLabel = known.k, EndsNextDay = overnight };
        if (overnight) shift.Notes.Add($"\"{known.k}\" runs overnight: ends {r.End:h:mmtt} the next day.");
        return (shift, flags);
    }

    private (DayResult, List<Flag>) ParseHoursCell(string text, int dayIndex, List<Flag> flags, Func<DayKind, DayResult> make)
    {
        var hours = WeekParser.ParseQuarterHours(text);
        var start = TimeRangeParser.TryParse((template!.UsualStart ?? "") + "-11:59pm")?.Start;
        if (hours is null || hours <= 0 || hours > 16 || start is null)
        {
            flags.Add(new(FlagCode.UnrecognizedMark, FlagSeverity.NeedsDecision, $"Couldn't read hours from \"{OneLine(text)}\".", dayIndex));
            return (make(DayKind.Unresolved), flags);
        }
        var end = start.Value.AddMinutes((double)hours.Value * 60);
        if (end <= start.Value)
        {
            flags.Add(new(FlagCode.InvalidTimeRange, FlagSeverity.NeedsDecision, $"{hours:0.##} hours from {start:h:mmtt} runs past midnight.", dayIndex));
            return (make(DayKind.Unresolved), flags);
        }
        var day = make(DayKind.Shift) with { Start = start, End = end };
        day.Notes.Add($"Schedule shows {hours:0.##} h; start time {start:h:mmtt} assumed from setup.");
        return (day, flags);
    }

    /// <summary>The role part of a shift cell: the text after the time range, on one line.</summary>
    public static string? RoleText(string raw)
    {
        var r = TimeRangeParser.TryParse(raw);
        if (r is null) return null;
        var after = raw[Math.Min(raw.Length, r.Index + r.Length)..];
        return OneLine(after).Trim(' ', '-', '–', '—', '.', ',');
    }

    private static string OneLine(string s) => string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
}
