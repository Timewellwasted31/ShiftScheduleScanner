using OpenCvSharp;

namespace ShiftScanner.Core.Imaging;

public sealed record FlattenResult(Mat Page, bool FoundPageEdges, Point2f[] Corners);

/// <summary>Finds the paper in a bulletin-board photo and warps it to a flat, upright rectangle.</summary>
public static class PageFlattener
{
    public const int TargetWidth = 3000;

    public static FlattenResult Flatten(Mat photo)
    {
        // Work on a downscaled copy for speed, then map corners back.
        var scale = 1000.0 / Math.Max(photo.Width, photo.Height);
        using var small = new Mat();
        Cv2.Resize(photo, small, new Size(), scale, scale, InterpolationFlags.Area);
        using var gray = new Mat();
        Cv2.CvtColor(small, gray, ColorConversionCodes.BGR2GRAY);
        Cv2.GaussianBlur(gray, gray, new Size(5, 5), 0);
        using var bin = new Mat();
        Cv2.Threshold(gray, bin, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        Cv2.MorphologyEx(bin, bin, MorphTypes.Close, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(15, 15)));

        Cv2.FindContours(bin, out var contours, out _, RetrievalModes.External, ContourApproximationModes.ApproxSimple);
        var page = contours.OrderByDescending(c => Cv2.ContourArea(c)).FirstOrDefault();
        var area = small.Width * small.Height;
        if (page is null || Cv2.ContourArea(page) < area * 0.2)
            return new FlattenResult(Normalized(photo), false, []);

        var hull = Cv2.ConvexHull(page);
        var peri = Cv2.ArcLength(hull, true);
        var approx = Cv2.ApproxPolyDP(hull, 0.02 * peri, true);
        Point2f[] quad = approx.Length == 4
            ? approx.Select(p => new Point2f(p.X, p.Y)).ToArray()
            : Cv2.MinAreaRect(hull).Points();
        // A page corner on the photo border means the page runs off the photo: its edges can't be trusted.
        var margin = 0.015 * Math.Max(small.Width, small.Height);
        if (quad.Any(p => p.X < margin || p.Y < margin || p.X > small.Width - margin || p.Y > small.Height - margin))
            return new FlattenResult(Normalized(photo), false, []);
        quad = Order(quad).Select(p => new Point2f((float)(p.X / scale), (float)(p.Y / scale))).ToArray();

        var w = (Dist(quad[0], quad[1]) + Dist(quad[3], quad[2])) / 2;
        var h = (Dist(quad[0], quad[3]) + Dist(quad[1], quad[2])) / 2;
        var outW = TargetWidth;
        var outH = (int)Math.Round(outW * h / w);
        var dst = new[] { new Point2f(0, 0), new Point2f(outW - 1, 0), new Point2f(outW - 1, outH - 1), new Point2f(0, outH - 1) };
        using var m = Cv2.GetPerspectiveTransform(quad, dst);
        var warped = new Mat();
        Cv2.WarpPerspective(photo, warped, m, new Size(outW, outH), InterpolationFlags.Cubic, BorderTypes.Replicate);
        return new FlattenResult(warped, true, quad);
    }

    /// <summary>The photo as is, scaled up so small text has enough pixels; the grid stage straightens each cell.</summary>
    private static Mat Normalized(Mat photo)
    {
        if (photo.Width >= TargetWidth) return photo.Clone();
        var outMat = new Mat();
        var s = (double)TargetWidth / photo.Width;
        Cv2.Resize(photo, outMat, new Size(), s, s, InterpolationFlags.Cubic);
        return outMat;
    }

    /// <summary>Top-left, top-right, bottom-right, bottom-left.</summary>
    private static Point2f[] Order(Point2f[] p)
    {
        var tl = p.MinBy(q => q.X + q.Y);
        var br = p.MaxBy(q => q.X + q.Y);
        var tr = p.MinBy(q => q.Y - q.X);
        var bl = p.MaxBy(q => q.Y - q.X);
        return [tl, tr, br, bl];
    }

    private static double Dist(Point2f a, Point2f b) => Math.Sqrt((a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y));
}
