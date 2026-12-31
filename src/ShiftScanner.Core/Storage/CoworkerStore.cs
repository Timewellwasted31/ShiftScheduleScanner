using System.Text;

namespace ShiftScanner.Core.Storage;

/// <summary>One coworker's day: a shift, nothing, or something printed that couldn't be read as a shift.</summary>
public readonly record struct CoworkerDay(TimeOnly? Start, TimeOnly? End, bool Unread = false)
{
    public static CoworkerDay None => default;
    public static CoworkerDay Unreadable => new(null, null, true);
    public bool IsShift => Start is not null && End is not null;
}

/// <summary>One coworker's week: the printed name and seven days in the schedule's own order.</summary>
public sealed record CoworkerRow(string Name, CoworkerDay[] Days);

/// <summary>
/// Coworkers' shifts, kept on the device in one small binary file. Each name is stored once however
/// many weeks it appears in; a person's week is a name number plus three bytes per day (start and end
/// as minutes of the day, twelve bits each). A week of thirty people is about 700 bytes.
/// Only times are kept: no roles, notes or photo.
/// </summary>
public sealed class CoworkerStore(string path)
{
    private const uint Magic = 0x31435353;        // "SSC1"
    private const int NoShift = 0xFFF, Unread = 0xFFE;
    private SortedDictionary<DateOnly, List<CoworkerRow>>? _weeks;

    public string FilePath { get; } = path;
    public long SizeBytes => File.Exists(FilePath) ? new FileInfo(FilePath).Length : 0;

    public IReadOnlyList<DateOnly> Weeks() => All().Keys.ToList();
    public IReadOnlyList<CoworkerRow> Load(DateOnly weekStart) => All().TryGetValue(weekStart, out var rows) ? rows : [];

    /// <summary>Stores (or replaces) one week.</summary>
    public void Save(DateOnly weekStart, IReadOnlyList<CoworkerRow> rows)
    {
        if (rows.Any(r => r.Days.Length != 7)) throw new ArgumentException("Each row needs seven days.", nameof(rows));
        All()[weekStart] = rows.ToList();
        Write();
    }

    public void Delete(DateOnly weekStart)
    {
        if (All().Remove(weekStart)) Write();
    }

    /// <summary>Removes everything stored about coworkers.</summary>
    public void Clear()
    {
        _weeks = new();
        if (File.Exists(FilePath)) File.Delete(FilePath);
    }

    private SortedDictionary<DateOnly, List<CoworkerRow>> All()
    {
        if (_weeks is not null) return _weeks;
        _weeks = new();
        if (!File.Exists(FilePath)) return _weeks;
        try
        {
            using var r = new BinaryReader(File.OpenRead(FilePath), Encoding.UTF8);
            if (r.ReadUInt32() != Magic) return _weeks;
            var names = new string[r.Read7BitEncodedInt()];
            for (var i = 0; i < names.Length; i++) names[i] = r.ReadString();
            var weekCount = r.Read7BitEncodedInt();
            for (var w = 0; w < weekCount; w++)
            {
                var start = DateOnly.FromDayNumber(r.ReadInt32());
                var rows = new List<CoworkerRow>(r.Read7BitEncodedInt());
                for (var i = rows.Capacity; i > 0; i--)
                {
                    var name = names[r.Read7BitEncodedInt()];
                    var days = new CoworkerDay[7];
                    for (var d = 0; d < 7; d++)
                    {
                        int b0 = r.ReadByte(), b1 = r.ReadByte(), b2 = r.ReadByte();
                        days[d] = Unpack(b0 << 4 | b1 >> 4, (b1 & 0xF) << 8 | b2);
                    }
                    rows.Add(new CoworkerRow(name, days));
                }
                _weeks[start] = rows;
            }
        }
        catch (Exception ex) when (ex is IOException or IndexOutOfRangeException or FormatException)
        {
            _weeks = new();   // a damaged file is treated as empty; the next scan rewrites it
        }
        return _weeks;
    }

    private void Write()
    {
        var weeks = All();
        var names = weeks.Values.SelectMany(rows => rows.Select(r => r.Name)).Distinct(StringComparer.Ordinal).ToList();
        var index = names.Select((n, i) => (n, i)).ToDictionary(x => x.n, x => x.i, StringComparer.Ordinal);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        var temp = FilePath + ".tmp";
        using (var w = new BinaryWriter(File.Create(temp), Encoding.UTF8))
        {
            w.Write(Magic);
            w.Write7BitEncodedInt(names.Count);
            foreach (var n in names) w.Write(n);
            w.Write7BitEncodedInt(weeks.Count);
            foreach (var (start, rows) in weeks)
            {
                w.Write(start.DayNumber);
                w.Write7BitEncodedInt(rows.Count);
                foreach (var row in rows)
                {
                    w.Write7BitEncodedInt(index[row.Name]);
                    foreach (var d in row.Days)
                    {
                        var (a, b) = Pack(d);
                        w.Write((byte)(a >> 4));
                        w.Write((byte)((a & 0xF) << 4 | b >> 8));
                        w.Write((byte)(b & 0xFF));
                    }
                }
            }
        }
        File.Move(temp, FilePath, overwrite: true);
    }

    private static (int Start, int End) Pack(CoworkerDay d) =>
        d.IsShift ? (Minutes(d.Start!.Value), Minutes(d.End!.Value)) : d.Unread ? (Unread, Unread) : (NoShift, NoShift);

    private static CoworkerDay Unpack(int start, int end) =>
        start == Unread ? CoworkerDay.Unreadable
        : start >= 1440 || end >= 1440 ? CoworkerDay.None
        : new CoworkerDay(Time(start), Time(end));

    private static int Minutes(TimeOnly t) => t.Hour * 60 + t.Minute;
    private static TimeOnly Time(int minutes) => new(minutes / 60, minutes % 60);
}
