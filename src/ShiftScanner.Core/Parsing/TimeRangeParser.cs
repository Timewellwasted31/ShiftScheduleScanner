using System.Text.RegularExpressions;

namespace ShiftScanner.Core.Parsing;

public sealed record TimeRange(TimeOnly Start, TimeOnly End, string Matched, int Index, int Length)
{
    /// <summary>A stray character had to be dropped to make sense of an hour; worth a flag.</summary>
    public bool Repaired { get; init; }
}

/// <summary>Parses "9:00am-6:00pm" style ranges, tolerating common OCR misreads.</summary>
public static partial class TimeRangeParser
{
    // A time: 1–2 digit-like chars, optional separator and 2 digit-like chars, then am/pm (m may read as rn/n).
    private const string D = "[0-9OoDQUlIi|!L\\]\\[ZzSs$GbBgq]";
    private const string TimePat = "(?<h>" + D + "{1,2})(?:\\s*[:.;,'`]\\s*(?<m>" + D + "{2}))?\\s*(?<ap>[aApP]|[0oOeu]{1,2}(?=\\s*(?:[mM]|rn|n)))\\.?\\s*(?:[mM]|rn|n|nn)?\\.?";

    // The start may omit am/pm ("4-9pm", "11:30-2:00pm"): it takes the end's, unless that would put it after the end.
    private const string StartPat = "(?<h>" + D + "{1,2})(?:\\s*[:.;,'`]\\s*(?<m>" + D + "{2}))?\\s*(?:(?<ap>[aApP]|[0oOeu]{1,2}(?=\\s*(?:[mM]|rn|n)))\\.?\\s*(?:[mM]|rn|n|nn)?\\.?)?";

    [GeneratedRegex("(?<t1>" + StartPat + ")\\s*[-–—~_=]+\\s*(?<t2>" + TimePat + ")", RegexOptions.CultureInvariant)]
    private static partial Regex RangeRegex();

    public static TimeRange? TryParse(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        // Join the first two lines in case the range wrapped.
        var flat = text.Replace('\r', ' ').Replace('\n', ' ');
        var m = RangeRegex().Match(flat);
        if (!m.Success) return null;

        var caps = m.Groups;
        // Two time groups share names; Captures preserve order.
        var hs = caps["h"].Captures;
        var ms = caps["m"].Captures;
        var aps = caps["ap"].Captures;
        if (hs.Count != 2 || aps.Count is < 1 or > 2) return null;
        // With only one am/pm it belongs to the end time; the start must then hold a real digit.
        string startAp, endAp;
        if (aps.Count == 2) { startAp = aps[0].Value; endAp = aps[1].Value; }
        else
        {
            if (aps[0].Index < caps["t2"].Index || !hs[0].Value.Any(char.IsDigit)) return null;
            endAp = aps[0].Value; startAp = endAp;
        }

        // Minutes are optional per time; map them to the right time by position.
        string? m1 = null, m2 = null;
        foreach (Capture c in ms)
        {
            if (c.Index < caps["t2"].Index) m1 = c.Value; else m2 = c.Value;
        }

        var start = ToTime(hs[0].Value, m1, startAp, allowRepair: false, out var r1);
        var end = ToTime(hs[1].Value, m2, endAp, allowRepair: true, out var r2);
        if (start is null || end is null) return null;
        if (aps.Count == 1 && start >= end)
        {
            // "11:30-2:00pm": 11:30pm would be after 2pm, so the start is 11:30am.
            var flipped = ToTime(hs[0].Value, m1, startAp is "p" or "P" ? "a" : "p", allowRepair: false, out _);
            if (flipped is { } f && f < end) start = f;
        }
        return new TimeRange(start.Value, end.Value, m.Value, m.Index, m.Length) { Repaired = r1 || r2 };
    }

    [GeneratedRegex(@"(?<h1>\d{1,2}):(?<m1>\d{2})(?:\s*[-–—~|]+\s*|\s{2,})(?<h2>\d{1,2}):(?<m2>\d{2})(?!\s*[aApP])")]
    private static partial Regex NoMeridiemRegex();

    /// <summary>
    /// "6:00-2:00" with no am/pm anywhere (24-hour clocks work as they are). Read as a daytime shift:
    /// a start from 5:00 to 11:59 is morning, 12 is noon, 1–4 is afternoon; the end is the first time
    /// after the start. Used only when setup confirmed that the schedule writes times this way.
    /// </summary>
    public static TimeRange? TryParseNoMeridiem(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = NoMeridiemRegex().Match(text.Replace('\n', ' '));
        if (!m.Success) return null;
        int h1 = int.Parse(m.Groups["h1"].Value), m1 = int.Parse(m.Groups["m1"].Value);
        int h2 = int.Parse(m.Groups["h2"].Value), m2 = int.Parse(m.Groups["m2"].Value);
        if (h1 > 23 || h2 > 23 || m1 > 59 || m2 > 59) return null;
        var startHour = h1 >= 13 || h1 == 0 ? h1 : h1 == 12 ? 12 : h1 <= 4 ? h1 + 12 : h1;
        var start = new TimeOnly(startHour, m1);
        TimeOnly end;
        if (h2 >= 13 || h2 == 0) end = new TimeOnly(h2, m2);
        else
        {
            var am = new TimeOnly(h2 == 12 ? 0 : h2, m2);
            var pm = new TimeOnly(h2 == 12 ? 12 : h2 + 12, m2);
            end = am > start ? am : pm;
        }
        return new TimeRange(start, end, m.Value, m.Index, m.Length);
    }

    private static TimeOnly? ToTime(string h, string? m, string ap, bool allowRepair, out bool repaired)
    {
        repaired = false;
        if (!int.TryParse(TextFuzz.ToDigits(h), out var hour)) return null;
        // "—86:15pm": a fragment of the dash read as a digit in front of the end time's one-digit hour.
        if (allowRepair && hour > 12 && h.Length == 2 && int.TryParse(TextFuzz.ToDigits(h[1..]), out var single) && single >= 1)
        {
            hour = single;
            repaired = true;
        }
        var minute = 0;
        if (m is not null && !int.TryParse(TextFuzz.ToDigits(m), out minute)) return null;
        if (hour is < 1 or > 12 || minute is < 0 or > 59) return null;
        var pm = ap is "p" or "P";   // anything else in the am/pm slot (a, or a misread 0/o/e/u) is am
        if (hour == 12) hour = 0;
        if (pm) hour += 12;
        return new TimeOnly(hour, minute);
    }
}
