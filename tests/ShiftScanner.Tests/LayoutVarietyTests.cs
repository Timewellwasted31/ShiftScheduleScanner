using OpenCvSharp;
using ShiftScanner.Core.Imaging;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;
using ShiftScanner.Core.Setup;
using ShiftScanner.Samples;
using Xunit.Abstractions;

namespace ShiftScanner.Tests;

/// <summary>Rules added for other employers' layouts; no photos needed.</summary>
public class LayoutRuleTests
{
    [Theory]
    [InlineData("MON", DayOfWeek.Monday)]
    [InlineData("TUES", DayOfWeek.Tuesday)]
    [InlineData("THURS", DayOfWeek.Thursday)]
    [InlineData("Monday (input date)", DayOfWeek.Monday)]
    [InlineData("SUN\n06/13/20XX", DayOfWeek.Sunday)]
    public void Day_names_on_their_own(string text, DayOfWeek dow) => Assert.Equal(dow, HeaderParser.ParseDayName(text));

    [Theory]
    [InlineData("Shift Start")]
    [InlineData("Total")]
    [InlineData("HOURS")]
    [InlineData("Employee Name")]
    public void Other_headers_are_not_days(string text) => Assert.Null(HeaderParser.ParseDayName(text));

    [Theory]
    [InlineData("4-9pm", 16, 0, 21, 0)]
    [InlineData("11:30-2:00pm", 11, 30, 14, 0)]   // 11:30pm would be after 2pm, so morning
    [InlineData("7:00-11:30am", 7, 0, 11, 30)]
    [InlineData("6:00-8:00pm", 18, 0, 20, 0)]
    public void Start_without_am_pm_takes_the_end_s(string text, int sh, int sm, int eh, int em)
    {
        var r = TimeRangeParser.TryParse(text);
        Assert.NotNull(r);
        Assert.Equal(new TimeOnly(sh, sm), r.Start);
        Assert.Equal(new TimeOnly(eh, em), r.End);
    }

    [Theory]
    [InlineData("6:00       |       2:00", 6, 14)]
    [InlineData("11:00-2:00", 11, 14)]
    [InlineData("10:00   6:00", 10, 18)]
    [InlineData("14:00-22:00", 14, 22)]
    [InlineData("1:00 - 9:30", 13, 21)]
    public void Times_without_am_pm_read_as_daytime(string text, int startHour, int endHour)
    {
        var r = TimeRangeParser.TryParseNoMeridiem(text);
        Assert.NotNull(r);
        Assert.Equal(startHour, r.Start.Hour);
        Assert.Equal(endHour, r.End.Hour);
    }

    [Fact]
    public void Times_without_am_pm_are_only_used_when_setup_said_so() =>
        Assert.Null(TimeRangeParser.TryParse("6:00-2:00"));

    [Theory]
    [InlineData("WEEK BEGINNING: 06/07/20XX", false, DayOfWeek.Monday, 2027, 6, 7)]   // placeholder year: the year it's a Monday
    [InlineData("WEEK BEGINNING: 05/03/2055", false, null, 2055, 5, 3)]
    [InlineData("Week Begin: 11/10/26", true, null, 2026, 10, 11)]
    public void Numeric_week_start(string text, bool dayFirst, DayOfWeek? start, int y, int m, int d) =>
        Assert.Equal(new DateOnly(y, m, d), HeaderParser.ParseWeekBeginNumeric(text, dayFirst, new DateOnly(2026, 12, 30), start));

    [Fact]
    public void Columns_found_by_day_names_with_monday_start_and_hours_total()
    {
        var headers = new[] { "EMPLOYEE NAME", "WORK ASSIGNED", "MON\n05/03/2055", "TUES\n05/04/2055", "WED\n05/05/2055",
                              "THURS\n05/06/2055", "FRI\n05/07/2055", "SAT\n05/08/2055", "SUN\n05/09/2055", "HOIIRS", "" };
        var l = ColumnLayout.Identify(headers);
        Assert.Equal(0, l.NameBand);
        Assert.Equal(9, l.TotalBand);
        Assert.Equal(DayOfWeek.Monday, l.WeekStartsOn);
        Assert.Equal(Enumerable.Range(2, 7).Cast<int?>(), l.DayBands);
        Assert.Equal(0, l.SplitColumns);
    }

    [Fact]
    public void Without_readable_day_headers_no_columns_are_invented()
    {
        var l = ColumnLayout.Identify(["Employee Name", "", "", "", "", "", "", "", "Total"]);
        Assert.All(l.DayBands, b => Assert.Null(b));
    }

    [Fact]
    public void Days_split_by_meal_period_are_detected()
    {
        var headers = new[] { "Role", "Employee", "Monday\nBreakfast", "(date)\nLunch", "\nDinner", "Hours", "Tuesday\nBreakfast", "(date)\nLunch", "\nDinner", "Hours" };
        Assert.True(ColumnLayout.Identify(headers).SplitColumns >= 2);
    }

    private static WeekReading Reading(params string[] cells) => new()
    {
        DayHeaders = ["MON 06/07", "TUE 06/08", "WED 06/09", "THU 06/10", "FRI 06/11", "SAT 06/12", "SUN 06/13"],
        Cells = cells.Select(c => new CellReading(c) { Hints = new() { HasInk = c.Length > 0 } }).ToArray(),
        NetHoursCell = new("40.00"),
    };

    [Fact]
    public void Named_shifts_use_the_times_given_at_setup_including_overnight()
    {
        var t = new ScheduleTemplate
        {
            DayFirst = false, WeekStartsOn = DayOfWeek.Monday, CellKind = CellKind.ShiftName,
            ShiftTimes = new(StringComparer.OrdinalIgnoreCase) { ["Night"] = "10pm-6am", ["Swing Shift"] = "2pm-10pm" },
        };
        var p = AppConfig.NewProfile("Alex D.", "Work");
        var r = new WeekParser(p, t).Parse(Reading("Night", "Swing Shift", "Day", "", "", "OFF", "OFF"), new DateOnly(2027, 6, 1));
        Assert.Equal(new DateOnly(2027, 6, 7), r.WeekStart);
        Assert.True(r.Days[0].EndsNextDay);
        Assert.Equal(8, r.Days[0].LengthHours, 3);
        var (start, end) = ShiftTimes.Instants(r.Days[0], p)!.Value;
        Assert.Equal(new DateTime(2027, 6, 8, 6, 0, 0), end.DateTime);           // ends the next morning
        Assert.True(end > start);
        Assert.Equal(new TimeOnly(14, 0), r.Days[1].Start);
        Assert.Equal(DayKind.Unresolved, r.Days[2].Kind);                           // "Day" has no times yet
        Assert.Contains(r.Flags, f => f.Code == FlagCode.UnknownRole && f.DayIndex == 2);
        Assert.Equal(DayKind.Off, r.Days[5].Kind);
    }

    [Fact]
    public void Hours_only_cells_start_at_the_usual_time_and_skip_the_break_rule()
    {
        var t = new ScheduleTemplate { DayFirst = false, WeekStartsOn = DayOfWeek.Monday, CellKind = CellKind.Hours, UsualStart = "8:30am" };
        var r = new WeekParser(AppConfig.NewProfile("Alex Hart", "Work"), t)
            .Parse(Reading("5.00", "7.50", "8.50", "9.00", "10.00", "", ""), new DateOnly(2027, 6, 1));
        Assert.Equal(new TimeOnly(8, 30), r.Days[1].Start);
        Assert.Equal(new TimeOnly(16, 0), r.Days[1].End);
        Assert.Equal(DayKind.Blank, r.Days[5].Kind);
        Assert.Equal(40.00m, r.CalculatedNetHours);
        Assert.DoesNotContain(r.Flags, f => f.Code == FlagCode.NetHoursMismatch);
    }

    [Fact]
    public void Week_far_from_the_photo_date_is_flagged()
    {
        var reading = ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week42")) with { WeekBeginText = "Week Begin: January-18-37" };
        var r = new WeekParser(SampleProfile.Create()).Parse(reading, new DateOnly(2026, 12, 30));
        Assert.Contains(r.Flags, f => f.Code == FlagCode.DateMismatch && f.Message.Contains("days from when the photo was taken"));
    }
}

/// <summary>
/// Example schedules from the web (fixtures/online, downloaded separately, not in git) and the edge
/// cases: a person not on the schedule, a photo that doesn't match the setup, blurry photos.
/// </summary>
[Trait("Category", "Image")]
public class LayoutVarietyImageTests(ScannerFixture fx, ITestOutputHelper output) : IClassFixture<ScannerFixture>
{
    private string Online(string file)
    {
        var p = Path.Combine(fx.FixturesDir, "online", file);
        Skip.IfNot(File.Exists(p), $"fixtures/online/{file} not present");
        return p;
    }

    private SetupProposal Setup(string path, string name, UserProfile? profile = null)
    {
        profile ??= AppConfig.NewProfile(name, "Work");
        using var photo = Cv2.ImRead(path);
        var p = new SetupAnalyzer(profile, fx.Ocr).Analyze(photo);
        foreach (var a in p.Assumptions) output.WriteLine("* " + a.Statement);
        return p;
    }

    [SkippableFact]
    public void Hours_only_spreadsheet_sets_up_and_reads()
    {
        var p = Setup(Online("ss_weekly.png"), "Alex Hart");
        Assert.Equal(CellKind.Hours, p.CellKind);
        Assert.Equal(DayOfWeek.Monday, p.WeekStartsOn);
        Assert.False(p.DayFirst);
        var w = p.ExampleWeek!;
        Assert.Equal(new DateOnly(2055, 5, 3), w.WeekStart);
        Assert.Equal(40.00m, w.PrintedNetHours);
        Assert.Equal(40.00m, w.CalculatedNetHours);
        Assert.Equal(DayKind.Blank, w.Days[5].Kind);
    }

    [SkippableFact]
    public void Shift_name_spreadsheet_asks_for_times_then_reads()
    {
        var profile = AppConfig.NewProfile("Alex D.", "Work");
        var p = Setup(Online("ss_employee.png"), "Alex D.", profile);
        Assert.Equal(CellKind.ShiftName, p.CellKind);
        Assert.True(p.Layout.NameFromContent);   // white-on-green header: chosen by its contents
        Assert.Equal(new DateOnly(2027, 6, 7), p.WeekBegin);
        Assert.Contains("Night", p.ShiftTimes.Keys);
        Assert.All(p.ExampleWeek!.Days.Take(5), d => Assert.Equal(DayKind.Unresolved, d.Kind));   // no times yet: never guessed
        p.ShiftTimes["Night"] = "10pm-6am";
        p.ShiftTimes["Swing Shift"] = "2pm-10pm";
        p.Reparse(profile);
        var days = p.ExampleWeek!.Days;
        Assert.Equal([DayKind.Shift, DayKind.Shift, DayKind.Shift, DayKind.Shift, DayKind.Shift, DayKind.Off, DayKind.Off], days.Select(d => d.Kind));
        Assert.True(days[0].EndsNextDay);
        Assert.Equal("Swing Shift", days[1].RoleLabel);
    }

    [SkippableTheory]
    [InlineData("Chiara", 6, 14, 6, 14)]
    [InlineData("Natalia", 11, 14, 8, 16)]
    public void Start_end_columns_without_am_pm_read_as_daytime(string name, int monStart, int monEnd, int tueStart, int tueEnd)
    {
        var p = Setup(Online("fsb_247.png"), name);
        Assert.True(p.TimesWithoutAmPm);
        var d = p.ExampleWeek!.Days;
        Assert.Equal(DayKind.Shift, d[0].Kind);
        Assert.Equal((monStart, monEnd), (d[0].Start!.Value.Hour, d[0].End!.Value.Hour));
        Assert.Equal((tueStart, tueEnd), (d[1].Start!.Value.Hour, d[1].End!.Value.Hour));
    }

    [SkippableTheory]
    [InlineData("fsb_weekly.png", "Judy", "clock hours")]
    [InlineData("fsb_shift.png", "Betty", "split into several columns")]
    [InlineData("fsb_daily.png", "Maria", "day columns")]
    [InlineData("ss_shift.png", "Nathan M.", "day columns")]
    [InlineData("wiw_main.png", "Will Barrel", "day columns")]
    [InlineData("ss_sunsat.png", "Alex", "names")]
    public void Unsupported_layouts_are_refused_with_a_reason(string file, string name, string reason)
    {
        var ex = Assert.Throws<SetupException>(() => Setup(Online(file), name));
        output.WriteLine(ex.Message);
        Assert.Contains(reason, ex.Message);
    }

    [SkippableFact]
    public void Person_not_on_the_schedule_gives_no_row()
    {
        var path = Path.Combine(fx.FixturesDir, "week41.jpg");
        Skip.IfNot(File.Exists(path), "fixtures/week41.jpg not present");
        var p = Setup(path, "Pat Smith");
        Assert.Null(p.MyRow);
        Assert.Null(p.ExampleWeek);
        var scan = new ScheduleScanner(AppConfig.NewProfile("Pat Smith", "Work"), fx.Ocr, p.BuildTemplate()).Scan(path);
        Assert.Empty(scan.Week.Days);
        Assert.Contains(scan.Week.Flags, f => f.Code == FlagCode.RowNotFound);
    }

    [SkippableFact]
    public void Photo_that_does_not_match_the_setup_is_flagged_and_nothing_accepted()
    {
        // A first name that appears on both schedules: set that person up on the 24/7 sheet, then scan the real photo.
        var real = Path.Combine(fx.FixturesDir, "week41.jpg");
        Skip.IfNot(File.Exists(real), "fixtures/week41.jpg not present");
        var shared = fx.Local("on-both-sheets");
        Skip.If(shared is null, "fixtures/local.txt has no on-both-sheets");
        var profile = AppConfig.NewProfile(shared!, "Work");
        var p = Setup(Online("fsb_247.png"), shared!, profile);
        var scan = new ScheduleScanner(profile, fx.Ocr, p.BuildTemplate()).Scan(real);
        foreach (var f in scan.Week.Flags) output.WriteLine($"{f.Code}: {f.Message}");
        Assert.Contains(scan.Week.Flags, f => f.Code == FlagCode.LayoutMismatch);
        Assert.DoesNotContain(scan.Week.Days, d => d.Kind == DayKind.Shift);
    }

    public static TheoryData<string, string> Degraded() => new()
    {
        { "week41", "focus1.0" }, { "week41", "focus2.0" }, { "week41", "shake9" }, { "week41", "lowres33" },
        { "week42", "focus3.5" }, { "week42", "shake17" }, { "week42", "lowres50" }, { "week42", "lowres33" },
    };

    /// <summary>Blurred, shaken and low-resolution copies of the real photos: every day is right or held back.</summary>
    [SkippableTheory, MemberData(nameof(Degraded))]
    public void Degraded_photos_are_read_correctly_or_flagged(string week, string variant)
    {
        var path = Path.Combine(fx.FixturesDir, week + ".jpg");
        Skip.IfNot(File.Exists(path), $"fixtures/{week}.jpg not present");
        Skip.If(fx.RealProfile() is null, "fixtures/local.txt has no name for the real photos");
        using var photo = Cv2.ImRead(path);
        var (_, image) = Degrade.Variants(photo).Single(v => v.Name == variant);
        using var img = image;
        var expected = ExpectedWeeks.ById(week);
        var scan = new ScheduleScanner(fx.RealProfile()!, fx.Ocr).Scan(img, new DateOnly(2026, 12, 30));
        foreach (var f in scan.Week.Flags) output.WriteLine($"{f.Severity} {f.Code}: {f.Message}");
        var sharp = ImageQuality.Classify(ImageQuality.Sharpness(img));
        if (sharp == Focus.Blurry) Assert.Contains(scan.Week.Flags, f => f.Code == FlagCode.Blurry && f.Severity == FlagSeverity.NeedsDecision);
        if (scan.Week.Days.Count == 0) { Assert.True(scan.Week.NeedsReview); return; }
        var wrongWeek = scan.Week.WeekStart != expected.Start;
        if (wrongWeek) Assert.Contains(scan.Week.Flags, f => f.Code is FlagCode.DateMismatch or FlagCode.HeaderUnreadable);
        for (var i = 0; i < 7; i++)
        {
            var a = scan.Week.Days[i];
            if (a.Kind is DayKind.Unresolved || wrongWeek) continue;
            var e = expected.Days[i];
            if (a.Kind == DayKind.Shift)
            {
                // A shift taken as read must be exactly right, or the week must be flagged as a whole.
                var right = e.Kind == DayKind.Shift && e.StartTime == a.Start && e.EndTime == a.End && e.Role == a.PrintedRole;
                if (!right) Assert.Contains(scan.Week.Flags, f => f.Code is FlagCode.NetHoursMismatch or FlagCode.NetHoursUnreadable or FlagCode.ReadsDisagree);
            }
        }
    }
}
