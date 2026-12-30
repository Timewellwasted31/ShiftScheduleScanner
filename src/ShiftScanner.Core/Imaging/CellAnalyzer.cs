using OpenCvSharp;
using ShiftScanner.Core.Model;

namespace ShiftScanner.Core.Imaging;

/// <summary>Image-only cues for one cell: colour, ink, handwriting size, strike lines. No text reading here.</summary>
public static class CellAnalyzer
{
    /// <param name="printedTextHeight">Height of printed letters in the same row (from the name cell), if known.
    /// Handwriting is then "much taller than print"; otherwise "taller than half the cell".</param>
    public static CellHints Analyze(Mat cellBgr, double? printedTextHeight = null)
    {
        using var hsv = new Mat();
        Cv2.CvtColor(cellBgr, hsv, ColorConversionCodes.BGR2HSV);
        using var sat = new Mat();
        Cv2.InRange(hsv, new Scalar(0, 60, 80), new Scalar(180, 255, 255), sat);
        using var green = new Mat();
        Cv2.InRange(hsv, new Scalar(35, 50, 80), new Scalar(90, 255, 255), green);
        double total = cellBgr.Width * cellBgr.Height;
        var satRatio = Cv2.CountNonZero(sat) / total;
        var greenRatio = Cv2.CountNonZero(green) / total;

        using var ink = InkMask(cellBgr);
        var inkRatio = Cv2.CountNonZero(ink) / total;

        // Connected ink components: a stroke taller than half the cell is handwriting, not print.
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cents);
        var tallest = 0; var largestArea = 0;
        for (var i = 1; i < n; i++)
        {
            var area = stats.At<int>(i, (int)ConnectedComponentsTypes.Area);
            if (area < 15) continue;
            largestArea = Math.Max(largestArea, area);
            // Thin straight lines (faint sub-column rules, grid remains) aren't handwriting.
            if (stats.At<int>(i, (int)ConnectedComponentsTypes.Width) <= 6) continue;
            tallest = Math.Max(tallest, stats.At<int>(i, (int)ConnectedComponentsTypes.Height));
        }

        return new CellHints
        {
            GreenHighlight = greenRatio > 0.25,
            ColouredBlock = satRatio > 0.25 && greenRatio <= 0.25,
            HasInk = inkRatio > 0.003 && largestArea > 40,
            Handwritten = printedTextHeight is { } ph and > 0 ? tallest > ph * 1.8 && tallest > cellBgr.Height * 0.3 : tallest > cellBgr.Height * 0.5,
            StrikeThrough = HasStrikeLine(ink),
            TMark = LooksLikeT(ink),
            DashesOnly = OnlyDashes(ink),
            NaMark = LooksLikeNA(ink),
        };
    }

    /// <summary>
    /// Ink without specks and without leftover grid lines (thin lines running along a cell border).
    /// Handwriting that crosses the border is kept.
    /// </summary>
    private static Mat MarkInk(Mat ink, out int components)
    {
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cents);
        var keep = new Mat(ink.Size(), MatType.CV_8UC1, Scalar.Black);
        components = 0;
        for (var i = 1; i < n; i++)
        {
            int x = stats.At<int>(i, 0), y = stats.At<int>(i, 1), w = stats.At<int>(i, 2), h = stats.At<int>(i, 3);
            if (stats.At<int>(i, 4) < 20) continue;
            var borderLine = (w >= ink.Width * 0.8 && h <= 8 && (y <= 3 || y + h >= ink.Height - 3))
                          || (h >= ink.Height * 0.8 && w <= 8 && (x <= 3 || x + w >= ink.Width - 3));
            var edgeSpeck = (x <= 1 || y <= 1 || x + w >= ink.Width - 1 || y + h >= ink.Height - 1) && w < 12 && h < 12;
            if (borderLine || edgeSpeck) continue;
            using var m = new Mat();
            Cv2.Compare(labels, i, m, CmpTypes.EQ);
            keep.SetTo(Scalar.White, m);
            components++;
        }
        return keep;
    }

    /// <summary>The only ink is a few short horizontal dashes ("---"), apart from thin straight rules.</summary>
    public static bool OnlyDashes(Mat ink)
    {
        using var keep = MarkInk(ink, out var n);
        if (n is 0 or > 9) return false;
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var count = Cv2.ConnectedComponentsWithStats(keep, labels, stats, cents);
        var dashes = 0;
        for (var i = 1; i < count; i++)
        {
            int w = stats.At<int>(i, 2), h = stats.At<int>(i, 3);
            if (w <= 6 && h > ink.Height * 0.5) continue;              // a thin vertical rule
            if (h <= Math.Max(6, ink.Height * 0.12) && w >= h * 2 && w <= ink.Width * 0.3) { dashes++; continue; }
            return false;
        }
        return dashes >= 1;
    }

    /// <summary>
    /// A handwritten "T": one ink cluster whose top part is a bar spanning most of its width and whose
    /// lower half is a single narrow stroke. Printed text and times never have that shape.
    /// </summary>
    public static bool LooksLikeT(Mat ink)
    {
        using var keep = MarkInk(ink, out var kept);
        if (kept is 0 or > 3) return false;   // a T is one or two strokes
        var box = Cv2.BoundingRect(keep);
        if (box.Height < ink.Height * 0.3 || box.Width < ink.Width * 0.12) return false;

        // Crossbar: in the top third, ink spans most of the width.
        using var top = new Mat(keep, new Rect(box.X, box.Y, box.Width, Math.Max(1, box.Height / 3)));
        using var topCols = new Mat();
        Cv2.Reduce(top, topCols, ReduceDimension.Row, ReduceTypes.Max, MatType.CV_8U);
        var barSpan = Cv2.CountNonZero(topCols) / (double)box.Width;

        // Stem: in the bottom half, ink sits in a narrow band.
        using var bottom = new Mat(keep, new Rect(box.X, box.Y + box.Height / 2, box.Width, box.Height - box.Height / 2));
        if (Cv2.CountNonZero(bottom) == 0) return false;
        var stemBox = Cv2.BoundingRect(bottom);
        var stemWidth = stemBox.Width / (double)box.Width;
        var stemCentre = (stemBox.X + stemBox.Width / 2.0) / box.Width;

        return barSpan >= 0.75 && stemWidth <= 0.35 && stemCentre is > 0.2 and < 0.8 && box.Width >= box.Height * 0.5;
    }

    public static Mat InkMask(Mat cellBgr)
    {
        using var gray = new Mat();
        Cv2.CvtColor(cellBgr, gray, ColorConversionCodes.BGR2GRAY);
        var bin = new Mat();
        Cv2.AdaptiveThreshold(gray, bin, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv, 41, 25);
        Cv2.MorphologyEx(bin, bin, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2)));
        return bin;
    }

    /// <summary>
    /// A long stroke across most of the cell width that is not a grid border. Printed characters have
    /// gaps between them, so only a drawn line survives an opening with a long line kernel. The mask is
    /// rotated through a range of angles to catch slanted lines, and thickened vertically to tolerate wobble.
    /// </summary>
    private static bool HasStrikeLine(Mat ink)
    {
        using var thick = new Mat();
        Cv2.Dilate(ink, thick, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, 7)));
        var len = (int)(ink.Width * 0.55);
        using var kernel = Cv2.GetStructuringElement(MorphShapes.Rect, new Size(len, 1));
        var centre = new Point2f(ink.Width / 2f, ink.Height / 2f);
        for (var angle = -40; angle <= 40; angle += 5)
        {
            using var rot = Cv2.GetRotationMatrix2D(centre, angle, 1.0);
            using var r = new Mat();
            Cv2.WarpAffine(thick, r, rot, ink.Size(), InterpolationFlags.Nearest, BorderTypes.Constant, Scalar.Black);
            using var opened = new Mat();
            Cv2.MorphologyEx(r, opened, MorphTypes.Open, kernel);
            // Ignore the top and bottom bands, where leftover grid lines live.
            var band = new Rect(0, (int)(ink.Height * 0.15), ink.Width, (int)(ink.Height * 0.7));
            using var mid = new Mat(opened, band);
            if (Cv2.CountNonZero(mid) > len) return true;
        }
        return false;
    }

    /// <summary>
    /// A handwritten "N/A": a long rising stroke (the slash, bottom-left to top-right) near the middle of
    /// the mark, with substantial ink on both sides of it (the N and the A).
    /// </summary>
    public static bool LooksLikeNA(Mat ink)
    {
        using var keep = MarkInk(ink, out var kept);
        if (kept is 0 or > 6) return false;
        var box = Cv2.BoundingRect(keep);
        if (box.Height < ink.Height * 0.25 || box.Width < box.Height * 1.2) return false;
        var total = Cv2.CountNonZero(keep);
        var lines = Cv2.HoughLinesP(keep, 1, Math.PI / 180, 15, box.Height * 0.55, 3);
        foreach (var l in lines)
        {
            // Rising to the right: as x grows, y shrinks.
            var (p1, p2) = l.P1.X <= l.P2.X ? (l.P1, l.P2) : (l.P2, l.P1);
            if (p2.Y >= p1.Y) continue;
            var angle = Math.Atan2(p1.Y - p2.Y, p2.X - p1.X) * 180 / Math.PI;
            if (angle is < 50 or > 88) continue;
            var midX = (p1.X + p2.X) / 2.0;
            var rel = (midX - box.X) / box.Width;
            if (rel is < 0.2 or > 0.8) continue;
            using var leftPart = new Mat(keep, new Rect(box.X, box.Y, Math.Max(1, p1.X - 3 - box.X), box.Height));
            var rightX = Math.Min(box.Right - 1, p2.X + 3);
            using var rightPart = new Mat(keep, new Rect(rightX, box.Y, Math.Max(1, box.Right - rightX), box.Height));
            if (p1.X - 3 - box.X < 3 || box.Right - rightX < 3) continue;
            var left = Cv2.CountNonZero(leftPart) / (double)total;
            var right = Cv2.CountNonZero(rightPart) / (double)total;
            if (left >= 0.15 && right >= 0.15) return true;
        }
        return false;
    }

    /// <summary>Median height of the letter-sized ink pieces in a crop of printed text (the row's name cell).</summary>
    public static double? TextHeight(Mat bgr)
    {
        using var ink = InkMask(bgr);
        using var labels = new Mat();
        using var stats = new Mat();
        using var cents = new Mat();
        var n = Cv2.ConnectedComponentsWithStats(ink, labels, stats, cents);
        var heights = new List<int>();
        for (var i = 1; i < n; i++)
        {
            int w = stats.At<int>(i, 2), h = stats.At<int>(i, 3), area = stats.At<int>(i, 4);
            if (area < 15 || w <= 2 || h < 5 || h > bgr.Height * 0.9 || w > bgr.Width * 0.5) continue;
            heights.Add(h);
        }
        if (heights.Count < 3) return null;
        heights.Sort();
        return heights[heights.Count / 2];
    }

    /// <summary>Crops to the ink (specks ignored) plus a margin; returns a copy of the input if there is no ink.</summary>
    public static Mat CropToInk(Mat bgr, int margin)
    {
        using var ink = InkMask(bgr);
        using var keep = MarkInk(ink, out var n);
        if (n == 0) return bgr.Clone();
        var box = Cv2.BoundingRect(keep);
        var x1 = Math.Max(0, box.X - margin); var y1 = Math.Max(0, box.Y - margin);
        var x2 = Math.Min(bgr.Width, box.Right + margin); var y2 = Math.Min(bgr.Height, box.Bottom + margin);
        using var roi = new Mat(bgr, new Rect(x1, y1, x2 - x1, y2 - y1));
        return roi.Clone();
    }

    /// <summary>Paints out printed grid-line remains (long thin lines) so only the text is left.</summary>
    public static Mat RemoveLines(Mat bgr)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        using var ink = new Mat();
        Cv2.AdaptiveThreshold(gray, ink, 255, AdaptiveThresholdTypes.GaussianC, ThresholdTypes.BinaryInv, 31, 15);
        using var h = new Mat();
        using var v = new Mat();
        Cv2.MorphologyEx(ink, h, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(Math.Max(5, bgr.Width / 2), 1)));
        Cv2.MorphologyEx(ink, v, MorphTypes.Open, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(1, Math.Max(5, bgr.Height * 2 / 3))));
        using var lines = new Mat();
        Cv2.BitwiseOr(h, v, lines);
        Cv2.Dilate(lines, lines, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(5, 5)));
        var outMat = bgr.Clone();
        outMat.SetTo(Background(bgr), lines);   // paper colour, so no new edges appear
        return outMat;
    }

    /// <summary>Upscaled, binarised crop ready for OCR: dark text on white with a margin.</summary>
    /// <summary>Median colour of the image: the paper.</summary>
    public static Scalar Background(Mat bgr)
    {
        var ch = bgr.Split();
        try
        {
            var v = ch.Select(Median).ToArray();
            return v.Length >= 3 ? new Scalar(v[0], v[1], v[2]) : new Scalar(v[0]);
        }
        finally { foreach (var c in ch) c.Dispose(); }
    }

    private static double Median(Mat m)
    {
        using var flat = m.Reshape(1, 1);
        using var sorted = new Mat();
        Cv2.Sort(flat, sorted, SortFlags.EveryRow | SortFlags.Ascending);
        return sorted.At<byte>(0, sorted.Cols / 2);
    }

    /// <summary>
    /// Crop ready for OCR: upscaled, contrast stretched (paper → white, darkest ink → black), with a white
    /// margin. Binarised with Otsu if asked.
    /// </summary>
    public static Mat PrepareForOcr(Mat bgr, double scale = 1.0, bool binarize = true)
    {
        using var gray = new Mat();
        Cv2.CvtColor(bgr, gray, ColorConversionCodes.BGR2GRAY);
        using var big = new Mat();
        Cv2.Resize(gray, big, new Size(), scale, scale, InterpolationFlags.Cubic);
        // Light text on a dark or coloured fill (spreadsheet header bands): flip it to dark on light.
        var mid = Median(big);
        using (var lighter = new Mat()) using (var darker = new Mat())
        {
            Cv2.Threshold(big, lighter, Math.Min(250, mid + 50), 255, ThresholdTypes.Binary);
            Cv2.Threshold(big, darker, Math.Max(5, mid - 50), 255, ThresholdTypes.BinaryInv);
            if (mid < 200 && Cv2.CountNonZero(lighter) > Cv2.CountNonZero(darker) * 1.5)
            {
                Cv2.BitwiseNot(big, big);
                // Thin light-on-colour lettering becomes thin dark strokes: thicken them a little.
                Cv2.Erode(big, big, Cv2.GetStructuringElement(MorphShapes.Rect, new Size(2, 2)));
            }
        }
        // Stretch: the paper (median) becomes white, the darkest 1% becomes black.
        var paper = Median(big);
        using var sorted = new Mat();
        using (var flat = big.Reshape(1, 1)) Cv2.Sort(flat, sorted, SortFlags.EveryRow | SortFlags.Ascending);
        var dark = sorted.At<byte>(0, Math.Max(0, sorted.Cols / 100));
        using var stretched = new Mat();
        var range = Math.Max(20.0, paper - dark);
        big.ConvertTo(stretched, MatType.CV_8U, 255.0 / range, -dark * 255.0 / range);
        using var src = new Mat();
        if (binarize) Cv2.Threshold(stretched, src, 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
        else stretched.CopyTo(src);
        var outMat = new Mat();
        Cv2.CopyMakeBorder(src, outMat, 20, 20, 20, 20, BorderTypes.Constant, new Scalar(255));
        return outMat;
    }
}
