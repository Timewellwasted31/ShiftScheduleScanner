using OpenCvSharp;
using Rect = OpenCvSharp.Rect;

namespace ShiftScanner.Core.Ocr;

public enum OcrMode
{
    /// <summary>A uniform block of text (cells, headers).</summary>
    Block,
    /// <summary>One line of text.</summary>
    Line,
    /// <summary>A single character (large handwritten marks).</summary>
    Char,
    /// <summary>Sparse text anywhere (areas around the grid).</summary>
    Sparse,
    /// <summary>One line of digits and a decimal point only (net hours).</summary>
    Digits,
}

public sealed record OcrWord(string Text, double Confidence, Rect Box, int LineId);

public sealed record OcrResult(string Text, double Confidence, IReadOnlyList<OcrWord> Words)
{
    public static OcrResult Empty { get; } = new("", 0, []);
}

/// <summary>
/// The text-recognition engine behind an interface, so the Android build can swap the Windows
/// Tesseract binding for an Android one without touching the pipeline.
/// </summary>
public interface IOcrEngine : IDisposable
{
    /// <param name="image">8-bit grey or BGR image, black text on white preferred.</param>
    OcrResult Read(Mat image, OcrMode mode);
}
