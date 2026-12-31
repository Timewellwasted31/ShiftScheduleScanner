using ShiftScanner.Core.Setup;

namespace ShiftScanner.App.Services;

/// <summary>
/// The one thing the app goes online for: asking the project's public release page which version is
/// newest. The request carries nothing about the user or the phone beyond what any web request does
/// (no name, no schedule, no identifier), and nothing is downloaded by the app; an update is offered
/// as a link that opens in the phone's browser.
/// </summary>
public static class UpdateService
{
    public const string LatestUrl = "https://github.com/Timewellwasted31/ShiftScheduleScanner/releases/latest";
    public const string DownloadUrl = LatestUrl + "/download/ShiftScanner.apk";
    private const string LastCheckKey = "update.lastCheck", LatestKey = "update.latest";

    public static string Installed => AppInfo.Current.VersionString;

    /// <summary>The release page carries the Android build; other platforms update through their own install route.</summary>
    public static bool Supported => DeviceInfo.Current.Platform == DevicePlatform.Android;

    /// <summary>The newer version found by the last check, or null when the installed one is current.</summary>
    public static Version? Available =>
        !Supported ? null : Version.TryParse(Preferences.Default.Get(LatestKey, ""), out var v) && UpdateCheck.IsNewer(Installed, v) ? v : null;

    /// <summary>Checks at most once a day. Returns true when the answer changed what <see cref="Available"/> says.</summary>
    public static async Task<bool> CheckIfDueAsync()
    {
        if (!Supported) return false;
        var last = new DateTime(Preferences.Default.Get(LastCheckKey, 0L), DateTimeKind.Utc);
        if (DateTime.UtcNow - last < TimeSpan.FromHours(24)) return false;
        var before = Available;
        await CheckNowAsync();
        return Available != before;
    }

    /// <summary>Asks now. Returns the newest published version, or null when it couldn't be reached.</summary>
    public static async Task<Version?> CheckNowAsync()
    {
        try
        {
            // The "latest" address answers with a redirect to the newest release's own address, which ends in its version.
            using var handler = new HttpClientHandler { AllowAutoRedirect = false };
            using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ShiftScanner");
            using var response = await http.GetAsync(LatestUrl, HttpCompletionOption.ResponseHeadersRead);
            var latest = UpdateCheck.VersionFromTagUrl(response.Headers.Location?.ToString());
            if (latest is null) return null;
            Preferences.Default.Set(LatestKey, latest.ToString());
            Preferences.Default.Set(LastCheckKey, DateTime.UtcNow.Ticks);
            return latest;
        }
        catch (Exception) { return null; }   // offline, timed out: try again another day
    }

    public static Task OpenDownloadAsync() => Launcher.Default.OpenAsync(new Uri(DownloadUrl));
}
