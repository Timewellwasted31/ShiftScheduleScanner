using OpenCvSharp;

namespace ShiftScanner.Core.Imaging;

/// <summary>
/// A fitted table line. Horizontal lines are y = f(x), vertical lines x = f(y), with f a polynomial of
/// degree 1 or 2 (a curling page bends the rows a little).
/// </summary>
public sealed class GridLine
{
    public required double[] Coef { get; init; }   // c0 + c1*t + c2*t^2, t in pixels
    public required double From { get; init; }     // extent along t
    public required double To { get; init; }
    public double At(double t) => Coef[0] + Coef[1] * t + (Coef.Length > 2 ? Coef[2] * t * t : 0);
    public double Mid => At((From + To) / 2);

    public static GridLine Fit(IReadOnlyList<(double T, double V)> pts, bool allowCurve)
    {
        var from = pts.Min(p => p.T); var to = pts.Max(p => p.T);
        var degree = allowCurve && pts.Count > 30 ? 2 : 1;
        return new GridLine { Coef = PolyFit(pts, degree), From = from, To = to };
    }

    private static double[] PolyFit(IReadOnlyList<(double T, double V)> pts, int degree)
    {
        // Normal equations on centred t for stability.
        var n = degree + 1;
        var mean = pts.Average(p => p.T);
        var a = new double[n, n + 1];
        foreach (var (t0, v) in pts)
        {
            var t = t0 - mean;
            var pow = new double[2 * n];
            pow[0] = 1;
            for (var i = 1; i < pow.Length; i++) pow[i] = pow[i - 1] * t;
            for (var r = 0; r < n; r++)
            {
                for (var c = 0; c < n; c++) a[r, c] += pow[r + c];
                a[r, n] += pow[r] * v;
            }
        }
        for (var col = 0; col < n; col++)
        {
            var piv = Enumerable.Range(col, n - col).MaxBy(r => Math.Abs(a[r, col]));
            for (var c = 0; c <= n; c++) (a[col, c], a[piv, c]) = (a[piv, c], a[col, c]);
            if (Math.Abs(a[col, col]) < 1e-12) return degree > 1 ? PolyFit(pts, degree - 1) : [pts.Average(p => p.V), 0];
            for (var r = 0; r < n; r++)
            {
                if (r == col) continue;
                var f = a[r, col] / a[col, col];
                for (var c = col; c <= n; c++) a[r, c] -= f * a[col, c];
            }
        }
        var centred = Enumerable.Range(0, n).Select(i => a[i, n] / a[i, i]).ToArray();
        // Expand back to raw t: sum k_i (t - m)^i.
        var raw = new double[3];
        raw[0] = centred[0] - centred[1] * mean + (n > 2 ? centred[2] * mean * mean : 0);
        raw[1] = centred[1] - (n > 2 ? 2 * centred[2] * mean : 0);
        raw[2] = n > 2 ? centred[2] : 0;
        return raw;
    }
}

/// <summary>
/// The table grid as fitted lines. Each cell is the quadrilateral between two vertical and two
/// horizontal lines, and is straightened on its own — so perspective and page curl are handled
/// locally, without needing the page edges.
/// </summary>
public sealed class Grid
{
    public required GridLine[] Verticals { get; init; }     // left → right
    public required GridLine[] Horizontals { get; set; }    // top → bottom

    /// <summary>Drops the first <paramref name="n"/> row lines (stray lines above the real header row).</summary>
    public void SkipRows(int n) => Horizontals = Horizontals[n..];

    /// <summary>Joins row <paramref name="row"/> with the row below it (a header written on two lines of cells).</summary>
    public void MergeRows(int row) => Horizontals = Horizontals.Where((_, i) => i != row + 1).ToArray();
    public int Bands => Verticals.Length - 1;
    public int RowLines => Horizontals.Length;
    public double Top => Enumerable.Range(0, Bands + 1).Min(i => Corner(i, 0).Y);

    public Point2f Corner(int v, int h)
    {
        // Intersect x = V(y) with y = H(x) by fixed-point iteration (lines are nearly axis-aligned).
        double y = Horizontals[h].Mid, x = 0;
        for (var i = 0; i < 6; i++) { x = Verticals[v].At(y); y = Horizontals[h].At(x); }
        return new Point2f((float)x, (float)y);
    }

    public double CellHeight(int band, int row) =>
        (Corner(band, row + 1).Y - Corner(band, row).Y + Corner(band + 1, row + 1).Y - Corner(band + 1, row).Y) / 2;

    /// <summary>Straightened crop of the cells from band..bandTo, row..rowTo (inclusive), shrunk by <paramref name="inset"/>.</summary>
    public Mat Crop(Mat img, int band, int row, int inset = 0, int? bandTo = null, int? rowTo = null)
    {
        var b2 = (bandTo ?? band) + 1; var r2 = (rowTo ?? row) + 1;
        var tl = Corner(band, row); var tr = Corner(b2, row); var br = Corner(b2, r2); var bl = Corner(band, r2);
        var w = (int)Math.Round((Dist(tl, tr) + Dist(bl, br)) / 2);
        var h = (int)Math.Round((Dist(tl, bl) + Dist(tr, br)) / 2);
        if (w < 4 || h < 4) return new Mat(Math.Max(1, h), Math.Max(1, w), img.Type(), Scalar.White);
        var dst = new[] { new Point2f(-inset, -inset), new Point2f(w - inset, -inset), new Point2f(w - inset, h - inset), new Point2f(-inset, h - inset) };
        using var m = Cv2.GetPerspectiveTransform([tl, tr, br, bl], dst);
        var outMat = new Mat();
        Cv2.WarpPerspective(img, outMat, m, new Size(Math.Max(1, w - 2 * inset), Math.Max(1, h - 2 * inset)),
            InterpolationFlags.Cubic, BorderTypes.Replicate);
        return outMat;
    }

    private static double Dist(Point2f a, Point2f b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}

public static class GridDetector
{
    public static (Grid? Grid, Mat HorizontalMask, Mat VerticalMask) Detect(Mat page)
    {
        using var gray = new Mat();
        Cv2.CvtColor(page, gray, ColorConversionCodes.BGR2GRAY);
        using var bin = new Mat();
        Cv2.AdaptiveThreshold(gray, bin, 255, AdaptiveThresholdTypes.MeanC, ThresholdTypes.BinaryInv, 31, 12);

        var W = page.Width; var H = page.Height;
        var horiz = new Mat();
        var vert = new Mat();
        Cv2.MorphologyEx(bin, horiz, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(W / 40, 1)));
        Cv2.MorphologyEx(bin, vert, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, H / 40)));
        // Bridge gaps (magnets, faint print, slight slope) along the line direction.
        Cv2.MorphologyEx(horiz, horiz, MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(W / 30, 3)));
        Cv2.MorphologyEx(vert, vert, MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(3, H / 30)));

        var hLines = Merge(Segments(horiz, horizontal: true, minLen: W / 10), allowCurve: true);
        var vLines = Merge(Segments(vert, horizontal: false, minLen: H / 8), allowCurve: false);
        // Lines hugging the image border are the page or photo edge, not the table.
        hLines = hLines.Where(l => l.Mid > 12 && l.Mid < H - 12).ToList();
        vLines = vLines.Where(l => l.Mid > 12 && l.Mid < W - 12).ToList();
        if (vLines.Count < 3 || hLines.Count < 3) return (null, horiz, vert);

        // Table extent from the vertical lines; keep horizontals that cross most of the columns.
        vLines = vLines.OrderBy(l => l.Mid).ToList();
        var left = vLines[0].Mid; var right = vLines[^1].Mid;
        hLines = hLines.Where(h => Coverage(horiz, h, left, right) >= 0.5).OrderBy(h => h.Mid).ToList();
        if (hLines.Count < 3) return (null, horiz, vert);
        // Keep verticals that run through most of the rows (rejects long handwriting strokes).
        var top = hLines[0].Mid; var bottom = hLines[^1].Mid;
        vLines = vLines.Where(v => Math.Min(v.To, bottom) - Math.Max(v.From, top) >= (bottom - top) * 0.5).ToList();
        if (vLines.Count < 3) return (null, horiz, vert);

        return (new Grid { Verticals = Dedupe(vLines, 25).ToArray(), Horizontals = Dedupe(hLines, 20).ToArray() }, horiz, vert);
    }

    /// <summary>Connected components of a line mask, each reduced to sample points along its length.</summary>
    private static List<List<(double T, double V)>> Segments(Mat mask, bool horizontal, int minLen)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(mask, labels, stats, cents, PixelConnectivity.Connectivity8, MatType.CV_32S);
        var result = new List<List<(double, double)>>();
        for (var i = 1; i < n; i++)
        {
            var x = stats.At<int>(i, 0); var y = stats.At<int>(i, 1);
            var w = stats.At<int>(i, 2); var h = stats.At<int>(i, 3);
            if ((horizontal ? w : h) < minLen) continue;
            if ((horizontal ? h : w) > (horizontal ? w : h) / 4) continue;   // blobs, not lines
            var pts = new List<(double, double)>();
            var len = horizontal ? w : h;
            for (var s = 0; s < len; s += 4)
            {
                double sum = 0; var cnt = 0;
                var across = horizontal ? h : w;
                for (var k = 0; k < across; k++)
                {
                    var (px, py) = horizontal ? (x + s, y + k) : (x + k, y + s);
                    if (labels.At<int>(py, px) == i) { sum += horizontal ? py : px; cnt++; }
                }
                if (cnt > 0) pts.Add((horizontal ? x + s : y + s, sum / cnt));
            }
            if (pts.Count >= 5) result.Add(pts);
        }
        return result;
    }

    /// <summary>Joins collinear segments (a line broken by a magnet or a gap) and fits each line.</summary>
    private static List<GridLine> Merge(List<List<(double T, double V)>> segments, bool allowCurve)
    {
        var groups = new List<List<(double T, double V)>>();
        foreach (var seg in segments.OrderByDescending(s => s.Count))
        {
            var segLine = GridLine.Fit(seg, false);
            var joined = false;
            foreach (var g in groups)
            {
                var gl = GridLine.Fit(g, false);
                // Close in position where they meet, and not overlapping much along the line.
                var probe = new[] { seg[0].T, seg[^1].T, (seg[0].T + seg[^1].T) / 2 };
                if (probe.All(t => Math.Abs(gl.At(t) - segLine.At(t)) < 10))
                {
                    g.AddRange(seg);
                    joined = true;
                    break;
                }
            }
            if (!joined) groups.Add(new List<(double, double)>(seg));
        }
        return groups.Select(g => GridLine.Fit(g.OrderBy(p => p.T).ToList(), allowCurve)).ToList();
    }

    /// <summary>Fraction of [from,to] along which the mask has line pixels near the fitted curve.</summary>
    private static double Coverage(Mat mask, GridLine line, double from, double to)
    {
        int hit = 0, total = 0;
        for (var x = (int)from; x < (int)to; x += 6)
        {
            total++;
            var y = (int)Math.Round(line.At(x));
            for (var dy = -4; dy <= 4; dy++)
            {
                var yy = y + dy;
                if (x >= 0 && x < mask.Width && yy >= 0 && yy < mask.Height && mask.At<byte>(yy, x) > 0) { hit++; break; }
            }
        }
        return total == 0 ? 0 : (double)hit / total;
    }

    private static List<GridLine> Dedupe(List<GridLine> lines, double minGap)
    {
        var outList = new List<GridLine>();
        foreach (var l in lines)
            if (outList.Count > 0 && l.Mid - outList[^1].Mid < minGap)
            {
                if (l.To - l.From > outList[^1].To - outList[^1].From) outList[^1] = l;
            }
            else outList.Add(l);
        return outList;
    }
}
