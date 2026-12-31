namespace ShiftScanner.Core.Setup;

/// <summary>Version arithmetic for the update check; the request itself is made by the app.</summary>
public static class UpdateCheck
{
    /// <summary>The version in a release address such as ".../releases/tag/v0.4.0", or null.</summary>
    public static Version? VersionFromTagUrl(string? url)
    {
        var text = url ?? "";
        var at = text.LastIndexOf("/tag/", StringComparison.OrdinalIgnoreCase);
        if (at < 0) return null;
        var tag = text[(at + 5)..].Split('?', '#', '/')[0].TrimStart('v', 'V');
        var digits = new string(tag.TakeWhile(c => char.IsDigit(c) || c == '.').ToArray()).Trim('.');
        return digits.Contains('.') && Version.TryParse(digits, out var v) ? v : null;
    }

    /// <summary>True when <paramref name="latest"/> is a later version than the installed one.</summary>
    public static bool IsNewer(string? installed, Version? latest)
    {
        if (latest is null || !Version.TryParse(installed, out var mine)) return false;
        Version Three(Version v) => new(v.Major, v.Minor, Math.Max(0, v.Build));
        return Three(latest) > Three(mine);
    }
}
