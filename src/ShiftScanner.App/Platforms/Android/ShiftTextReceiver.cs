using Android.App;
using Android.Content;
using Android.Provider;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Setup;
using ShiftScanner.Core.Sharing;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.App;

/// <summary>
/// Picks up an incoming text that carries a week of shifts (the "SS2:" code a coworker's Shift Scanner
/// writes) and stores that week. Every other text is ignored unread: nothing about it is kept or shown.
/// Works only after the user allows "receive SMS" on the Show my code screen.
/// </summary>
[BroadcastReceiver(Enabled = true, Exported = true, Permission = "android.permission.BROADCAST_SMS")]
[IntentFilter(["android.provider.Telephony.SMS_RECEIVED"])]
public sealed class ShiftTextReceiver : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        try
        {
            if (context is null || intent is null) return;
            var parts = Telephony.Sms.Intents.GetMessagesFromIntent(intent);
            if (parts is null || parts.Length == 0) return;
            var body = string.Concat(parts.Select(p => p.MessageBody ?? ""));   // a long text arrives in pieces
            if (!ShiftPacket.HasCode(body)) return;

            var files = context.FilesDir!.AbsolutePath;   // the same folder AppState uses
            var profile = new AppConfig(Path.Combine(files, "config")).LoadProfile();
            if (profile is null) return;   // not set up: nobody to show the week to
            // Only a text locked with this user's own key is accepted; anything else is dropped.
            var packet = ShiftPacket.TryDecode(body, profile.ShareKey);
            if (packet.Outcome != ShiftPacket.Outcome.Ok) return;
            var week = ShiftPacket.ToWeek(packet.WeekStart, packet.Days, profile, parts[0].OriginatingAddress);
            if (new WeekStore(Path.Combine(files, "weeks")).SaveReceived(week, DateTime.Now) is not null)
                AppState.RaiseWeeksChanged();
        }
        catch (Exception) { /* a text that can't be used is left alone */ }
    }
}
