using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShiftScanner.Core.Profile;

/// <summary>Every personal value lives here. Nothing personal is hard-coded elsewhere.</summary>
public sealed class UserProfile
{
    /// <summary>Name exactly as printed on the schedule, "Last, First Middle". Codes in brackets are ignored.</summary>
    public string PrintedName { get; set; } = "";
    public string EmployerLabel { get; set; } = "";
    /// <summary>Placeholders: {employer}, {role}. A holiday tag is appended as " [Holiday]".</summary>
    public string EventTitlePattern { get; set; } = "{employer} Shift – {role}";
    /// <summary>Printed role → short label. Roles not listed keep their printed text.</summary>
    public List<RoleMapping> Roles { get; set; } = new();
    /// <summary>Platform calendar id, chosen from the phone's list (Milestone 3).</summary>
    public string? TargetCalendarId { get; set; }
    /// <summary>That calendar's name as shown to the user ("My calendar", an account name).</summary>
    public string? TargetCalendarName { get; set; }
    /// <summary>Reminders a set amount of time before each shift starts.</summary>
    public List<TimeSpan> Reminders { get; set; } = new();
    /// <summary>Reminders at a clock time, on the day of the shift or some days before it.</summary>
    public List<ClockReminder> ClockReminders { get; set; } = new();
    public string ShowAs { get; set; } = "busy";
    public string TimeZoneId { get; set; } = "America/Toronto";
    public List<string> NoShiftMarks { get; set; } = new();
    public BreakRule BreakRule { get; set; } = BreakRule.Default;
    public bool ConflictCheck { get; set; } = true;
    /// <summary>Also read and keep coworkers' shift times from each scanned schedule (on the device only).</summary>
    public bool KeepCoworkerShifts { get; set; } = true;
    /// <summary>Ask the project's release page once a day whether a newer version exists (the app's only use of the internet).</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>The user's own mobile number, only used to make the code a coworker scans to text them their shifts.</summary>
    public string? MyPhone { get; set; }
    /// <summary>
    /// The user's own key (base64, 16 random bytes), made on this device. It goes into their code; only
    /// texts locked with it are accepted. Making a new one ends every earlier subscription.
    /// </summary>
    public string? ShareKey { get; set; }
    /// <summary>Coworkers who showed their code and asked to be texted their shifts after each scan.</summary>
    public List<Sharing.Follower> Followers { get; set; } = new();
    /// <summary>Role that a green highlight hints at. The printed role always wins.</summary>
    public string HighlightRole { get; set; } = "Shift Leader";
    /// <summary>Fixed-date holiday names used to tag shifts and recognise closed-day writing.</summary>
    public List<HolidayName> Holidays { get; set; } = new();
    /// <summary>Fields read below this confidence are flagged.</summary>
    public double MinConfidence { get; set; } = 0.50;

    /// <summary>Starting values that aren't personal. Name, employer and roles come from the user's setup.</summary>
    public static UserProfile Defaults() => new()
    {
        Reminders = { TimeSpan.FromDays(1), TimeSpan.FromHours(1) },
        NoShiftMarks = { "T", "N/A", "", "Request Off", "Off" },
        Holidays =
        {
            new(1, 1, "New Year's Day"),
            new(7, 1, "Canada Day"),
            new(11, 11, "Remembrance Day"),
            new(12, 24, "Christmas Eve"),
            new(12, 25, "Christmas Day"),
            new(12, 26, "Boxing Day"),
            new(12, 31, "New Year's Eve"),
        },
    };

    [JsonIgnore] public TimeZoneInfo TimeZone => TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId);

    public string? HolidayOn(DateOnly date) =>
        Holidays.FirstOrDefault(h => h.Month == date.Month && h.Day == date.Day)?.Name;

    public string LabelFor(string printedRole) =>
        Roles.FirstOrDefault(r => string.Equals(r.Printed, printedRole, StringComparison.OrdinalIgnoreCase))?.Label
        ?? printedRole;

    public string EventTitle(string printedRole, string? holiday)
    {
        var title = EventTitlePattern.Replace("{employer}", EmployerLabel).Replace("{role}", LabelFor(printedRole));
        return holiday is null ? title : $"{title} [{holiday}]";
    }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static UserProfile FromJson(string json) => JsonSerializer.Deserialize<UserProfile>(json, Json)
        ?? throw new InvalidDataException("Empty profile");
    public static UserProfile Load(string path) => FromJson(File.ReadAllText(path));
}

public sealed record RoleMapping(string Printed, string Label);
/// <summary>"8:00 PM, the day before": <paramref name="DaysBefore"/> 0 is the day of the shift.</summary>
public sealed record ClockReminder(int DaysBefore, TimeOnly Time);
public sealed record HolidayName(int Month, int Day, string Name);

/// <summary>
/// Unpaid break by shift length: the largest tier whose MinHours the shift reaches applies.
/// Default from the brief: 9h → 8 paid, 8.5h → 8, 7h → 6.5.
/// </summary>
public sealed class BreakRule
{
    public List<BreakTier> Tiers { get; set; } = new();

    public static BreakRule Default => new()
    {
        Tiers = { new(9.0, 1.0), new(7.0, 0.5) },
    };

    public decimal PaidHours(double lengthHours)
    {
        var tier = Tiers.OrderByDescending(t => t.MinHours).FirstOrDefault(t => lengthHours >= t.MinHours - 1e-9);
        return (decimal)Math.Round(lengthHours - (tier?.UnpaidHours ?? 0), 2);
    }
}

public sealed record BreakTier(double MinHours, double UnpaidHours);
