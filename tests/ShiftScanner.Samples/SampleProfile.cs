using ShiftScanner.Core.Profile;

namespace ShiftScanner.Samples;

/// <summary>
/// The profile used by the tests and the generated schedules: an invented person on the layout the
/// app was first built for. Nothing here belongs to a real employee.
/// </summary>
public static class SampleProfile
{
    public const string PrintedName = "Carter, Sam Morgan";
    public const string ShortName = "Sam Carter";

    public static UserProfile Create(string? printedName = null)
    {
        var p = UserProfile.Defaults();
        p.PrintedName = printedName ?? PrintedName;
        p.EmployerLabel = "Corner Market";
        p.Roles.Add(new("060 - Customer Service Representative", "CSR"));
        p.Roles.Add(new("Shift Leader", "Shift Leader"));
        return p;
    }
}

/// <summary>
/// Values that only exist on the developer's own PC, read from <c>fixtures/local.txt</c> (not in git):
/// one <c>key=value</c> per line. Tests on real schedule photos need the real name printed on them;
/// they are skipped when the file or the key is missing.
/// </summary>
public static class LocalFixtures
{
    public static string? Get(string fixturesDir, string key)
    {
        var path = Path.Combine(fixturesDir, "local.txt");
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadAllLines(path))
        {
            var parts = line.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals(key, StringComparison.OrdinalIgnoreCase) && parts[1].Trim().Length > 0)
                return parts[1].Trim();
        }
        return null;
    }
}
