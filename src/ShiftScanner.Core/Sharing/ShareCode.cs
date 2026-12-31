using OpenCvSharp;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Storage;
using ZXing;
using ZXing.Common;
using ZXing.QrCode;

namespace ShiftScanner.Core.Sharing;

/// <summary>A coworker who asked, by showing their code, to be texted their shifts.</summary>
/// <param name="Key">Their key from the code (base64); texts to them are locked with it.</param>
public sealed record Follower(string Name, string Phone, string Key = "");

/// <summary>
/// What a share code holds: the name as printed on the schedule, the phone number to text, and that
/// person's key. The key passes from one phone to the other only through this code, shown on one
/// screen and photographed by the other; it is never put in a text. Nothing goes online.
/// </summary>
public sealed record ShareCode(string Name, string Phone, string Key)
{
    private const string Prefix = "SHIFTSCAN2";

    public string ToText() => $"{Prefix}\n{Name.Trim()}\n{CleanPhone(Phone)}\n{Key}";

    public static ShareCode? TryParse(string? text)
    {
        var lines = (text ?? "").Split('\n').Select(l => l.Trim()).ToArray();
        if (lines.Length != 4 || lines[0] != Prefix) return null;
        var phone = CleanPhone(lines[2]);
        return lines[1].Count(char.IsLetter) >= 2 && IsPhone(phone) && ShiftPacket.KeyBytes(lines[3]) is not null
            ? new ShareCode(lines[1], phone, lines[3]) : null;
    }

    /// <summary>Digits, with a leading + kept.</summary>
    public static string CleanPhone(string? phone)
    {
        var p = (phone ?? "").Trim();
        return (p.StartsWith('+') ? "+" : "") + new string(p.Where(char.IsDigit).ToArray());
    }

    public static bool IsPhone(string? phone) => CleanPhone(phone).Count(char.IsDigit) is >= 7 and <= 15;
}

public static class QrCode
{
    /// <summary>A black-on-white QR code picture, about <paramref name="pixels"/> on a side.</summary>
    public static Mat Render(string text, int pixels = 720)
    {
        var writer = new QRCodeWriter();
        var hints = new Dictionary<EncodeHintType, object> { [EncodeHintType.MARGIN] = 2, [EncodeHintType.CHARACTER_SET] = "UTF-8" };
        var bits = writer.encode(text, BarcodeFormat.QR_CODE, 0, 0, hints);   // one cell per module
        var small = new Mat(bits.Height, bits.Width, MatType.CV_8UC1, Scalar.White);
        for (var y = 0; y < bits.Height; y++)
            for (var x = 0; x < bits.Width; x++)
                if (bits[x, y]) small.Set(y, x, (byte)0);
        var scale = Math.Max(1, pixels / bits.Width);
        var image = new Mat();
        Cv2.Resize(small, image, new Size(bits.Width * scale, bits.Height * scale), 0, 0, InterpolationFlags.Nearest);
        small.Dispose();
        return image;
    }

    /// <summary>The text of a QR code in a photo, or null when none can be read.</summary>
    public static string? Read(Mat photo)
    {
        using var grey = new Mat();
        if (photo.Channels() == 1) photo.CopyTo(grey); else Cv2.CvtColor(photo, grey, ColorConversionCodes.BGR2GRAY);
        // A code photographed off another phone's screen fills part of a large picture: try a few sizes.
        foreach (var side in new[] { 1200, 800, 2000 })
        {
            var scale = Math.Min(1.0, (double)side / Math.Max(grey.Width, grey.Height));
            using var sized = new Mat();
            if (scale < 1) Cv2.Resize(grey, sized, new Size(), scale, scale, InterpolationFlags.Area); else grey.CopyTo(sized);
            sized.GetArray(out byte[] bytes);
            var source = new RGBLuminanceSource(bytes, sized.Width, sized.Height, RGBLuminanceSource.BitmapFormat.Gray8);
            var hints = new Dictionary<DecodeHintType, object>
            {
                [DecodeHintType.TRY_HARDER] = true,
                [DecodeHintType.POSSIBLE_FORMATS] = new List<BarcodeFormat> { BarcodeFormat.QR_CODE },
            };
            foreach (var binarizer in new Binarizer[] { new HybridBinarizer(source), new GlobalHistogramBinarizer(source) })
            {
                try
                {
                    if (new QRCodeReader().decode(new BinaryBitmap(binarizer), hints) is { Text: { Length: > 0 } text }) return text;
                }
                catch (ReaderException) { }
            }
        }
        return null;
    }
}

/// <summary>The text message that tells a coworker their shifts for one scanned week.</summary>
public static class ShiftMessage
{
    /// <summary>The stored row that belongs to a follower, or null when their name isn't on this schedule.</summary>
    public static CoworkerRow? RowFor(Follower follower, IReadOnlyList<CoworkerRow> rows)
    {
        var best = rows.Select(r => (Row: r, Score: NameMatcher.Score(follower.Name, r.Name))).OrderByDescending(x => x.Score).FirstOrDefault();
        return best.Row is not null && best.Score >= NameMatcher.Threshold ? best.Row : null;
    }

    /// <summary>
    /// One short text: a plain sentence for the person, then the week as a compact code that their
    /// Shift Scanner picks up by itself.
    /// </summary>
    public static string Compose(DateOnly weekStart, CoworkerRow row, string key) =>
        $"Here are your shifts for the week of {Day(weekStart, "MMM d")}. Open Shift Scanner to see them. {ShiftPacket.Encode(weekStart, row.Days, key)}";

    private static string Day(DateOnly d, string format) => d.ToString(format, System.Globalization.CultureInfo.InvariantCulture);
}
