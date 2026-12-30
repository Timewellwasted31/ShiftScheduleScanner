using ShiftScanner.Core.Profile;

namespace ShiftScanner.Core.Setup;

/// <summary>
/// Where the user's settings live, all on the device: profile.json (who and how) and template.json
/// (what the schedule looks like). On the phone the folder is the app's private data directory.
/// </summary>
public sealed class AppConfig(string folder)
{
    public string Folder { get; } = folder;
    public string ProfilePath => Path.Combine(Folder, "profile.json");
    public string TemplatePath => Path.Combine(Folder, "template.json");
    public string PreviewPath => Path.Combine(Folder, "setup_preview.png");

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ShiftScheduleScanner");

    public static AppConfig Default() => new(DefaultFolder);

    public bool IsSetUp => File.Exists(ProfilePath) && File.Exists(TemplatePath);

    public UserProfile? LoadProfile() => File.Exists(ProfilePath) ? UserProfile.Load(ProfilePath) : null;
    public ScheduleTemplate? LoadTemplate() => File.Exists(TemplatePath) ? ScheduleTemplate.FromJson(File.ReadAllText(TemplatePath)) : null;

    public void Save(UserProfile profile)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(ProfilePath, profile.ToJson());
    }

    public void Save(ScheduleTemplate template)
    {
        Directory.CreateDirectory(Folder);
        File.WriteAllText(TemplatePath, template.ToJson());
    }

    /// <summary>A new profile with the defaults that aren't personal (time zone from this device).</summary>
    public static UserProfile NewProfile(string printedName, string employer)
    {
        var p = UserProfile.Defaults();   // roles are learned from the user's own example row during setup
        p.PrintedName = printedName;
        p.EmployerLabel = employer;
        p.TimeZoneId = LocalIanaTimeZone();
        return p;
    }

    public static string LocalIanaTimeZone()
    {
        var id = TimeZoneInfo.Local.Id;
        if (TimeZoneInfo.TryConvertWindowsIdToIanaId(id, out var iana)) return iana;
        return id;
    }
}
