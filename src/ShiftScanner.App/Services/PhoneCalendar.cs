namespace ShiftScanner.App.Services;

/// <summary>A calendar on this phone that the app may write to.</summary>
/// <param name="AccountType">Android: the account type ("LOCAL", "com.google", …). iPhone: the source kind ("Local", "CalDav", "Exchange", …).</param>
public sealed record PhoneCalendar(string Id, string Name, string Account, string AccountType)
{
    public bool OnThisPhoneOnly => AccountType.Contains("local", StringComparison.OrdinalIgnoreCase);
    public string Where => OnThisPhoneOnly ? "On this phone only"
        : AccountType.Contains("google", StringComparison.OrdinalIgnoreCase) ? $"Google · {Account}"
        : AccountType.Contains("samsung", StringComparison.OrdinalIgnoreCase) ? $"Samsung · {Account}"
        : Account;
}
