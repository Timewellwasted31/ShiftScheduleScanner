using OpenCvSharp;

namespace ShiftScanner.Core.Imaging;

/// <summary>
/// Whether a cell is wholly in the photo: all four corners inside the image, and all four borders
/// actually present as printed lines. A cell at a cut edge, or one that runs off the photo, fails.
/// </summary>
public static class GridCompleteness
{
    private const int Margin = 4;
    private const double MinCoverage = 0.5;

    public static bool IsComplete(Grid g, Mat hmask, Mat vmask, int band, int row)
    {
        var tl = g.Corner(band, row); var tr = g.Corner(band + 1, row);
        var bl = g.Corner(band, row + 1); var br = g.Corner(band + 1, row + 1);
        if (new[] { tl, tr, bl, br }.Any(p => p.X < Margin || p.Y < Margin || p.X > hmask.Width - Margin || p.Y > hmask.Height - Margin))
            return false;
        return Coverage(hmask, tl, tr) >= MinCoverage && Coverage(hmask, bl, br) >= MinCoverage
            && Coverage(vmask, tl, bl) >= MinCoverage && Coverage(vmask, tr, br) >= MinCoverage;
    }

    /// <summary>complete[band, row] for every cell of the grid.</summary>
    public static bool[,] All(Grid g, Mat hmask, Mat vmask)
    {
        var c = new bool[g.Bands, g.RowLines - 1];
        for (var b = 0; b < g.Bands; b++)
            for (var r = 0; r < g.RowLines - 1; r++)
                c[b, r] = IsComplete(g, hmask, vmask, b, r);
        return c;
    }

    /// <summary>Fraction of points along a→b (ends trimmed) with line pixels within a few pixels across.</summary>
    private static double Coverage(Mat mask, Point2f a, Point2f b)
    {
        var len = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
        if (len < 10) return 0;
        var steps = (int)(len / 4);
        var horizontal = Math.Abs(b.X - a.X) >= Math.Abs(b.Y - a.Y);
        int hit = 0, total = 0;
        for (var i = 1; i < steps; i++)
        {
            var t = (double)i / steps;
            if (t < 0.08 || t > 0.92) continue;   // corners sit on the crossing line
            var x = (int)Math.Round(a.X + (b.X - a.X) * t);
            var y = (int)Math.Round(a.Y + (b.Y - a.Y) * t);
            total++;
            for (var d = -4; d <= 4; d++)
            {
                var (xx, yy) = horizontal ? (x, y + d) : (x + d, y);
                if (xx >= 0 && yy >= 0 && xx < mask.Width && yy < mask.Height && mask.At<byte>(yy, xx) > 0) { hit++; break; }
            }
        }
        return total == 0 ? 0 : (double)hit / total;
    }
}
