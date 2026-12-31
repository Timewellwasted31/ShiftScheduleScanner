using OpenCvSharp;

namespace ShiftScanner.Core.Setup;

/// <summary>A block of cells to light up (inclusive, in grid indexes; row 0 is the header row).</summary>
public sealed record FocusRange(int BandFrom, int BandTo, int RowFrom, int RowTo, bool Warn = false);

/// <summary>
/// A picture of part of the schedule with one thing lit and the rest dimmed, plus what is needed to
/// place controls over it: <see cref="Crop"/> is the part of the page shown, <see cref="Scale"/> is
/// picture pixels per page pixel.
/// </summary>
public sealed record FocusView(Mat Image, Rect Crop, double Scale)
{
    /// <summary>Page position → position in <see cref="Image"/>.</summary>
    public Point2f ToImage(Point2f page) => new((float)((page.X - Crop.X) * Scale), (float)((page.Y - Crop.Y) * Scale));
    /// <summary>Position in <see cref="Image"/> → page position.</summary>
    public Point2f ToPage(double x, double y) => new((float)(x / Scale + Crop.X), (float)(y / Scale + Crop.Y));
}

public sealed partial class SetupProposal
{
    private static readonly Scalar Lit = new(61, 163, 232);     // amber (BGR)
    private static readonly Scalar WarnInk = new(60, 60, 220);  // red (BGR)

    /// <summary>
    /// The schedule photo with the given cells (and optionally a free rectangle) at full brightness and
    /// outlined, everything else dimmed, cut to <paramref name="crop"/>. This is what the user is asked
    /// to confirm, shown on the photo itself.
    /// </summary>
    public FocusView RenderFocus(IReadOnlyList<FocusRange> ranges, Rect? crop = null, Rect? litRect = null, int maxSide = 1400)
    {
        var whole = new Rect(0, 0, Page.Width, Page.Height);
        var cut = (crop ?? whole) & whole;
        if (cut.Width < 8 || cut.Height < 8) cut = whole;

        using var canvas = new Mat();
        Page.ConvertTo(canvas, -1, 0.38, 0);                    // dimmed copy
        using var mask = new Mat(Page.Size(), MatType.CV_8UC1, Scalar.Black);
        using var warn = new Mat(Page.Size(), MatType.CV_8UC1, Scalar.Black);
        foreach (var r in ranges)
            for (var b = r.BandFrom; b <= r.BandTo; b++)
                for (var row = r.RowFrom; row <= r.RowTo; row++)
                    Cv2.FillConvexPoly(r.Warn ? warn : mask, Quad(b, row), Scalar.White);
        if (litRect is { } lr && (lr & whole) is { Width: > 0, Height: > 0 } inside) Cv2.Rectangle(mask, inside, Scalar.White, -1);
        Page.CopyTo(canvas, mask);
        if (Cv2.CountNonZero(warn) > 0)
        {
            using var red = new Mat(Page.Size(), Page.Type(), WarnInk);
            using var mixed = new Mat();
            Cv2.AddWeighted(Page, 0.55, red, 0.45, 0, mixed);
            mixed.CopyTo(canvas, warn);
        }

        var thick = Math.Max(3, Math.Max(cut.Width, cut.Height) / 260);
        foreach (var r in ranges)
            Cv2.Polylines(canvas, [Outline(r)], true, r.Warn ? WarnInk : Lit, thick, LineTypes.AntiAlias);
        if (litRect is { } box) Cv2.Rectangle(canvas, box & whole, Lit, thick, LineTypes.AntiAlias);

        using var part = new Mat(canvas, cut);
        var scale = Math.Min(1.0, (double)maxSide / Math.Max(cut.Width, cut.Height));
        var image = new Mat();
        if (scale < 1) Cv2.Resize(part, image, new Size(), scale, scale, InterpolationFlags.Area);
        else part.CopyTo(image);
        return new FocusView(image, cut, scale);
    }

    private Point[] Quad(int band, int row) =>
        new[] { Grid.Corner(band, row), Grid.Corner(band + 1, row), Grid.Corner(band + 1, row + 1), Grid.Corner(band, row + 1) }
            .Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();

    /// <summary>The outer edge of a block of cells, following the (gently curved) table lines.</summary>
    private Point[] Outline(FocusRange r)
    {
        var pts = new List<Point2f>();
        for (var b = r.BandFrom; b <= r.BandTo + 1; b++) pts.Add(Grid.Corner(b, r.RowFrom));
        for (var row = r.RowFrom + 1; row <= r.RowTo + 1; row++) pts.Add(Grid.Corner(r.BandTo + 1, row));
        for (var b = r.BandTo; b >= r.BandFrom; b--) pts.Add(Grid.Corner(b, r.RowTo + 1));
        for (var row = r.RowTo; row > r.RowFrom; row--) pts.Add(Grid.Corner(r.BandFrom, row));
        return pts.Select(p => new Point((int)Math.Round(p.X), (int)Math.Round(p.Y))).ToArray();
    }

    /// <summary>The page rectangle around a block of cells, widened by a share of its own size.</summary>
    public Rect BoundsOf(int bandFrom, int bandTo, int rowFrom, int rowTo, double marginShare = 0.08)
    {
        var corners = new[]
        {
            Grid.Corner(bandFrom, rowFrom), Grid.Corner(bandTo + 1, rowFrom),
            Grid.Corner(bandTo + 1, rowTo + 1), Grid.Corner(bandFrom, rowTo + 1),
        };
        double x0 = corners.Min(c => c.X), x1 = corners.Max(c => c.X), y0 = corners.Min(c => c.Y), y1 = corners.Max(c => c.Y);
        var m = Math.Max(12, Math.Min(x1 - x0, y1 - y0) * marginShare);
        var rect = new Rect((int)(x0 - m), (int)(y0 - m), (int)(x1 - x0 + 2 * m), (int)(y1 - y0 + 2 * m));
        return rect & new Rect(0, 0, Page.Width, Page.Height);
    }

    /// <summary>Middle of a cell on the page.</summary>
    public Point2f CellCentre(int band, int row)
    {
        var a = Grid.Corner(band, row); var c = Grid.Corner(band + 1, row + 1);
        var b = Grid.Corner(band + 1, row); var d = Grid.Corner(band, row + 1);
        return new((a.X + b.X + c.X + d.X) / 4, (a.Y + b.Y + c.Y + d.Y) / 4);
    }

    /// <summary>The cell under a page position, or null outside the table.</summary>
    public (int Band, int Row)? CellAt(Point2f page)
    {
        for (var b = 0; b < Bands; b++)
            for (var r = 0; r < Rows; r++)
                if (Cv2.PointPolygonTest(Quad(b, r).Select(p => new Point2f(p.X, p.Y)), page, false) >= 0)
                    return (b, r);
        return null;
    }

    /// <summary>The column line (0..Bands) nearest to a page x, measured at the table's mid height.</summary>
    public int NearestColumnLine(double pageX)
    {
        var mid = Rows / 2;
        return Enumerable.Range(0, Bands + 1).MinBy(v => Math.Abs((Grid.Corner(v, mid).X + Grid.Corner(v, mid + 1).X) / 2 - pageX));
    }

    /// <summary>The row line (0..Rows) nearest to a page y, measured at the table's mid width.</summary>
    public int NearestRowLine(double pageY)
    {
        var mid = Bands / 2;
        return Enumerable.Range(0, Rows + 1).MinBy(h => Math.Abs((Grid.Corner(mid, h).Y + Grid.Corner(mid + 1, h).Y) / 2 - pageY));
    }

    /// <summary>Cells of real table columns that the photo cuts off (shown in red). Edge strips with no header are not table cells.</summary>
    public IEnumerable<FocusRange> CutOffCells()
    {
        for (var b = 0; b < Bands; b++)
            for (var r = 0; r < Rows; r++)
                if (CutOff[b, r] && RoleOf(b) != ColumnRole.Ignore) yield return new FocusRange(b, b, r, r, Warn: true);
    }

    /// <summary>
    /// Where the printed lines above the table are (the week's date), so that step can zoom in on them.
    /// Null when nothing text-like is found there.
    /// </summary>
    public Rect? TextAboveTable()
    {
        var left = Grid.Corner(FirstBand, FirstRow); var right = Grid.Corner(LastBand + 1, FirstRow);
        var top = (int)Math.Min(left.Y, right.Y) - 6;
        var region = new Rect((int)left.X, 0, (int)(right.X - left.X), top) & new Rect(0, 0, Page.Width, Page.Height);
        if (region.Width < 50 || region.Height < 20) return null;
        using var roi = new Mat(Page, region);
        using var ink = Imaging.CellAnalyzer.InkMask(roi);
        // Join letters into words and lines; magnets and shadows become blobs far taller than a line of print.
        Cv2.Dilate(ink, ink, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(31, 3)));
        using var labels = new Mat(); using var stats = new Mat(); using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cents);
        var printHeight = Math.Max(14, Grid.CellHeight(FirstBand, FirstRow) * 0.35);
        var lines = new List<Rect>();
        for (var i = 1; i < n; i++)
        {
            var w = stats.At<int>(i, (int)ConnectedComponentsTypes.Width); var h = stats.At<int>(i, (int)ConnectedComponentsTypes.Height);
            if (h < 8 || h > printHeight * 2.2 || w < h * 4 || w > region.Width * 0.6) continue;
            lines.Add(new Rect(region.X + stats.At<int>(i, (int)ConnectedComponentsTypes.Left), region.Y + stats.At<int>(i, (int)ConnectedComponentsTypes.Top), w, h));
        }
        if (lines.Count == 0) return null;
        // The title block: the widest line, plus the lines stacked directly above or below it.
        // Writing elsewhere along the top (a note in a corner) is left out.
        var anchor = lines.MaxBy(l => l.Width);
        var block = anchor;
        foreach (var l in lines.OrderBy(l => Math.Abs(l.Y - anchor.Y)))
        {
            var overlap = Math.Min(l.Right, block.Right) - Math.Max(l.Left, block.Left);
            var gap = Math.Max(l.Top - block.Bottom, block.Top - l.Bottom);
            if (overlap > Math.Min(l.Width, block.Width) / 2 && gap < anchor.Height * 2.5) block |= l;
        }
        return block;
    }

    /// <summary>Things the photo cut off, in plain words; empty when the whole table is in view.</summary>
    public IReadOnlyList<string> CutOffNotes() =>
        Removed.Where(r => r.Why.Contains("runs off") || r.Why.StartsWith("looks like a row cut off"))
               .Select(r => $"{r.What} {r.Why.Replace("; ignored", "")}, so I skipped it.").ToList();
}
