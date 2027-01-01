using OpenCvSharp;
using ShiftScanner.Core.Imaging;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Ocr;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Setup;

namespace ShiftScanner.Core.Scanning;

public sealed class ScanResult
{
    public required WeekResult Week { get; init; }
    public required WeekReading Reading { get; init; }
    /// <summary>Crops of my row only: 7 day cells then the net hours cell (for the review screen).</summary>
    public List<Mat> RowCrops { get; } = new();
    public Mat? FlatPage { get; init; }
    public Grid? Grid { get; init; }
    public int? RowIndex { get; init; }
    public double NameMatchScore { get; init; }
    /// <summary>What <see cref="ScheduleScanner.ReadCoworkers"/> needs to read the other rows; never stored.</summary>
    internal ColumnLayout? Layout { get; init; }
    internal double? PrintHeight { get; init; }
    internal Mat? HMask { get; init; }
    internal Mat? VMask { get; init; }
    internal List<(int Row, string Text)> NameRows { get; init; } = new();
}

/// <summary>
/// Photo → my row → <see cref="WeekResult"/>. A scan reads other rows only far enough to compare their
/// name with the profile name. <see cref="ReadCoworkers"/> is the separate, optional step that reads the
/// other rows' shift times.
/// </summary>
public sealed partial class ScheduleScanner(UserProfile profile, IOcrEngine ocr, ScheduleTemplate? template = null)
{
    private const double NameThreshold = 0.75;
    private List<(int Row, string Text)> _nameRows = new();

    public ScanResult Scan(string photoPath, DateOnly? referenceDate = null)
    {
        using var photo = Cv2.ImRead(photoPath, ImreadModes.Color);
        if (photo.Empty()) throw new FileNotFoundException($"Could not read image {photoPath}");
        return Scan(photo, referenceDate ?? DateOnly.FromDateTime(File.GetLastWriteTime(photoPath)));
    }

    public ScanResult Scan(Mat photo, DateOnly referenceDate)
    {
        var imageFlags = new List<Flag>();
        var sharpness = ImageQuality.Sharpness(photo);
        var focus = ImageQuality.Classify(sharpness);
        if (focus == Focus.Blurry)
            imageFlags.Add(new(FlagCode.Blurry, FlagSeverity.NeedsDecision,
                $"The photo is blurry (sharpness {sharpness:0}); hold the phone steady, tap to focus and retake it."));
        else if (focus == Focus.Soft)
            imageFlags.Add(new(FlagCode.Blurry, FlagSeverity.Warning, $"The photo is a little soft (sharpness {sharpness:0}); check the results closely."));
        var (page, pageEdges, grid, hm, vm) = Prepare(photo);
        using var hmask = hm;
        using var vmask = vm;
        if (!pageEdges)
            imageFlags.Add(new(FlagCode.CutOff, FlagSeverity.Info, "Page edges not all visible; cells were straightened from the table lines."));
        if (grid is null)
            return Fail(page, imageFlags, "No table grid found in the photo.");

        var layout = FindHeader(page, grid);
        imageFlags.AddRange(layout.Flags);
        var mismatch = template is null ? [] : LayoutDifferences(layout, template);
        if (layout.NameBand is null)
            return Fail(page, imageFlags, "Employee Name column not found (cut off?).", grid);

        // Find my row by name only (bracketed codes ignored).
        var (row, score, runnerUp) = FindMyRow(page, grid, layout.NameBand.Value);
        if (row is null && mismatch.Count > 0)
            imageFlags.Add(new(FlagCode.LayoutMismatch, FlagSeverity.NeedsDecision,
                "This photo doesn't look like the schedule you set up: " + string.Join("; ", mismatch) + "."));
        if (row is null)
            return Fail(page, imageFlags, $"Could not find \"{profile.PrintedName}\" in the name column (best match {score:P0}).", grid);
        if (runnerUp >= NameThreshold && score - runnerUp < 0.05)
            imageFlags.Add(new(FlagCode.RowNotFound, FlagSeverity.NeedsDecision,
                $"Two rows match \"{profile.PrintedName}\" almost equally ({score:P0} and {runnerUp:P0}); check it's the right row."));
        if (row.Value + 2 == grid.RowLines && grid.Corner(layout.NameBand.Value, grid.RowLines - 1).Y >= page.Height - 15)
            imageFlags.Add(new(FlagCode.CutOff, FlagSeverity.NeedsDecision, "My row touches the bottom edge of the photo and may be cut off."));

        // Text above the grid: the week-begin line, plus any notes over day columns.
        var (weekBegin, outside) = ReadAboveGrid(page, grid, layout);

        // Printed letter height in this row, from the name cell: the yardstick for "handwritten".
        double? printHeight;
        using (var nameCell = grid.Crop(page, layout.NameBand.Value, row.Value, 6)) printHeight = CellAnalyzer.TextHeight(nameCell);
        // The same letters measured in the original photo's pixels: too few and nothing reads reliably.
        if (printHeight is { } ph && ph * photo.Width / page.Width < ImageQuality.MinTextPixels)
            imageFlags.Add(new(FlagCode.LowConfidence, FlagSeverity.NeedsDecision,
                $"The writing is very small in this photo (about {ph * photo.Width / page.Width:0} pixels tall); move closer or use a higher-resolution photo."));

        var cells = new CellReading[7];
        var headers = new string?[7];
        var columnNotes = new string?[7];
        var crops = new List<Mat>();
        for (var d = 0; d < 7; d++)
        {
            var band = layout.DayBands[d];
            if (band is null)
            {
                cells[d] = new CellReading("", 0) { Hints = new CellHints { CutOff = true } };
                crops.Add(new Mat());
                continue;
            }
            headers[d] = layout.DayHeaderTexts[d];
            using (var cell = grid.Crop(page, band.Value, row.Value, 6)) crops.Add(cell.Clone());
            cells[d] = ReadDay(page, grid, layout, d, row.Value, printHeight, secondRead: true);
            // A cell whose borders aren't all inside the photo may be missing information.
            if (!GridCompleteness.IsComplete(grid, hmask, vmask, band.Value, row.Value))
                cells[d] = cells[d] with { Hints = cells[d].Hints with { CutOff = true } };
            columnNotes[d] = ReadColumnNote(page, grid, band.Value);
        }

        CellReading? net = null;
        if (layout.TotalBand is { } tb)
        {
            // The total is printed hard against the cell's right edge: crop tight, paint out the lines.
            using var raw = grid.Crop(page, tb, row.Value, 2);
            using var clean = CellAnalyzer.RemoveLines(raw);
            using var cell = CellAnalyzer.CropToInk(clean, 10);
            crops.Add(cell.Clone());
            // Several reads; the parser takes the first that is a whole quarter hour and flags disagreement.
            var reads = new[]
            {
                Read(cell, OcrMode.Digits, binarize: false),
                Read(cell, OcrMode.Digits, binarize: true),
                Read(cell, OcrMode.Line, binarize: false),
            };
            var valid = reads.Where(x => WeekParser.ParseQuarterHours(x.Text) is not null).ToList();
            var first = valid.FirstOrDefault() ?? reads[0];
            var second = valid.Skip(1).FirstOrDefault(x => WeekParser.ParseQuarterHours(x.Text) != WeekParser.ParseQuarterHours(first.Text))
                         ?? valid.Skip(1).FirstOrDefault() ?? reads[1];
            net = new CellReading(first.Text, first.Confidence) { AltText = second.Text };
        }
        else imageFlags.Add(new(FlagCode.CutOff, FlagSeverity.NeedsDecision, "Total Net Hours column not found (cut off?)."));

        // Cells holding something other than what setup learned (times vs shift names vs hours).
        if (template is not null) mismatch.AddRange(CellKindDifferences(cells, template));
        if (mismatch.Count > 0)
            imageFlags.Insert(0, new(FlagCode.LayoutMismatch, FlagSeverity.NeedsDecision,
                "This photo doesn't look like the schedule you set up: " + string.Join("; ", mismatch) +
                ". If your schedule's layout changed, run setup again with this photo."));

        var reading = new WeekReading
        {
            WeekBeginText = weekBegin,
            DayHeaders = headers,
            Cells = cells,
            ColumnNotes = columnNotes,
            OutsideNotes = outside,
            NetHoursCell = net,
        };
        var week = new WeekParser(profile, template).Parse(reading, referenceDate);
        week.Flags.InsertRange(0, imageFlags);
        var result = new ScanResult
        {
            Week = week, Reading = reading, FlatPage = page, Grid = grid, RowIndex = row, NameMatchScore = score,
            Layout = layout, PrintHeight = printHeight, NameRows = _nameRows, HMask = hm.Clone(), VMask = vm.Clone(),
        };
        result.RowCrops.AddRange(crops);
        return result;
    }

    /// <summary>One day of one row: the cell, joined with its "End" cell where start and end have separate columns.</summary>
    private CellReading ReadDay(Mat page, Grid grid, ColumnLayout layout, int d, int row, double? printHeight, bool secondRead)
    {
        using var cell = grid.Crop(page, layout.DayBands[d]!.Value, row, 6);
        var reading = ReadDayCell(cell, printHeight, secondRead);
        if (layout.DayEndBands[d] is not { } endBand) return reading;
        // Start and end in separate columns: read both and join them into one range.
        using var endCell = grid.Crop(page, endBand, row, 6);
        var end = ReadDayCell(endCell, printHeight, secondRead);
        string First(string? t) => (t ?? "").Split('\n').Select(x => x.Trim()).FirstOrDefault(x => x.Length > 0) ?? "";
        var (a, b) = (First(reading.Text), First(end.Text));
        var joined = a.Length > 0 && b.Length > 0 && a.Any(char.IsDigit) && b.Any(char.IsDigit) ? $"{a}-{b}" : (a + " " + b).Trim();
        return reading with { Text = joined, AltText = null, Confidence = Math.Min(reading.Confidence, end.Confidence),
                              Hints = reading.Hints with { HasInk = reading.Hints.HasInk || end.Hints.HasInk,
                                                           DashesOnly = (reading.Hints.DashesOnly || !reading.Hints.HasInk) && (end.Hints.DashesOnly || !end.Hints.HasInk) } };
    }

    /// <summary>
    /// Reads the other rows' shift times from a finished scan: one read per printed cell, parsed with the
    /// same rules as the user's row. A cell that holds something other than a clear shift or a no-shift
    /// mark comes back as unreadable rather than guessed. Nothing is flagged or confirmed; these are for
    /// reference only and never go to the calendar.
    /// </summary>
    /// <param name="include">Which printed names to read; all when null.</param>
    /// <param name="careful">Names read to the same standard as the user's own row (two reads per cell, and
    /// anything flagged for a decision comes back unreadable): people who will be sent what is read.</param>
    public IReadOnlyList<Storage.CoworkerRow> ReadCoworkers(ScanResult scan, CancellationToken cancel = default,
        Func<string, bool>? include = null, Func<string, bool>? careful = null)
    {
        var rows = new List<Storage.CoworkerRow>();
        if (scan is not { FlatPage: { } page, Grid: { } grid, Layout: { } layout, RowIndex: { } mine } || scan.Week.Days.Count != 7) return rows;
        var parser = new CellParser(profile, template);
        foreach (var (r, text) in scan.NameRows)
        {
            if (r == mine) continue;
            var name = System.Text.RegularExpressions.Regex.Replace(NameMatcher.PrintedName(text), @"\s+", " ").Trim(' ', ',', '.', '|', '_', '-');
            if (name.Count(char.IsLetter) < 3 || include?.Invoke(name) == false) continue;
            var twice = careful?.Invoke(name) == true;
            var days = new Storage.CoworkerDay[7];
            for (var d = 0; d < 7; d++)
            {
                cancel.ThrowIfCancellationRequested();
                if (layout.DayBands[d] is null) { days[d] = Storage.CoworkerDay.Unreadable; continue; }
                var cell = ReadDay(page, grid, layout, d, r, scan.PrintHeight, secondRead: twice);
                if (!cell.Hints.HasInk) continue;
                if (twice && !GridCompleteness.IsComplete(grid, scan.HMask!, scan.VMask!, layout.DayBands[d]!.Value, r))
                    cell = cell with { Hints = cell.Hints with { CutOff = true } };
                var (day, flags) = parser.Parse(scan.Week.Days[d].Date, d, cell, scan.Reading.ColumnNotes[d], null);
                // Only the times of a coworker's shift are kept, so a role the user's own profile doesn't
                // know is no doubt about the shift: the times were read cleanly.
                var questions = flags.Where(f => f.Severity == FlagSeverity.NeedsDecision && f.Code != FlagCode.UnknownRole).ToList();
                var doubtful = twice && questions.Count > 0;
                var roleOnly = day.Kind == DayKind.Unresolved && questions.Count == 0 && day is { Start: { } rs, End: { } re } && re > rs;
                days[d] = day.Kind switch
                {
                    _ when doubtful => Storage.CoworkerDay.Unreadable,
                    _ when roleOnly => new Storage.CoworkerDay(day.Start!.Value, day.End!.Value),
                    DayKind.Shift when day is { Start: { } s, End: { } e } => new Storage.CoworkerDay(s, e),
                    DayKind.Unresolved => Storage.CoworkerDay.Unreadable,
                    _ => Storage.CoworkerDay.None,
                };
            }
            rows.Add(new Storage.CoworkerRow(name, days));
        }
        return rows;
    }

    /// <summary>Photo → working page (straightened or scaled up) and the fitted grid with its line masks.</summary>
    internal static (Mat Page, bool PageEdges, Grid? Grid, Mat HMask, Mat VMask) Prepare(Mat photo)
    {
        var flat = PageFlattener.Flatten(photo);
        var (grid, hm, vm) = GridDetector.Detect(flat.Page);
        return (flat.Page, flat.FoundPageEdges, grid, hm, vm);
    }

    /// <summary>Header-level differences from the saved layout: date order, first day of the week, total column.</summary>
    private static List<string> LayoutDifferences(ColumnLayout layout, ScheduleTemplate t)
    {
        var diffs = new List<string>();
        var raws = layout.DayHeaderTexts.Select(HeaderParser.ParseDayHeaderRaw).ToList();
        if (t.DayFirst && raws.Any(r => r is { Second: > 12 })) diffs.Add("dates here are written month/day, your setup has day/month");
        if (!t.DayFirst && raws.Any(r => r is { First: > 12 })) diffs.Add("dates here are written day/month, your setup has month/day");
        // Each day column's printed weekday against the one setup expects in that position.
        int same = 0, other = 0;
        for (var i = 0; i < 7; i++)
        {
            var actual = HeaderParser.ParseDayHeader(layout.DayHeaderTexts[i], t.DayFirst)?.DayOfWeek ?? HeaderParser.ParseDayName(layout.DayHeaderTexts[i]);
            if (actual is null) continue;
            if (actual == (DayOfWeek)(((int)t.WeekStartsOn + i) % 7)) same++; else other++;
        }
        if (other > same) diffs.Add($"the days here don't start on {t.WeekStartsOn} as in your setup");
        // The leftmost day column is the first day of the week in the saved layout.
        var placed = Enumerable.Range(0, 7).Where(i => layout.DayBands[i] is not null).OrderBy(i => layout.DayBands[i]).ToList();
        if (placed.Count >= 3 && placed[0] != 0 && layout.NameBand is { } nb && layout.DayBands[placed[0]] <= nb + 2)
            diffs.Add($"the week here starts on {(DayOfWeek)(((int)t.WeekStartsOn + placed[0]) % 7)}, your setup starts on {t.WeekStartsOn}");
        if (t.HasTotalColumn && layout.TotalBand is null && layout.DayBands.All(b => b is not null))
            diffs.Add("there is no total-hours column");
        if (!t.HasTotalColumn && layout.TotalBand is not null) diffs.Add("there is a total-hours column your setup didn't have");
        return diffs;
    }

    private static IEnumerable<string> CellKindDifferences(CellReading[] cells, ScheduleTemplate t)
    {
        var texts = cells.Select(c => (c.Text ?? "").Trim()).Where(x => x.Length > 0).ToList();
        var ranges = texts.Count(x => TimeRangeParser.TryParse(x) is not null || (t.TimesWithoutAmPm && TimeRangeParser.TryParseNoMeridiem(x) is not null));
        var marks = new[] { "off", "t", "na", "requestoff" };
        var words = texts.Count(x => !x.Any(char.IsDigit) && x.Count(char.IsLetter) >= 3 && !marks.Contains(TextFuzz.Squash(x)));
        var numbers = texts.Count(x => !x.Any(char.IsLetter) && WeekParser.ParseQuarterHours(x) is not null && TimeRangeParser.TryParse(x) is null);
        if (t.CellKind == CellKind.TimeRange && ranges == 0 && words >= 2) yield return "your days hold shift names, not times";
        if (t.CellKind == CellKind.TimeRange && ranges == 0 && numbers >= 2) yield return "your days hold numbers of hours, not times";
        if (t.CellKind != CellKind.TimeRange && ranges >= 2) yield return "your days hold times, not " + (t.CellKind == CellKind.Hours ? "hours" : "shift names");
    }

    /// <summary>Finds the header row (the first of the top rows with day names) and identifies the columns.</summary>
    internal ColumnLayout FindHeader(Mat page, Grid grid)
    {
        for (var skip = 0; skip < 4 && grid.RowLines - skip >= 3; skip++)
        {
            var texts = Enumerable.Range(0, grid.Bands).Select(b => ReadCell(page, grid, b, skip, OcrMode.Block).Text).ToArray();
            if (HeaderScore(texts) < 3) continue;
            grid.SkipRows(skip);
            // A second header row (dates under the day names, or "Employee"/"Start"/"End" labels) joins the first.
            if (grid.RowLines >= 4)
            {
                var next = Enumerable.Range(0, grid.Bands).Select(b => ReadCell(page, grid, b, 1, OcrMode.Block).Text).ToArray();
                var dates = next.Count(t => DateLike().IsMatch(t));
                var labels = next.Count(t => TextFuzz.BestWindowSimilarity(t, "Employee") >= 0.8 || TextFuzz.BestWindowSimilarity(t, "Name") >= 0.9);
                if (dates >= 3 || labels > 0)
                {
                    grid.MergeRows(0);
                    texts = texts.Zip(next, (x, y) => (x + "\n" + y).Trim()).ToArray();
                }
            }
            var found = ColumnLayout.Identify(texts, template);
            NameByContent(found, page, grid);
            return found;
        }
        // Nothing looked like a header (magnets?): assume the first row.
        return ColumnLayout.Identify(Enumerable.Range(0, grid.Bands).Select(b => ReadCell(page, grid, b, 0, OcrMode.Block).Text).ToArray(), template);
    }

    /// <summary>
    /// The names header couldn't be read (light text on a coloured band, say): take the column just left
    /// of the first day if its cells hold words rather than times or numbers. Setup shows this assumption.
    /// </summary>
    private void NameByContent(ColumnLayout layout, Mat page, Grid grid)
    {
        if (layout.NameBand is not null) return;
        var firstDay = layout.DayBands.Where(b => b is not null).Select(b => b!.Value).DefaultIfEmpty(-1).Min();
        if (firstDay <= 0) return;
        var b0 = firstDay - 1;
        var samples = Enumerable.Range(1, Math.Min(4, grid.RowLines - 2)).Select(r => ReadCell(page, grid, b0, r, OcrMode.Block).Text).ToList();
        var wordy = samples.Count(t => t.Count(char.IsLetter) >= 3 && TimeRangeParser.TryParse(t) is null);
        if (wordy >= 1 && wordy * 2 >= samples.Count(t => t.Trim().Length > 0))
        {
            layout.NameBand = b0;
            layout.NameFromContent = true;
            layout.Flags.RemoveAll(f => f.Message.StartsWith("Employee Name column missing"));
        }
    }

    private static int HeaderScore(string[] texts) =>
        texts.Count(t => HeaderParser.ParseDayHeader(t) is not null || HeaderParser.ParseDayName(t) is not null)
        + (texts.Any(t => TextFuzz.BestWindowSimilarity(t, "Employee") >= 0.75) ? 2 : 0);

    [System.Text.RegularExpressions.GeneratedRegex(@"\d{1,2}\s*/\s*\d{1,2}")]
    private static partial System.Text.RegularExpressions.Regex DateLike();

    private ScanResult Fail(Mat page, List<Flag> flags, string message, Grid? grid = null)
    {
        // When the photo is blurry, that is the likely reason; say so first.
        if (flags.Any(f => f.Code == FlagCode.Blurry && f.Severity == FlagSeverity.NeedsDecision))
            message = "Couldn't read the schedule, most likely because the photo is blurry. (" + message + ")";
        flags.Add(new(FlagCode.RowNotFound, FlagSeverity.NeedsDecision, message));
        var empty = new WeekReading();
        return new ScanResult
        {
            Week = new WeekResult { WeekStart = default, Days = [], Flags = flags },
            Reading = empty, FlatPage = page, Grid = grid,
        };
    }

    internal (int? Row, double Score, double RunnerUp) FindMyRow(Mat page, Grid grid, int nameBand)
    {
        var scores = new List<(int Row, double Score)>();
        _nameRows = NameCells(page, grid, nameBand).ToList();   // held for this scan only, in case the other rows are read
        foreach (var (r, text) in _nameRows)
            scores.Add((r, NameMatcher.Score(profile.PrintedName, text)));
        var ranked = scores.OrderByDescending(x => x.Score).ToList();
        if (ranked.Count == 0) return (null, 0, 0);
        var runnerUp = ranked.Count > 1 ? ranked[1].Score : 0;
        return ranked[0].Score >= NameThreshold ? (ranked[0].Row, ranked[0].Score, runnerUp) : (null, ranked[0].Score, runnerUp);
    }

    /// <summary>Reads the name column row by row (spacer rows skipped).</summary>
    internal IEnumerable<(int Row, string Text)> NameCells(Mat page, Grid grid, int nameBand)
    {
        for (var r = 1; r < grid.RowLines - 1; r++)
        {
            if (grid.CellHeight(nameBand, r) < 20) continue;
            using var cell = grid.Crop(page, nameBand, r, 6);
            if (!CellAnalyzer.Analyze(cell).HasInk) continue;
            yield return (r, Read(cell, OcrMode.Block).Text);
        }
    }

    private CellReading ReadDayCell(Mat cell, double? printHeight = null, bool secondRead = true)
    {
        var hints = CellAnalyzer.Analyze(cell, printHeight);
        if (!hints.HasInk) return new CellReading("", 1.0) { Hints = hints };
        var r = Read(cell, OcrMode.Block, binarize: false);
        var text = r.Text;
        var conf = r.Confidence;
        if (hints.Handwritten && TextFuzz.Squash(text).Length <= 2)
        {
            // A big single mark: try reading it as one character.
            var c = Read(cell, OcrMode.Char);
            if (c.Text.Length > 0 && c.Confidence >= conf) { text = c.Text; conf = c.Confidence; }
        }
        // Second, independent read of the same cell (binarised instead of greyscale). The parser compares
        // the two; a disagreement on the times is flagged rather than resolved by guessing.
        if (!secondRead) return new CellReading(text, conf) { Hints = hints };
        var alt = Read(cell, OcrMode.Block, binarize: true);
        return new CellReading(text, conf) { Hints = hints, AltText = alt.Text };
    }

    /// <summary>Handwriting down a whole column (holiday). Reads the column strip below the header, rotated.</summary>
    private string? ReadColumnNote(Mat page, Grid grid, int band)
    {
        if (grid.RowLines < 4) return null;
        using var strip = grid.Crop(page, band, 1, 6, rowTo: grid.RowLines - 2);
        if (strip.Height < 100) return null;
        using var prepped = CellAnalyzer.PrepareForOcr(strip, 0.6);
        var candidates = new List<string>();
        foreach (var rot in new[] { RotateFlags.Rotate90Counterclockwise, RotateFlags.Rotate90Clockwise })
        {
            using var rotated = new Mat();
            Cv2.Rotate(prepped, rotated, rot);
            candidates.Add(ocr.Read(rotated, OcrMode.Sparse).Text);
        }
        // Letters stacked vertically.
        candidates.Add(ocr.Read(prepped, OcrMode.Block).Text.Replace("\n", ""));

        var names = profile.Holidays.Select(h => h.Name).Append("Closed").ToArray();
        string? bestText = null; var bestScore = 0.0;
        foreach (var c in candidates)
            foreach (var n in names)
            {
                var s = TextFuzz.BestWindowSimilarity(c, n);
                if (s > bestScore) { bestScore = s; bestText = n; }
            }
        if (bestScore < 0.75)
        {
            // Text unreadable: fall back to shape. Handwriting written down a column crosses the row lines;
            // printed cell text never does.
            return HandwritingCrossesRows(strip, grid, band) ? UnreadableColumnNote : null;
        }
        // A whole-column note must both look like a holiday word and not be ordinary printed shifts.
        // (Other rows are only checked for "is there a time range", nothing is kept.)
        var rows = Enumerable.Range(1, grid.RowLines - 2).Count(r => grid.CellHeight(band, r) >= 20);
        var shiftsPrinted = Enumerable.Range(1, grid.RowLines - 2).Count(r =>
            grid.CellHeight(band, r) >= 20 && TimeRangeParser.TryParse(ReadCell(page, grid, band, r, OcrMode.Block).Text) is not null);
        return shiftsPrinted <= Math.Max(1, rows / 4) ? bestText : null;
    }

    public const string UnreadableColumnNote = "(handwriting down the column)";

    private static bool HandwritingCrossesRows(Mat strip, Grid grid, int band)
    {
        using var ink = CellAnalyzer.InkMask(strip);
        // Remove the printed row lines, then re-join strokes they cut.
        using var lines = new Mat();
        Cv2.MorphologyEx(ink, lines, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Math.Max(10, strip.Width * 2 / 3), 1)));
        Cv2.Dilate(lines, lines, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, 5)));
        Cv2.Subtract(ink, lines, ink);
        Cv2.MorphologyEx(ink, ink, MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, 15)));

        var rowHeights = Enumerable.Range(0, grid.RowLines - 1).Select(r => grid.CellHeight(band, r)).Order().ToArray();
        var rowH = rowHeights[rowHeights.Length / 2];
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cents);
        var crossing = 0;
        for (var i = 1; i < n; i++)
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Height) > rowH * 1.1 &&
                stats.At<int>(i, (int)ConnectedComponentsTypes.Left) > 2 &&                       // not a leftover column line
                stats.At<int>(i, (int)ConnectedComponentsTypes.Left) + stats.At<int>(i, (int)ConnectedComponentsTypes.Width) < strip.Width - 2 &&
                stats.At<int>(i, (int)ConnectedComponentsTypes.Width) >= 12)                      // a thin straight printed line isn't handwriting
                crossing++;
        return crossing >= 2;
    }

    internal (string? WeekBegin, string?[] Outside) ReadAboveGrid(Mat page, Grid grid, ColumnLayout layout)
    {
        var outside = new string?[7];
        var top = (int)Math.Max(0, grid.Top - 6);
        if (top < 20) return (null, outside);
        using var region = new Mat(page, new Rect(0, 0, page.Width, top));
        using var prepped = CellAnalyzer.PrepareForOcr(region);
        var r = ocr.Read(prepped, OcrMode.Sparse);
        var lines = r.Words.GroupBy(w => w.LineId).ToList();
        string? weekBegin = null;
        foreach (var line in lines)
        {
            var text = string.Join(' ', line.Select(w => w.Text));
            if (TextFuzz.BestWindowSimilarity(text, "Week Begin") >= 0.75 || HeaderParser.ParseWeekBegin(text) is not null)
            { weekBegin ??= text; continue; }
            if (TextFuzz.BestWindowSimilarity(text, "Employee Schedule") >= 0.75) continue;
            foreach (var w in line.Where(w => w.Confidence >= 0.5 && TextFuzz.Squash(w.Text).Length >= 2))
            {
                var cx = w.Box.X + w.Box.Width / 2 - 20;   // undo OCR border
                for (var d = 0; d < 7; d++)
                    if (layout.DayBands[d] is { } b && cx >= grid.Corner(b, 0).X && cx < grid.Corner(b + 1, 0).X)
                        outside[d] = outside[d] is null ? w.Text : outside[d] + " " + w.Text;
            }
        }
        // Fall back to the whole text if line grouping missed the week line.
        weekBegin ??= r.Text.Split('\n').FirstOrDefault(l => l.Contains("egin", StringComparison.OrdinalIgnoreCase));
        weekBegin ??= r.Text.Split('\n').FirstOrDefault(l => HeaderParser.ParseWeekBegin(l) is not null
                                                        || HeaderParser.ParseWeekBeginNumeric(l, true, DateOnly.FromDateTime(DateTime.Today)) is not null
                                                        || HeaderParser.ParseWeekBeginNumeric(l, false, DateOnly.FromDateTime(DateTime.Today)) is not null);
        return (weekBegin, outside);
    }

    internal OcrResult ReadCell(Mat page, Grid grid, int band, int row, OcrMode mode)
    {
        using var cell = grid.Crop(page, band, row, 6);
        return Read(cell, mode);
    }

    internal OcrResult Read(Mat cellBgr, OcrMode mode, bool binarize = true)
    {
        // Aim for printed text around 30–40 px tall.
        var scale = cellBgr.Height < 80 ? 3.0 : cellBgr.Height < 160 ? 2.2 : 1.2;
        using var prepped = CellAnalyzer.PrepareForOcr(cellBgr, scale, binarize);
        return ocr.Read(prepped, mode);
    }
}

/// <summary>Which column band holds the names, each weekday and the totals.</summary>
public sealed partial class ColumnLayout
{
    public DayOfWeek WeekStartsOn { get; private init; } = DayOfWeek.Sunday;
    /// <summary>For days split into Start / End columns: the End column of each day.</summary>
    public int?[] DayEndBands { get; private init; } = new int?[7];
    /// <summary>Unexplained columns between the day columns (days split by meal period, etc.).</summary>
    public int SplitColumns { get; private init; }
    /// <summary>True when the name column was found by its contents, not its header.</summary>
    public bool NameFromContent { get; internal set; }
    /// <summary>How many header cells are clock times (hour-by-hour layouts).</summary>
    public int ClockColumns { get; private init; }
    public int? NameBand { get; internal set; }
    public int?[] DayBands { get; private init; } = new int?[7];
    public string?[] DayHeaderTexts { get; private init; } = new string?[7];
    public int? TotalBand { get; private init; }
    public List<Flag> Flags { get; } = new();

    public static ColumnLayout Identify(string[] headers, ScheduleTemplate? template = null)
    {
        var n = headers.Length;
        // Which weekday each column header names ("Wed, 14/10", "MON", "Monday (input date)").
        var dows = headers.Select(h => HeaderParser.ParseDayHeader(h, template?.DayFirst ?? true)?.DayOfWeek ?? HeaderParser.ParseDayName(h)).ToArray();
        var clock = headers.Count(h => ClockHeader().IsMatch(h ?? ""));
        var dayCols = Enumerable.Range(0, n).Where(b => dows[b] is not null).ToList();

        int? name = null, total = null;
        var nameScore = headers.Select(h => new[] { "Employee", "Name", "Staff" }.Max(k => TextFuzz.BestWindowSimilarity(h, k))).ToArray();
        var bestName = Enumerable.Range(0, n).Where(b => dows[b] is null && (dayCols.Count == 0 || b < dayCols[0]))
                                 .OrderByDescending(b => nameScore[b]).Cast<int?>().FirstOrDefault();
        if (bestName is { } bn && nameScore[bn] >= 0.75) name = bn;
        // Days split into "Shift Start / Shift End / Hours" sub-columns: the End column follows its day.
        var endOf = new int?[n];
        var perDayHours = new HashSet<int>();
        foreach (var b in dayCols)
        {
            if (b + 1 < n && dows[b + 1] is null && TextFuzz.BestWindowSimilarity(headers[b + 1], "End") >= 0.99) endOf[b] = b + 1;
            var h = endOf[b] is { } e ? e + 1 : b + 1;
            if (h < n && dows[h] is null && TextFuzz.BestWindowSimilarity(headers[h], "Hours") >= 0.65) perDayHours.Add(h);
        }
        // A single "Hours" after the last day is the weekly total, not a per-day column.
        if (perDayHours.Count == 1 && endOf.All(e => e is null)) perDayHours.Clear();
        var totalScore = headers.Select(h => new[] { "Total", "Net Hours", "Hours" }.Max(k => TextFuzz.BestWindowSimilarity(h, k))).ToArray();
        var bestTotal = Enumerable.Range(0, n).Where(b => dows[b] is null && b != name && !perDayHours.Contains(b) && !endOf.Contains(b)
                                                         && (dayCols.Count == 0 || b > dayCols[^1]))
                                  .OrderByDescending(b => totalScore[b]).ThenBy(b => b).Cast<int?>().FirstOrDefault();
        if (bestTotal is { } bt && totalScore[bt] >= 0.65) total = bt;

        // A hidden header: the template knows the column order. Anchor it on whichever end was read.
        if (template is { Columns.Count: > 0 } t)
        {
            var tName = t.Columns.FindIndex(c => c.Role == ColumnRole.Name);
            var tTotal = t.Columns.FindIndex(c => c.Role == ColumnRole.Total);
            if (name is null && total is not null && tName >= 0 && tTotal >= 0) name = total - (tTotal - tName);
            if (total is null && name is not null && tName >= 0 && tTotal >= 0 && name + (tTotal - tName) < n) total = name + (tTotal - tName);
            if (name is < 0) name = null;
        }

        // Fill a column whose header is hidden (magnet) from its neighbours: one band between Fri and the
        // total is Saturday. Only inside the table (between the name and total columns or known days).
        var lo = name ?? (dayCols.Count > 0 ? dayCols[0] : -1);
        var hi = total ?? (dayCols.Count > 0 ? dayCols[^1] : n);
        bool changed;
        do
        {
            changed = false;
            for (var b = lo + 1; b < hi; b++)
            {
                if (dows[b] is not null || b == name || b == total || endOf.Contains(b) || perDayHours.Contains(b)) continue;
                var guess = b > 0 && dows[b - 1] is { } l ? (DayOfWeek)(((int)l + 1) % 7)
                          : b + 1 < n && dows[b + 1] is { } r ? (DayOfWeek)(((int)r + 6) % 7) : (DayOfWeek?)null;
                if (guess is { } gd && !dows.Contains(gd)) { dows[b] = gd; changed = true; }
            }
        } while (changed);
        // With a template and still nothing readable, use its order between the name and total columns.
        if (template is { } tt && !dows.Any(d => d is not null) && name is not null && total is not null && total - name - 1 == tt.DayColumnCount)
            for (var b = name.Value + 1; b < total; b++) dows[b] = (DayOfWeek)(((int)tt.WeekStartsOn + b - name.Value - 1) % 7);

        var firstDay = Enumerable.Range(0, n).FirstOrDefault(b => dows[b] is not null, -1);
        var weekStart = template?.WeekStartsOn ?? (firstDay >= 0 ? dows[firstDay]!.Value : DayOfWeek.Sunday);
        var days = new int?[7];
        var ends = new int?[7];
        var texts = new string?[7];
        for (var b = 0; b < n; b++)
            if (dows[b] is { } d)
            {
                var idx = ((int)d - (int)weekStart + 7) % 7;
                if (days[idx] is null) { days[idx] = b; ends[idx] = endOf[b]; texts[idx] = headers[b]; }
            }
        // Columns between the days that are none of day / end / per-day hours: days split another way
        // (Breakfast / Lunch / Dinner), which isn't supported.
        var dayList = days.Where(x => x is not null).Select(x => x!.Value).Order().ToList();
        var split = dayList.Count < 2 ? 0 : Enumerable.Range(dayList[0], dayList[^1] - dayList[0] + 1)
            .Count(b => dows[b] is null && !endOf.Contains(b) && !perDayHours.Contains(b));
        var layout = new ColumnLayout
        {
            NameBand = name, TotalBand = total, DayBands = days, DayEndBands = ends, DayHeaderTexts = texts,
            WeekStartsOn = weekStart, ClockColumns = clock, SplitColumns = split,
        };
        var found = days.Count(d => d is not null);
        if (found is > 0 and < 7)
        {
            var missing = Enumerable.Range(0, 7).Where(i => days[i] is null).Select(i => ((DayOfWeek)(((int)weekStart + i) % 7)).ToString()[..3]);
            layout.Flags.Add(new(FlagCode.CutOff, FlagSeverity.NeedsDecision, $"Day columns missing from the photo: {string.Join(", ", missing)}."));
        }
        if (name is null)
            layout.Flags.Add(new(FlagCode.CutOff, FlagSeverity.NeedsDecision, "Employee Name column missing from the photo."));
        return layout;
    }

    /// <summary>Header cells that are clock times ("7:00 AM"): a sign of an hour-by-hour grid.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^\s*\d{1,2}(:\d{2})?\s*[AaPp]\.?[Mm]\.?\s*$")]
    private static partial System.Text.RegularExpressions.Regex ClockHeader();
}
