using OpenCvSharp;
using ShiftScanner.Core.Ocr;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Setup;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.App.Services;

/// <summary>Everything the setup screens share, plus the saved configuration.</summary>
public sealed class AppState
{
    public static AppState Current { get; } = new();

    public AppConfig Config { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "config"));
    /// <summary>Weeks scanned so far (the user's own row only), kept in the app's private folder.</summary>
    public WeekStore Weeks { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "weeks"));
    /// <summary>Coworkers' shift times from the scanned schedules, when the profile asks for them.</summary>
    public CoworkerStore Coworkers { get; } = new(Path.Combine(FileSystem.AppDataDirectory, "coworkers.bin"));
    public UserProfile? Profile { get; set; }
    public ScheduleTemplate? Template { get; set; }

    /// <summary>The other rows of the last scan being read after the user's own week is already on screen.</summary>
    public Task CoworkerTask { get; private set; } = Task.CompletedTask;
    public DateOnly? CoworkerWeekBeingRead { get; private set; }

    /// <summary>Reads and stores the coworkers' rows of a finished scan in the background.</summary>
    public void StartCoworkerRead(ShiftScanner.Core.Scanning.ScheduleScanner scanner, ShiftScanner.Core.Scanning.ScanResult scan, SavedWeek saved)
    {
        var week = scan.Week.WeekStart;
        var keepAll = Profile!.KeepCoworkerShifts;
        var followers = Profile.Followers.ToList();
        // People who will be texted what is read get the same two-read standard as the user's own row.
        bool IsFollower(string printed) => followers.Any(f => ShiftScanner.Core.Parsing.NameMatcher.Score(f.Name, printed) >= ShiftScanner.Core.Parsing.NameMatcher.Threshold);
        CoworkerWeekBeingRead = week;
        CoworkerTask = Task.Run(() =>
        {
            try
            {
                var rows = scanner.ReadCoworkers(scan, default, keepAll ? null : IsFollower, IsFollower);
                Coworkers.Save(week, rows);
                saved.TextReadyFor = followers.Select(f => f.Phone).ToList();
                Weeks.Save(saved);
            }
            catch (Exception) { /* the user's own week is already saved; coworkers are optional */ }
            finally { CoworkerWeekBeingRead = null; }
        });
    }

    // Setup in progress
    public string? PhotoPath { get; set; }
    public Mat? Photo { get; set; }
    public SetupProposal? Proposal { get; set; }
    public SetupAnalyzer? Analyzer { get; set; }

    /// <summary>Raised (on any thread) when a week arrives by text, so an open home screen can show it.</summary>
    public static event Action? WeeksChanged;
    public static void RaiseWeeksChanged() => WeeksChanged?.Invoke();

    private IOcrEngine? _ocr;
    private readonly SemaphoreSlim _ocrLock = new(1, 1);

    public void Load()
    {
        Profile = Config.LoadProfile();
        Template = Config.LoadTemplate();
    }

    public bool IsSetUp => Profile is not null && Template is not null;

    /// <summary>The text reader, created once. The English model is copied out of the app package on first use.</summary>
    public async Task<IOcrEngine> GetOcrAsync()
    {
        await _ocrLock.WaitAsync();
        try
        {
            if (_ocr is not null) return _ocr;
            var folder = Path.Combine(FileSystem.AppDataDirectory, "tessdata");
            var file = Path.Combine(folder, "eng.traineddata");
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(folder);
                await using var src = await FileSystem.OpenAppPackageFileAsync("eng.traineddata");
                await using var dst = File.Create(file + ".tmp");
                await src.CopyToAsync(dst);
                dst.Close();
                File.Move(file + ".tmp", file, overwrite: true);
            }
            _ocr = new AndroidOcrEngine(folder);
            return _ocr;
        }
        finally { _ocrLock.Release(); }
    }

    /// <summary>Copies a picked or captured photo into app storage and loads it (EXIF rotation applied).</summary>
    public async Task<bool> UsePhotoAsync(FileResult file)
    {
        var path = Path.Combine(FileSystem.CacheDirectory, "example" + Path.GetExtension(file.FileName));
        await using (var src = await file.OpenReadAsync())
        await using (var dst = File.Create(path))
            await src.CopyToAsync(dst);
        if (CoworkerTask.IsCompleted) Photo?.Dispose();   // a background read may still be using the last photo
        Photo = Cv2.ImRead(path, ImreadModes.Color);
        PhotoPath = path;
        return !Photo.Empty();
    }

    /// <summary>Lossless, for pictures with hard edges (the share code).</summary>
    public static ImageSource ToPng(Mat mat)
    {
        Cv2.ImEncode(".png", mat, out var bytes);
        return ImageSource.FromStream(() => new MemoryStream(bytes));
    }

    public static ImageSource ToImage(Mat mat)
    {
        Cv2.ImEncode(".jpg", mat, out var bytes, new ImageEncodingParam(ImwriteFlags.JpegQuality, 88));
        return ImageSource.FromStream(() => new MemoryStream(bytes));
    }
}
