using OpenCvSharp;

namespace ShiftScanner.Core.Imaging;

public enum Focus { Sharp, Soft, Blurry }

/// <summary>How sharp a photo is, measured the same way whatever its resolution.</summary>
public static class ImageQuality
{
    /// <summary>Width the photo is resized to before measuring, so a 12-megapixel and a 2-megapixel photo compare fairly.</summary>
    public const int MeasureWidth = 1600;

    /// <summary>
    /// Edge strength in the weaker direction: the smaller of the horizontal and vertical gradient
    /// energies over the middle of the photo. Out-of-focus blur lowers both; camera shake lowers the
    /// one across the shake, which a single combined measure would miss.
    /// </summary>
    public static double Sharpness(Mat photo)
    {
        using var gray = new Mat();
        Cv2.CvtColor(photo, gray, ColorConversionCodes.BGR2GRAY);
        using var sized = new Mat();
        var s = (double)MeasureWidth / gray.Width;
        Cv2.Resize(gray, sized, new Size(), s, s, s < 1 ? InterpolationFlags.Area : InterpolationFlags.Cubic);
        var roi = new Rect(sized.Width / 10, sized.Height / 10, sized.Width * 8 / 10, sized.Height * 8 / 10);
        using var mid = new Mat(sized, roi);
        double Energy(int dx, int dy)
        {
            using var g = new Mat();
            Cv2.Sobel(mid, g, MatType.CV_64F, dx, dy, 3);
            Cv2.MeanStdDev(g, out _, out var std);
            return std.Val0 * std.Val0;
        }
        return Math.Min(Energy(1, 0), Energy(0, 1));
    }

    /// <summary>Thresholds are calibrated on real schedule photos and blurred copies of them (see README).</summary>
    public static Focus Classify(double sharpness) =>
        sharpness >= SoftBelow ? Focus.Sharp : sharpness >= BlurryBelow ? Focus.Soft : Focus.Blurry;

    // Real photos in focus: 6,500-7,300. Copies that still read correctly: 2,860+ (slight blur).
    // Copies that failed: 950 and below (blur sigma 2, camera shake 9-17 px).
    public static double SoftBelow { get; set; } = 2500;
    public static double BlurryBelow { get; set; } = 1200;

    /// <summary>Printed letters smaller than this many photo pixels are too small to read reliably.</summary>
    public const double MinTextPixels = 5;
}
