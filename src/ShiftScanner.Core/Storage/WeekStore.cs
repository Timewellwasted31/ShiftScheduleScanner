using System.Text.Json;
using System.Text.Json.Serialization;
using ShiftScanner.Core.Model;

namespace ShiftScanner.Core.Storage;

/// <summary>One scanned week as kept on the device: the user's own row only, plus where it went in the calendar.</summary>
public sealed class SavedWeek
{
    public required WeekResult Week { get; set; }
    public DateTime ScannedAt { get; set; } = DateTime.Now;
    /// <summary>Calendar the shifts were added to, if any.</summary>
    public string? CalendarId { get; set; }
    public string? CalendarName { get; set; }
    public DateTime? AddedToCalendarAt { get; set; }
    /// <summary>Calendar event id per day ("yyyy-MM-dd"), so a re-scan replaces its own events and nothing else.</summary>
    public Dictionary<string, long> EventIds { get; set; } = new();
    /// <summary>The same for iPhone, whose calendar gives each event a text identifier.</summary>
    public Dictionary<string, string> EventRefs { get; set; } = new();
    [JsonIgnore] public int EventCount => EventIds.Count + EventRefs.Count;
    /// <summary>
    /// Phone numbers of the followers whose rows were read to the careful standard in this scan. Only
    /// they are offered a text for this week; someone added later needs the week scanned again.
    /// </summary>
    public List<string> TextReadyFor { get; set; } = new();

    /// <summary>True when this week arrived by text from a coworker's scan instead of the user's own photo.</summary>
    public bool ReceivedByText { get; set; }

    [JsonIgnore] public int ShiftCount => Week.Days.Count(d => d.Kind == DayKind.Shift);
    [JsonIgnore] public bool InCalendar => AddedToCalendarAt is not null;
}

/// <summary>
/// The scanned weeks, one small JSON file per week start, in the app's private folder. Scanning the
/// same week again replaces the stored reading but keeps its calendar links, so the old events can be
/// replaced rather than duplicated.
/// </summary>
public sealed class WeekStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    public string Folder { get; } = folder;

    private string PathFor(DateOnly weekStart) => Path.Combine(Folder, $"week-{weekStart:yyyy-MM-dd}.json");

    public SavedWeek? Load(DateOnly weekStart)
    {
        var path = PathFor(weekStart);
        if (!File.Exists(path)) return null;
        try { return JsonSerializer.Deserialize<SavedWeek>(File.ReadAllText(path), Json); }
        catch (JsonException) { return null; }
    }

    /// <summary>Stores a newly read week. Calendar links from an earlier scan of the same week are carried over.</summary>
    public SavedWeek Save(WeekResult week, DateTime scannedAt)
    {
        var earlier = Load(week.WeekStart);
        var saved = new SavedWeek
        {
            Week = week, ScannedAt = scannedAt,
            CalendarId = earlier?.CalendarId, CalendarName = earlier?.CalendarName,
            EventIds = earlier?.EventIds ?? new(),
            EventRefs = earlier?.EventRefs ?? new(),
            // A changed reading is not "in the calendar" until the user adds it again.
            AddedToCalendarAt = earlier is not null && SameShifts(earlier.Week, week) ? earlier.AddedToCalendarAt : null,
        };
        Save(saved);
        return saved;
    }

    /// <summary>
    /// Stores a week that arrived by text. The user's own scan of the same week is never replaced by a
    /// text (returns null); a newer text replaces an older one and keeps its calendar links.
    /// </summary>
    public SavedWeek? SaveReceived(WeekResult week, DateTime receivedAt)
    {
        if (Load(week.WeekStart) is { ReceivedByText: false }) return null;
        var saved = Save(week, receivedAt);
        saved.ReceivedByText = true;
        Save(saved);
        return saved;
    }

    public void Save(SavedWeek saved)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(PathFor(saved.Week.WeekStart), JsonSerializer.Serialize(saved, Json));
    }

    /// <summary>Most recent weeks first (by the week's own date).</summary>
    public IReadOnlyList<SavedWeek> Recent(int count = 8)
    {
        if (!Directory.Exists(Folder)) return [];
        return Directory.GetFiles(Folder, "week-*.json").OrderDescending().Take(count)
            .Select(f => DateOnly.TryParseExact(Path.GetFileNameWithoutExtension(f)[5..], "yyyy-MM-dd", out var d) ? Load(d) : null)
            .Where(w => w is not null).Select(w => w!).ToList();
    }

    public void Delete(DateOnly weekStart)
    {
        var path = PathFor(weekStart);
        if (File.Exists(path)) File.Delete(path);
        DeletePictures(weekStart);
    }

    // ---- pictures of the cells that need the user's decision ----
    // Only the user's own cell for a day the reader would not decide, so the question can show what was
    // printed. Kept as plain pixels (every build can write those) and removed once the day is decided.

    private const int PictureWidth = 480;
    private string PictureFor(DateOnly weekStart, int day) => Path.Combine(Folder, $"cell-{weekStart:yyyy-MM-dd}-{day}.pix");

    /// <summary>Keeps the cell pictures of the days that still need a decision; drops any others for that week.</summary>
    public void KeepPictures(WeekResult week, IReadOnlyList<OpenCvSharp.Mat> dayCrops)
    {
        DeletePictures(week.WeekStart);
        Directory.CreateDirectory(Folder);
        for (var d = 0; d < week.Days.Count && d < dayCrops.Count && d < 7; d++)
        {
            var crop = dayCrops[d];
            if (week.Days[d].Kind != DayKind.Unresolved || crop.Empty() || crop.Width < 4 || crop.Height < 4) continue;
            using var bgr = new OpenCvSharp.Mat();
            if (crop.Channels() == 1) OpenCvSharp.Cv2.CvtColor(crop, bgr, OpenCvSharp.ColorConversionCodes.GRAY2BGR);
            else if (crop.Channels() == 4) OpenCvSharp.Cv2.CvtColor(crop, bgr, OpenCvSharp.ColorConversionCodes.BGRA2BGR);
            else crop.CopyTo(bgr);
            using var small = new OpenCvSharp.Mat();
            if (bgr.Width > PictureWidth)
                OpenCvSharp.Cv2.Resize(bgr, small, new OpenCvSharp.Size(PictureWidth, Math.Max(1, bgr.Height * PictureWidth / bgr.Width)), 0, 0, OpenCvSharp.InterpolationFlags.Area);
            else bgr.CopyTo(small);
            var pixels = new byte[small.Width * small.Height * 3];
            for (var y = 0; y < small.Height; y++)
                System.Runtime.InteropServices.Marshal.Copy(small.Ptr(y), pixels, y * small.Width * 3, small.Width * 3);
            using var file = File.Create(PictureFor(week.WeekStart, d));
            using var writer = new BinaryWriter(file);
            writer.Write(small.Width);
            writer.Write(small.Height);
            writer.Write(pixels);
        }
    }

    /// <summary>The kept picture of one day's cell (blue, green, red bytes per pixel), or null.</summary>
    public (int Width, int Height, byte[] Bgr)? LoadPicture(DateOnly weekStart, int day)
    {
        var path = PictureFor(weekStart, day);
        if (!File.Exists(path)) return null;
        try
        {
            using var reader = new BinaryReader(File.OpenRead(path));
            int w = reader.ReadInt32(), h = reader.ReadInt32();
            if (w is < 1 or > 4096 || h is < 1 or > 4096) return null;
            var pixels = reader.ReadBytes(w * h * 3);
            return pixels.Length == w * h * 3 ? (w, h, pixels) : null;
        }
        catch (IOException) { return null; }
    }

    public void DeletePicture(DateOnly weekStart, int day)
    {
        var path = PictureFor(weekStart, day);
        if (File.Exists(path)) File.Delete(path);
    }

    public void DeletePictures(DateOnly weekStart)
    {
        if (!Directory.Exists(Folder)) return;
        foreach (var path in Directory.GetFiles(Folder, $"cell-{weekStart:yyyy-MM-dd}-*.pix")) File.Delete(path);
    }

    public static bool SameShifts(WeekResult a, WeekResult b) =>
        a.Days.Count == b.Days.Count &&
        a.Days.Zip(b.Days).All(p => p.First.Date == p.Second.Date && p.First.Kind == p.Second.Kind && p.First.Start == p.Second.Start &&
                                    p.First.End == p.Second.End && p.First.PrintedRole == p.Second.PrintedRole);
}
