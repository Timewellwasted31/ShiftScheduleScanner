using System.Text.Json;
using System.Text.Json.Serialization;

namespace ShiftScanner.Core.Setup;

public enum ColumnRole { Name, Day, Total, Ignore }

/// <summary>What a filled-in day cell holds.</summary>
public enum CellKind
{
    /// <summary>A time range ("9:00am-6:00pm"), maybe with a role below it.</summary>
    TimeRange,
    /// <summary>A named shift ("Day", "Night", "Swing Shift") whose times the user gave during setup.</summary>
    ShiftName,
    /// <summary>A number of hours ("7.50") with no times; events start at the user's usual start time.</summary>
    Hours,
}

public sealed record TemplateColumn(ColumnRole Role, int? DayIndex = null, string HeaderSample = "");

/// <summary>
/// What a schedule looks like, learned from the user's first (example) photo and confirmed by them.
/// Holds layout only — never anyone's shifts. Later scans use it when the photo alone is ambiguous
/// (a header hidden by a magnet, extra lines at the edge, which number in "03/01" is the day).
/// </summary>
public sealed class ScheduleTemplate
{
    public int Version { get; set; } = 1;
    public DateTime CreatedUtc { get; set; } = DateTime.UtcNow;
    /// <summary>True when a header like "Sun, 03/01" means day 3, month 1.</summary>
    public bool DayFirst { get; set; } = true;
    public DayOfWeek WeekStartsOn { get; set; } = DayOfWeek.Sunday;
    /// <summary>Table columns left to right (only the confirmed table, cut-off parts excluded).</summary>
    public List<TemplateColumn> Columns { get; set; } = new();
    public CellKind CellKind { get; set; } = CellKind.TimeRange;
    /// <summary>Shift cells name a role under the times. When false, a cell with only times is a complete shift.</summary>
    public bool CellsHaveRole { get; set; } = true;
    /// <summary>For <see cref="CellKind.ShiftName"/>: shift name → "7:00am-3:00pm" or "off". Names with no entry are asked about.</summary>
    public Dictionary<string, string> ShiftTimes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Times are written without am/pm ("6:00" to "2:00") and read as daytime shifts.</summary>
    public bool TimesWithoutAmPm { get; set; }
    /// <summary>For <see cref="CellKind.Hours"/>: when shifts start, e.g. "9:00am".</summary>
    public string? UsualStart { get; set; }
    /// <summary>Employee rows seen in the example (for information only).</summary>
    public int ExampleRowCount { get; set; }

    [JsonIgnore] public bool HasTotalColumn => Columns.Any(c => c.Role == ColumnRole.Total);
    [JsonIgnore] public int DayColumnCount => Columns.Count(c => c.Role == ColumnRole.Day);

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static ScheduleTemplate FromJson(string json) => JsonSerializer.Deserialize<ScheduleTemplate>(json, Json)
        ?? throw new InvalidDataException("Empty template");
}
