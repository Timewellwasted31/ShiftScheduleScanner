using System.Security.Cryptography;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.Core.Sharing;

/// <summary>
/// One person's week packed small enough to ride in a text message, locked with the receiver's key.
/// Inside: the week's first day (3 bytes) and seven days of start and end minutes (3 bytes each); only
/// times travel, no name, role or note. The 24 bytes are scrambled with a keystream made from the key
/// and a fresh 3-byte number, then signed (HMAC-SHA256, first 6 bytes). 44 characters after "SS2:".
/// Without the key a text can neither be read nor forged; a text made with another key is refused.
/// </summary>
public static class ShiftPacket
{
    public const string Marker = "SS2:";
    private const int NoShift = 0xFFF, Unread = 0xFFE, CodeLength = 44;

    public enum Outcome { NoCode, WrongKey, Ok }

    /// <summary>A new random key, as it is stored and put in the share code.</summary>
    public static string NewKey() => Convert.ToBase64String(RandomNumberGenerator.GetBytes(16));

    /// <summary>The 16 bytes of a stored key, or null when the text isn't one.</summary>
    public static byte[]? KeyBytes(string? key)
    {
        try { return Convert.FromBase64String(key ?? "") is { Length: 16 } b ? b : null; }
        catch (FormatException) { return null; }
    }

    public static bool HasCode(string? message) => (message ?? "").Contains(Marker, StringComparison.Ordinal);

    public static string Encode(DateOnly weekStart, IReadOnlyList<CoworkerDay> days, string key)
    {
        if (days.Count != 7) throw new ArgumentException("A week has seven days.", nameof(days));
        var k = KeyBytes(key) ?? throw new ArgumentException("Not a key.", nameof(key));
        var bytes = new byte[33];
        RandomNumberGenerator.Fill(bytes.AsSpan(0, 3));
        var n = weekStart.DayNumber;
        bytes[3] = (byte)(n >> 16); bytes[4] = (byte)(n >> 8); bytes[5] = (byte)n;
        for (var d = 0; d < 7; d++)
        {
            var (a, b) = days[d].IsShift ? (Minutes(days[d].Start!.Value), Minutes(days[d].End!.Value)) : days[d].Unread ? (Unread, Unread) : (NoShift, NoShift);
            bytes[6 + d * 3] = (byte)(a >> 4);
            bytes[7 + d * 3] = (byte)((a & 0xF) << 4 | b >> 8);
            bytes[8 + d * 3] = (byte)b;
        }
        Scramble(bytes, k);
        Sign(bytes, k).AsSpan(0, 6).CopyTo(bytes.AsSpan(27));
        return Marker + Convert.ToBase64String(bytes).Replace('+', '-').Replace('/', '_');
    }

    /// <summary>The week carried by a text message, when it was locked with <paramref name="key"/>.</summary>
    public static (Outcome Outcome, DateOnly WeekStart, CoworkerDay[] Days) TryDecode(string? message, string? key)
    {
        (Outcome, DateOnly, CoworkerDay[]) Fail(Outcome o) => (o, default, []);
        var text = message ?? "";
        var at = text.IndexOf(Marker, StringComparison.Ordinal);
        if (at < 0) return Fail(Outcome.NoCode);
        var code = new string(text[(at + Marker.Length)..].TakeWhile(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        if (code.Length != CodeLength) return Fail(Outcome.NoCode);
        byte[] bytes;
        try { bytes = Convert.FromBase64String(code.Replace('-', '+').Replace('_', '/')); }
        catch (FormatException) { return Fail(Outcome.NoCode); }
        if (bytes.Length != 33) return Fail(Outcome.NoCode);
        if (KeyBytes(key) is not { } k) return Fail(Outcome.WrongKey);
        if (!CryptographicOperations.FixedTimeEquals(Sign(bytes, k).AsSpan(0, 6), bytes.AsSpan(27, 6))) return Fail(Outcome.WrongKey);
        Scramble(bytes, k);
        var n = bytes[3] << 16 | bytes[4] << 8 | bytes[5];
        if (n < new DateOnly(2020, 1, 1).DayNumber || n > new DateOnly(2100, 1, 1).DayNumber) return Fail(Outcome.NoCode);
        var days = new CoworkerDay[7];
        for (var d = 0; d < 7; d++)
        {
            var a = bytes[6 + d * 3] << 4 | bytes[7 + d * 3] >> 4;
            var b = (bytes[7 + d * 3] & 0xF) << 8 | bytes[8 + d * 3];
            if (a == Unread) days[d] = CoworkerDay.Unreadable;
            else if (a == NoShift && b == NoShift) days[d] = CoworkerDay.None;
            else if (a < 1440 && b < 1440 && b > a) days[d] = new CoworkerDay(new TimeOnly(a / 60, a % 60), new TimeOnly(b / 60, b % 60));
            else return Fail(Outcome.NoCode);
        }
        return (Outcome.Ok, DateOnly.FromDayNumber(n), days);
    }

    /// <summary>XORs the 24 content bytes with a keystream from the key and the packet's own 3-byte number.</summary>
    private static void Scramble(byte[] packet, byte[] key)
    {
        var stream = HMACSHA256.HashData(key, new[] { (byte)'E', packet[0], packet[1], packet[2] });
        for (var i = 0; i < 24; i++) packet[3 + i] ^= stream[i];
    }

    private static byte[] Sign(byte[] packet, byte[] key) => HMACSHA256.HashData(key, new[] { (byte)'S' }.Concat(packet.Take(27)).ToArray());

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
}
