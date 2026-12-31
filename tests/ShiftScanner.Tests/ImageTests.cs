using ShiftScanner.Core.Model;
using ShiftScanner.Core.Ocr;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;
using ShiftScanner.Samples;
using Xunit.Abstractions;

namespace ShiftScanner.Tests;

/// <summary>Shared OCR engine and fixture paths (Tesseract start-up is slow, so it is created once).</summary>
public sealed class ScannerFixture : IDisposable
{
    public string Root { get; }
    public string FixturesDir => Path.Combine(Root, "fixtures");
    public string SyntheticDir => Path.Combine(FixturesDir, "synthetic");
    public string EdgeDir => Path.Combine(FixturesDir, "synthetic-edge");
    public IOcrEngine Ocr { get; }
    public ScheduleScanner Scanner { get; }
    public UserProfile Profile { get; } = SampleProfile.Create();

    /// <summary>For real photos: the sample profile under the name printed on them (fixtures/local.txt), or null.</summary>
    public UserProfile? RealProfile() => LocalFixtures.Get(FixturesDir, "me") is { } name ? SampleProfile.Create(name) : null;
    public string? Local(string key) => LocalFixtures.Get(FixturesDir, key);

    public ScannerFixture()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ShiftScheduleScanner.slnx"))) dir = dir.Parent;
        Root = dir?.FullName ?? throw new DirectoryNotFoundException("Solution root not found");
        Ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
        Scanner = new ScheduleScanner(Profile, Ocr);
        if (!Directory.Exists(SyntheticDir) || Directory.GetFiles(SyntheticDir, "*.jpg").Length < ExpectedWeeks.All.Length)
            SyntheticSchedule.GenerateAll(SyntheticDir);
    }

    public void Dispose() => Ocr.Dispose();
}

[Trait("Category", "Image")]
public class ImageTests(ScannerFixture fx, ITestOutputHelper output) : IClassFixture<ScannerFixture>
{
    public static TheoryData<string> WeekIds() => ParserTests.WeekIds();

    /// <summary>
    /// The Milestone 1 exit rule: every day is either read exactly right, or held back for a decision
    /// (Unresolved with a flag). A confident wrong value fails the test.
    /// </summary>
    private void AssertCorrectOrFlagged(ExpectedWeek expected, ScanResult scan)
    {
        var week = scan.Week;
        foreach (var f in week.Flags) output.WriteLine($"{f.Severity} {f.Code} {f.DayIndex}: {f.Message}");
        Assert.True(week.Days.Count == 7, $"row not read: {string.Join("; ", week.Flags.Select(f => f.Message))}");
        Assert.Equal(expected.Start, week.WeekStart);
        for (var i = 0; i < 7; i++)
        {
            var e = expected.Days[i];
            var a = week.Days[i];
            var where = $"{expected.Id} {a.Date:ddd}";
            output.WriteLine($"{where}: {a.Kind} {a.Start}-{a.End} {a.RoleLabel} raw=\"{a.RawText.Replace('\n', '|')}\"");
            if (a.Kind == DayKind.Unresolved)
            {
                Assert.True(week.Flags.Any(f => f.DayIndex == i && f.Severity == FlagSeverity.NeedsDecision), $"{where}: unresolved without a flag");
                continue;
            }
            Assert.True(e.Kind == a.Kind, $"{where}: expected {e.Kind}, read {a.Kind} (\"{a.RawText}\")");
            if (e.Kind == DayKind.Shift)
            {
                Assert.True(e.StartTime == a.Start && e.EndTime == a.End, $"{where}: expected {e.Start}-{e.End}, read {a.Start}-{a.End}");
                Assert.True(e.Role == a.PrintedRole, $"{where}: expected {e.Role}, read {a.PrintedRole}");
            }
        }
        // Net hours either agree, or the whole week is flagged.
        if (week.PrintedNetHours != expected.NetHours || week.CalculatedNetHours != expected.NetHours)
            Assert.Contains(week.Flags, f => f.Code is FlagCode.NetHoursMismatch or FlagCode.NetHoursUnreadable);
    }

    [Theory, MemberData(nameof(WeekIds))]
    public void Synthetic_photo_is_read_correctly_or_flagged(string id)
    {
        var scan = fx.Scanner.Scan(Path.Combine(fx.SyntheticDir, id + ".jpg"));
        AssertCorrectOrFlagged(ExpectedWeeks.ById(id), scan);
    }

    /// <summary>Real photos: put them in fixtures/ as week29.jpg … week43.jpg (see fixtures/README.md).</summary>
    [SkippableTheory, MemberData(nameof(WeekIds))]
    public void Real_photo_is_read_correctly_or_flagged(string id)
    {
        var path = new[] { ".jpg", ".jpeg", ".png", ".JPG" }.Select(ext => Path.Combine(fx.FixturesDir, id + ext)).FirstOrDefault(File.Exists);
        Skip.If(path is null, $"No real photo fixtures/{id}.jpg yet");
        Skip.If(fx.RealProfile() is null, "fixtures/local.txt has no name for the real photos");
        AssertCorrectOrFlagged(ExpectedWeeks.ById(id), new ScheduleScanner(fx.RealProfile()!, fx.Ocr).Scan(path!));
    }

    [Fact]
    public void Coworker_rows_are_read_without_the_users_own_row()
    {
        var scan = fx.Scanner.Scan(Path.Combine(fx.SyntheticDir, ExpectedWeeks.All[0].Id + ".jpg"));
        var rows = fx.Scanner.ReadCoworkers(scan);
        foreach (var r in rows)
            output.WriteLine($"{r.Name}: {string.Join(" | ", r.Days.Select(d => d.IsShift ? $"{d.Start:H:mm}-{d.End:H:mm}" : d.Unread ? "?" : "-"))}");
        Assert.InRange(rows.Count, 10, 12);   // 14 rows less the spacer and the user's own
        Assert.All(rows, r => Assert.StartsWith("Employee, Sample", r.Name));
        Assert.DoesNotContain(rows, r => r.Name.Contains("Carter"));
        var shifts = rows.SelectMany(r => r.Days).Where(d => d.IsShift).ToList();
        Assert.True(shifts.Count >= 20, $"only {shifts.Count} coworker shifts read");
        Assert.All(shifts, d => Assert.True(d.End > d.Start));
    }

    [Fact]
    public void A_followers_row_is_read_alone_and_to_the_careful_standard()
    {
        var scan = fx.Scanner.Scan(Path.Combine(fx.SyntheticDir, ExpectedWeeks.All[0].Id + ".jpg"));
        var quick = fx.Scanner.ReadCoworkers(scan).Single(r => r.Name.EndsWith("Sample D"));
        bool IsD(string name) => name.EndsWith("Sample D");
        var rows = fx.Scanner.ReadCoworkers(scan, include: IsD, careful: IsD);
        var d = Assert.Single(rows);
        output.WriteLine(string.Join(" | ", d.Days.Select(x => x.IsShift ? $"{x.Start:H:mm}-{x.End:H:mm}" : x.Unread ? "?" : "-")));
        // Careful reading may hold a day back as unreadable, but never gives a different time.
        for (var i = 0; i < 7; i++)
            Assert.True(d.Days[i].Unread || d.Days[i] == quick.Days[i], $"day {i}: {d.Days[i]} vs {quick.Days[i]}");
        Assert.True(d.Days.Count(x => x.IsShift) >= 4);
    }

    [Fact]
    public void Edge_cases_are_flagged_not_guessed()
    {
        var cases = SyntheticSchedule.GenerateEdgeCases(fx.EdgeDir).ToDictionary(c => c.Case);
        WeekResult Scan(string name)
        {
            var w = fx.Scanner.Scan(cases[name].Path).Week;
            output.WriteLine($"-- {name}");
            foreach (var f in w.Flags) output.WriteLine($"   {f.Severity} {f.Code} {f.DayIndex}: {f.Message}");
            return w;
        }

        var strike = Scan("strike_tue");
        Assert.Equal(DayKind.Unresolved, strike.Days[2].Kind);
        Assert.Contains(strike.Flags, f => f.Code == FlagCode.StrikeThrough && f.DayIndex == 2);

        var hand = Scan("handwritten_mon");
        Assert.NotEqual(DayKind.Shift, hand.Days[1].Kind);
        Assert.NotEqual(DayKind.Blank, hand.Days[1].Kind);
        Assert.Contains(hand.Flags, f => f.DayIndex == 1 && f.Severity == FlagSeverity.NeedsDecision);

        var note = Scan("note_above_fri");
        Assert.Contains(note.Flags, f => f.Code == FlagCode.NoteOutsideGrid && f.DayIndex == 5);
        Assert.Equal(DayKind.Closed, note.Days[5].Kind);

        var cut = Scan("cutoff_right");
        Assert.Contains(cut.Flags, f => f.Code == FlagCode.CutOff);
        Assert.True(cut.NeedsReview);
    }
}
