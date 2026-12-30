namespace ShiftScanner.Core.Parsing;

/// <summary>
/// Matches the name the user entered against a printed "Last, First Middle [CODES]" cell.
/// Word order doesn't matter: "Jordan Lee" matches "Lee, Jordan [CAS,THECL]". Every word the
/// user entered must be found (fuzzily) in the printed name; extra printed words (a middle name) are fine.
/// </summary>
public static class NameMatcher
{
    public const double Threshold = 0.75;

    /// <summary>Name part of a printed cell: everything before the first bracket, one line.</summary>
    public static string PrintedName(string cellText) =>
        cellText.Split('[')[0].Replace('\n', ' ').Replace('\r', ' ').Trim();

    public static string[] Words(string s) =>
        s.Split([' ', ',', '.', '\t', '-', '\''], StringSplitOptions.RemoveEmptyEntries)
         .Select(TextFuzz.Squash).Where(w => w.Length > 0).ToArray();

    /// <summary>0..1. Average of each entered word's best match among the printed words, weighted by length;
    /// a word with no reasonable match pulls the score well down.</summary>
    public static double Score(string entered, string printedCell)
    {
        var want = Words(entered);
        var have = Words(PrintedName(printedCell));
        if (want.Length == 0 || have.Length == 0) return 0;
        double total = 0, weight = 0;
        foreach (var w in want)
        {
            var best = have.Max(h => TextFuzz.Similarity(w, h));
            if (best < 0.6) best *= 0.5;   // a missing word is a strong sign of another person
            total += best * w.Length;
            weight += w.Length;
        }
        return total / weight;
    }
}
