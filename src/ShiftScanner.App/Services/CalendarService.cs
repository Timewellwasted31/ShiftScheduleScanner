using Android.Content;
using Android.Provider;
using ShiftScanner.Core.Calendar;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.App.Services;

/// <summary>Permission to be handed incoming texts as they arrive (not to read stored ones, and not to send).</summary>
public sealed class ReceiveSmsPermission : Permissions.BasePlatformPermission
{
    public override (string androidPermission, bool isRuntime)[] RequiredPermissions => [(Android.Manifest.Permission.ReceiveSms, true)];
}

/// <summary>A calendar on this phone that the app may write to.</summary>
public sealed record PhoneCalendar(string Id, string Name, string Account, string AccountType)
{
    public bool OnThisPhoneOnly => AccountType == CalendarContract.AccountTypeLocal || AccountType.Contains("local", StringComparison.OrdinalIgnoreCase);
    public string Where => OnThisPhoneOnly ? "On this phone only"
        : AccountType.Contains("google", StringComparison.OrdinalIgnoreCase) ? $"Google · {Account}"
        : AccountType.Contains("samsung", StringComparison.OrdinalIgnoreCase) ? $"Samsung · {Account}"
        : Account;
}

/// <summary>
/// Writes shifts into the phone's own calendar storage, which Samsung Calendar, Google Calendar and
/// other calendar apps all show. The app never sends shifts anywhere itself: if the chosen calendar belongs to
/// an online account, it is the phone's own account sync that carries the events there.
/// </summary>
public static class CalendarService
{
    private const string LocalAccount = "Shift Scanner";
    private const string LocalName = "Shift Scanner (this phone only)";
    private static ContentResolver Resolver => Android.App.Application.Context.ContentResolver!;

    public static async Task<bool> EnsurePermissionAsync()
    {
        var read = await Permissions.CheckStatusAsync<Permissions.CalendarRead>();
        if (read != PermissionStatus.Granted) read = await Permissions.RequestAsync<Permissions.CalendarRead>();
        var write = await Permissions.CheckStatusAsync<Permissions.CalendarWrite>();
        if (write != PermissionStatus.Granted) write = await Permissions.RequestAsync<Permissions.CalendarWrite>();
        return read == PermissionStatus.Granted && write == PermissionStatus.Granted;
    }

    public static async Task<bool> HasPermissionAsync() =>
        await Permissions.CheckStatusAsync<Permissions.CalendarRead>() == PermissionStatus.Granted &&
        await Permissions.CheckStatusAsync<Permissions.CalendarWrite>() == PermissionStatus.Granted;

    /// <summary>Calendars the user can add events to.</summary>
    public static List<PhoneCalendar> List()
    {
        var found = new List<PhoneCalendar>();
        string[] columns = ["_id", "calendar_displayName", "account_name", "account_type", "calendar_access_level"];
        using var cursor = Resolver.Query(CalendarContract.Calendars.ContentUri!, columns, null, null, null);
        while (cursor is not null && cursor.MoveToNext())
        {
            if (cursor.GetInt(4) < 500) continue;   // below "contributor": read-only (holidays, birthdays)
            found.Add(new PhoneCalendar(cursor.GetLong(0).ToString(), cursor.GetString(1) ?? "Calendar", cursor.GetString(2) ?? "", cursor.GetString(3) ?? ""));
        }
        return found.OrderBy(c => c.OnThisPhoneOnly ? 1 : 0).ThenBy(c => c.Account).ThenBy(c => c.Name).ToList();
    }

    /// <summary>The app's own calendar that never leaves the phone; created on first use.</summary>
    public static PhoneCalendar EnsureLocalCalendar()
    {
        if (List().FirstOrDefault(c => c.Account == LocalAccount && c.OnThisPhoneOnly) is { } existing) return existing;
        var uri = CalendarContract.Calendars.ContentUri!.BuildUpon()!
            .AppendQueryParameter("caller_is_syncadapter", "true")!
            .AppendQueryParameter("account_name", LocalAccount)!
            .AppendQueryParameter("account_type", CalendarContract.AccountTypeLocal)!.Build()!;
        var values = new ContentValues();
        values.Put("account_name", LocalAccount);
        values.Put("account_type", CalendarContract.AccountTypeLocal);
        values.Put("name", LocalName);
        values.Put("calendar_displayName", LocalName);
        values.Put("calendar_color", unchecked((int)0xFF2E5E4E));
        values.Put("calendar_access_level", 700);   // owner
        values.Put("ownerAccount", LocalAccount);
        values.Put("visible", 1);
        values.Put("sync_events", 1);
        values.Put("calendar_timezone", TimeZoneInfo.Local.Id);
        var created = Resolver.Insert(uri, values) ?? throw new InvalidOperationException("The phone refused to create a calendar.");
        return new PhoneCalendar(ContentUris.ParseId(created).ToString(), LocalName, LocalAccount, CalendarContract.AccountTypeLocal);
    }

    public static bool Exists(string calendarId) => List().Any(c => c.Id == calendarId);

    /// <summary>
    /// Puts a week's shifts into the calendar. Events this app added for the same week earlier are removed
    /// first, so a re-scan or a revised schedule replaces them; nothing else in the calendar is touched.
    /// </summary>
    public static int Write(SavedWeek saved, IReadOnlyList<PlannedEvent> events, PhoneCalendar calendar, string timeZoneId)
    {
        Remove(saved);
        foreach (var e in events)
        {
            var values = new ContentValues();
            values.Put("calendar_id", long.Parse(calendar.Id));
            values.Put("title", e.Title);
            values.Put("description", e.Description);
            values.Put("dtstart", e.Start.ToUnixTimeMilliseconds());
            values.Put("dtend", e.End.ToUnixTimeMilliseconds());
            values.Put("eventTimezone", timeZoneId);
            values.Put("availability", 0);   // busy
            values.Put("hasAlarm", e.ReminderMinutes.Count > 0 ? 1 : 0);
            var created = Resolver.Insert(CalendarContract.Events.ContentUri!, values);
            if (created is null) continue;
            var id = ContentUris.ParseId(created);
            saved.EventIds[e.Date.ToString("yyyy-MM-dd")] = id;
            foreach (var minutes in e.ReminderMinutes)
            {
                var r = new ContentValues();
                r.Put("event_id", id);
                r.Put("minutes", minutes);
                r.Put("method", 1);   // notification
                Resolver.Insert(CalendarContract.Reminders.ContentUri!, r);
            }
        }
        saved.CalendarId = calendar.Id;
        saved.CalendarName = calendar.Name;
        saved.AddedToCalendarAt = DateTime.Now;
        return saved.EventIds.Count;
    }

    /// <summary>Removes the events this app added for a week.</summary>
    public static void Remove(SavedWeek saved)
    {
        foreach (var id in saved.EventIds.Values)
            Resolver.Delete(ContentUris.WithAppendedId(CalendarContract.Events.ContentUri!, id), null, null);
        saved.EventIds.Clear();
        saved.AddedToCalendarAt = null;
    }
}
