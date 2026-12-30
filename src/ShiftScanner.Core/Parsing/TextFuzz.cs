using System.Text;

namespace ShiftScanner.Core.Parsing;

/// <summary>Small helpers for tolerating OCR misreads.</summary>
public static class TextFuzz
{
    /// <summary>Letters commonly read in place of digits.</summary>
    public static char DigitFor(char c) => c switch
    {
        'O' or 'o' or 'D' or 'Q' or 'U' => '0',
        'l' or 'I' or '|' or 'i' or '!' or 'L' or ']' or '[' => '1',
        'Z' or 'z' => '2',
        'S' or 's' or '$' => '5',
        'G' or 'b' => '6',
        'B' => '8',
        'g' or 'q' => '9',
        _ => c,
    };

    public static string ToDigits(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(DigitFor(c));
        return sb.ToString();
    }

    /// <summary>Lowercase letters and digits only.</summary>
    public static string Squash(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
            if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    public static int Levenshtein(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                cur[j] = Math.Min(Math.Min(cur[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    /// <summary>1.0 = identical after squashing, 0 = nothing in common.</summary>
    public static double Similarity(string a, string b)
    {
        a = Squash(a); b = Squash(b);
        if (a.Length == 0 && b.Length == 0) return 1;
        var max = Math.Max(a.Length, b.Length);
        return 1.0 - (double)Levenshtein(a, b) / max;
    }

    /// <summary>Best similarity of <paramref name="needle"/> against any same-length window of <paramref name="hay"/>.</summary>
    public static double BestWindowSimilarity(string hay, string needle)
    {
        hay = Squash(hay); needle = Squash(needle);
        if (needle.Length == 0) return 0;
        if (hay.Length <= needle.Length) return Similarity(hay, needle);
        var best = 0.0;
        for (var len = Math.Max(1, needle.Length - 2); len <= needle.Length + 2 && len <= hay.Length; len++)
            for (var i = 0; i + len <= hay.Length; i++)
                best = Math.Max(best, 1.0 - (double)Levenshtein(hay.Substring(i, len), needle) / Math.Max(len, needle.Length));
        return best;
    }
}
