using EventKit;
using Foundation;
using ShiftScanner.Core.Calendar;
using ShiftScanner.Core.Storage;
using UIKit;

namespace ShiftScanner.App.Services;

/// <summary>
/// Writes shifts into the iPhone's calendar store (EventKit), which the Calendar app and other calendar
/// apps show. Same contract as the Android service: only events this app added are ever changed, and if
/// the chosen calendar belongs to an online account it is the phone's own sync that carries them there.
/// </summary>
public static class CalendarService
{
    private const string LocalName = "Shift Scanner";
    private static readonly EKEventStore Store = new();

    public static async Task<bool> EnsurePermissionAsync()
    {
        if (await HasPermissionAsync()) return true;
        try
        {
            if (UIDevice.CurrentDevice.CheckSystemVersion(17, 0))
                return (await Store.RequestFullAccessToEventsAsync()).Item1;
            return (await Store.RequestAccessAsync(EKEntityType.Event)).Item1;
        }
        catch (NSErrorException) { return false; }
    }

    public static Task<bool> HasPermissionAsync()
    {
        var status = EKEventStore.GetAuthorizationStatus(EKEntityType.Event);
        // "Authorized" is the same value iOS 17 calls full access: the app can read back and replace its own events.
        return Task.FromResult(status == EKAuthorizationStatus.Authorized);
    }

    /// <summary>Calendars the user can add events to.</summary>
    public static List<PhoneCalendar> List() =>
        Store.GetCalendars(EKEntityType.Event)
             .Where(c => c.AllowsContentModifications)
             .Select(ToPhone)
             .OrderBy(c => c.OnThisPhoneOnly ? 1 : 0).ThenBy(c => c.Account).ThenBy(c => c.Name).ToList();

    private static PhoneCalendar ToPhone(EKCalendar c) =>
        new(c.CalendarIdentifier, c.Title ?? "Calendar", c.Source?.Title ?? "", c.Source?.SourceType.ToString() ?? "");

    /// <summary>
    /// The app's own calendar that stays on the phone; created on first use. An iPhone that syncs its
    /// calendars with iCloud may offer no on-phone store, in which case this fails with a clear message.
    /// </summary>
    public static PhoneCalendar EnsureLocalCalendar()
    {
        if (List().FirstOrDefault(c => c.Name == LocalName && c.OnThisPhoneOnly) is { } existing) return existing;
        var local = Store.Sources.FirstOrDefault(s => s.SourceType == EKSourceType.Local)
            ?? throw new InvalidOperationException("This iPhone keeps its calendars in an online account and offers no on-phone calendar. Pick one of the listed calendars instead.");
        var calendar = EKCalendar.Create(EKEntityType.Event, Store);
        calendar.Title = LocalName;
        calendar.Source = local;
        if (!Store.SaveCalendar(calendar, true, out var error))
            throw new InvalidOperationException(error?.LocalizedDescription ?? "The phone refused to create a calendar.");
        return ToPhone(calendar);
    }

    public static bool Exists(string calendarId) => List().Any(c => c.Id == calendarId);

    /// <summary>
    /// Puts a week's shifts into the calendar. Events this app added for the same week earlier are removed
    /// first, so a re-scan or a revised schedule replaces them; nothing else in the calendar is touched.
    /// </summary>
    public static int Write(SavedWeek saved, IReadOnlyList<PlannedEvent> events, PhoneCalendar calendar, string timeZoneId)
    {
        Remove(saved);
        var target = Store.GetCalendar(calendar.Id) ?? throw new InvalidOperationException("That calendar isn't on this phone any more.");
        var zone = NSTimeZone.FromName(timeZoneId);
        foreach (var e in events)
        {
            var item = EKEvent.FromStore(Store);
            item.Calendar = target;
            item.Title = e.Title;
            item.Notes = e.Description;
            item.StartDate = (NSDate)e.Start.UtcDateTime;
            item.EndDate = (NSDate)e.End.UtcDateTime;
            if (zone is not null) item.TimeZone = zone;
            item.Availability = EKEventAvailability.Busy;
            foreach (var minutes in e.ReminderMinutes)
                item.AddAlarm(EKAlarm.FromTimeInterval(-minutes * 60.0));
            if (!Store.SaveEvent(item, EKSpan.ThisEvent, false, out _)) continue;
            saved.EventRefs[e.Date.ToString("yyyy-MM-dd")] = item.EventIdentifier;
        }
        Store.Commit(out _);
        saved.CalendarId = calendar.Id;
        saved.CalendarName = calendar.Name;
        saved.AddedToCalendarAt = DateTime.Now;
        return saved.EventRefs.Count;
    }

    /// <summary>Removes the events this app added for a week.</summary>
    public static void Remove(SavedWeek saved)
    {
        foreach (var id in saved.EventRefs.Values)
            if (Store.EventFromIdentifier(id) is { } item)
                Store.RemoveEvent(item, EKSpan.ThisEvent, false, out _);
        Store.Commit(out _);
        saved.EventRefs.Clear();
        saved.AddedToCalendarAt = null;
    }
}
