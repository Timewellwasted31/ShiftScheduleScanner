using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.Core.Sharing;

/// <summary>
/// One person's week packed small enough to ride in a text message: the week's first day (3 bytes),
/// seven days of start and end minutes (3 bytes each) and a check byte, 34 characters in all after the
/// "SS1:" marker. Only times travel; no name, role or note.
/// </summary>
public static class ShiftPacket
{
    public const string Marker = "SS1:";
    private const int NoShift = 0xFFF, Unread = 0xFFE;

    public static string Encode(DateOnly weekStart, IReadOnlyList<CoworkerDay> days)
    {
        if (days.Count != 7) throw new ArgumentException("A week has seven days.", nameof(days));
        var bytes = new byte[25];
        var n = weekStart.DayNumber;
        bytes[0] = (byte)(n >> 16); bytes[1] = (byte)(n >> 8); bytes[2] = (byte)n;
        for (var d = 0; d < 7; d++)
        {
            var (a, b) = days[d].IsShift ? (Minutes(days[d].Start!.Value), Minutes(days[d].End!.Value)) : days[d].Unread ? (Unread, Unread) : (NoShift, NoShift);
            bytes[3 + d * 3] = (byte)(a >> 4);
            bytes[4 + d * 3] = (byte)((a & 0xF) << 4 | b >> 8);
            bytes[5 + d * 3] = (byte)b;
        }
        bytes[24] = Check(bytes);
        return Marker + Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The week carried by a text message, or null when the text holds no valid code.</summary>
    public static (DateOnly WeekStart, CoworkerDay[] Days)? TryDecode(string? message)
    {
        var text = message ?? "";
        var at = text.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return null;
        var code = new string(text[(at + Marker.Length)..].TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (code.Length != 34) return null;
        byte[] bytes;
        try { bytes = Convert.FromBase64String(code.Replace('-', '+').Replace('_', '/') + "=="); }
        catch (FormatException) { return null; }
        if (bytes.Length != 25 || bytes[24] != Check(bytes)) return null;
        var n = bytes[0] << 16 | bytes[1] << 8 | bytes[2];
        if (n < new DateOnly(2020, 1, 1).DayNumber || n > new DateOnly(2100, 1, 1).DayNumber) return null;
        var days = new CoworkerDay[7];
        for (var d = 0; d < 7; d++)
        {
            var a = bytes[3 + d * 3] << 4 | bytes[4 + d * 3] >> 4;
            var b = (bytes[4 + d * 3] & 0xF) << 8 | bytes[5 + d * 3];
            if (a == Unread) days[d] = CoworkerDay.Unreadable;
            else if (a == NoShift && b == NoShift) days[d] = CoworkerDay.None;
            else if (a < 1440 && b < 1440 && b > a) days[d] = new CoworkerDay(new TimeOnly(a / 60, a % 60), new TimeOnly(b / 60, b % 60));
            else return null;
        }
        return (DateOnly.FromDayNumber(n), days);
    }

    /// <summary>
    /// A received week as the app keeps any week. A day the sender's scan couldn't read arrives as
    /// "needs a look" with a flag; nothing is filled in.
    /// </summary>
    public static WeekResult ToWeek(DateOnly weekStart, IReadOnlyList<CoworkerDay> days, UserProfile profile, string? sender)
    {
        var flags = new List<Flag>
        {
            new(FlagCode.LowConfidence, FlagSeverity.Info, $"Received by text{(string.IsNullOrWhiteSpace(sender) ? "" : $" from {sender}")}, read from a coworker's photo of the schedule."),
        };
        var list = new List<DayResult>();
        decimal hours = 0;
        for (var d = 0; d < 7; d++)
        {
            var date = weekStart.AddDays(d);
            if (days[d].IsShift)
            {
                var day = new DayResult { Date = date, Kind = DayKind.Shift, Start = days[d].Start, End = days[d].End, HolidayName = profile.HolidayOn(date) };
                hours += profile.BreakRule.PaidHours(day.LengthHours);
                list.Add(day);
            }
            else if (days[d].Unread)
            {
                list.Add(new DayResult { Date = date, Kind = DayKind.Unresolved });
                flags.Add(new(FlagCode.LowConfidence, FlagSeverity.NeedsDecision, "Couldn't be read from your coworker's photo. Check the posted schedule.", d));
            }
            else list.Add(new DayResult { Date = date, Kind = DayKind.Off });
        }
        return new WeekResult { WeekStart = weekStart, Days = list, CalculatedNetHours = hours, Flags = flags };
    }

    private static int Minutes(TimeOnly t) => t.Hour * 60 + t.Minute;
    private static byte Check(byte[] bytes)
    {
        var sum = 0x5A;
        for (var i = 0; i < 24; i++) sum = (sum * 31 + bytes[i]) & 0xFF;
        return (byte)sum;
    }
}
