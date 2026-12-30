using System.Runtime.InteropServices;
using System.Security.Cryptography;
using OpenCvSharp;

namespace ShiftScanner.Core.Ocr;

/// <summary>
/// Remembers what each image read as, so a step that looks at the same cell again (setup checks the
/// layout, finds the row, then reads the example week) doesn't run the recogniser a second time.
/// Held in memory only for one setup run; <see cref="Clear"/> empties it. The inner engine is not owned.
/// </summary>
public sealed class CachingOcrEngine(IOcrEngine inner) : IOcrEngine
{
    private readonly Dictionary<(OcrMode, int, int, MatType, string), OcrResult> _seen = new();
    public int Hits { get; private set; }
    public int Misses { get; private set; }

    public OcrResult Read(Mat image, OcrMode mode)
    {
        if (image.Empty()) return inner.Read(image, mode);
        var key = (mode, image.Width, image.Height, image.Type(), Fingerprint(image));
        if (_seen.TryGetValue(key, out var known)) { Hits++; return known; }
        Misses++;
        return _seen[key] = inner.Read(image, mode);
    }

    private static string Fingerprint(Mat image)
    {
        using var copy = image.IsContinuous() ? null : image.Clone();
        var m = copy ?? image;
        var bytes = new byte[checked((int)(m.Total() * m.ElemSize()))];
        Marshal.Copy(m.Data, bytes, 0, bytes.Length);
        return Convert.ToHexString(SHA256.HashData(bytes));
    }

    public void Clear() => _seen.Clear();

    /// <summary>Forgets what was read; the inner engine stays open for its owner.</summary>
    public void Dispose() => Clear();
}
