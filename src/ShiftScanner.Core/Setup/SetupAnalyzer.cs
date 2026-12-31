using OpenCvSharp;
using ShiftScanner.Core.Imaging;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Ocr;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;

namespace ShiftScanner.Core.Setup;

/// <summary>Setup can't continue with this photo; the message says why and what to do.</summary>
public sealed class SetupException(string message) : Exception(message);

/// <summary>Something the analyzer assumed, shown to the user to confirm or correct.</summary>
public sealed record Assumption(string Id, string Statement, string HowToChange);

public sealed record RemovedPart(string What, string Why);

/// <summary>
/// What the first (example) photo looks like, as proposed by the analyzer. Row and column numbers are
/// "display numbers": columns 1..N left to right over every detected column, row 0 = header row,
/// rows 1..M = the rows below it. The preview image shows the same numbers.
/// </summary>
public sealed partial class SetupProposal
{
    public required Mat Page { get; init; }
    public required Grid Grid { get; init; }
    public required ColumnLayout Layout { get; init; }
    public required bool[,] Complete { get; init; }
    public required bool[,] CutOff { get; init; }

    public int FirstBand { get; set; }
    public int LastBand { get; set; }
    public int FirstRow { get; set; }          // cell row index (0 = header row)
    public int LastRow { get; set; }
    public List<RemovedPart> Removed { get; } = new();
    public List<Rect> HangingOff { get; } = new();

    public bool DayFirst { get; set; } = true;
    public string DayFirstReason { get; set; } = "";
    public DayOfWeek WeekStartsOn { get; set; } = DayOfWeek.Sunday;
    public string? WeekBeginText { get; set; }
    public DateOnly? WeekBegin { get; set; }

    public int? MyRow { get; set; }
    public double MyRowScore { get; set; }
    public string? MyRowPrintedName { get; set; }

    /// <summary>Printed role → proposed short label, from the shifts in the user's own row.</summary>
    public Dictionary<string, string> RoleLabels { get; } = new();
    public List<string> MarksSeen { get; } = new();
    public WeekResult? ExampleWeek { get; set; }
    /// <summary>The user's own row as read (text only), kept so the example week can be re-parsed after answers.</summary>
    public WeekReading? ExampleReading { get; set; }
    public CellKind CellKind { get; set; } = CellKind.TimeRange;
    public bool TimesWithoutAmPm { get; set; }
    public bool CellsHaveRole { get; set; } = true;
    /// <summary>Shift names seen in the user's row → times ("" until the user says).</summary>
    public Dictionary<string, string> ShiftTimes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string UsualStart { get; set; } = "9:00am";
    public List<Assumption> Assumptions { get; } = new();

    public int Bands => Grid.Bands;
    public int Rows => Grid.RowLines - 1;

    public ColumnRole RoleOf(int band) =>
        band == Layout.NameBand ? ColumnRole.Name :
        band == Layout.TotalBand ? ColumnRole.Total :
        Layout.DayBands.Contains(band) ? ColumnRole.Day : ColumnRole.Ignore;

    public List<TemplateColumn> Columns() => Enumerable.Range(FirstBand, LastBand - FirstBand + 1).Select(b =>
    {
        var role = RoleOf(b);
        var day = role == ColumnRole.Day ? Array.IndexOf(Layout.DayBands, b) : (int?)null;
        var raw = role == ColumnRole.Day && day is >= 0 ? Layout.DayHeaderTexts[day.Value] ?? "" : "";
        // Keep only the line that reads as a day header (magnets and stray marks add junk lines).
        var sample = raw.Split('\n').Select(x => x.Trim()).FirstOrDefault(x => HeaderParser.ParseDayHeaderRaw(x) is not null) ?? raw.Trim();
        return new TemplateColumn(role, day, sample);
    }).ToList();

    // ---- answers ----

    /// <summary>Display numbers: columns are 1-based, rows 1-based below the header.</summary>
    public void SetBounds(int? firstColumn, int? lastColumn, int? firstRow, int? lastRow)
    {
        if (firstColumn is { } fc) FirstBand = Math.Clamp(fc - 1, 0, Bands - 1);
        if (lastColumn is { } lc) LastBand = Math.Clamp(lc - 1, FirstBand, Bands - 1);
        if (firstRow is { } fr) FirstRow = Math.Clamp(fr, 0, Rows - 1);
        if (lastRow is { } lr) LastRow = Math.Clamp(lr, FirstRow, Rows - 1);
    }

    public ScheduleTemplate BuildTemplate() => new()
    {
        DayFirst = DayFirst,
        WeekStartsOn = WeekStartsOn,
        Columns = Columns(),
        ExampleRowCount = Math.Max(0, LastRow - Math.Max(FirstRow, 1) + 1),
        CellKind = CellKind,
        TimesWithoutAmPm = TimesWithoutAmPm,
        CellsHaveRole = CellsHaveRole,
        ShiftTimes = new(ShiftTimes.Where(kv => kv.Value.Length > 0), StringComparer.OrdinalIgnoreCase),
        UsualStart = CellKind == CellKind.Hours ? UsualStart : null,
    };

    /// <summary>Reads the example week again from the stored cell text, with the current answers.</summary>
    public void Reparse(UserProfile profile)
    {
        if (ExampleReading is null) return;
        var withRoles = UserProfile.FromJson(profile.ToJson());
        ApplyTo(withRoles);
        var flags = ExampleWeek?.Flags.Where(f => f.Code is FlagCode.CutOff or FlagCode.RowNotFound).ToList() ?? [];
        ExampleWeek = new WeekParser(withRoles, BuildTemplate()).Parse(ExampleReading, DateOnly.FromDateTime(DateTime.Today));
        ExampleWeek.Flags.InsertRange(0, flags);
    }

    /// <summary>Copies the confirmed role labels into the profile.</summary>
    public void ApplyTo(UserProfile profile)
    {
        foreach (var (printed, label) in RoleLabels)
        {
            profile.Roles.RemoveAll(r => string.Equals(r.Printed, printed, StringComparison.OrdinalIgnoreCase));
            profile.Roles.Add(new RoleMapping(printed, label));
        }
    }

    /// <summary>The preview: kept table in green, cut-off parts in red, hanging-off writing in orange,
    /// the user's row in magenta, with the display numbers.</summary>
    public Mat RenderPreview(int maxWidth = 1800)
    {
        var img = Page.Clone();
        using var overlay = img.Clone();
        for (var b = 0; b < Bands; b++)
            for (var r = 0; r < Rows; r++)
            {
                var kept = b >= FirstBand && b <= LastBand && r >= FirstRow && r <= LastRow;
                var quad = new[] { Grid.Corner(b, r), Grid.Corner(b + 1, r), Grid.Corner(b + 1, r + 1), Grid.Corner(b, r + 1) }
                    .Select(p => new Point((int)p.X, (int)p.Y)).ToArray();
                if (!kept) Cv2.FillConvexPoly(overlay, quad, new Scalar(60, 60, 230));
                else if (r == MyRow) Cv2.FillConvexPoly(overlay, quad, new Scalar(230, 80, 230));
            }
        foreach (var h in HangingOff) Cv2.Rectangle(overlay, h, new Scalar(0, 150, 255), -1);
        Cv2.AddWeighted(overlay, 0.35, img, 0.65, 0, img);

        var thick = Math.Max(2, img.Width / 800);
        for (var b = 0; b <= Bands; b++)
            for (var r = 0; r < Rows; r++)
                Cv2.Line(img, Grid.Corner(b, r).ToPoint(), Grid.Corner(b, r + 1).ToPoint(), Kept(b, r, true) ? new Scalar(40, 170, 40) : new Scalar(40, 40, 200), thick);
        for (var r = 0; r <= Rows; r++)
            for (var b = 0; b < Bands; b++)
                Cv2.Line(img, Grid.Corner(b, r).ToPoint(), Grid.Corner(b + 1, r).ToPoint(), Kept(r, b, false) ? new Scalar(40, 170, 40) : new Scalar(40, 40, 200), thick);

        // Display numbers: columns above the header, rows to the left of the table.
        var font = HersheyFonts.HersheyDuplex;
        var scale = img.Width / 1500.0;
        for (var b = 0; b < Bands; b++)
        {
            var c = Grid.Corner(b, 0); var d = Grid.Corner(b + 1, 0);
            Label(img, $"{b + 1}", new Point((int)((c.X + d.X) / 2) - 10, (int)Math.Max(30, c.Y - 12)), font, scale);
        }
        for (var r = 0; r < Rows; r++)
        {
            var c = Grid.Corner(0, r); var d = Grid.Corner(0, r + 1);
            Label(img, r == 0 ? "H" : $"{r}", new Point((int)Math.Max(5, c.X - 45 * scale), (int)((c.Y + d.Y) / 2) + 10), font, scale);
        }

        if (img.Width <= maxWidth) return img;
        var small = new Mat();
        Cv2.Resize(img, small, new Size(), (double)maxWidth / img.Width, (double)maxWidth / img.Width, InterpolationFlags.Area);
        img.Dispose();
        return small;
    }

    private bool Kept(int lineIndex, int cellIndex, bool vertical) => vertical
        ? lineIndex >= FirstBand && lineIndex <= LastBand + 1 && cellIndex >= FirstRow && cellIndex <= LastRow
        : lineIndex >= FirstRow && lineIndex <= LastRow + 1 && cellIndex >= FirstBand && cellIndex <= LastBand;

    private static void Label(Mat img, string text, Point at, HersheyFonts font, double scale)
    {
        Cv2.PutText(img, text, at, font, scale, Scalar.White, (int)(6 * scale) + 2, LineTypes.AntiAlias);
        Cv2.PutText(img, text, at, font, scale, new Scalar(160, 0, 160), (int)(2 * scale) + 1, LineTypes.AntiAlias);
    }
}

/// <summary>
/// Learns the schedule layout from the user's first photo. It keeps the largest block of the table
/// that is wholly in the photo (rows/columns cut by the photo edge are dropped), works out what each
/// column is, how dates are written and where the user's row is, and lists every assumption.
/// </summary>
public sealed partial class SetupAnalyzer(UserProfile profile, IOcrEngine ocr)
{
    // Setup looks at the header, the name column and the user's row more than once; each is read only once.
    private readonly CachingOcrEngine _ocr = new(ocr);
    /// <summary>Recogniser runs saved / made by the last setup step (for timing reports).</summary>
    public (int Saved, int Made) OcrRuns => (_ocr.Hits, _ocr.Misses);

    /// <summary>
    /// Drops everything remembered from the photo. Call it when setup ends: until then the reads are kept
    /// (in memory only) so that picking a different row doesn't read the whole photo again.
    /// </summary>
    public void Forget() => _ocr.Clear();

    public SetupProposal Analyze(Mat photo)
    {
        _ocr.Clear();
        var scanner = new ScheduleScanner(profile, _ocr);
        var sharpness = ImageQuality.Sharpness(photo);
        if (ImageQuality.Classify(sharpness) == Focus.Blurry)
            throw new SetupException($"The example photo is blurry (sharpness {sharpness:0}). Setup learns your schedule's layout from it, " +
                "so it needs a sharp photo: hold the phone steady, tap the schedule to focus, and try again.");
        var (page, _, grid, hm, vm) = ScheduleScanner.Prepare(photo);
        using var hmask = hm;
        using var vmask = vm;
        if (grid is null)
            throw new InvalidDataException("No table grid was found in the photo. Try a straighter, closer photo of the whole schedule.");

        var layout = scanner.FindHeader(page, grid);   // may drop stray lines above the header row
        CheckLayout(layout, scanner, page, grid);
        var complete = GridCompleteness.All(grid, hmask, vmask);
        var cutOff = new bool[grid.Bands, grid.RowLines - 1];
        for (var b = 0; b < grid.Bands; b++)
            for (var r = 0; r < grid.RowLines - 1; r++)
                cutOff[b, r] = !complete[b, r] && TouchesPhotoEdge(grid, b, r, page.Size());

        var p = new SetupProposal { Page = page, Grid = grid, Layout = layout, Complete = complete, CutOff = cutOff };
        ChooseBounds(p);
        FindHangingOff(p, page);
        DateFormat(p, scanner);
        FindMyRow(p, scanner, page);
        ReadExampleWeek(p, photo);
        WriteAssumptions(p);
        return p;
    }

    private static bool TouchesPhotoEdge(Grid g, int b, int r, Size size)
    {
        // Tight: a table that starts close to a cropped screenshot's edge is not cut off.
        var margin = Math.Max(size.Width, size.Height) * 0.006;
        return new[] { g.Corner(b, r), g.Corner(b + 1, r), g.Corner(b, r + 1), g.Corner(b + 1, r + 1) }
            .Any(c => c.X < margin || c.Y < margin || c.X > size.Width - margin || c.Y > size.Height - margin);
    }

    /// <summary>Table columns from the header, then strip edges that hold cut-off cells until none remain.</summary>
    private static void ChooseBounds(SetupProposal p)
    {
        var l = p.Layout;
        var known = new List<int>();
        if (l.NameBand is { } nb) known.Add(nb);
        if (l.TotalBand is { } tb) known.Add(tb);
        known.AddRange(l.DayBands.Where(d => d is not null).Select(d => d!.Value));
        p.FirstBand = known.Count > 0 ? known.Min() : 0;
        p.LastBand = known.Count > 0 ? known.Max() : p.Bands - 1;
        for (var b = 0; b < p.FirstBand; b++) p.Removed.Add(new($"Column {b + 1}", "left of the table, no header (page or board edge)"));
        for (var b = p.LastBand + 1; b < p.Bands; b++) p.Removed.Add(new($"Column {b + 1}", "right of the table, no header (page or board edge)"));
        p.FirstRow = 0;
        p.LastRow = p.Rows - 1;

        int CutIn(int b0, int b1, int r0, int r1)
        {
            var n = 0;
            for (var b = b0; b <= b1; b++) for (var r = r0; r <= r1; r++) if (p.CutOff[b, r]) n++;
            return n;
        }

        while (p.FirstBand <= p.LastBand && p.FirstRow <= p.LastRow && CutIn(p.FirstBand, p.LastBand, p.FirstRow, p.LastRow) > 0)
        {
            var width = p.LastBand - p.FirstBand + 1;
            var height = p.LastRow - p.FirstRow + 1;
            var options = new List<(double Frac, int Pref, string Edge)>
            {
                ((double)CutIn(p.FirstBand, p.LastBand, p.LastRow, p.LastRow) / width, 0, "bottom"),
                ((double)CutIn(p.LastBand, p.LastBand, p.FirstRow, p.LastRow) / height, 1, "right"),
                ((double)CutIn(p.FirstBand, p.LastBand, p.FirstRow, p.FirstRow) / width, 2, "top"),
                ((double)CutIn(p.FirstBand, p.FirstBand, p.FirstRow, p.LastRow) / height, 3, "left"),
            };
            var pick = options.OrderByDescending(o => o.Frac).ThenBy(o => o.Pref).First();
            switch (pick.Edge)
            {
                case "bottom": p.Removed.Add(new(p.LastRow == 0 ? "Header row" : $"Row {p.LastRow}", "runs off the bottom of the photo")); p.LastRow--; break;
                case "top": p.Removed.Add(new(p.FirstRow == 0 ? "Header row" : $"Row {p.FirstRow}", "runs off the top of the photo")); p.FirstRow++; break;
                case "right": p.Removed.Add(new($"Column {p.LastBand + 1}", "runs off the right of the photo")); p.LastBand--; break;
                default: p.Removed.Add(new($"Column {p.FirstBand + 1}", "runs off the left of the photo")); p.FirstBand++; break;
            }
        }

        // Interior cells with a faint or hidden border (a magnet, a fold) are kept but mentioned.
        var faint = 0;
        for (var b = p.FirstBand; b <= p.LastBand; b++)
            for (var r = p.FirstRow; r <= p.LastRow; r++)
                if (!p.Complete[b, r]) faint++;
        if (faint > 0) p.Removed.Add(new($"{faint} cell(s) kept", "a border is faint or covered (magnet, fold?); not cut off, so kept"));
    }

    /// <summary>Writing past the last complete row or column, cut by the photo edge (no lines left to see).</summary>
    private static void FindHangingOff(SetupProposal p, Mat page)
    {
        var g = p.Grid;
        var rowHeights = Enumerable.Range(Math.Max(1, p.FirstRow), Math.Max(1, p.LastRow - Math.Max(1, p.FirstRow) + 1))
            .Select(r => g.CellHeight(p.FirstBand, r)).Order().ToArray();
        var rowH = rowHeights.Length > 0 ? rowHeights[rowHeights.Length / 2] : 60;

        // Below the last kept row.
        var bl = g.Corner(p.FirstBand, p.LastRow + 1); var br = g.Corner(p.LastBand + 1, p.LastRow + 1);
        var top = (int)Math.Max(bl.Y, br.Y) + 6;
        var bottom = (int)Math.Min(page.Height, top + rowH);
        if (bottom - top > 10)
        {
            var rect = new Rect((int)bl.X, top, (int)(br.X - bl.X), bottom - top) & new Rect(0, 0, page.Width, page.Height);
            if (rect.Width > 10 && HasInk(page, rect))
            {
                p.HangingOff.Add(rect);
                var cutByPhoto = top + rowH > page.Height - 5;
                p.Removed.Add(new("Writing below the last row", cutByPhoto
                    ? "looks like a row cut off by the bottom of the photo; ignored"
                    : "outside the table; ignored"));
            }
        }
    }

    private static bool HasInk(Mat page, Rect rect)
    {
        using var roi = new Mat(page, rect);
        using var ink = CellAnalyzer.InkMask(roi);
        return Cv2.CountNonZero(ink) > rect.Width * rect.Height * 0.01;
    }

    private static void DateFormat(SetupProposal p, ScheduleScanner scanner)
    {
        var raws = p.Layout.DayHeaderTexts.Select(HeaderParser.ParseDayHeaderRaw).ToArray();
        var known = raws.Where(r => r is not null).Select(r => r!.Value).ToList();
        if (known.Any(r => r.First > 12)) { p.DayFirst = true; p.DayFirstReason = "a header has a first number above 12"; }
        else if (known.Any(r => r.Second > 12)) { p.DayFirst = false; p.DayFirstReason = "a header has a second number above 12"; }
        else
        {
            // Consecutive columns: the day number goes up by one.
            var steps = known.Zip(known.Skip(1)).ToList();
            var firstUp = steps.Count(s => s.Second.First == s.First.First + 1);
            var secondUp = steps.Count(s => s.Second.Second == s.First.Second + 1);
            p.DayFirst = firstUp >= secondUp;
            p.DayFirstReason = firstUp != secondUp
                ? $"the {(p.DayFirst ? "first" : "second")} number goes up by one each day"
                : "can't tell from this week; assuming day/month";
        }
        p.WeekStartsOn = p.Layout.WeekStartsOn;
        var (weekBegin, _) = scanner.ReadAboveGrid(p.Page, p.Grid, p.Layout);
        p.WeekBeginText = weekBegin;
        p.WeekBegin = HeaderParser.ParseWeekBegin(weekBegin)
                      ?? HeaderParser.ParseWeekBeginNumeric(weekBegin, p.DayFirst, DateOnly.FromDateTime(DateTime.Today), p.WeekStartsOn);
    }

    /// <summary>
    /// The user picked their row by number: learn the name exactly as printed there (so later scans
    /// match it) and read the example week again.
    /// </summary>
    public void UseRow(SetupProposal p, int row, Mat photo)
    {
        if (p.Layout.NameBand is not { } nb || row < 1 || row >= p.Rows) return;
        var scanner = new ScheduleScanner(profile, _ocr);
        var printed = NameMatcher.PrintedName(scanner.ReadCell(p.Page, p.Grid, nb, row, OcrMode.Block).Text);
        if (printed.Length < 3) return;
        profile.PrintedName = printed;
        p.MyRow = row;
        p.MyRowPrintedName = printed;
        p.MyRowScore = 1;
        p.RoleLabels.Clear();
        p.MarksSeen.Clear();
        ReadExampleWeek(p, photo);
    }

    private void FindMyRow(SetupProposal p, ScheduleScanner scanner, Mat page)
    {
        if (p.Layout.NameBand is not { } nb) return;
        var (row, score, _) = scanner.FindMyRow(page, p.Grid, nb);
        p.MyRow = row;
        p.MyRowScore = score;
        if (row is { } r)
            p.MyRowPrintedName = NameMatcher.PrintedName(scanner.ReadCell(page, p.Grid, nb, r, OcrMode.Block).Text);
    }

    /// <summary>Reads the user's own row with the proposed layout, to show the result and learn their roles.</summary>
    private void ReadExampleWeek(SetupProposal p, Mat photo)
    {
        if (p.MyRow is null) return;
        var template = p.BuildTemplate();
        var scan = new ScheduleScanner(profile, _ocr, template).Scan(photo, DateOnly.FromDateTime(DateTime.Today));
        var week = scan.Week;
        p.ExampleWeek = week;
        p.ExampleReading = scan.Reading;
        ClassifyCells(p, scan.Reading);
        if (p.CellKind != CellKind.TimeRange) { p.Reparse(profile); return; }
        var roleTexts = new List<string>();
        foreach (var d in week.Days)
        {
            if (d.PrintedRole is { } known) roleTexts.Add(known);
            else if (d.Start is not null && CellParser.RoleText(d.RawText) is { Length: > 3 } t) roleTexts.Add(t);
            if (d.Kind == DayKind.Off && !string.IsNullOrWhiteSpace(d.RawText)) p.MarksSeen.Add(d.RawText.Trim());
        }
        // Group OCR variants of the same role and keep the most common spelling.
        foreach (var group in GroupSimilar(roleTexts))
        {
            var printed = group.GroupBy(x => x).MaxBy(g => g.Count())!.Key;
            p.RoleLabels[printed] = profile.Roles.FirstOrDefault(r => TextFuzz.Similarity(r.Printed, printed) >= 0.85)?.Label ?? ShortLabel(printed);
        }
        // Read the same cells again with everything now learned (roles, am/pm rule); no new photo reading.
        p.Reparse(profile);
    }

    /// <summary>
    /// Stops setup, with a reason the user can act on, when the photo isn't a layout the app can read:
    /// people down the side, days across the top.
    /// </summary>
    private void CheckLayout(ColumnLayout layout, ScheduleScanner scanner, Mat page, Grid grid)
    {
        // Hour-by-hour grids put clock times across a row near the top (maybe under a day name).
        // Only a header row has them: times in every data row instead means a one-day sheet (start / end columns).
        var clockRows = Enumerable.Range(0, Math.Min(4, grid.RowLines - 1))
            .Count(r => Enumerable.Range(0, grid.Bands).Count(b => ClockText().IsMatch(scanner.ReadCell(page, grid, b, r, OcrMode.Block).Text.Trim())) >= 3);
        if (layout.ClockColumns >= 3 || clockRows == 1)
            throw new SetupException("This schedule's columns are clock hours (7:00 AM, 8:00 AM, ...) rather than days. " +
                "Hour-by-hour schedules aren't supported yet; the app needs one column per day with the shift written in it.");
        var days = layout.DayBands.Count(d => d is not null);
        if (days == 0)
            throw new SetupException("I couldn't find any day columns (Mon, Tue... or dates) in the header row. " +
                "If this is a one-day sheet, that isn't supported yet; otherwise retake the photo with the header row in view.");
        if (layout.SplitColumns >= 2)
            throw new SetupException("Each day in this schedule is split into several columns (such as Breakfast / Lunch / Dinner), " +
                "so one person can have several shifts a day. That layout isn't supported yet.");
        if (layout.NameBand is not { } nb)
            throw new SetupException("I couldn't find the column of names (a header such as \"Employee\" or \"Name\"). " +
                "Retake the photo with the left side of the table in view.");
        if (!scanner.NameCells(page, grid, nb).Any(c => NameMatcher.PrintedName(c.Text).Count(char.IsLetter) >= 2))
            throw new SetupException("The schedule has no names filled in, so there's no row to find yet. " +
                "Use a photo of a filled-in week.");
    }

    /// <summary>What the user's cells hold: times, shift names, or numbers of hours.</summary>
    private static void ClassifyCells(SetupProposal p, WeekReading reading)
    {
        var texts = reading.Cells.Select(c => (c.Text ?? "").Trim()).Where(t => t.Length > 0).ToList();
        var marks = new[] { "off", "t", "na", "requestoff" };
        var informative = texts.Where(t => !marks.Contains(TextFuzz.Squash(t))).ToList();
        var ranges = informative.Count(t => TimeRangeParser.TryParse(t) is not null);
        var numbers = informative.Count(t => TimeRangeParser.TryParse(t) is null && WeekParser.ParseQuarterHours(t) is not null && !t.Any(char.IsLetter));
        var words = informative.Count - ranges - numbers;
        var loose = informative.Count(t => TimeRangeParser.TryParse(t) is null && TimeRangeParser.TryParseNoMeridiem(t) is not null);
        p.TimesWithoutAmPm = ranges == 0 && loose > 0;
        if (p.TimesWithoutAmPm) { ranges = loose; numbers = 0; words = informative.Count - loose; }
        // Do the shift cells also name a role? (letters beyond the am/pm marks)
        p.CellsHaveRole = informative.Any(t => System.Text.RegularExpressions.Regex.Replace(t, @"(?i)[ap]\.?m\.?", "").Count(char.IsLetter) >= 3);
        p.CellKind = ranges > 0 ? CellKind.TimeRange : numbers > 0 && words == 0 ? CellKind.Hours : words > 0 ? CellKind.ShiftName : CellKind.TimeRange;
        if (p.CellKind == CellKind.ShiftName)
            foreach (var g in GroupSimilar(informative.Select(t => string.Join(' ', t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))))
                p.ShiftTimes.TryAdd(g.GroupBy(x => x).MaxBy(x => x.Count())!.Key, "");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{1,2}(:\d{2})?\s*[AaPp]\.?[Mm]\.?$")]
    private static partial System.Text.RegularExpressions.Regex ClockText();

    private static List<List<string>> GroupSimilar(IEnumerable<string> items)
    {
        var groups = new List<List<string>>();
        foreach (var s in items)
        {
            var g = groups.FirstOrDefault(g => TextFuzz.Similarity(g[0], s) >= 0.85);
            if (g is null) groups.Add([s]); else g.Add(s);
        }
        return groups;
    }

    /// <summary>"060 - Customer Service Representative" → "CSR"; short roles ("Shift Leader") stay as printed.</summary>
    public static string ShortLabel(string printed)
    {
        var words = printed.Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries).Where(w => w.Any(char.IsLetter)).ToArray();
        return words.Length > 2 ? string.Concat(words.Select(w => char.ToUpperInvariant(w.First(char.IsLetter)))) : string.Join(' ', words);
    }

    private static void WriteAssumptions(SetupProposal p)
    {
        string Col(int b) => $"{b + 1}";
        var employeeRows = p.LastRow - Math.Max(p.FirstRow, 1) + 1;
        p.Assumptions.Add(new("bounds",
            $"The complete part of the table is columns {Col(p.FirstBand)}–{Col(p.LastBand)} and rows {Math.Max(p.FirstRow, 1)}–{p.LastRow} " +
            $"({employeeRows} rows below the header{(p.FirstRow == 0 ? "" : "; the header row is cut off")}).",
            "Type new bounds like \"columns 2-10 rows 1-9\", or press Enter to accept."));

        var cols = p.Columns();
        var parts = new List<string>();
        for (var i = 0; i < cols.Count; i++)
        {
            var b = p.FirstBand + i;
            parts.Add(cols[i].Role switch
            {
                ColumnRole.Name => $"{Col(b)} = names{(p.Layout.NameFromContent ? " (its header couldn't be read; chosen because it holds names)" : "")}",
                ColumnRole.Total => $"{Col(b)} = total net hours",
                ColumnRole.Day => $"{Col(b)} = {(DayOfWeek)(((int)p.WeekStartsOn + cols[i].DayIndex!.Value) % 7)}",
                _ => $"{Col(b)} = (ignored)",
            });
        }
        var missingDays = 7 - cols.Count(c => c.Role == ColumnRole.Day);
        p.Assumptions.Add(new("columns", "Columns: " + string.Join(", ", parts) +
            (missingDays > 0 ? $". {missingDays} day column(s) are not in this photo." : "."),
            "If this is wrong, retake the photo with the whole table in view."));

        var sample = p.Layout.DayHeaderTexts.Where(t => t is not null)
            .SelectMany(t => t!.Split('\n')).FirstOrDefault(t => HeaderParser.ParseDayHeaderRaw(t) is not null);
        // Show just the header text up to its date ("Sun, 03/01"), not OCR noise after it.
        if (sample is not null && System.Text.RegularExpressions.Regex.Match(sample, @"^.*?\d{1,2}\s*/\s*\d{1,2}(\s*/\s*(\d{2,4}|20XX))?") is { Success: true } sm)
            sample = sm.Value;
        p.Assumptions.Add(new("dateorder",
            $"Dates in the day headers are written {(p.DayFirst ? "day/month" : "month/day")}" +
            (sample is null ? "" : $" (\"{sample.Trim()}\")") + $": {p.DayFirstReason}.",
            "Type \"dm\" for day/month or \"md\" for month/day, or press Enter."));
        p.Assumptions.Add(new("weekstart", $"The week starts on {p.WeekStartsOn}.", "Type a day name to change it, or press Enter."));
        p.Assumptions.Add(new("weekline", p.WeekBegin is { } wb
            ? $"The week's start date is printed above the table: \"{p.WeekBeginText?.Trim()}\" = {wb:dddd, MMMM d, yyyy}."
            : "No week start line was read above the table; dates will come from the day headers.", "Press Enter."));
        p.Assumptions.Add(new("myrow", p.MyRow is { } mr
            ? $"Your row is row {mr} (\"{p.MyRowPrintedName}\", {p.MyRowScore:P0} match){(mr < p.FirstRow || mr > p.LastRow ? " — but it is in the cut-off part" : "")}."
            : $"Your name wasn't found (best match {p.MyRowScore:P0}).",
            "Type your row number from the preview, or press Enter."));
        if (p.CellKind == CellKind.ShiftName)
        {
            p.Assumptions.Add(new("cellkind", $"Your cells hold shift names instead of times ({string.Join(", ", p.ShiftTimes.Keys.Select(k => $"\"{k}\""))}).", "Press Enter."));
            foreach (var name in p.ShiftTimes.Keys.ToList())
                p.Assumptions.Add(new($"shift:{name}", $"What are the times of a \"{name}\" shift? Until you say, those days are flagged for review.",
                    "Type times like \"7am-3pm\" (or \"off\"), or press Enter to leave it for later."));
        }
        if (p.TimesWithoutAmPm)
        {
            var sampleCell = p.ExampleReading?.Cells.Select(c => c.Text).FirstOrDefault(t => TimeRangeParser.TryParseNoMeridiem(t) is not null);
            var r = TimeRangeParser.TryParseNoMeridiem(sampleCell ?? "");
            p.Assumptions.Add(new("nomeridiem", "Times are written without am/pm" + (r is null ? "" : $": \"{r.Matched}\" will be read as {r.Start:h:mm tt}–{r.End:h:mm tt}") +
                ". Starts from 5:00 to 11:59 are mornings, 1:00–4:59 afternoons; the end is the first time after the start.", "Press Enter (24-hour times like 14:00 are read as written)."));
        }
        if (p.CellKind == CellKind.Hours)
            p.Assumptions.Add(new("usualstart", $"Your cells hold a number of hours, not times. Calendar events will start at {p.UsualStart} and last that many hours (marked as assumed).",
                "Type your usual start time (e.g. \"8:30am\"), or press Enter."));
        foreach (var (printed, label) in p.RoleLabels)
            p.Assumptions.Add(new($"role:{printed}", $"Role \"{printed}\" will show in calendar titles as \"{label}\".",
                "Type a different short label, or press Enter."));
    }
}
