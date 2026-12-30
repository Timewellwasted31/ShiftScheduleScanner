using ShiftScanner.Core.Model;

namespace ShiftScanner.Samples;

/// <summary>One expected day in my row.</summary>
public sealed record ExpectedDay(DayKind Kind, string? Start = null, string? End = null, string? Role = null, string? Holiday = null)
{
    public TimeOnly? StartTime => Start is null ? null : TimeOnly.Parse(Start);
    public TimeOnly? EndTime => End is null ? null : TimeOnly.Parse(End);
}

/// <summary>How a no-shift day is marked in the generated cell (varied across weeks to exercise every rule).</summary>
public enum OffStyle { T, NA, RequestOff, ColourBlock }

public sealed record ExpectedWeek(string Id, DateOnly Start, ExpectedDay[] Days, decimal NetHours)
{
    /// <summary>Day indexes that carry a green highlight (role still as printed).</summary>
    public int[] GreenHighlight { get; init; } = [];
    /// <summary>Column notes written down a closed column, by day index.</summary>
    public Dictionary<int, string> ColumnNotes { get; init; } = new();
    public override string ToString() => Id;
}

/// <summary>The "Expected results for my row" table from the brief.</summary>
public static class ExpectedWeeks
{
    private const string SL = "Shift Leader";
    private const string CSR = "060 - Customer Service Representative";

    private static ExpectedDay Off => new(DayKind.Off);
    private static ExpectedDay Blank => new(DayKind.Blank);
    private static ExpectedDay Closed(string holiday) => new(DayKind.Closed, Holiday: holiday);
    private static ExpectedDay S(string start, string end, string role, string? holiday = null) => new(DayKind.Shift, start, end, role, holiday);
    private static ExpectedDay Day9(string role) => S("9:00am", "6:00pm", role);
    private static ExpectedDay Late(string role = SL) => S("1:00pm", "9:30pm", role);

    private static DateOnly D(int y, int m, int d) => new(y, m, d);

    public static readonly ExpectedWeek[] All =
    [
        new("week29", D(2026, 10, 11), [S("9:15am", "6:15pm", SL), Blank, Off, Day9(CSR), Day9(CSR), Day9(CSR), Off], 32.00m),
        new("week30", D(2026, 10, 18), [Off, Off, Late(), Late(), Late(), Late(), Late()], 40.00m),
        new("week31", D(2026, 10, 25), [Off, Day9(CSR), Off, Day9(CSR), Late(), Day9(CSR), Day9(CSR)], 40.00m),
        new("week31-revised", D(2026, 10, 25), [Off, Off, Late(), Late(), Late(), Late(), Late()], 40.00m),
        new("week32", D(2026, 11, 1), [Off, Day9(SL), Day9(CSR), Day9(SL), Day9(CSR), Day9(CSR), Off], 40.00m),
        new("week33-revised", D(2026, 11, 8),
            [Off, Off, Late(), S("10:00am", "5:00pm", SL, "Remembrance Day"), Late(), Late(), Late()], 38.50m),
        new("week34", D(2026, 11, 15), [Off, Day9(CSR), Off, Day9(SL), Day9(CSR), Day9(CSR), Day9(SL)], 40.00m),
        new("week35", D(2026, 11, 22), [Off, Day9(CSR), Day9(CSR), Day9(SL), Day9(CSR), Day9(CSR), Off], 40.00m)
            { GreenHighlight = [1] },
        new("week36", D(2026, 11, 29), [Off, Off, Late(), Late(), Late(), Late(), Late()], 40.00m),
        new("week37", D(2026, 12, 6), [Off, Day9(CSR), Off, Day9(CSR), Day9(CSR), Day9(CSR), Day9(CSR)], 40.00m),
        new("week38", D(2026, 12, 13), [Off, Day9(SL), Day9(CSR), Day9(SL), Day9(CSR), Day9(CSR), Off], 40.00m),
        new("week38-revision", D(2026, 12, 13), [Off, Day9(SL), Day9(CSR), Day9(SL), Day9(CSR), Day9(CSR), Off], 40.00m),
        new("week39", D(2026, 12, 20),
            [Off, Off, S("2:00pm", "10:30pm", SL), Late(), S("8:30am", "5:30pm", CSR, "Christmas Eve"),
             Closed("Christmas Day"), Closed("Boxing Day")], 24.00m)
            { ColumnNotes = { [5] = "CHRISTMAS DAY", [6] = "BOXING DAY" } },
        new("week40", D(2026, 12, 27),
            [Off, Day9(CSR), Off, Day9(CSR), S("8:30am", "5:30pm", CSR, "New Year's Eve"), Closed("New Year's Day"), Day9(CSR)], 32.00m)
            { ColumnNotes = { [5] = "NEW YEAR'S DAY" } },
        new("week41", D(2027, 1, 3), [Off, Day9(CSR), Day9(CSR), Day9(CSR), Day9(SL), Day9(CSR), Off], 40.00m)
            { GreenHighlight = [1] },
        new("week42", D(2027, 1, 10), [Off, Off, Late(), Late(), Late(), Late(), Late()], 40.00m),
        new("week43", D(2027, 1, 17), [Off, Day9(CSR), Off, Day9(CSR), Day9(CSR), Day9(CSR), Day9(CSR)], 40.00m),
    ];

    public static ExpectedWeek ById(string id) => All.Single(w => w.Id == id);

    /// <summary>Off marks rotate through every style so each rule is exercised somewhere.</summary>
    public static OffStyle OffStyleFor(ExpectedWeek week, int day) =>
        (OffStyle)((Array.IndexOf(All, week) + day) % 4);

    public static string FormatTime(TimeOnly t) => t.ToString("h:mm", System.Globalization.CultureInfo.InvariantCulture)
                                                  + (t.Hour < 12 ? "am" : "pm");

    /// <summary>Cell text exactly as it is printed (what a perfect OCR read would return).</summary>
    public static string PrintedCellText(ExpectedWeek week, int day) => week.Days[day] switch
    {
        { Kind: DayKind.Shift } d => $"{FormatTime(d.StartTime!.Value)}-{FormatTime(d.EndTime!.Value)}\n" +
                                     (d.Role == CSR ? "060 - Customer Service\nRepresentative" : d.Role),
        { Kind: DayKind.Off } => OffStyleFor(week, day) switch
        {
            OffStyle.T => "T",
            OffStyle.NA => "N/A",
            OffStyle.RequestOff => "Request Off",
            _ => "V\n12:00am-11:59pm",
        },
        _ => "",
    };

    public static string WeekBeginText(DateOnly start) =>
        $"Week Begin: {start.ToString("MMMM", System.Globalization.CultureInfo.InvariantCulture)}-{start:dd}-{start:yy}";

    public static string DayHeaderText(DateOnly date) =>
        $"{date.ToString("ddd", System.Globalization.CultureInfo.InvariantCulture)}, {date:dd}/{date:MM}";

    /// <summary>A clean reading of the week, as the image stage would hand it to the parser.</summary>
    public static WeekReading CleanReading(ExpectedWeek w) => new()
    {
        WeekBeginText = WeekBeginText(w.Start),
        DayHeaders = Enumerable.Range(0, 7).Select(i => (string?)DayHeaderText(w.Start.AddDays(i))).ToArray(),
        Cells = Enumerable.Range(0, 7).Select(i => new CellReading(PrintedCellText(w, i))
        {
            Hints = new CellHints
            {
                HasInk = PrintedCellText(w, i).Length > 0,
                GreenHighlight = w.GreenHighlight.Contains(i),
                ColouredBlock = w.Days[i].Kind == DayKind.Off && OffStyleFor(w, i) == OffStyle.ColourBlock,
                Handwritten = w.Days[i].Kind == DayKind.Off && OffStyleFor(w, i) is OffStyle.T or OffStyle.NA,
            },
        }).ToArray(),
        ColumnNotes = Enumerable.Range(0, 7).Select(i => w.ColumnNotes.GetValueOrDefault(i)).ToArray(),
        NetHoursCell = new CellReading(w.NetHours.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)),
    };
}
