using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Storage;
using ShiftScanner.Core.Calendar;
using ShiftScanner.Core.Sharing;
using ShiftScanner.Core.Setup;
using OpenCvSharp;
using ShiftScanner.Samples;

namespace ShiftScanner.Tests;

/// <summary>Parser tests on cell text alone — no photos needed.</summary>
public class ParserTests
{
    private static readonly UserProfile Profile = SampleProfile.Create();
    private static WeekParser Parser => new(Profile);

    public static TheoryData<string> WeekIds()
    {
        var d = new TheoryData<string>();
        foreach (var w in ExpectedWeeks.All) d.Add(w.Id);
        return d;
    }

    internal static void AssertMatches(ExpectedWeek expected, WeekResult result)
    {
        Assert.Equal(expected.Start, result.WeekStart);
        for (var i = 0; i < 7; i++)
        {
            var e = expected.Days[i];
            var a = result.Days[i];
            var where = $"{expected.Id} {a.Date:ddd MMM d}";
            Assert.True(e.Kind == a.Kind, $"{where}: expected {e.Kind}, got {a.Kind} (\"{a.RawText}\")");
            Assert.Equal(expected.Start.AddDays(i), a.Date);
            if (e.Kind == DayKind.Shift)
            {
                Assert.True(e.StartTime == a.Start, $"{where}: start {a.Start}");
                Assert.True(e.EndTime == a.End, $"{where}: end {a.End}");
                Assert.True(e.Role == a.PrintedRole, $"{where}: role {a.PrintedRole}");
            }
            if (e.Holiday is not null) Assert.True(e.Holiday == a.HolidayName, $"{where}: holiday {a.HolidayName}");
        }
        Assert.Equal(expected.NetHours, result.PrintedNetHours);
        Assert.Equal(expected.NetHours, result.CalculatedNetHours);
    }

    [Theory, MemberData(nameof(WeekIds))]
    public void Clean_reading_parses_to_expected_row(string id)
    {
        var w = ExpectedWeeks.ById(id);
        var r = Parser.Parse(ExpectedWeeks.CleanReading(w));
        AssertMatches(w, r);
        // Only the green-highlight hint may raise a warning; nothing needs a decision.
        Assert.All(r.Flags.Where(f => f.Severity != FlagSeverity.Info),
            f => Assert.Equal(FlagCode.HighlightRoleMismatch, f.Code));
        Assert.Equal(w.GreenHighlight.Length, r.Flags.Count(f => f.Code == FlagCode.HighlightRoleMismatch));
    }

    [Theory]
    [InlineData("9:00am-6:00pm", 9, 0, 18, 0)]
    [InlineData("9:OOam-6:0Opm", 9, 0, 18, 0)]          // letter O for zero
    [InlineData("1:00pm - 9:30prn", 13, 0, 21, 30)]     // m read as rn
    [InlineData("l0:00am-5:00pm", 10, 0, 17, 0)]        // l for 1
    [InlineData("9.15am–6.15pm", 9, 15, 18, 15)]         // dots and en dash
    [InlineData("2:00 pm-10:30 pm\nShift Leader", 14, 0, 22, 30)]
    [InlineData("12:00am-11:59pm", 0, 0, 23, 59)]
    [InlineData("8:3Oam-S:30pm", 8, 30, 17, 30)]         // S for 5
    public void Time_ranges_tolerate_misreads(string text, int sh, int sm, int eh, int em)
    {
        var r = TimeRangeParser.TryParse(text);
        Assert.NotNull(r);
        Assert.Equal(new TimeOnly(sh, sm), r.Start);
        Assert.Equal(new TimeOnly(eh, em), r.End);
    }

    [Theory]
    [InlineData("Shift Leader")]
    [InlineData("T")]
    [InlineData("")]
    [InlineData("25:00am-6:00pm")]
    public void Non_ranges_are_rejected(string text) => Assert.Null(TimeRangeParser.TryParse(text));

    [Theory]
    [InlineData("Week Begin: October-11-26", 2026, 10, 11)]
    [InlineData("Week Begin: 0ctober-1l-26", 2026, 10, 11)]
    [InlineData("Employee Schedule  Week Begin:December-27-26", 2026, 12, 27)]
    [InlineData("Week Begin: Januray-03-27", 2027, 1, 3)]
    public void Week_begin_line_parses(string text, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), HeaderParser.ParseWeekBegin(text));

    [Theory]
    [InlineData("Wed, 14/10", DayOfWeek.Wednesday, 14, 10)]
    [InlineData("Fri, O1/O1", DayOfWeek.Friday, 1, 1)]
    [InlineData("5at, 02/01", DayOfWeek.Saturday, 2, 1)]
    public void Day_headers_parse(string text, DayOfWeek dow, int d, int m)
    {
        var h = HeaderParser.ParseDayHeader(text);
        Assert.NotNull(h);
        Assert.Equal(dow, h.DayOfWeek);
        Assert.Equal(d, h.Day);
        Assert.Equal(m, h.Month);
    }

    [Fact]
    public void Week_spanning_new_year_gives_each_day_its_year()
    {
        var r = Parser.Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week40")));
        Assert.Equal(new DateOnly(2026, 12, 31), r.Days[4].Date);
        Assert.Equal(new DateOnly(2027, 1, 1), r.Days[5].Date);
        Assert.Equal(new DateOnly(2027, 1, 2), r.Days[6].Date);
        Assert.DoesNotContain(r.Flags, f => f.Code == FlagCode.DateMismatch);
    }

    [Fact]
    public void Magnet_over_a_date_cell_rebuilds_it_from_week_start()
    {
        var w = ExpectedWeeks.ById("week30");
        var reading = ExpectedWeeks.CleanReading(w);
        reading.DayHeaders[3] = null;               // hidden
        reading.DayHeaders[4] = "Th";               // partly hidden, unreadable
        var r = Parser.Parse(reading);
        AssertMatches(w, r);
        Assert.Equal(2, r.Flags.Count(f => f.Code == FlagCode.DateRebuilt));
        Assert.False(r.NeedsReview);
    }

    [Fact]
    public void Magnet_over_week_begin_line_rebuilds_from_headers()
    {
        var w = ExpectedWeeks.ById("week40");
        var reading = ExpectedWeeks.CleanReading(w) with { WeekBeginText = "Week Beg" };
        var r = Parser.Parse(reading, referenceDate: new DateOnly(2026, 12, 23));
        AssertMatches(w, r);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.HeaderUnreadable);
    }

    [Fact]
    public void Header_disagreeing_with_week_start_is_flagged()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29"));
        reading.DayHeaders[2] = "Tue, 14/10";       // should be 13/10
        var r = Parser.Parse(reading);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.DateMismatch && f.DayIndex == 2);
        Assert.True(r.NeedsReview);
    }

    [Fact]
    public void Net_hours_mismatch_flags_the_week()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29")) with { NetHoursCell = new("40.00") };
        var r = Parser.Parse(reading);
        var f = Assert.Single(r.Flags, f => f.Code == FlagCode.NetHoursMismatch);
        Assert.Null(f.DayIndex);
        Assert.True(r.NeedsReview);
    }

    [Theory]
    [InlineData("32.0O", 32.00)]
    [InlineData("38,5O", 38.50)]
    [InlineData("4O.00", 40.00)]
    [InlineData("40", 40)]
    public void Net_hours_tolerate_misreads(string text, double expected) =>
        Assert.Equal((decimal)expected, WeekParser.ParseHours(text));

    [Theory]
    [InlineData(9.0, 8.0)]
    [InlineData(8.5, 8.0)]
    [InlineData(7.0, 6.5)]
    public void Break_rule_matches_brief(double length, double paid) =>
        Assert.Equal((decimal)paid, BreakRule.Default.PaidHours(length));

    [Fact]
    public void Strike_through_asks_keep_or_drop()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[2] = reading.Cells[2] with { Hints = reading.Cells[2].Hints with { StrikeThrough = true } };
        var r = Parser.Parse(reading);
        Assert.Equal(DayKind.Unresolved, r.Days[2].Kind);
        Assert.Equal(new TimeOnly(13, 0), r.Days[2].Start);   // kept for the keep/drop question
        Assert.Contains(r.Flags, f => f.Code == FlagCode.StrikeThrough && f.DayIndex == 2);
        // Net hours: printed 40 vs 32 resolved, with a hint that the struck shift would make it match.
        Assert.Contains(r.Flags, f => f.Code == FlagCode.NetHoursMismatch && f.Message.Contains("would match"));
    }

    [Fact]
    public void Handwritten_time_in_empty_cell_is_never_auto_accepted()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29"));
        reading.Cells[1] = new CellReading("10-4pm 10:00am-4:00pm", 0.55) { Hints = new() { HasInk = true, Handwritten = true } };
        var r = Parser.Parse(reading);
        Assert.Equal(DayKind.Unresolved, r.Days[1].Kind);
        Assert.Equal(new TimeOnly(10, 0), r.Days[1].Start);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.HandwrittenTime && f.DayIndex == 1);
    }

    [Fact]
    public void Green_highlight_never_changes_printed_role()
    {
        var w = ExpectedWeeks.ById("week35");
        var r = Parser.Parse(ExpectedWeeks.CleanReading(w));
        Assert.Equal("CSR", r.Days[1].RoleLabel);
        Assert.Equal(DayKind.Shift, r.Days[1].Kind);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.HighlightRoleMismatch && f.DayIndex == 1);
    }

    [Fact]
    public void Note_outside_grid_is_shown_but_changes_nothing()
    {
        var w = ExpectedWeeks.ById("week39");
        var reading = ExpectedWeeks.CleanReading(w);
        reading.OutsideNotes[4] = "Store hours 9-5";
        var r = Parser.Parse(reading);
        AssertMatches(w, r);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.NoteOutsideGrid && f.DayIndex == 4);
        Assert.Contains("Store hours 9-5", r.Days[4].Notes);
    }

    [Fact]
    public void Low_confidence_field_is_flagged()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[3] = reading.Cells[3] with { Confidence = 0.4 };
        var r = Parser.Parse(reading);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.LowConfidence && f.DayIndex == 3);
    }

    [Fact]
    public void Cut_off_cell_is_reported()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[6] = reading.Cells[6] with { Hints = reading.Cells[6].Hints with { CutOff = true } };
        var r = Parser.Parse(reading);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.CutOff && f.DayIndex == 6);
    }

    [Fact]
    public void End_before_start_is_flagged()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[2] = new CellReading("9:30pm-1:00pm\nShift Leader") { Hints = new() { HasInk = true } };
        var r = Parser.Parse(reading);
        Assert.Equal(DayKind.Unresolved, r.Days[2].Kind);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.InvalidTimeRange);
    }

    [Fact]
    public void Unreadable_ink_is_flagged_not_guessed()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29"));
        reading.Cells[2] = new CellReading("", 0.2) { Hints = new() { HasInk = true, Handwritten = true } };
        var r = Parser.Parse(reading);
        Assert.Equal(DayKind.Unresolved, r.Days[2].Kind);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.UnrecognizedMark && f.DayIndex == 2);
    }

    [Fact]
    public void Wrapped_and_misread_role_still_matches()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29"));
        reading.Cells[3] = new CellReading("9:00am-6:00pm\nO60 - Customer Servlce\nRepresentatlve") { Hints = new() { HasInk = true } };
        var r = Parser.Parse(reading);
        Assert.Equal("CSR", r.Days[3].RoleLabel);
    }

    [Fact]
    public void Daylight_saving_is_applied_per_date()
    {
        var tz = Profile.TimeZone;
        var fri = ShiftTimes.ToInstant(new DateOnly(2026, 10, 30), new TimeOnly(9, 0), tz);   // EDT
        var mon = ShiftTimes.ToInstant(new DateOnly(2026, 11, 2), new TimeOnly(9, 0), tz);    // EST, after Nov 1
        Assert.Equal(TimeSpan.FromHours(-4), fri.Offset);
        Assert.Equal(TimeSpan.FromHours(-5), mon.Offset);
        Assert.Equal(9, mon.Hour);
    }

    [Fact]
    public void Event_title_uses_profile_pattern_and_holiday_tag()
    {
        Assert.Equal("Corner Market Shift – CSR", Profile.EventTitle("060 - Customer Service Representative", null));
        Assert.Equal("Corner Market Shift – Shift Leader [Remembrance Day]", Profile.EventTitle("Shift Leader", "Remembrance Day"));
    }

    [Fact]
    public void Profile_round_trips_through_json()
    {
        var back = UserProfile.FromJson(Profile.ToJson());
        Assert.Equal(Profile.PrintedName, back.PrintedName);
        Assert.Equal(Profile.Reminders, back.Reminders);
        Assert.Equal(8.0m, back.BreakRule.PaidHours(9));
        Assert.Equal("CSR", back.LabelFor("060 - Customer Service Representative"));
    }
}

public class TimeRepairTests
{
    [Fact]
    public void Dash_fragment_before_end_hour_is_repaired_and_marked()
    {
        var r = TimeRangeParser.TryParse("9:00am-—86:00pm");
        Assert.NotNull(r);
        Assert.Equal(new TimeOnly(18, 0), r.End);
        Assert.True(r.Repaired);
    }

    [Fact]
    public void Repaired_time_raises_a_flag()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[2] = new CellReading("1:00pm-—89:30pm\nShift Leader") { Hints = new() { HasInk = true } };
        var r = new WeekParser(SampleProfile.Create()).Parse(reading);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.LowConfidence && f.DayIndex == 2);
    }

    [Fact]
    public void Second_read_disagreeing_is_flagged()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        reading.Cells[2] = reading.Cells[2] with { AltText = "1:00pm-8:30pm\nShift Leader" };
        var r = new WeekParser(SampleProfile.Create()).Parse(reading);
        Assert.Equal(DayKind.Unresolved, r.Days[2].Kind);
        Assert.Contains(r.Flags, f => f.Code == FlagCode.ReadsDisagree && f.DayIndex == 2);
    }

    [Fact]
    public void Handwritten_slash_mark_reads_as_na()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29"));
        reading.Cells[2] = new CellReading("7/4") { Hints = new() { HasInk = true, Handwritten = true } };
        var r = new WeekParser(SampleProfile.Create()).Parse(reading);
        Assert.Equal(DayKind.Off, r.Days[2].Kind);
    }
}

public class NameMatcherTests
{
    [Theory]
    [InlineData("Jordan Lee", "Lee, Jordan [CAS,THECL]")]
    [InlineData("Lee, Jordan", "Lee, Jordan [CAS,THECL]")]
    [InlineData("Sam Carter", "Carter, Sam Morgan [PERM,FT,SL,KEYS]")]
    [InlineData("Carter, Sam Morgan", "Carter, Sam Morgan\n[PERM,FT,SL,KEYS]")]
    [InlineData("Jordan Lee", "Lce, Jordan |CAS,THECL]")]   // OCR misread of the surname
    public void Matches_in_any_word_order(string entered, string printed) =>
        Assert.True(NameMatcher.Score(entered, printed) >= NameMatcher.Threshold);

    [Theory]
    [InlineData("Jordan Lee", "Patel, Priya [PERM,FT,KEYS]")]
    [InlineData("Sam Carter", "Carter, Mary [CAS]")]                // same surname, different person
    [InlineData("Sam Rivera", "Nguyen, Alex [CAS,SL]")]
    public void Rejects_other_people(string entered, string printed) =>
        Assert.True(NameMatcher.Score(entered, printed) < NameMatcher.Threshold);
}

public class ReminderTests
{
    private static DayResult Shift(DateOnly date) =>
        new() { Date = date, Kind = DayKind.Shift, Start = new TimeOnly(9, 0), End = new TimeOnly(18, 0) };

    [Fact]
    public void Reminders_fire_before_the_shift_and_at_set_times()
    {
        var p = SampleProfile.Create();
        p.Reminders.Clear();
        p.Reminders.Add(TimeSpan.FromHours(1));
        p.ClockReminders.Add(new(1, new TimeOnly(20, 0)));   // 8 pm the day before
        p.ClockReminders.Add(new(0, new TimeOnly(7, 0)));    // 7 am the same day
        p.ClockReminders.Add(new(0, new TimeOnly(12, 0)));   // after the shift has started: left out
        var times = ShiftTimes.ReminderInstants(Shift(new DateOnly(2026, 11, 2)), p);
        Assert.Equal(3, times.Count);
        Assert.Equal(new DateTimeOffset(2026, 11, 1, 20, 0, 0, TimeSpan.FromHours(-5)), times[0]);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 7, 0, 0, TimeSpan.FromHours(-5)), times[1]);
        Assert.Equal(new DateTimeOffset(2026, 11, 2, 8, 0, 0, TimeSpan.FromHours(-5)), times[2]);
    }

    [Fact]
    public void Changing_the_time_zone_moves_shifts_and_reminders()
    {
        var p = SampleProfile.Create();
        p.TimeZoneId = "America/Vancouver";
        var shift = ShiftTimes.Instants(Shift(new DateOnly(2026, 11, 2)), p)!.Value;
        Assert.Equal(TimeSpan.FromHours(-8), shift.Start.Offset);
        Assert.Equal(9, shift.Start.Hour);
        Assert.Equal(TimeSpan.FromHours(-7), ShiftTimes.Instants(Shift(new DateOnly(2026, 10, 30)), p)!.Value.Start.Offset);
    }

    [Fact]
    public void Clock_reminders_survive_saving()
    {
        var p = SampleProfile.Create();
        p.ClockReminders.Add(new(7, new TimeOnly(18, 30)));
        var back = UserProfile.FromJson(p.ToJson());
        Assert.Equal(p.ClockReminders, back.ClockReminders);
        Assert.Equal(p.Reminders, back.Reminders);
    }
}

public class HistoryAndCalendarTests
{
    private static WeekResult Week30() => new WeekParser(SampleProfile.Create()).Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30")));

    [Fact]
    public void Scanned_weeks_are_kept_and_listed_newest_first()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sss_weeks_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WeekStore(dir);
            Assert.Empty(store.Recent());
            var a = Week30();
            var b = new WeekParser(SampleProfile.Create()).Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week29")));
            store.Save(a, new DateTime(2026, 12, 1));
            store.Save(b, new DateTime(2026, 12, 2));
            var recent = store.Recent();
            Assert.Equal(2, recent.Count);
            Assert.True(recent[0].Week.WeekStart > recent[1].Week.WeekStart);
            var back = store.Load(a.WeekStart)!;
            Assert.True(WeekStore.SameShifts(a, back.Week));
            Assert.Equal(a.CalculatedNetHours, back.Week.CalculatedNetHours);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Rescanning_a_week_keeps_its_calendar_links_but_a_changed_week_needs_adding_again()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sss_weeks_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WeekStore(dir);
            var first = store.Save(Week30(), DateTime.Now);
            first.CalendarId = "7"; first.AddedToCalendarAt = DateTime.Now; first.EventIds["2026-10-19"] = 41;
            store.Save(first);

            var same = store.Save(Week30(), DateTime.Now);
            Assert.True(same.InCalendar);
            Assert.Equal(41, same.EventIds["2026-10-19"]);

            var week = Week30();
            var firstShift = week.Days.ToList().FindIndex(d => d.Kind == DayKind.Shift);
            var changed = week with { Days = week.Days.Select((d, i) => i == firstShift ? d with { Kind = DayKind.Off, Start = null, End = null } : d).ToList() };
            var again = store.Save(changed, DateTime.Now);
            Assert.False(again.InCalendar);                   // must be added again
            Assert.Equal(41, again.EventIds["2026-10-19"]);   // old event still known, so it can be replaced
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Only_read_shifts_become_calendar_events_with_the_profile_reminders()
    {
        var profile = SampleProfile.Create();
        profile.ClockReminders.Add(new(1, new TimeOnly(20, 0)));
        var week = Week30();
        var events = CalendarPlanner.Plan(week, profile);
        Assert.Equal(week.Days.Count(d => d.Kind == DayKind.Shift), events.Count);
        var e = events[0];
        var day = week.Days.First(d => d.Kind == DayKind.Shift);
        Assert.Equal(day.Date, e.Date);
        Assert.Equal(day.Start!.Value.Hour, e.Start.Hour);
        Assert.StartsWith("Corner Market Shift", e.Title);
        Assert.Contains(60, e.ReminderMinutes);       // 1 hour before
        Assert.Contains(1440, e.ReminderMinutes);     // 1 day before
        Assert.Contains((int)(e.Start - ShiftTimes.ToInstant(day.Date.AddDays(-1), new TimeOnly(20, 0), profile.TimeZone)).TotalMinutes, e.ReminderMinutes);
        Assert.All(e.ReminderMinutes, m => Assert.InRange(m, 0, CalendarPlanner.MaxReminderMinutes));
    }

    [Fact]
    public void A_day_needing_a_decision_is_held_back_not_put_in_the_calendar()
    {
        var week = Week30();
        var shiftIndex = week.Days.ToList().FindIndex(d => d.Kind == DayKind.Shift);
        var unsure = week with { Days = week.Days.Select((d, i) => i == shiftIndex ? d with { Kind = DayKind.Unresolved } : d).ToList() };
        var events = CalendarPlanner.Plan(unsure, SampleProfile.Create());
        Assert.DoesNotContain(events, e => e.Date == week.Days[shiftIndex].Date);
        Assert.Equal([week.Days[shiftIndex].Date], CalendarPlanner.HeldBack(unsure));
    }
}

public class CoworkerStoreTests
{
    private static CoworkerRow Row(string name, params (int Day, string Start, string End)[] shifts)
    {
        var days = new CoworkerDay[7];
        foreach (var (d, s, e) in shifts) days[d] = new CoworkerDay(TimeOnly.Parse(s), TimeOnly.Parse(e));
        return new CoworkerRow(name, days);
    }

    [Fact]
    public void Weeks_come_back_as_stored_and_the_file_stays_small()
    {
        var path = Path.Combine(Path.GetTempPath(), "sss-cw-" + Guid.NewGuid().ToString("N"), "coworkers.bin");
        try
        {
            var store = new CoworkerStore(path);
            var rows = Enumerable.Range(0, 30).Select(i => Row($"Employee, Sample {i:00}", (i % 7, "09:00", "17:30"), ((i + 2) % 7, "13:05", "21:00"))).ToList();
            rows[3].Days[5] = CoworkerDay.Unreadable;
            var first = new DateOnly(2027, 1, 3);
            for (var w = 0; w < 52; w++) store.Save(first.AddDays(7 * w), rows);

            var again = new CoworkerStore(path);
            Assert.Equal(52, again.Weeks().Count);
            var back = again.Load(first.AddDays(7 * 20));
            Assert.Equal(30, back.Count);
            for (var i = 0; i < 30; i++)
            {
                Assert.Equal(rows[i].Name, back[i].Name);
                Assert.Equal(rows[i].Days, back[i].Days);
            }
            Assert.True(back[3].Days[5].Unread);
            Assert.Equal(new TimeOnly(13, 5), back[0].Days[2].Start);
            // A year of thirty people: each name once, 22 bytes per person per week.
            Assert.InRange(again.SizeBytes, 1, 40_000);

            again.Save(first, [Row("Employee, Sample 00", (1, "10:00", "18:00"))]);   // a re-scan replaces the week
            Assert.Single(new CoworkerStore(path).Load(first));
            again.Clear();
            Assert.False(File.Exists(path));
            Assert.Empty(new CoworkerStore(path).Weeks());
        }
        finally { if (Directory.Exists(Path.GetDirectoryName(path))) Directory.Delete(Path.GetDirectoryName(path)!, true); }
    }
}

public class NextShiftTests
{
    private static readonly UserProfile Profile = SampleProfile.Create();

    private static WeekResult Week(DateOnly start, params (int Day, string Start, string End)[] shifts) => new()
    {
        WeekStart = start,
        Days = Enumerable.Range(0, 7).Select(i => shifts.FirstOrDefault(s => s.Day == i) is { Start: not null } s
            ? new DayResult { Date = start.AddDays(i), Kind = DayKind.Shift, Start = TimeOnly.Parse(s.Start), End = TimeOnly.Parse(s.End) }
            : new DayResult { Date = start.AddDays(i), Kind = DayKind.Off }).ToList(),
    };

    private static DateTimeOffset At(int day, int hour, int minute = 0) =>
        ShiftTimes.ToInstant(new DateOnly(2027, 1, day), new TimeOnly(hour, minute), Profile.TimeZone);

    [Fact]
    public void The_next_shift_is_the_one_on_now_or_the_next_to_start()
    {
        var weeks = new[] { Week(new DateOnly(2027, 1, 10), (1, "09:00", "17:00")), Week(new DateOnly(2027, 1, 3), (1, "09:00", "18:00"), (3, "13:00", "21:00")) };

        var before = NextShift.Find(weeks, Profile, At(3, 20))!;
        Assert.Equal(new DateOnly(2027, 1, 4), before.Day.Date);
        Assert.Equal("In 13 h", NextShift.When(before, At(3, 20)));
        Assert.Equal("In 2 h", NextShift.When(before, At(4, 7)));
        Assert.Equal("In 1 h 25 min", NextShift.When(before, At(4, 7, 35)));
        Assert.Equal("In 20 min", NextShift.When(before, At(4, 8, 40)));
        Assert.Equal("In 1 day", NextShift.When(before, At(3, 8)));   // 25 hours away

        var during = NextShift.Find(weeks, Profile, At(4, 12))!;
        Assert.Equal(new DateOnly(2027, 1, 4), during.Day.Date);
        Assert.Equal("Ends in 6 h", NextShift.When(during, At(4, 12)));
        Assert.Equal("Ends in 45 min", NextShift.When(during, At(4, 17, 15)));

        var after = NextShift.Find(weeks, Profile, At(4, 18))!;
        Assert.Equal(new DateOnly(2027, 1, 6), after.Day.Date);
        Assert.Equal("In 2 days", NextShift.When(after, At(4, 18)));

        Assert.Equal(new DateOnly(2027, 1, 11), NextShift.Find(weeks, Profile, At(7, 0))!.Day.Date);
        var far = NextShift.Find([weeks[0]], Profile, At(1, 12))!;   // Jan 11 seen from Jan 1
        Assert.Equal("In 1 week 3 days", NextShift.When(far, At(1, 12)));
        Assert.Equal("In 1 week", NextShift.When(far, At(4, 12)));
        Assert.Null(NextShift.Find(weeks, Profile, At(11, 17)));
    }
}

public class ShareCodeTests
{
    [Theory]
    [InlineData("https://timewellwasted31.github.io/ShiftScheduleScanner/")]
    [InlineData("https://github.com/Timewellwasted31/ShiftScheduleScanner/releases/latest/download/ShiftScanner.apk")]
    public void The_share_the_app_addresses_read_back_from_their_codes(string address)
    {
        using var qr = QrCode.Render(address);
        Assert.Equal(address, QrCode.Read(qr));
    }

    [Fact]
    public void A_share_code_survives_being_photographed()
    {
        var key = ShiftPacket.NewKey();
        var code = new ShareCode("Employee, Sample B", "+1 (555) 010-2030", key);
        Assert.Equal("+15550102030", ShareCode.TryParse(code.ToText())!.Phone);
        using var qr = QrCode.Render(code.ToText());
        Assert.Equal(code.ToText(), QrCode.Read(qr));

        // As a phone would see it: small in a larger grey picture, turned, at an angle, slightly blurred.
        using var scene = new Mat(1600, 1200, MatType.CV_8UC3, new Scalar(70, 80, 90));
        using var colour = new Mat();
        Cv2.CvtColor(qr, colour, ColorConversionCodes.GRAY2BGR);
        var src = new[] { new Point2f(0, 0), new Point2f(qr.Width, 0), new Point2f(qr.Width, qr.Height), new Point2f(0, qr.Height) };
        var dst = new[] { new Point2f(330, 420), new Point2f(880, 470), new Point2f(840, 1010), new Point2f(300, 930) };
        using var m = Cv2.GetPerspectiveTransform(src, dst);
        Cv2.WarpPerspective(colour, scene, m, scene.Size(), InterpolationFlags.Linear, BorderTypes.Transparent);
        Cv2.GaussianBlur(scene, scene, new Size(5, 5), 0);
        var read = ShareCode.TryParse(QrCode.Read(scene));
        Assert.Equal(new ShareCode("Employee, Sample B", "+15550102030", key), read);

        using var blank = new Mat(600, 600, MatType.CV_8UC3, Scalar.White);
        Assert.Null(QrCode.Read(blank));
        Assert.Null(ShareCode.TryParse("https://example.com"));
        Assert.Null(ShareCode.TryParse("SHIFTSCAN2"+(char)10+"Someone"+(char)10+"12"+(char)10+key));
        Assert.Null(ShareCode.TryParse("SHIFTSCAN2"+(char)10+"Someone"+(char)10+"5550102030"+(char)10+"notakey"));
    }

    [Fact]
    public void The_text_lists_shifts_and_says_what_could_not_be_read()
    {
        var days = new CoworkerDay[7];
        days[1] = new CoworkerDay(new TimeOnly(9, 30), new TimeOnly(14, 30));
        days[3] = CoworkerDay.Unreadable;
        days[5] = new CoworkerDay(new TimeOnly(13, 0), new TimeOnly(21, 0));
        var rows = new[] { new CoworkerRow("Employee, Sample A", new CoworkerDay[7]), new CoworkerRow("Employee, Sample B", days) };
        var row = ShiftMessage.RowFor(new Follower("Employee, Sample B", "5550102030"), rows)!;
        Assert.Same(rows[1], row);
        Assert.Null(ShiftMessage.RowFor(new Follower("Nobody, Else", "5550102030"), rows));

        var key = ShiftPacket.NewKey();
        var text = ShiftMessage.Compose(new DateOnly(2027, 1, 3), row, key);
        Assert.StartsWith("Here are your shifts for the week of Jan 3.", text);
        Assert.True(text.Length <= 160, $"{text.Length} characters: more than one text message");
        Assert.DoesNotContain("9:30", text);

        // The other phone gets the same week back out of the text.
        var (outcome, start, got) = ShiftPacket.TryDecode(text, key);
        Assert.Equal(ShiftPacket.Outcome.Ok, outcome);
        Assert.Equal(new DateOnly(2027, 1, 3), start);
        Assert.Equal(days, got);
        Assert.Equal(ShiftPacket.Outcome.NoCode, ShiftPacket.TryDecode("See you Monday at 9", key).Outcome);
        var code = text[text.IndexOf("SS2:")..];
        // Only the receiver's own key opens it: another key, no key, a changed character or a cut-off text all fail.
        Assert.Equal(ShiftPacket.Outcome.WrongKey, ShiftPacket.TryDecode(text, ShiftPacket.NewKey()).Outcome);
        Assert.Equal(ShiftPacket.Outcome.WrongKey, ShiftPacket.TryDecode(text, null).Outcome);
        Assert.Equal(ShiftPacket.Outcome.WrongKey, ShiftPacket.TryDecode(code[..10] + (code[10] == 'A' ? 'B' : 'A') + code[11..], key).Outcome);
        Assert.Equal(ShiftPacket.Outcome.NoCode, ShiftPacket.TryDecode(code[..^1], key).Outcome);
        // The same week sent twice doesn't produce the same text, and the times aren't visible in it.
        Assert.NotEqual(text, ShiftMessage.Compose(new DateOnly(2027, 1, 3), row, key));

        var profile = SampleProfile.Create();
        var week = ShiftPacket.ToWeek(start, got, profile, "+15550102030");
        Assert.Equal(DayKind.Shift, week.Days[1].Kind);
        Assert.Equal(new TimeOnly(14, 30), week.Days[1].End);
        Assert.Equal(DayKind.Unresolved, week.Days[3].Kind);
        Assert.Contains(week.Flags, f => f.DayIndex == 3 && f.Severity == FlagSeverity.NeedsDecision);
        Assert.Equal(DayKind.Off, week.Days[0].Kind);
        Assert.Equal(profile.BreakRule.PaidHours(5) + profile.BreakRule.PaidHours(8), week.CalculatedNetHours);

        // A text never replaces the user's own scan of that week; it does replace an earlier text.
        var dir = Path.Combine(Path.GetTempPath(), "sss_recv_" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WeekStore(dir);
            Assert.True(store.SaveReceived(week, DateTime.Now)!.ReceivedByText);
            Assert.NotNull(store.SaveReceived(week, DateTime.Now));
            store.Save(week, DateTime.Now);   // the user's own scan
            Assert.Null(store.SaveReceived(week, DateTime.Now));
            Assert.False(store.Load(start)!.ReceivedByText);
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}

public class UpdateCheckTests
{
    [Theory]
    [InlineData("https://github.com/o/r/releases/tag/v0.4.0", "0.4.0")]
    [InlineData("https://github.com/o/r/releases/tag/v1.12.3?x=1", "1.12.3")]
    [InlineData("https://github.com/o/r/releases/tag/0.5", "0.5")]
    [InlineData("https://github.com/o/r/releases", null)]
    [InlineData("https://github.com/o/r/releases/tag/nightly", null)]
    [InlineData(null, null)]
    public void The_version_is_read_from_the_release_address(string? url, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), UpdateCheck.VersionFromTagUrl(url));

    [Theory]
    [InlineData("0.4.0", "0.4.1", true)]
    [InlineData("0.4.0", "0.10.0", true)]
    [InlineData("0.4.0", "0.4.0", false)]
    [InlineData("0.4.0", "0.4", false)]
    [InlineData("0.4.0", "0.3.9", false)]
    [InlineData("not a version", "9.0.0", false)]
    public void Only_a_later_version_counts_as_an_update(string installed, string latest, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(installed, Version.Parse(latest)));
}

public class CalendarFileTests
{
    private static readonly UserProfile Profile = SampleProfile.Create();

    private static PlannedEvent Event(int day, int hour, int hours, string title, params int[] reminders)
    {
        var start = ShiftTimes.ToInstant(new DateOnly(2027, 1, day), new TimeOnly(hour, 0), Profile.TimeZone);
        return new PlannedEvent(new DateOnly(2027, 1, day), title, start, start.AddHours(hours), reminders, "Added by Shift Scanner from your schedule photo.");
    }

    [Fact]
    public void Each_shift_becomes_one_event_in_utc_with_its_reminders()
    {
        var made = new DateTimeOffset(2026, 12, 31, 12, 0, 0, TimeSpan.Zero);
        var text = IcsWriter.Write([Event(4, 9, 9, "Work Shift – CSR", 1440, 60), Event(5, 13, 8, "Work Shift – CSR")], made);
        var lines = text.Split("\r\n");

        Assert.Equal("BEGIN:VCALENDAR", lines[0]);
        Assert.Equal("END:VCALENDAR", lines[^2]);
        Assert.Equal(2, lines.Count(l => l == "BEGIN:VEVENT"));
        Assert.Equal(2, lines.Count(l => l == "BEGIN:VALARM"));
        // 9:00 in Toronto in January is 14:00 UTC.
        Assert.Contains("DTSTART:20270104T140000Z", lines);
        Assert.Contains("DTEND:20270104T230000Z", lines);
        Assert.Contains("TRIGGER:-PT1440M", lines);
        Assert.Contains("TRIGGER:-PT60M", lines);
        Assert.Contains("DTSTAMP:20261231T120000Z", lines);
    }

    [Fact]
    public void A_shift_keeps_its_id_so_a_second_file_updates_it()
    {
        var first = IcsWriter.Write([Event(4, 9, 9, "Work Shift – CSR")], DateTimeOffset.UtcNow);
        var second = IcsWriter.Write([Event(4, 10, 8, "Work Shift – Shift Leader")], DateTimeOffset.UtcNow.AddDays(1));
        Assert.Contains("UID:shift-20270104@shift-scanner", first);
        Assert.Contains("UID:shift-20270104@shift-scanner", second);
    }

    [Fact]
    public void Text_is_escaped_and_long_lines_are_folded()
    {
        var title = "Corner Market, Main; Shift – " + new string('x', 90);
        var text = IcsWriter.Write([Event(4, 9, 9, title)], DateTimeOffset.UtcNow);
        Assert.Contains(@"SUMMARY:Corner Market\, Main\; Shift", text);
        Assert.All(text.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75, l));
        // Unfolding gives the whole title back.
        Assert.Contains(new string('x', 90), text.Replace("\r\n ", ""));
    }
}

/// <summary>A day the reader would not decide, answered by the user.</summary>
public class WeekDecisionTests
{
    /// <summary>Week 30 with one cell's role replaced by one the profile doesn't know.</summary>
    private static (WeekResult Week, UserProfile Profile, int Day) UnknownRoleWeek()
    {
        var profile = SampleProfile.Create();
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        var clean = new WeekParser(profile).Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30")));
        var day = Enumerable.Range(0, 7).First(i => clean.Days[i].Kind == DayKind.Shift);
        var times = reading.Cells[day].Text.Split('\n')[0];
        reading.Cells[day] = new CellReading(times + "\nKeyholder Opening") { Hints = new() { HasInk = true } };
        return (new WeekParser(profile).Parse(reading), profile, day);
    }

    [Fact]
    public void An_unknown_role_waits_for_the_user_and_offers_the_printed_text()
    {
        var (week, _, day) = UnknownRoleWeek();
        Assert.Equal(DayKind.Unresolved, week.Days[day].Kind);
        Assert.Equal([day], WeekDecision.Pending(week));
        Assert.Equal("Keyholder Opening", WeekDecision.PrintedRoleText(week.Days[day]));
        Assert.Contains(week.Flags, f => f.Code == FlagCode.NetHoursMismatch);
    }

    [Fact]
    public void Saying_it_is_a_shift_clears_the_question_and_the_total_matches_again()
    {
        var (week, profile, day) = UnknownRoleWeek();
        var d = week.Days[day];
        var decided = WeekDecision.Shift(week, day, d.Start!.Value, d.End!.Value, "Keyholder Opening", profile, null);
        Assert.Equal(DayKind.Shift, decided.Days[day].Kind);
        Assert.Equal("Keyholder Opening", decided.Days[day].PrintedRole);
        Assert.Empty(WeekDecision.Pending(decided));
        Assert.DoesNotContain(decided.Flags, f => f.Severity == FlagSeverity.NeedsDecision);
        Assert.Equal(decided.PrintedNetHours, decided.CalculatedNetHours);
        Assert.Contains(CalendarPlanner.Plan(decided, profile), e => e.Date == d.Date);
        // The week the user was shown is not changed behind their back.
        Assert.Equal(DayKind.Unresolved, week.Days[day].Kind);
    }

    [Fact]
    public void Saying_it_is_a_day_off_leaves_the_printed_total_in_question()
    {
        var (week, profile, day) = UnknownRoleWeek();
        var decided = WeekDecision.Off(week, day, profile, null);
        Assert.Equal(DayKind.Off, decided.Days[day].Kind);
        Assert.Empty(WeekDecision.Pending(decided));
        var mismatch = Assert.Single(decided.Flags, f => f.Code == FlagCode.NetHoursMismatch);
        Assert.DoesNotContain("awaiting a decision", mismatch.Message);
    }

    [Fact]
    public void Different_times_from_the_user_are_used_and_counted()
    {
        var (week, profile, day) = UnknownRoleWeek();
        var decided = WeekDecision.Shift(week, day, new TimeOnly(22, 0), new TimeOnly(6, 0), null, profile, null);
        Assert.True(decided.Days[day].EndsNextDay);
        Assert.Equal(8, decided.Days[day].LengthHours);
        Assert.Null(decided.Days[day].PrintedRole);
    }

    [Fact]
    public void One_answer_about_a_role_settles_the_other_days_held_back_only_for_it()
    {
        var profile = SampleProfile.Create();
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30"));
        var clean = new WeekParser(profile).Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30")));
        var shifts = Enumerable.Range(0, 7).Where(i => clean.Days[i].Kind == DayKind.Shift).Take(3).ToList();
        foreach (var i in shifts)
            reading.Cells[i] = new CellReading(reading.Cells[i].Text.Split('\n')[0] + "\nKeyholder Opening") { Hints = new() { HasInk = true } };
        // The third also has a line through it: that is a different question and stays open.
        reading.Cells[shifts[2]] = reading.Cells[shifts[2]] with { Hints = new() { HasInk = true, StrikeThrough = true } };
        var week = new WeekParser(profile).Parse(reading);

        Assert.Equal([shifts[1]], WeekDecision.SameRoleOnly(week, shifts[0]));
        var d = week.Days[shifts[0]];
        var decided = WeekDecision.Shift(week, shifts[0], d.Start!.Value, d.End!.Value, "Keyholder Opening", profile, null);
        decided = WeekDecision.SettleSameRole(decided, [shifts[1]], "Keyholder Opening", profile, null);
        Assert.Equal([shifts[2]], WeekDecision.Pending(decided));
        Assert.Equal(clean.Days[shifts[1]].Start, decided.Days[shifts[1]].Start);
    }

    [Fact]
    public void A_cell_picture_is_kept_only_while_its_day_is_undecided()
    {
        var (week, profile, day) = UnknownRoleWeek();
        var folder = Path.Combine(Path.GetTempPath(), "shift-scanner-tests-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new WeekStore(folder);
            var crops = Enumerable.Range(0, 7).Select(i => new Mat(40, 900, MatType.CV_8UC3, new Scalar(10 + i, 20, 30))).ToList();
            store.KeepPictures(week, crops);
            foreach (var c in crops) c.Dispose();
            var kept = store.LoadPicture(week.WeekStart, day);
            Assert.NotNull(kept);
            Assert.Equal(480, kept.Value.Width);
            Assert.Equal((byte)(10 + day), kept.Value.Bgr[0]);
            Assert.Single(Directory.GetFiles(folder, "cell-*"));
            store.DeletePicture(week.WeekStart, day);
            Assert.Null(store.LoadPicture(week.WeekStart, day));
        }
        finally { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
    }
}
