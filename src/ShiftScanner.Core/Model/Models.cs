namespace ShiftScanner.Core.Model;

/// <summary>What a single day cell in my row turned out to be.</summary>
public enum DayKind
{
    /// <summary>A printed shift was read.</summary>
    Shift,
    /// <summary>A no-shift mark (T, N/A, Request Off, coloured all-day block).</summary>
    Off,
    /// <summary>Nothing in the cell.</summary>
    Blank,
    /// <summary>The store is closed (holiday written down the column).</summary>
    Closed,
    /// <summary>Could not be decided; needs the user. Never auto-accepted.</summary>
    Unresolved,
}

public enum FlagSeverity { Info, Warning, NeedsDecision }

public enum FlagCode
{
    LowConfidence,
    StrikeThrough,          // printed shift with a handwritten line through it: keep or drop
    HandwrittenTime,        // time written into an empty cell: editable, never auto-accepted
    HighlightRoleMismatch,  // green highlight but the printed role is not Shift Leader
    NoteOutsideGrid,        // e.g. store hours above a holiday column
    CutOff,                 // row/column cut off at the photo edge
    ReadsDisagree,          // two independent reads of a cell gave different times
    DateMismatch,           // week start disagrees with a column header
    DateRebuilt,            // a header was unreadable (magnet) and was rebuilt from the week start
    NetHoursMismatch,       // flags the whole week
    NetHoursUnreadable,
    InvalidTimeRange,       // end not after start, etc.
    UnrecognizedMark,       // ink present but no rule matched
    LayoutMismatch,         // the photo doesn't look like the layout saved at setup
    Blurry,                 // the photo is out of focus
    RowNotFound,
    HeaderUnreadable,
    UnknownRole,
}

public sealed record Flag(FlagCode Code, FlagSeverity Severity, string Message, int? DayIndex = null);

/// <summary>Raw text of one cell as read by OCR, plus image hints from the mark classifier.</summary>
public sealed record CellReading(string Text, double Confidence = 1.0)
{
    public CellHints Hints { get; init; } = new();
    /// <summary>An independent second read of the same cell, if one was made.</summary>
    public string? AltText { get; init; }
    public static CellReading Empty => new("");
}

/// <summary>Visual cues the image stage found in a cell. Text rules still decide; hints only add flags.</summary>
public sealed record CellHints
{
    public bool GreenHighlight { get; init; }
    /// <summary>A large coloured (non-green) block, e.g. a Request Off code block.</summary>
    public bool ColouredBlock { get; init; }
    public bool StrikeThrough { get; init; }
    /// <summary>Ink that looks handwritten (large/irregular strokes), as opposed to printed text.</summary>
    public bool Handwritten { get; init; }
    /// <summary>Ink present in the cell at all.</summary>
    public bool HasInk { get; init; }
    public bool CutOff { get; init; }
    /// <summary>Ink shaped like a handwritten "T" (bar on top, one stem below).</summary>
    public bool TMark { get; init; }
    /// <summary>The only ink is short dashes ("---"): no shift.</summary>
    public bool DashesOnly { get; init; }
    /// <summary>Ink shaped like a handwritten "N/A" (a slash with ink either side).</summary>
    public bool NaMark { get; init; }
}

/// <summary>Everything the parser needs for one week, independent of how it was read.</summary>
public sealed record WeekReading
{
    /// <summary>The "Week Begin: October-11-26" line (may be null if hidden).</summary>
    public string? WeekBeginText { get; init; }
    /// <summary>Seven column headers like "Wed, 14/10"; null entries are unreadable.</summary>
    public string?[] DayHeaders { get; init; } = new string?[7];
    /// <summary>Seven day cells from my row.</summary>
    public CellReading[] Cells { get; init; } = Enumerable.Repeat(CellReading.Empty, 7).ToArray();
    /// <summary>Column-wide handwriting per day, e.g. a holiday name written down the column.</summary>
    public string?[] ColumnNotes { get; init; } = new string?[7];
    /// <summary>Writing outside the grid (above the header etc.), per day where it can be attributed.</summary>
    public string?[] OutsideNotes { get; init; } = new string?[7];
    public CellReading? NetHoursCell { get; init; }
}

public sealed record DayResult
{
    public required DateOnly Date { get; init; }
    public required DayKind Kind { get; init; }
    public TimeOnly? Start { get; init; }
    public TimeOnly? End { get; init; }
    /// <summary>Role as printed (normalized to the canonical printed form, e.g. "Shift Leader").</summary>
    public string? PrintedRole { get; init; }
    /// <summary>Short label from the profile's role mapping, e.g. "CSR".</summary>
    public string? RoleLabel { get; init; }
    public string? HolidayName { get; init; }
    public double Confidence { get; init; } = 1.0;
    public string RawText { get; init; } = "";
    public List<string> Notes { get; init; } = new();

    /// <summary>The shift runs past midnight (only for named shifts whose times the user gave).</summary>
    public bool EndsNextDay { get; init; }

    public double LengthHours => Start is { } s && End is { } e
        ? (EndsNextDay ? 24 - (s - e).TotalHours : (e - s).TotalHours) : 0;
}

public sealed record WeekResult
{
    public required DateOnly WeekStart { get; init; }
    public required IReadOnlyList<DayResult> Days { get; init; }
    public decimal? PrintedNetHours { get; init; }
    public decimal CalculatedNetHours { get; init; }
    public List<Flag> Flags { get; init; } = new();
    public int Revision { get; init; } = 1;

    public bool NeedsReview => Flags.Any(f => f.Severity != FlagSeverity.Info);
}
