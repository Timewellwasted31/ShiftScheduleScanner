using System.Globalization;
using System.Text;

namespace ShiftScanner.Core.Calendar;

/// <summary>
/// Planned shifts as a calendar file (iCalendar, .ics) for platforms where the app can't write to the
/// calendar itself: the user opens the file and the phone's calendar adds the events. Times are written
/// in UTC, so no time-zone table is needed. Each shift keeps the same id from one file to the next, so
/// adding a re-scanned week updates the events instead of doubling them.
/// </summary>
public static class IcsWriter
{
    public static string Write(IEnumerable<PlannedEvent> events, DateTimeOffset madeAt, bool busy = true)
    {
        var sb = new StringBuilder();
        void Line(string text)
        {
            // Lines are folded at 75 bytes; a continuation starts with one space.
            var bytes = Encoding.UTF8.GetBytes(text);
            if (bytes.Length <= 75) { sb.Append(text).Append("\r\n"); return; }
            var line = new StringBuilder();
            var used = 0;
            foreach (var rune in text.EnumerateRunes())
            {
                var size = rune.Utf8SequenceLength;
                if (used + size > 74) { sb.Append(line).Append("\r\n "); line.Clear(); used = 1; }
                line.Append(rune.ToString());
                used += size;
            }
            sb.Append(line).Append("\r\n");
        }
        static string Utc(DateTimeOffset t) => t.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        static string Text(string t) => t.Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r", "").Replace("\n", "\\n");

        Line("BEGIN:VCALENDAR");
        Line("VERSION:2.0");
        Line("PRODID:-//Shift Scanner//Shifts//EN");
        Line("CALSCALE:GREGORIAN");
        Line("METHOD:PUBLISH");
        foreach (var e in events)
        {
            Line("BEGIN:VEVENT");
            Line($"UID:shift-{e.Date:yyyyMMdd}@shift-scanner");
            Line($"DTSTAMP:{Utc(madeAt)}");
            Line($"DTSTART:{Utc(e.Start)}");
            Line($"DTEND:{Utc(e.End)}");
            Line($"SUMMARY:{Text(e.Title)}");
            Line($"DESCRIPTION:{Text(e.Description)}");
            Line($"TRANSP:{(busy ? "OPAQUE" : "TRANSPARENT")}");
            foreach (var minutes in e.ReminderMinutes)
            {
                Line("BEGIN:VALARM");
                Line("ACTION:DISPLAY");
                Line($"DESCRIPTION:{Text(e.Title)}");
                Line($"TRIGGER:-PT{minutes}M");
                Line("END:VALARM");
            }
            Line("END:VEVENT");
        }
        Line("END:VCALENDAR");
        return sb.ToString();
    }
}
