using OpenCvSharp;
using ShiftScanner.Core.Model;

namespace ShiftScanner.Samples;

/// <summary>
/// Draws a printed schedule in the real layout (with marks, highlights, holiday columns and a magnet),
/// then fakes a bulletin-board photo of it: angle, slight curl, uneven light, blur, JPEG.
/// Coworker names are generic placeholders.
/// </summary>
public static class SyntheticSchedule
{
    private const int PageW = 3300, PageH = 2550;
    private const int X0 = 60, NameW = 860, DayW = 280, TotalW = 300, TableTop = 280, HeaderH = 100, RowH = 130;
    private static readonly HersheyFonts Print = HersheyFonts.HersheyDuplex;
    private static readonly HersheyFonts Hand = HersheyFonts.HersheyScriptSimplex;
    private static readonly Scalar Ink = new(20, 20, 20);
    private static readonly Scalar Pen = new(140, 60, 20);       // blue ballpoint (BGR)
    private static readonly Scalar Marker = new(40, 40, 170);    // red marker

    public const string MyCodes = "[PERM,FT,SL,KEYS]";

    public sealed record Options
    {
        public string PrintedName { get; init; } = SampleProfile.PrintedName;
        public bool Magnet { get; init; } = true;
        public bool PhotoEffects { get; init; } = true;
        /// <summary>Day whose printed shift gets a handwritten line through it.</summary>
        public int? StrikeDay { get; init; }
        /// <summary>Day (empty cell) that gets a handwritten time.</summary>
        public (int Day, string Text)? HandwrittenTime { get; init; }
        /// <summary>Handwriting above the grid over a day column.</summary>
        public (int Day, string Text)? OutsideNote { get; init; }
    }

    public static Mat DrawPage(ExpectedWeek week, Options? options = null)
    {
        options ??= new Options();
        var idx = Array.IndexOf(ExpectedWeeks.All, week);
        var rng = new Random(1000 + idx);
        var page = new Mat(PageH, PageW, MatType.CV_8UC3, Scalar.White);

        Text(page, "Employee Schedule", new Point(X0, 120), Print, 2.2, Ink, 3);
        Text(page, ExpectedWeeks.WeekBeginText(week.Start), new Point(X0, 200), Print, 1.3, Ink, 2);

        // Rows: coworkers with my row at a week-dependent position, and one blank spacer row.
        const int rowCount = 14;
        var myRow = 1 + (idx * 5) % (rowCount - 2);
        var spacer = myRow == 6 ? 9 : 6;
        var xs = new List<int> { X0, X0 + NameW };
        for (var d = 1; d <= 7; d++) xs.Add(X0 + NameW + d * DayW);
        xs.Add(xs[^1] + TotalW);
        var ys = new List<int> { TableTop, TableTop + HeaderH };
        for (var r = 1; r <= rowCount; r++) ys.Add(TableTop + HeaderH + r * RowH);

        // Header row.
        CellText(page, new Rect(xs[0], ys[0], NameW, HeaderH), ["Employee Name"], 0.9);
        for (var d = 0; d < 7; d++)
            CellText(page, new Rect(xs[d + 1], ys[0], DayW, HeaderH), [ExpectedWeeks.DayHeaderText(week.Start.AddDays(d))], 0.9);
        CellText(page, new Rect(xs[8], ys[0], TotalW, HeaderH), ["Total Net", "Hours"], 0.8);

        for (var r = 0; r < rowCount; r++)
        {
            if (r == spacer) continue;
            var y = ys[r + 1];
            if (r == myRow)
            {
                DrawMyRow(page, week, xs, y, options.PrintedName);
                if (options.StrikeDay is { } sd)
                    Cv2.Line(page, new Point(xs[sd + 1] + 15, y + RowH - 30), new Point(xs[sd + 2] - 15, y + 30), Pen, 5, LineTypes.AntiAlias);
                if (options.HandwrittenTime is { } ht)
                    Text(page, ht.Text, new Point(xs[ht.Day + 1] + 20, y + 85), Hand, 1.6, Pen, 3);
                continue;
            }
            var name = $"Employee, Sample {(char)('A' + r)}";
            CellText(page, new Rect(xs[0], y, NameW, RowH), [name, "[PERM,CSR]"], 0.8);
            decimal hours = 0;
            for (var d = 0; d < 7; d++)
            {
                if (week.ColumnNotes.ContainsKey(d) || rng.NextDouble() < 0.35) continue;
                var (text, h) = rng.Next(3) switch
                {
                    0 => ("9:00am-6:00pm", 8m),
                    1 => ("1:00pm-9:30pm", 8m),
                    _ => ("10:00am-5:00pm", 6.5m),
                };
                hours += h;
                CellText(page, new Rect(xs[d + 1], y, DayW, RowH), [text, "060 - Customer Service", "Representative"], 0.8);
            }
            CellText(page, new Rect(xs[8], y, TotalW, RowH), [hours.ToString("0.00")], 0.9);
        }

        // Grid lines.
        foreach (var x in xs) Cv2.Line(page, new Point(x, ys[0]), new Point(x, ys[^1]), Ink, 3);
        foreach (var y in ys) Cv2.Line(page, new Point(xs[0], y), new Point(xs[^1], y), Ink, 3);

        // Holiday names written down the whole column.
        foreach (var (d, note) in week.ColumnNotes)
            VerticalHandwriting(page, new Rect(xs[d + 1], ys[1], DayW, ys[^1] - ys[1]), note);

        if (options.OutsideNote is { } on)
            Text(page, on.Text, new Point(xs[on.Day + 1] + 10, TableTop - 25), Hand, 1.5, Pen, 3);

        if (options.Magnet && idx % 3 == 0)
        {
            var d = 3 + idx % 4;  // a mid/late day header
            var c = new Point(xs[d + 1] + DayW / 2 + 10, ys[0] + HeaderH / 2 - 5);
            Cv2.Circle(page, c, 75, new Scalar(60, 60, 60), -1, LineTypes.AntiAlias);
            Cv2.Circle(page, c - new Point(20, 20), 25, new Scalar(130, 130, 130), -1, LineTypes.AntiAlias);
        }
        return page;
    }

    private static void DrawMyRow(Mat page, ExpectedWeek week, List<int> xs, int y, string name)
    {
        CellText(page, new Rect(xs[0], y, NameW, RowH), [name, MyCodes], 0.8);
        for (var d = 0; d < 7; d++)
        {
            var rect = new Rect(xs[d + 1], y, DayW, RowH);
            var day = week.Days[d];
            if (week.GreenHighlight.Contains(d))
                page[Inset(rect, 4)].SetTo(new Scalar(140, 235, 150));
            switch (day.Kind)
            {
                case DayKind.Shift:
                    CellText(page, rect, ExpectedWeeks.PrintedCellText(week, d).Split('\n'), 0.8);
                    break;
                case DayKind.Off:
                    switch (ExpectedWeeks.OffStyleFor(week, d))
                    {
                        case OffStyle.T:
                            var cx = rect.X + rect.Width / 2;
                            Cv2.Line(page, new Point(cx - 45, rect.Y + 22), new Point(cx + 50, rect.Y + 18), Pen, 7, LineTypes.AntiAlias);
                            Cv2.Line(page, new Point(cx + 2, rect.Y + 20), new Point(cx - 4, rect.Bottom - 15), Pen, 7, LineTypes.AntiAlias);
                            break;
                        case OffStyle.NA:
                            Text(page, "N/A", new Point(rect.X + 50, rect.Y + 95), Hand, 2.4, Pen, 4);
                            break;
                        case OffStyle.RequestOff:
                            CellText(page, rect, ["Request Off"], 0.9);
                            break;
                        default:
                            page[Inset(rect, 4)].SetTo(new Scalar(120, 190, 255));
                            CellText(page, rect, ["V", "12:00am-11:59pm"], 0.8);
                            break;
                    }
                    break;
            }
        }
        CellText(page, new Rect(xs[8], y, TotalW, RowH), [week.NetHours.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)], 0.9);
    }

    /// <summary>Simulates a phone photo of the page pinned to a cork board.</summary>
    public static Mat ToPhoto(Mat page, int seed)
    {
        var rng = new Random(seed);
        // Gentle curl: the middle of the page bows down a little.
        using var mapX = new Mat(page.Size(), MatType.CV_32FC1);
        using var mapY = new Mat(page.Size(), MatType.CV_32FC1);
        var amp = 6 + rng.Next(6);
        for (var y = 0; y < page.Height; y++)
            for (var x = 0; x < page.Width; x++)
            {
                mapX.Set(y, x, (float)x);
                mapY.Set(y, x, (float)(y - amp * Math.Sin(Math.PI * x / page.Width)));
            }
        using var curled = new Mat();
        Cv2.Remap(page, curled, mapX, mapY, InterpolationFlags.Linear, BorderTypes.Constant, Scalar.White);

        const int W = 4000, H = 3000;
        var board = new Mat(H, W, MatType.CV_8UC3, new Scalar(70, 120, 165));
        using (var noise = new Mat(H, W, MatType.CV_8UC3))
        {
            Cv2.Randn(noise, new Scalar(0, 0, 0), new Scalar(18, 18, 18));
            Cv2.Add(board, noise, board);
        }
        float J() => (float)(rng.NextDouble() * 160 - 80);
        var src = new[] { new Point2f(0, 0), new Point2f(page.Width, 0), new Point2f(page.Width, page.Height), new Point2f(0, page.Height) };
        var dst = new[]
        {
            new Point2f(300 + J(), 280 + J()), new Point2f(3700 + J(), 340 + J()),
            new Point2f(3620 + J(), 2700 + J()), new Point2f(380 + J(), 2640 + J()),
        };
        using var m = Cv2.GetPerspectiveTransform(src, dst);
        using var warped = new Mat();
        using var mask = new Mat(page.Size(), MatType.CV_8UC1, Scalar.White);
        using var warpedMask = new Mat();
        Cv2.WarpPerspective(curled, warped, m, board.Size(), InterpolationFlags.Linear);
        Cv2.WarpPerspective(mask, warpedMask, m, board.Size(), InterpolationFlags.Nearest);
        warped.CopyTo(board, warpedMask);

        // Uneven light: darker towards one corner.
        using var light = new Mat(H, W, MatType.CV_32FC3);
        for (var y = 0; y < H; y++)
        {
            var row = light.Row(y);
            var v = (float)(0.80 + 0.2 * (1.0 - (double)y / H));
            row.SetTo(new Scalar(v, v, v));
        }
        using var f = new Mat();
        board.ConvertTo(f, MatType.CV_32FC3);
        Cv2.Multiply(f, light, f);
        f.ConvertTo(board, MatType.CV_8UC3);
        Cv2.GaussianBlur(board, board, new Size(3, 3), 0.8);
        return board;
    }

    public static void WriteJpeg(Mat img, string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Cv2.ImWrite(path, img, new ImageEncodingParam(ImwriteFlags.JpegQuality, 85));
    }

    /// <summary>Writes synthetic photos for all expected weeks; returns the paths.</summary>
    public static List<string> GenerateAll(string folder, Options? options = null)
    {
        var paths = new List<string>();
        foreach (var w in ExpectedWeeks.All)
        {
            using var page = DrawPage(w, options);
            using var photo = (options?.PhotoEffects ?? true) ? ToPhoto(page, 7000 + Array.IndexOf(ExpectedWeeks.All, w)) : page.Clone();
            var path = Path.Combine(folder, $"{w.Id}.jpg");
            WriteJpeg(photo, path);
            paths.Add(path);
        }
        return paths;
    }

    /// <summary>Edge-case photos for the "flag, never guess" rules. Returns (file, week id, case).</summary>
    public static List<(string Path, string WeekId, string Case)> GenerateEdgeCases(string folder)
    {
        var list = new List<(string, string, string)>();
        void Make(string weekId, string name, Options o, Func<Mat, Mat>? post = null)
        {
            var w = ExpectedWeeks.ById(weekId);
            using var page = DrawPage(w, o);
            using var photo = ToPhoto(page, 9000 + list.Count);
            using var final = post is null ? photo.Clone() : post(photo);
            var path = Path.Combine(folder, $"{name}.jpg");
            WriteJpeg(final, path);
            list.Add((path, weekId, name));
        }
        Make("week30", "strike_tue", new Options { StrikeDay = 2 });
        Make("week29", "handwritten_mon", new Options { HandwrittenTime = (1, "10-4") });
        Make("week39", "note_above_fri", new Options { OutsideNote = (5, "Open 12-5") });
        // Photo taken too far right: the Saturday and totals columns are off the edge.
        Make("week30", "cutoff_right", new Options(), p => new Mat(p, new Rect(0, 0, (int)(p.Width * 0.80), p.Height)).Clone());
        return list;
    }

    // ---- drawing helpers ----

    private static Rect Inset(Rect r, int n) => new(r.X + n, r.Y + n, r.Width - 2 * n, r.Height - 2 * n);

    private static void Text(Mat img, string text, Point org, HersheyFonts font, double scale, Scalar color, int thickness) =>
        Cv2.PutText(img, text, org, font, scale, color, thickness, LineTypes.AntiAlias);

    /// <summary>Left-aligned lines, shrunk to fit the cell width.</summary>
    private static void CellText(Mat img, Rect cell, string[] lines, double scale)
    {
        var fit = lines.Select(l =>
        {
            var s = scale;
            while (s > 0.4 && Cv2.GetTextSize(l, Print, s, 2, out _).Width > cell.Width - 24) s -= 0.05;
            return s;
        }).Min();
        var lineH = (int)(Cv2.GetTextSize("Ag", Print, fit, 2, out _).Height * 1.7);
        var y = cell.Y + 14 + lineH;
        foreach (var l in lines)
        {
            Text(img, l, new Point(cell.X + 12, y), Print, fit, Ink, fit >= 0.7 ? 2 : 1);
            y += lineH;
        }
    }

    private static void VerticalHandwriting(Mat page, Rect column, string text)
    {
        // Draw horizontally on a scratch canvas, then rotate it to run down the column.
        var size = Cv2.GetTextSize(text, Hand, 3.2, 6, out _);
        using var canvas = new Mat(size.Height + 80, size.Width + 40, MatType.CV_8UC3, Scalar.White);
        Text(canvas, text, new Point(20, size.Height + 30), Hand, 3.2, Marker, 6);
        using var rot = new Mat();
        Cv2.Rotate(canvas, rot, RotateFlags.Rotate90Clockwise);
        var scale = Math.Min((double)(column.Width - 20) / rot.Width, (double)(column.Height - 40) / rot.Height);
        using var fitted = new Mat();
        Cv2.Resize(rot, fitted, new Size(), scale, scale, InterpolationFlags.Area);
        var x = column.X + (column.Width - fitted.Width) / 2;
        var y = column.Y + 20;
        using var gray = new Mat();
        Cv2.CvtColor(fitted, gray, ColorConversionCodes.BGR2GRAY);
        using var inkMask = new Mat();
        Cv2.Threshold(gray, inkMask, 200, 255, ThresholdTypes.BinaryInv);
        using var target = new Mat(page, new Rect(x, y, fitted.Width, fitted.Height));
        fitted.CopyTo(target, inkMask);
    }
}
