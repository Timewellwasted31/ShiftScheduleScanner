using System.Globalization;
using System.Text.RegularExpressions;

namespace ShiftScanner.Core.Parsing;

public sealed record DayHeader(DayOfWeek? DayOfWeek, int Day, int Month)
{
    /// <summary>Year when the header prints one ("05/03/2055").</summary>
    public int? Year { get; init; }
}

public static partial class HeaderParser
{
    private static readonly string[] Months = CultureInfo.InvariantCulture.DateTimeFormat.MonthNames[..12];
    private static readonly string[] DayAbbr = { "sun", "mon", "tue", "wed", "thu", "fri", "sat" };

    [GeneratedRegex(@"(?<mon>[A-Za-z]{3,})\s*[-–—.,\s]\s*(?<d>[0-9OoIlSs|]{1,2})\s*[-–—.,\s]\s*(?<y>[0-9OoIlSs|]{2,4})")]
    private static partial Regex WeekBeginRegex();

    [GeneratedRegex(@"(?<dow>[A-Za-z]{2,4})?[^0-9A-Za-z]*(?<d>[0-9OoIlSs|]{1,2})\s*[/\\|lI1]\s*(?<m>[0-9OoIlSs|]{1,2})\b(?:\s*/\s*(?<y>\d{4}|\d{2})\b)?")]
    private static partial Regex DayHeaderRegex();

    /// <summary>Parses "Week Begin: October-11-26" (Month-DD-YY).</summary>
    public static DateOnly? ParseWeekBegin(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var idx = text.IndexOf("begin", StringComparison.OrdinalIgnoreCase);
        var tail = idx >= 0 ? text[(idx + 5)..] : text;
        foreach (Match m in WeekBeginRegex().Matches(tail))
        {
            var month = MatchMonth(m.Groups["mon"].Value);
            if (month is null) continue;
            if (!int.TryParse(TextFuzz.ToDigits(m.Groups["d"].Value), out var day)) continue;
            if (!int.TryParse(TextFuzz.ToDigits(m.Groups["y"].Value), out var year)) continue;
            if (year < 100) year += 2000;
            if (day < 1 || day > DateTime.DaysInMonth(year, month.Value)) continue;
            return new DateOnly(year, month.Value, day);
        }
        return null;
    }

    private static readonly string[] DayNames = CultureInfo.InvariantCulture.DateTimeFormat.DayNames;

    /// <summary>
    /// A weekday named on its own: "MON", "TUES", "THURS", "Monday", "Monday (input date)". The first word
    /// must be a recognisable prefix of a day name (three letters exact, longer words allow one slip).
    /// </summary>
    public static DayOfWeek? ParseDayName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        foreach (var raw in text.Split(['\n', ' ', ',', '.', '(', '/'], StringSplitOptions.RemoveEmptyEntries).Take(3))
        {
            var w = new string(raw.Where(char.IsLetter).ToArray()).ToLowerInvariant();
            if (w.Length < 3 || w.Length > 9) continue;
            for (var d = 0; d < 7; d++)
            {
                var full = DayNames[d].ToLowerInvariant();
                if (w.Length > full.Length) continue;
                var prefix = full[..w.Length];
                var dist = TextFuzz.Levenshtein(w, prefix);
                if (dist == 0 || (w.Length >= 5 && dist <= 1)) return (DayOfWeek)d;
            }
        }
        return null;
    }

    [GeneratedRegex(@"(?<a>[0-9OoIl|]{1,2})\s*/\s*(?<b>[0-9OoIl|]{1,2})\s*/\s*(?<y>20XX|XX|[0-9OoIl|]{4}|[0-9OoIl|]{2}(?![0-9OoIlXx]))", RegexOptions.IgnoreCase)]
    private static partial Regex NumericDateRegex();

    /// <summary>
    /// Week start written as numbers: "WEEK BEGINNING: 05/03/2055", "06/07/20XX". An unreadable or
    /// placeholder year ("20XX") takes the year of <paramref name="reference"/>.
    /// </summary>
    public static DateOnly? ParseWeekBeginNumeric(string? text, bool dayFirst, DateOnly reference, DayOfWeek? weekStartsOn = null)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = NumericDateRegex().Match(text);
        if (!m.Success) return null;
        if (!int.TryParse(TextFuzz.ToDigits(m.Groups["a"].Value), out var a) || !int.TryParse(TextFuzz.ToDigits(m.Groups["b"].Value), out var b)) return null;
        var (day, month) = dayFirst ? (a, b) : (b, a);
        var yText = m.Groups["y"].Value;
        if (!int.TryParse(TextFuzz.ToDigits(yText), out var y))
        {
            // Placeholder year ("20XX"): the year nearest the reference in which that date is the week's first day.
            if (month is < 1 or > 12 || day < 1 || day > 31) return null;
            var candidates = Enumerable.Range(reference.Year - 6, 13)
                .Where(yy => day <= DateTime.DaysInMonth(yy, month))
                .Select(yy => new DateOnly(yy, month, day))
                .Where(d => weekStartsOn is null || d.DayOfWeek == weekStartsOn)
                .OrderBy(d => Math.Abs(d.DayNumber - reference.DayNumber)).ToList();
            return candidates.Count > 0 ? candidates[0] : null;
        }
        var year = y < 100 ? 2000 + y : y;
        if (month is < 1 or > 12 || year is < 1900 or > 2200 || day < 1 || day > DateTime.DaysInMonth(year, month)) return null;
        return new DateOnly(year, month, day);
    }

    /// <summary>The two numbers and weekday of a header like "Wed, 14/10", without deciding which is the day.</summary>
    public static (DayOfWeek? Dow, int First, int Second)? ParseDayHeaderRaw(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = DayHeaderRegex().Match(text);
        if (!m.Success) return null;
        if (!int.TryParse(TextFuzz.ToDigits(m.Groups["d"].Value), out var a)) return null;
        if (!int.TryParse(TextFuzz.ToDigits(m.Groups["m"].Value), out var b)) return null;
        var h = ParseDayHeader(text) ?? ParseDayHeader(text, dayFirst: false);
        return (h?.DayOfWeek, a, b);
    }

    /// <summary>Parses "Wed, 14/10": DD/MM when <paramref name="dayFirst"/>, otherwise MM/DD.</summary>
    public static DayHeader? ParseDayHeader(string? text, bool dayFirst = true)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = DayHeaderRegex().Match(text);
        if (!m.Success) return null;
        if (!int.TryParse(TextFuzz.ToDigits(m.Groups[dayFirst ? "d" : "m"].Value), out var d)) return null;
        if (!int.TryParse(TextFuzz.ToDigits(m.Groups[dayFirst ? "m" : "d"].Value), out var mo)) return null;
        if (d is < 1 or > 31 || mo is < 1 or > 12) return null;
        DayOfWeek? dow = null;
        if (m.Groups["dow"].Success)
        {
            var w = m.Groups["dow"].Value.ToLowerInvariant();
            var best = DayAbbr.Select((a, i) => (i, s: TextFuzz.Similarity(a, w[..Math.Min(3, w.Length)])))
                              .MaxBy(x => x.s);
            if (best.s >= 0.66) dow = (DayOfWeek)best.i;
        }
        int? year = m.Groups["y"].Success && int.TryParse(m.Groups["y"].Value, out var yy) ? (yy < 100 ? 2000 + yy : yy) : null;
        return new DayHeader(dow, d, mo) { Year = year };
    }

    private static int? MatchMonth(string word)
    {
        var best = Months.Select((name, i) => (i, s: TextFuzz.Similarity(name, word))).MaxBy(x => x.s);
        // Also accept 3-letter abbreviations.
        var abbr = Months.Select((name, i) => (i, s: TextFuzz.Similarity(name[..3], word))).MaxBy(x => x.s);
        if (best.s >= 0.7) return best.i + 1;
        if (word.Length <= 4 && abbr.s >= 0.99) return abbr.i + 1;
        return null;
    }
}
