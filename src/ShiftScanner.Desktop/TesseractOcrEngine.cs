using OpenCvSharp;
using Tesseract;
using Rect = OpenCvSharp.Rect;

namespace ShiftScanner.Core.Ocr;

/// <summary>Windows text reader (Tesseract via the charlesw binding).</summary>
public sealed class TesseractOcrEngine : IOcrEngine
{
    private readonly TesseractEngine _engine;

    public TesseractOcrEngine(string tessdataDir, string language = "eng")
    {
        _engine = new TesseractEngine(tessdataDir, language, EngineMode.LstmOnly);
        _engine.SetVariable("preserve_interword_spaces", "1");
        _engine.SetVariable("user_defined_dpi", "300");
        _engine.SetVariable("debug_file", OperatingSystem.IsWindows() ? "NUL" : "/dev/null");   // silence engine chatter
    }

    /// <summary>Finds a tessdata folder next to the app or in a parent folder.</summary>
    public static string FindTessdata()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "tessdata");
            if (File.Exists(Path.Combine(candidate, "eng.traineddata"))) return candidate;
        }
        throw new FileNotFoundException("tessdata/eng.traineddata not found next to the app or in any parent folder.");
    }

    public OcrResult Read(Mat image, OcrMode mode)
    {
        if (image.Empty() || image.Width < 4 || image.Height < 4) return OcrResult.Empty;
        Cv2.ImEncode(".png", image, out var png);
        using var pix = Pix.LoadFromMemory(png);
        var psm = mode switch
        {
            OcrMode.Line or OcrMode.Digits => PageSegMode.SingleLine,
            OcrMode.Char => PageSegMode.SingleChar,
            OcrMode.Sparse => PageSegMode.SparseText,
            _ => PageSegMode.SingleBlock,
        };
        _engine.SetVariable("tessedit_char_whitelist", mode == OcrMode.Digits ? "0123456789." : "");
        using var page = _engine.Process(pix, psm);
        var text = page.GetText() ?? "";
        var conf = page.GetMeanConfidence();
        var words = new List<OcrWord>();
        using (var it = page.GetIterator())
        {
            it.Begin();
            var line = 0;
            do
            {
                do
                {
                    var w = it.GetText(PageIteratorLevel.Word);
                    if (!string.IsNullOrWhiteSpace(w) && it.TryGetBoundingBox(PageIteratorLevel.Word, out var b))
                        words.Add(new OcrWord(w.Trim(), it.GetConfidence(PageIteratorLevel.Word) / 100.0,
                            new Rect(b.X1, b.Y1, b.Width, b.Height), line));
                } while (it.Next(PageIteratorLevel.TextLine, PageIteratorLevel.Word));
                line++;
            } while (it.Next(PageIteratorLevel.TextLine));
        }
        return new OcrResult(text.Trim(), conf, words);
    }

    public void Dispose() => _engine.Dispose();
}
