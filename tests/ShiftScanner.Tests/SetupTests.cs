using OpenCvSharp;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;
using ShiftScanner.Core.Setup;
using ShiftScanner.Samples;
using Xunit.Abstractions;

namespace ShiftScanner.Tests;

/// <summary>Setup logic that needs no photos.</summary>
public class SetupLogicTests
{
    [Fact]
    public void Template_round_trips_through_json()
    {
        var t = new ScheduleTemplate
        {
            DayFirst = false,
            WeekStartsOn = DayOfWeek.Monday,
            Columns = { new(ColumnRole.Name), new(ColumnRole.Day, 0, "Mon, 01/04"), new(ColumnRole.Total) },
        };
        var back = ScheduleTemplate.FromJson(t.ToJson());
        Assert.False(back.DayFirst);
        Assert.Equal(DayOfWeek.Monday, back.WeekStartsOn);
        Assert.Equal(3, back.Columns.Count);
        Assert.True(back.HasTotalColumn);
        Assert.DoesNotContain("HasTotalColumn", t.ToJson());
    }

    [Fact]
    public void Config_saves_and_loads_profile_and_template()
    {
        var dir = Path.Combine(Path.GetTempPath(), "sss_cfg_" + Guid.NewGuid().ToString("N"));
        try
        {
            var cfg = new AppConfig(dir);
            Assert.False(cfg.IsSetUp);
            cfg.Save(AppConfig.NewProfile("Jordan Lee", "Work"));
            cfg.Save(new ScheduleTemplate { Columns = { new(ColumnRole.Name) } });
            Assert.True(cfg.IsSetUp);
            Assert.Equal("Jordan Lee", cfg.LoadProfile()!.PrintedName);
            Assert.Empty(cfg.LoadProfile()!.Roles);   // roles come from the user's own example row
            Assert.DoesNotContain("\"TimeZone\":", File.ReadAllText(cfg.ProfilePath));
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }

    [Fact]
    public void Template_fills_in_a_hidden_name_header()
    {
        var t = new ScheduleTemplate
        {
            Columns = [new(ColumnRole.Name), .. Enumerable.Range(0, 7).Select(d => new TemplateColumn(ColumnRole.Day, d)), new(ColumnRole.Total)],
        };
        // Photo has an extra edge column on the left and a magnet over "Employee Name".
        var headers = new[] { "", "(@)", "Sun, 10/01", "Mon, 11/01", "Tue, 12/01", "Wed, 13/01", "Thu, 14/01", "Fri, 15/01", "Sat, 16/01", "Total Net Hours", "" };
        var layout = ColumnLayout.Identify(headers, t);
        Assert.Equal(1, layout.NameBand);
        Assert.Equal(9, layout.TotalBand);
        Assert.Equal(2, layout.DayBands[0]);
        Assert.Equal(8, layout.DayBands[6]);
    }

    [Theory]
    [InlineData("Wed, 14/10", true, 14, 10)]
    [InlineData("Wed, 10/14", false, 14, 10)]
    public void Day_headers_follow_the_template_date_order(string text, bool dayFirst, int day, int month)
    {
        var h = HeaderParser.ParseDayHeader(text, dayFirst);
        Assert.NotNull(h);
        Assert.Equal(day, h.Day);
        Assert.Equal(month, h.Month);
        Assert.Equal(DayOfWeek.Wednesday, h.DayOfWeek);
    }

    [Theory]
    [InlineData("060 - Customer Service Representative", "CSR")]
    [InlineData("Shift Leader", "Shift Leader")]
    [InlineData("010 - Store Manager", "Store Manager")]
    public void Short_role_labels(string printed, string label) => Assert.Equal(label, SetupAnalyzer.ShortLabel(printed));

    [Fact]
    public void A_profile_with_no_roles_flags_rather_than_crashes()
    {
        var p = AppConfig.NewProfile(SampleProfile.ShortName, "Work");
        var r = new WeekParser(p).Parse(ExpectedWeeks.CleanReading(ExpectedWeeks.ById("week30")));
        Assert.Contains(r.Flags, f => f.Code == FlagCode.UnknownRole);
        Assert.Equal("Shift Leader", CellParser.RoleText(ExpectedWeeks.PrintedCellText(ExpectedWeeks.ById("week30"), 2)));
    }
}

/// <summary>Setup on photos: bounds, cut-off trimming, columns, date format, the user's row and roles.</summary>
[Trait("Category", "Image")]
public class SetupImageTests(ScannerFixture fx, ITestOutputHelper output) : IClassFixture<ScannerFixture>
{
    private SetupProposal Analyze(string path, string name)
    {
        var profile = AppConfig.NewProfile(name, "Work");
        using var photo = Cv2.ImRead(path);
        var analyzer = new SetupAnalyzer(profile, fx.Ocr);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var p = analyzer.Analyze(photo);
        output.WriteLine($"setup took {sw.Elapsed.TotalSeconds:0.0}s; recogniser runs: {analyzer.OcrRuns.Made} made, {analyzer.OcrRuns.Saved} saved by the cache");
        foreach (var a in p.Assumptions) output.WriteLine("* " + a.Statement);
        foreach (var r in p.Removed) output.WriteLine($"- {r.What}: {r.Why}");
        return p;
    }

    private static void AssertNormalColumns(SetupProposal p)
    {
        var cols = p.Columns();
        Assert.Equal(9, cols.Count);
        Assert.Equal(ColumnRole.Name, cols[0].Role);
        Assert.Equal(Enumerable.Range(0, 7), cols.Skip(1).Take(7).Select(c => c.DayIndex!.Value));
        Assert.Equal(ColumnRole.Total, cols[8].Role);
    }

    [Fact]
    public void Synthetic_full_page_keeps_the_whole_table()
    {
        var p = Analyze(Path.Combine(fx.SyntheticDir, "week30.jpg"), SampleProfile.ShortName);
        AssertNormalColumns(p);
        Assert.Equal(0, p.FirstRow);
        Assert.Equal(p.Rows - 1, p.LastRow);
        Assert.DoesNotContain(p.Removed, r => r.Why.Contains("runs off"));
        Assert.True(p.DayFirst);
        Assert.Equal(DayOfWeek.Sunday, p.WeekStartsOn);
        Assert.Equal(new DateOnly(2026, 10, 18), p.WeekBegin);
        Assert.NotNull(p.MyRow);
        Assert.Contains("Shift Leader", p.RoleLabels.Keys);
        Assert.Equal(40.00m, p.ExampleWeek!.CalculatedNetHours);

        // The on-photo confirmation views: a lit block, cut to it, with positions that map both ways.
        var row = p.MyRow!.Value;
        var crop = p.BoundsOf(p.FirstBand, p.LastBand, row, row);
        using var view = p.RenderFocus([new FocusRange(p.FirstBand, p.LastBand, row, row)], crop).Image;
        Assert.False(view.Empty());
        Assert.True(view.Width <= 1400 && view.Width > view.Height);
        var focus = p.RenderFocus([], crop);
        using (focus.Image)
        {
            var centre = p.CellCentre(p.FirstBand + 2, row);
            var there = focus.ToImage(centre);
            var back = focus.ToPage(there.X, there.Y);
            Assert.True(Math.Abs(back.X - centre.X) < 1 && Math.Abs(back.Y - centre.Y) < 1);
            Assert.Equal((p.FirstBand + 2, row), p.CellAt(centre));
        }
        Assert.Null(p.CellAt(new Point2f(-5, -5)));
        Assert.Equal(p.FirstBand + 1, p.NearestColumnLine(p.Grid.Corner(p.FirstBand + 1, row).X + 3));
        Assert.Equal(row, p.NearestRowLine(p.Grid.Corner(p.FirstBand + 1, row).Y - 2));
        Assert.Empty(p.CutOffNotes());
    }

    [SkippableFact]
    public void Real_week42_trims_the_row_running_off_the_bottom()
    {
        var path = Path.Combine(fx.FixturesDir, "week42.jpg");
        Skip.IfNot(File.Exists(path), "fixtures/week42.jpg not present");
        Skip.If(fx.Local("me-short") is null, "fixtures/local.txt has no me-short");
        var p = Analyze(path, fx.Local("me-short")!);
        AssertNormalColumns(p);
        Assert.Contains(p.Removed, r => r.Why.Contains("runs off the bottom"));
        Assert.NotEmpty(p.HangingOff);
        Assert.Equal(3, p.MyRow);
        Assert.Equal(new DateOnly(2027, 1, 10), p.WeekBegin);
        Assert.Equal(40.00m, p.ExampleWeek!.PrintedNetHours);
    }

    [SkippableFact]
    public void Real_week41_drops_edge_lines_that_are_not_table_columns()
    {
        var path = Path.Combine(fx.FixturesDir, "week41.jpg");
        Skip.IfNot(File.Exists(path), "fixtures/week41.jpg not present");
        Skip.If(fx.Local("me-short") is null, "fixtures/local.txt has no me-short");
        var p = Analyze(path, fx.Local("me-short")!);
        AssertNormalColumns(p);
        Assert.True(p.Bands > 9);   // the photo has extra lines at the page/board edges
        Assert.Contains(p.Removed, r => r.Why.Contains("no header"));
        Assert.Equal(3, p.MyRow);
        Assert.Equal(["CSR", "Shift Leader"], p.RoleLabels.Values.Order());
        Assert.Equal(40.00m, p.ExampleWeek!.CalculatedNetHours);
    }
}
