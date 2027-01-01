using System.Runtime.InteropServices.JavaScript;
using System.Runtime.Versioning;
using System.Text.Json;
using OpenCvSharp;
using ShiftScanner.Core.Ocr;

[assembly: SupportedOSPlatform("browser")]

namespace ShiftScanner.Web;

/// <summary>What the page's worker calls. Every request is a name plus JSON, answered with JSON.</summary>
public static partial class Api
{
    private static readonly JsonSerializerOptions Json = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly Session Session = new();

    public static void Main() { }

    /// <summary>The text reader, provided by the page (Tesseract compiled for the browser). Answers "confidence, new line, text".</summary>
    [JSImport("ocr", "host")]
    internal static partial string Ocr([JSMarshalAs<JSType.MemoryView>] Span<byte> picture, int mode, string whitelist);

    [JSExport]
    public static string Call(string command, string args)
    {
        try
        {
            using var doc = JsonDocument.Parse(string.IsNullOrEmpty(args) ? "{}" : args);
            return JsonSerializer.Serialize(Session.Run(command, doc.RootElement), Json);
        }
        catch (Exception ex)
        {
            return JsonSerializer.Serialize(new { error = ex.Message, title = "Something went wrong", failed = true }, Json);
        }
    }

    /// <summary>The photo the next request works on, as RGBA pixels (the browser decodes the file).</summary>
    [JSExport]
    public static void SetPhoto(byte[] rgba, int width, int height) => Session.SetPhoto(rgba, width, height);

    /// <summary>The picture belonging to the last answer (RGBA), or nothing.</summary>
    [JSExport]
    public static byte[] TakeImage() => Session.Image ?? [];

    /// <summary>Every stored file as name → base64, for the page to keep in the browser's storage.</summary>
    [JSExport]
    public static string ExportFiles()
    {
        var files = new Dictionary<string, string>();
        if (Directory.Exists(Session.Root))
            foreach (var path in Directory.GetFiles(Session.Root, "*", SearchOption.AllDirectories))
                if (!path.EndsWith(".tmp", StringComparison.Ordinal))
                    files[path[Session.Root.Length..].Replace('\\', '/')] = Convert.ToBase64String(File.ReadAllBytes(path));
        return JsonSerializer.Serialize(files);
    }

    /// <summary>Puts the stored files back at start-up.</summary>
    [JSExport]
    public static void ImportFiles(string json)
    {
        foreach (var (name, data) in JsonSerializer.Deserialize<Dictionary<string, string>>(json) ?? [])
        {
            var path = Session.Root + name;
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, Convert.FromBase64String(data));
        }
        Session.Load();
    }
}

/// <summary>The same Tesseract engine and English model as the other builds, running in the browser.</summary>
public sealed class BrowserOcr : IOcrEngine
{
    public OcrResult Read(Mat image, OcrMode mode)
    {
        if (image.Empty() || image.Width < 4 || image.Height < 4) return OcrResult.Empty;
        // Sent as a plain grey picture (PGM): the browser build of the image library has no PNG writer.
        using var grey = new Mat();
        if (image.Channels() == 1) image.CopyTo(grey);
        else Cv2.CvtColor(image, grey, image.Channels() == 4 ? ColorConversionCodes.BGRA2GRAY : ColorConversionCodes.BGR2GRAY);
        var head = System.Text.Encoding.ASCII.GetBytes($"P5 {grey.Width} {grey.Height} 255" + (char)10);
        var picture = new byte[head.Length + grey.Width * grey.Height];
        head.CopyTo(picture, 0);
        for (var y = 0; y < grey.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(grey.Ptr(y), picture, head.Length + y * grey.Width, grey.Width);

        var psm = mode switch { OcrMode.Line or OcrMode.Digits => 7, OcrMode.Char => 10, OcrMode.Sparse => 11, _ => 6 };
        var reply = Api.Ocr(picture, psm, mode == OcrMode.Digits ? "0123456789." : "");
        var cut = reply.IndexOf((char)10);
        var conf = double.Parse(reply[..cut], System.Globalization.CultureInfo.InvariantCulture) / 100.0;
        var text = reply[(cut + 1)..];

        // Text above the grid: each line becomes one "word" so the week line can be picked out (as on the phone).
        var words = new List<OcrWord>();
        if (mode == OcrMode.Sparse)
        {
            var line = 0;
            foreach (var t in text.Split((char)10).Select(x => x.Trim()).Where(x => x.Length > 0))
                words.Add(new OcrWord(t, conf, new OpenCvSharp.Rect(-1000, 0, 1, 1), line++));
        }
        return new OcrResult(text.Trim(), conf, words);
    }

    public void Dispose() { }
}
