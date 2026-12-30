using Microsoft.Extensions.Logging.Abstractions;
using OpenCvSharp;
using ShiftScanner.Core.Ocr;
using TesseractOcrMaui;
using TesseractOcrMaui.Enums;
using Rect = OpenCvSharp.Rect;

namespace ShiftScanner.App.Services;

/// <summary>
/// The phone's text reader: the same Tesseract engine and English model as the desktop build, through
/// the TesseractOcrMaui binding. Everything runs on the device.
/// </summary>
public sealed class AndroidOcrEngine : IOcrEngine
{
    private readonly TessEngine _engine;

    public AndroidOcrEngine(string tessdataFolder)
    {
        _engine = new TessEngine("eng", tessdataFolder, EngineMode.LstmOnly, new Dictionary<string, object>(), NullLogger.Instance);
        _engine.SetVariable("preserve_interword_spaces", "1");
        _engine.SetVariable("user_defined_dpi", "300");
        _engine.SetVariable("debug_file", "/dev/null");
    }

    public OcrResult Read(Mat image, OcrMode mode)
    {
        if (image.Empty() || image.Width < 4 || image.Height < 4) return OcrResult.Empty;
        Cv2.ImEncode(".png", image, out var png);
        using var pix = Pix.LoadFromMemory(png);
        var psm = mode switch
        {
            OcrMode.Line or OcrMode.Digits => PageSegmentationMode.SingleLine,
            OcrMode.Char => PageSegmentationMode.SingleChar,
            OcrMode.Sparse => PageSegmentationMode.SparseText,
            _ => PageSegmentationMode.SingleBlock,
        };
        _engine.SetVariable("tessedit_char_whitelist", mode == OcrMode.Digits ? "0123456789." : "");
        string text;
        double conf;
        using (var page = _engine.ProcessImage(pix, psm))
        {
            text = page.GetText() ?? "";
            conf = page.GetConfidence();
        }
        ResetEngineFlags();

        // Text above the grid: each line becomes one "word" so the week line can be picked out. (This
        // binding's line iterator leaves the image attached to the engine, so lines come from the page text.)
        var words = new List<OcrWord>();
        if (mode == OcrMode.Sparse)
        {
            var line = 0;
            foreach (var t in text.Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0))
                words.Add(new OcrWord(t, conf, new Rect(-1000, 0, 1, 1), line++));
        }
        return new OcrResult(text.Trim(), conf, words);
    }

    // TesseractOcrMaui 1.5.2 sets IsImageSet / IsRecognized when a page is processed and never clears
    // them (disposing the page clears Tesseract itself, not the flags), so a second ProcessImage throws
    // "Engine image already set". Reset both so one engine, loaded once, reads every cell.
    private static readonly System.Reflection.PropertyInfo ImageSetProp =
        typeof(TessEngine).GetProperty(nameof(TessEngine.IsImageSet))!;
    private static readonly System.Reflection.PropertyInfo RecognizedProp =
        typeof(TessEngine).GetProperty(nameof(TessEngine.IsRecognized))!;

    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.PublicProperties | System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicMethods, typeof(TessEngine))]
    private void ResetEngineFlags()
    {
        ImageSetProp.GetSetMethod(true)!.Invoke(_engine, [false]);
        RecognizedProp.GetSetMethod(true)!.Invoke(_engine, [false]);
    }

    public void Dispose() => _engine.Dispose();
}
