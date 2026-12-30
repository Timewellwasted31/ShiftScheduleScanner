using OpenCvSharp;

namespace ShiftScanner.Samples;

/// <summary>Makes worse copies of a photo for robustness tests: out of focus, camera shake, low resolution.</summary>
public static class Degrade
{
    public static IEnumerable<(string Name, Mat Image)> Variants(Mat photo)
    {
        foreach (var sigma in new[] { 1.0, 2.0, 3.5 })
        {
            var m = new Mat();
            Cv2.GaussianBlur(photo, m, new Size(0, 0), sigma);
            yield return ($"focus{sigma:0.0}", m);
        }
        foreach (var len in new[] { 9, 17 })
        {
            using var k = new Mat(len, len, MatType.CV_32F, Scalar.All(0));
            for (var i = 0; i < len; i++) k.Set(len / 2, i, 1f / len);   // horizontal shake
            var m = new Mat();
            Cv2.Filter2D(photo, m, -1, k);
            yield return ($"shake{len}", m);
        }
        foreach (var f in new[] { 0.5, 0.33 })
        {
            using var small = new Mat();
            Cv2.Resize(photo, small, new Size(), f, f, InterpolationFlags.Area);
            yield return ($"lowres{(int)(f * 100)}", small.Clone());
        }
    }
}
