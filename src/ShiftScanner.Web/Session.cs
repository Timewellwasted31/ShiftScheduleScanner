using System.Globalization;
using System.Text.Json;
using OpenCvSharp;
using ShiftScanner.Core.Calendar;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;
using ShiftScanner.Core.Setup;
using ShiftScanner.Core.Sharing;
using ShiftScanner.Core.Storage;

namespace ShiftScanner.Web;

/// <summary>
/// Everything the web page asks for: the same setup, scanning and storage as the phone app, with each
/// screen's content returned as plain data for the page to draw. Runs inside the browser; files live in
/// the runtime's in-memory folder and the page copies them to the browser's own storage.
/// </summary>
internal sealed partial class Session
{
    public const string Root = "/data";
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private readonly AppConfig _config = new(Root + "/config");
    private readonly WeekStore _weeks = new(Root + "/weeks");
    private CoworkerStore _coworkers = new(Root + "/coworkers.bin");
    private readonly BrowserOcr _ocr = new();
    private UserProfile? _profile;
    private ScheduleTemplate? _template;
    private Mat? _photo;
    private SetupAnalyzer? _analyzer;
    private SetupProposal? _proposal;
    private bool _justSetUp;

    /// <summary>The picture that goes with the last answer (RGBA), collected by the page right after it.</summary>
    public byte[]? Image { get; private set; }

    public void Load()
    {
        _profile = _config.LoadProfile();
        _template = _config.LoadTemplate();
        _coworkers = new CoworkerStore(Root + "/coworkers.bin");
    }

    public void SetPhoto(byte[] rgba, int width, int height)
    {
        var mat = new Mat();
        using (var src = Mat.FromPixelData(height, width, MatType.CV_8UC4, rgba)) Cv2.CvtColor(src, mat, ColorConversionCodes.RGBA2BGR);
        if (_job is null) _photo?.Dispose();
        _photo = mat;
    }

    private static string Clock(TimeOnly? t) => t?.ToString("h:mm tt", Inv) ?? "";
    private static string Span(DayResult d) => $"{Clock(d.Start)} – {Clock(d.End)}{(d.EndsNextDay ? " (next day)" : "")}";
    private static string First(string printed) =>
        printed.Contains(',') ? printed[(printed.IndexOf(',') + 1)..].Trim().Split(' ')[0] : printed.Split(' ')[0];
    private static DateOnly Day(JsonElement a, string name) => DateOnly.ParseExact(a.GetProperty(name).GetString()!, "yyyy-MM-dd", Inv);
    private static string? Str(JsonElement a, string name) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static int? Int(JsonElement a, string name) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)Math.Round(v.GetDouble()) : null;
    private static double? Num(JsonElement a, string name) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    public object Run(string command, JsonElement a)
    {
        Image = null;
        return command switch
        {
            "start" => new { setUp = _profile is not null && _template is not null },
            "home" => Home(),
            "profile" => ProfileGet(),
            "profileSave" => ProfileSave(a),
            "zones" => Zones(Str(a, "q") ?? ""),
            "setupRead" => SetupRead(),
            "confirm" => Confirm(Int(a, "index") ?? 0),
            "confirmAct" => ConfirmAct(a),
            "confirmBack" => ConfirmBack(Int(a, "index") ?? 0),
            "setupWeek" => new { week = WeekView(_proposal!.ExampleWeek!, setup: true, null) },
            "setupSave" => SetupSave(),
            "scan" => Scan(),
            "coworkerStep" => CoworkerStep(),
            "week" => _weeks.Load(Day(a, "week")) is { } w ? new { week = WeekView(w.Week, false, w) } : new { week = (object?)null },
            "decide" => Decide(Day(a, "week"), Int(a, "day") ?? 0),
            "decideAct" => DecideAct(a),
            "ics" => Ics(Day(a, "week")),
            "weekDelete" => WeekDelete(Day(a, "week")),
            "coworkers" => CoworkersView(Day(a, "week"), Str(a, "day")),
            "settings" => Settings(),
            "settingsKeep" => SettingsKeep(a.GetProperty("on").GetBoolean()),
            "coworkersClear" => CoworkersClear(),
            "myCode" => MyCode(Str(a, "phone")),
            "newKey" => NewKey(),
            "paste" => Paste(Str(a, "text") ?? ""),
            "followers" => Followers(),
            "followerRemove" => FollowerRemove(Str(a, "phone") ?? ""),
            "followerScan" => FollowerScan(),
            "followerAdd" => FollowerAdd(a),
            "qr" => new { qr = Qr(Str(a, "text") ?? "") },
            _ => throw new InvalidOperationException("Unknown request: " + command),
        };
    }

    // ---- home ----

    private object Home()
    {
        var profile = _profile!;
        var weeks = _weeks.Recent(8);
        var now = DateTimeOffset.Now;
        object? next = null;
        if (NextShift.Find(weeks.Select(w => w.Week), profile, now) is { } shift)
        {
            var d = shift.Day;
            var role = d.PrintedRole is { } pr ? profile.LabelFor(pr) : null;
            var inWeek = weeks.FirstOrDefault(w => w.Week.Days.Any(x => x.Date == d.Date));
            next = new
            {
                head = shift.OnNow(now) ? "YOUR SHIFT · ON NOW" : "YOUR NEXT SHIFT",
                date = d.Date.ToString("dddd, MMM d", Inv),
                times = Span(d),
                sub = (role ?? profile.EmployerLabel) + (d.HolidayName is { } h ? $" · {h}" : ""),
                countdown = NextShift.When(shift, now),
                week = inWeek?.Week.WeekStart.ToString("yyyy-MM-dd", Inv),
                day = d.Date.ToString("yyyy-MM-dd", Inv),
            };
        }
        var justSetUp = _justSetUp;
        _justSetUp = false;
        return new
        {
            first = First(profile.PrintedName),
            justSetUp,
            next,
            noWeeks = weeks.Count == 0,
            weeks = weeks.Select(w =>
            {
                var needsLook = w.Week.NeedsReview && w.Week.Flags.Any(f => f.Severity == FlagSeverity.NeedsDecision);
                var (status, tone) = w.InCalendar ? ("Calendar file made", "ok") : needsLook ? ("Needs a look", "warn") : ("Not in calendar", "plain");
                return new
                {
                    week = w.Week.WeekStart.ToString("yyyy-MM-dd", Inv),
                    title = $"Week of {w.Week.WeekStart.ToString("MMM d, yyyy", Inv)}",
                    sub = $"{w.ShiftCount} shift(s) · {w.Week.CalculatedNetHours.ToString("0.##", Inv)} h · {(w.ReceivedByText ? "by text" : "scanned")} {w.ScannedAt.ToString("MMM d", Inv)}",
                    status, tone,
                };
            }).ToList(),
        };
    }

    // ---- profile ----

    private static string[] SplitName(string printed)
    {
        var parts = new[] { "", "", "", "" };
        printed = printed.Trim();
        if (printed.Length == 0) return parts;
        string[] Words(string t) => t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string[] given;
        if (printed.Contains(','))
        {
            var i = printed.IndexOf(',');
            parts[3] = printed[..i].Trim();
            given = Words(printed[(i + 1)..]);
        }
        else
        {
            var w = Words(printed);
            if (w.Length > 1) parts[3] = w[^1];
            given = w.Length > 1 ? w[..^1] : w;
        }
        if (given.Length > 0) parts[0] = given[0];
        if (given.Length > 1) parts[1] = given[1];
        if (given.Length > 2) parts[2] = string.Join(' ', given[2..]);
        return parts;
    }

    private object ProfileGet()
    {
        var n = SplitName(_profile?.PrintedName ?? "");
        var before = _profile?.Reminders ?? [TimeSpan.FromDays(1), TimeSpan.FromHours(1)];
        var clock = _profile?.ClockReminders ?? [];
        return new
        {
            first = n[0], second = n[1], third = n[2], last = n[3],
            employer = _profile?.EmployerLabel is { Length: > 0 } e && e != "Work" ? e : "",
            before = before.Select(t => t.TotalMinutes).ToList(),
            clock = clock.Select(c => new { days = c.DaysBefore, time = c.Time.ToString("HH:mm", Inv) }).ToList(),
            timeZone = _profile?.TimeZoneId ?? AppConfig.LocalIanaTimeZone(),
        };
    }

    private object ProfileSave(JsonElement a)
    {
        string T(string name) => (Str(a, name) ?? "").Trim();
        if (T("first").Count(char.IsLetter) < 1 || T("last").Count(char.IsLetter) < 1)
            return new { error = "Enter your first and last name so I can find your row." };
        var given = string.Join(' ', new[] { T("first"), T("second"), T("third") }.Where(x => x.Length > 0));
        var printed = $"{T("last")}, {given}";
        var p = _profile ?? AppConfig.NewProfile(printed, "");
        p.PrintedName = printed;
        p.EmployerLabel = T("employer").Length == 0 ? "Work" : T("employer");
        p.TimeZoneId = T("timeZone").Length == 0 ? AppConfig.LocalIanaTimeZone() : T("timeZone");
        p.Reminders = a.GetProperty("before").EnumerateArray().Select(m => TimeSpan.FromMinutes(m.GetDouble())).Distinct().OrderDescending().ToList();
        p.ClockReminders = a.GetProperty("clock").EnumerateArray()
            .Select(c => new ClockReminder(c.GetProperty("days").GetInt32(), TimeOnly.ParseExact(c.GetProperty("time").GetString()!, "HH:mm", Inv)))
            .Distinct().OrderByDescending(c => c.DaysBefore).ThenBy(c => c.Time).ToList();
        _profile = p;
        if (a.TryGetProperty("edit", out var edit) && edit.ValueKind == JsonValueKind.True) _config.Save(p);
        return new { ok = true };
    }

    private static List<(string Id, string Text)>? _zones;

    private static object Zones(string query)
    {
        if (_zones is null)
        {
            var now = DateTime.UtcNow;
            var here = TimeZoneInfo.Local.GetUtcOffset(now);
            static string Offset(TimeSpan o) => $"{(o < TimeSpan.Zero ? "−" : "+")}{Math.Abs(o.Hours):00}:{Math.Abs(o.Minutes):00}";
            _zones = TimeZoneInfo.GetSystemTimeZones()
                .Select(z => (Zone: (z.Id, Text: $"{z.Id.Replace('_', ' ')}   (UTC{Offset(z.GetUtcOffset(now))})"), Near: z.GetUtcOffset(now) == here))
                .OrderByDescending(z => z.Near).ThenBy(z => z.Zone.Id, StringComparer.OrdinalIgnoreCase).Select(z => z.Zone).ToList();
        }
        var q = query.Trim().Replace(' ', '_');
        var hits = q.Length == 0 ? _zones : _zones.Where(z => z.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
        const int shown = 40;
        return new
        {
            zones = hits.Take(shown).Select(z => new { id = z.Id, text = z.Text }).ToList(),
            more = hits.Count == 0 ? "No time zone matches that." : hits.Count > shown ? $"Showing {shown} of {hits.Count}. Type a city to narrow it down." : "",
        };
    }

    // ---- reading a photo ----

    private object SetupRead()
    {
        try
        {
            _analyzer?.Forget();
            _analyzer = new SetupAnalyzer(_profile!, _ocr);
            _proposal = _analyzer.Analyze(_photo!);
            _pickRow = false;
            return new { ok = true };
        }
        catch (Exception ex) when (ex is SetupException or InvalidDataException)
        {
            return new { error = ex.Message, title = "Can't use this photo" };
        }
    }

    private object SetupSave()
    {
        var p = _proposal!;
        _template = p.BuildTemplate();
        _config.Save(_profile!);
        _config.Save(_template);
        if (p.ExampleWeek is { Days.Count: 7 } week) _weeks.Save(week, DateTime.Now);   // the example is a real week: keep it
        _analyzer?.Forget();   // nothing read from other rows outlives setup
        _analyzer = null;
        _proposal = null;
        _justSetUp = true;
        return new { ok = true };
    }

    private object Scan()
    {
        try
        {
            EndJob();
            var scanner = new ScheduleScanner(_profile!, _ocr, _template);
            var result = scanner.Scan(_photo!, DateOnly.FromDateTime(DateTime.Today));
            // A week that was read is kept in the history; a photo that couldn't be read is only shown.
            var saved = result.Week.Days.Count == 7 ? _weeks.Save(result.Week, DateTime.Now) : null;
            if (saved is not null) _weeks.KeepPictures(result.Week, result.RowCrops);   // only cells that need the user's decision
            if (saved is not null && (_profile!.KeepCoworkerShifts || _profile.Followers.Count > 0)) StartJob(scanner, result, saved);
            else Release(result);
            return new { week = WeekView(result.Week, false, saved), coworkers = _job is not null };
        }
        catch (Exception ex) when (ex is SetupException or InvalidDataException)
        {
            return new { error = ex.Message, title = "Can't use this photo" };
        }
    }

    private static void Release(ScanResult scan)
    {
        scan.FlatPage?.Dispose();
        scan.HMask?.Dispose();
        scan.VMask?.Dispose();
        foreach (var m in scan.RowCrops) m.Dispose();
    }

    // ---- coworkers' rows, read one row per request so the page stays usable ----

    private sealed class Job
    {
        public required ScheduleScanner Scanner;
        public required ScanResult Scan;
        public required SavedWeek Saved;
        public required List<Follower> Followers;
        public bool KeepAll;
        public int Index;
        public int Total = -1;
        public List<CoworkerRow> Rows = new();
    }

    private Job? _job;

    private void StartJob(ScheduleScanner scanner, ScanResult scan, SavedWeek saved) =>
        _job = new Job { Scanner = scanner, Scan = scan, Saved = saved, Followers = _profile!.Followers.ToList(), KeepAll = _profile.KeepCoworkerShifts };

    private void EndJob()
    {
        if (_job is null) return;
        Release(_job.Scan);
        _job = null;
    }

    private object CoworkerStep()
    {
        if (_job is not { } job) return new { done = true, index = 0, total = 0 };
        // People who will be texted what is read get the same two-read standard as the user's own row.
        bool IsFollower(string printed) => job.Followers.Any(f => NameMatcher.Score(f.Name, printed) >= NameMatcher.Threshold);
        try
        {
            var seen = 0;
            var rows = job.Scanner.ReadCoworkers(job.Scan, default,
                name => seen++ == job.Index && (job.KeepAll || IsFollower(name)), IsFollower);
            job.Rows.AddRange(rows);
            job.Total = seen;
            job.Index++;
            if (job.Index < job.Total) return new { done = false, index = job.Index, total = job.Total };
            _coworkers.Save(job.Scan.Week.WeekStart, job.Rows);
            job.Saved.TextReadyFor = job.Followers.Select(f => f.Phone).ToList();
            _weeks.Save(job.Saved);
        }
        catch (Exception) { /* the user's own week is already saved; coworkers are optional */ }
        var total = Math.Max(job.Total, 0);
        EndJob();
        return new { done = true, index = total, total };
    }

    // ---- a week ----

    private object WeekView(WeekResult week, bool setup, SavedWeek? saved)
    {
        var profile = _profile!;
        var flags = week.Flags.Where(f => f.Severity != FlagSeverity.Info).ToList();
        var total = week.PrintedNetHours is { } ph
            ? $"Printed total {ph.ToString("0.##", Inv)} h · I count {week.CalculatedNetHours.ToString("0.##", Inv)} h"
            : $"I count {week.CalculatedNetHours.ToString("0.##", Inv)} h";
        var shifts = CalendarPlanner.Plan(week, profile).Count;
        var held = CalendarPlanner.HeldBack(week);
        object? calendar = null, coworkers = null;
        if (!setup && saved is not null)
        {
            calendar = new
            {
                made = saved.InCalendar,
                heading = saved.InCalendar ? "✓ Calendar file made" : "Calendar",
                text = saved.InCalendar ? $"A calendar file for this week was made {saved.AddedToCalendarAt?.ToString("MMM d, h:mm tt", Inv)}. Opening it again updates the same shifts."
                    : shifts == 0 ? "This week has no shifts to add."
                    : $"{shifts} shift(s) ready. The file opens in your phone's calendar, where you confirm adding them.",
                held = held.Count > 0 ? $"{string.Join(", ", held.Select(d => d.ToString("ddd", Inv)))} need{(held.Count == 1 ? "s" : "")} a look and won't be added." : null,
                shifts,
            };
            if (profile.KeepCoworkerShifts || profile.Followers.Count > 0)
            {
                var reading = _job is { } j && j.Scan.Week.WeekStart == week.WeekStart;
                var rows = _coworkers.Load(week.WeekStart);
                var texts = new List<object>();
                foreach (var f in reading ? [] : profile.Followers)
                {
                    var first = First(f.Name);
                    if (ShiftPacket.KeyBytes(f.Key) is null) texts.Add(new { note = $"{first}'s code has no key. Remove them in Profile and scan their code again." });
                    else if (!saved.TextReadyFor.Contains(f.Phone)) texts.Add(new { note = $"{first} was added after this week was scanned. Scan it again to text them." });
                    else if (ShiftMessage.RowFor(f, rows) is not { } row) texts.Add(new { note = $"{f.Name} isn't on this schedule, so there is nothing to text." });
                    else texts.Add(new { label = $"Text {first} their shifts", phone = f.Phone, body = ShiftMessage.Compose(week.WeekStart, row, f.Key) });
                }
                coworkers = new
                {
                    reading,
                    text = reading ? "Reading the other rows in the background…"
                        : rows.Count == 0 ? "No coworker shifts are stored for this week."
                        : !profile.KeepCoworkerShifts ? "Only the people you text were read."
                        : $"{rows.Count} people · {rows.Sum(r => r.Days.Count(d => d.IsShift))} shifts stored on this device. Tap to see who's working.",
                    open = !reading && profile.KeepCoworkerShifts && rows.Count > 0,
                    texts,
                };
            }
        }
        return new
        {
            setup,
            saved = saved is not null,
            week = week.WeekStart.ToString("yyyy-MM-dd", Inv),
            title = setup ? "Here's your week" : week.Days.Count > 0 ? $"Week of {week.WeekStart.ToString("MMM d", Inv)}" : "Couldn't read this photo",
            lead = setup ? "As I read it from your photo. If it's right, I'll remember how to read your schedule." : total,
            total,
            days = week.Days.Select(d =>
            {
                var (what, tone) = d.Kind switch
                {
                    DayKind.Shift => (Span(d), "text"),
                    DayKind.Off => ("Off", "muted"),
                    DayKind.Blank => ("—", "muted"),
                    DayKind.Closed => ($"Closed{(d.HolidayName is null ? "" : $" · {d.HolidayName}")}", "muted"),
                    _ => ("Needs a look", "warn"),
                };
                return new
                {
                    decide = d.Kind == DayKind.Unresolved && !setup && saved is not null,
                    dow = d.Date.ToString("ddd", Inv), date = d.Date.ToString("MMM d", Inv), what, tone,
                    role = d.Kind == DayKind.Shift && d.PrintedRole is { } pr ? profile.LabelFor(pr) : "",
                };
            }).ToList(),
            flagsOk = flags.Count == 0,
            flagNote = flags.Count > 0 ? null : saved?.ReceivedByText == true
                ? "Sent by text from a coworker's photo of the schedule. The posted schedule is the one that counts."
                : "The printed total matches the shifts I read.",
            flags = flags.Take(8).Select(f => (f.DayIndex is { } i && i < week.Days.Count ? $"{week.Days[i].Date.ToString("ddd", Inv)}: " : "") + f.Message).ToList(),
            calendar, coworkers,
            // Days waiting for the user's answer, and the words for the way in.
            pending = !setup && saved is not null ? WeekDecision.Pending(week) : [],
            pendingText = !setup && saved is not null && WeekDecision.Pending(week) is { Count: > 0 } open
                ? $"Tap to decide {string.Join(", ", open.Select(i => week.Days[i].Date.ToString("ddd", Inv)))}  ›" : null,
        };
    }

    // ---- a day the reader would not decide ----

    private object Decide(DateOnly weekStart, int dayIndex)
    {
        if (_weeks.Load(weekStart) is not { } saved || dayIndex < 0 || dayIndex >= saved.Week.Days.Count) return new { error = "That week isn't stored any more." };
        var week = saved.Week;
        var day = week.Days[dayIndex];
        var pending = WeekDecision.Pending(week);
        var flags = week.Flags.Where(f => f.DayIndex == dayIndex && f.Severity != FlagSeverity.Info).Select(f => f.Message).ToList();
        if (flags.Count == 0) flags.Add("This day could not be read clearly.");
        var printedRole = WeekDecision.PrintedRoleText(day);
        object? image = null;
        if (_weeks.LoadPicture(weekStart, dayIndex) is { } p)
        {
            // Stored blue-green-red; the page draws red-green-blue with an opacity byte.
            var rgba = new byte[p.Width * p.Height * 4];
            for (int i = 0, o = 0; i < p.Bgr.Length; i += 3, o += 4)
            {
                rgba[o] = p.Bgr[i + 2]; rgba[o + 1] = p.Bgr[i + 1]; rgba[o + 2] = p.Bgr[i]; rgba[o + 3] = 255;
            }
            Image = rgba;
            image = new { width = p.Width, height = p.Height };
        }
        return new
        {
            week = weekStart.ToString("yyyy-MM-dd", Inv), day = dayIndex,
            label = pending.Count > 1 && pending.ToList().IndexOf(dayIndex) >= 0 ? $"NEEDS A LOOK · {pending.ToList().IndexOf(dayIndex) + 1} OF {pending.Count}" : "NEEDS A LOOK",
            title = $"What's on {day.Date.ToString("dddd, MMM d", Inv)}?",
            image,
            caption = $"{day.Date.ToString("dddd", Inv)} in your row, from your photo",
            noPicture = saved.ReceivedByText ? "This week came by text, so there is no photo of it. Check the posted schedule."
                : "The picture of this cell isn't kept any more. Check the posted schedule, or scan the week again.",
            flags,
            read = string.IsNullOrWhiteSpace(day.RawText) ? null
                : "I read: \"" + string.Join(" / ", day.RawText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) + "\"",
            timesNote = day.Start is null ? "I couldn't read the times. Set them from the schedule." : "These are the times I read. Change them if they're wrong.",
            start = (day.Start ?? new TimeOnly(9, 0)).ToString("HH:mm", Inv),
            end = (day.End ?? new TimeOnly(17, 0)).ToString("HH:mm", Inv),
            role = printedRole ?? "",
            remember = printedRole is not null && week.Flags.Any(f => f.DayIndex == dayIndex && f.Code == FlagCode.UnknownRole)
                ? $"Remember \"{printedRole}\" as a role, so it isn't asked again"
                  + (WeekDecision.SameRoleOnly(week, dayIndex) is { Count: > 0 } also
                      ? $". This also settles {string.Join(", ", also.Select(i => week.Days[i].Date.ToString("ddd", Inv)))}, which wait{(also.Count == 1 ? "s" : "")} only on this role." : "")
                : null,
        };
    }

    private object DecideAct(JsonElement a)
    {
        var weekStart = Day(a, "week");
        var dayIndex = Int(a, "day") ?? -1;
        if (_weeks.Load(weekStart) is not { } saved || dayIndex < 0 || dayIndex >= saved.Week.Days.Count) return new { error = "That week isn't stored any more." };
        var week = saved.Week;
        var profile = _profile!;
        WeekResult decided;
        if (Str(a, "kind") == "off") decided = WeekDecision.Off(week, dayIndex, profile, _template);
        else
        {
            if (!TimeOnly.TryParseExact(Str(a, "start"), "HH:mm", Inv, System.Globalization.DateTimeStyles.None, out var from) ||
                !TimeOnly.TryParseExact(Str(a, "end"), "HH:mm", Inv, System.Globalization.DateTimeStyles.None, out var to))
                return new { error = "Set the start and end times from the schedule.", title = "Shift times" };
            if (from == to) return new { error = "The start and end are the same. Set the times from the schedule.", title = "Shift times" };
            var typed = (Str(a, "role") ?? "").Trim();
            var roleName = typed;
            var printedRole = WeekDecision.PrintedRoleText(week.Days[dayIndex]);
            var unknown = printedRole is not null && week.Flags.Any(f => f.DayIndex == dayIndex && f.Code == FlagCode.UnknownRole);
            var learned = unknown && typed.Length > 0 && a.TryGetProperty("remember", out var r) && r.ValueKind == JsonValueKind.True;
            var also = learned ? WeekDecision.SameRoleOnly(week, dayIndex) : [];
            if (learned)
            {
                // Learned the same way setup learns a role: the printed text, and the short name to show.
                profile.Roles.RemoveAll(m => string.Equals(m.Printed, printedRole, StringComparison.OrdinalIgnoreCase));
                profile.Roles.Add(new RoleMapping(printedRole!, typed));
                _config.Save(profile);
                roleName = printedRole!;
            }
            decided = WeekDecision.Shift(week, dayIndex, from, to, roleName, profile, _template);
            decided = WeekDecision.SettleSameRole(decided, also, roleName, profile, _template);
            foreach (var i in also) _weeks.DeletePicture(weekStart, i);
        }
        saved.Week = decided;
        saved.AddedToCalendarAt = null;   // a changed week needs its calendar file made again
        _weeks.Save(saved);
        _weeks.DeletePicture(weekStart, dayIndex);
        var left = WeekDecision.Pending(decided);
        return new { ok = true, week = weekStart.ToString("yyyy-MM-dd", Inv), next = left.Count > 0 ? left[0] : (int?)null };
    }

    private object Ics(DateOnly weekStart)
    {
        if (_weeks.Load(weekStart) is not { } saved) return new { error = "That week isn't stored any more." };
        var events = CalendarPlanner.Plan(saved.Week, _profile!);
        if (events.Count == 0) return new { error = "This week has no shifts to add." };
        var text = IcsWriter.Write(events, DateTimeOffset.Now, _profile!.ShowAs != "free");
        saved.AddedToCalendarAt = DateTime.Now;
        saved.CalendarName = "calendar file";
        _weeks.Save(saved);
        return new { name = $"shifts-{weekStart.ToString("yyyy-MM-dd", Inv)}.ics", text, count = events.Count };
    }

    private object WeekDelete(DateOnly weekStart)
    {
        _weeks.Delete(weekStart);
        _coworkers.Delete(weekStart);
        return new { ok = true };
    }

    // ---- who's working ----

    private object CoworkersView(DateOnly weekStart, string? day)
    {
        if (_weeks.Load(weekStart) is not { } saved) return new { error = "That week isn't stored any more." };
        var week = saved.Week;
        var rows = _coworkers.Load(weekStart);
        var open = day is null ? DateOnly.FromDateTime(DateTime.Today) : DateOnly.ParseExact(day, "yyyy-MM-dd", Inv);
        // The other stored weeks: a swipe moves to the one after or before.
        var others = _weeks.Recent(60).Select(w => w.Week.WeekStart).Order().ToList();
        return new
        {
            later = others.Where(w => w > weekStart).Select(w => w.ToString("yyyy-MM-dd", Inv)).FirstOrDefault(),
            earlier = others.Where(w => w < weekStart).Select(w => w.ToString("yyyy-MM-dd", Inv)).LastOrDefault(),
            title = $"Week of {week.WeekStart.ToString("MMM d", Inv)}",
            week = week.WeekStart.ToString("yyyy-MM-dd", Inv),
            open = Math.Max(0, week.Days.ToList().FindIndex(d => d.Date == open)),
            days = week.Days.Select((mine, i) =>
            {
                var working = rows.Where(r => r.Days[i].IsShift).OrderBy(r => r.Days[i].Start).ThenBy(r => r.Name).ToList();
                return new
                {
                    dow = mine.Date.ToString("ddd", Inv), n = mine.Date.Day,
                    you = mine.Kind == DayKind.Shift ? $"{Clock(mine.Start)} – {Clock(mine.End)}" : "Not working",
                    rows = working.Select(r =>
                    {
                        var d = r.Days[i];
                        var together = mine.Kind == DayKind.Shift && mine.Start is { } ms && mine.End is { } me && !mine.EndsNextDay && d.Start < me && d.End > ms;
                        return new { name = r.Name, time = $"{Clock(d.Start)} – {Clock(d.End)}", together };
                    }).ToList(),
                    unread = rows.Where(r => r.Days[i].Unread).Select(r => r.Name).ToList(),
                };
            }).ToList(),
        };
    }

    // ---- profile screen ----

    private object Settings()
    {
        var p = _profile!;
        var t = _template!;
        var reminders = p.Reminders.Count + p.ClockReminders.Count;
        var kind = t.CellKind switch
        {
            CellKind.ShiftName => "shift names (with the times you gave)",
            CellKind.Hours => $"hours, starting at {t.UsualStart}",
            _ => t.TimesWithoutAmPm ? "times without am/pm" : "times and roles",
        };
        var weeks = _coworkers.Weeks().Count;
        var size = _coworkers.SizeBytes;
        return new
        {
            details = new[]
            {
                $"Name on the schedule: {p.PrintedName}",
                $"Workplace: {p.EmployerLabel}",
                $"Time zone: {p.TimeZoneId.Replace('_', ' ')}",
                reminders == 0 ? "No reminders" : $"{reminders} reminder{(reminders == 1 ? "" : "s")} per shift",
            },
            reading = new[]
            {
                $"Week starts {t.WeekStartsOn} · dates written {(t.DayFirst ? "day/month" : "month/day")}",
                $"Each day holds {kind}" + (t.HasTotalColumn ? " · has a total-hours column" : ""),
                "Learned from the example photo you confirmed. If the schedule's layout changes, set it up again with a new photo.",
            },
            followers = p.Followers.Count == 0 ? "Nobody yet. Scan a coworker's code to add them."
                : "After each scan you can text: " + string.Join("; ", p.Followers.Select(f => f.Name)) + ".",
            followerCount = p.Followers.Count,
            keep = p.KeepCoworkerShifts,
            stored = weeks == 0 ? "Nothing stored yet."
                : $"Stored now: {weeks} week{(weeks == 1 ? "" : "s")}, {(size < 1024 ? $"{size} bytes" : $"{(size / 1024.0).ToString("0.#", Inv)} KB")}.",
            hasStored = weeks > 0,
        };
    }

    private object SettingsKeep(bool on)
    {
        _profile!.KeepCoworkerShifts = on;
        _config.Save(_profile);
        return new { ok = true };
    }

    private object CoworkersClear()
    {
        EndJob();
        _coworkers.Clear();
        return new { ok = true };
    }

    // ---- shifts by text ----

    private static List<string> Qr(string text)
    {
        var bits = new ZXing.QrCode.QRCodeWriter().encode(text, ZXing.BarcodeFormat.QR_CODE, 0, 0,
            new Dictionary<ZXing.EncodeHintType, object> { [ZXing.EncodeHintType.MARGIN] = 2, [ZXing.EncodeHintType.CHARACTER_SET] = "UTF-8" });
        var rows = new List<string>(bits.Height);
        for (var y = 0; y < bits.Height; y++)
        {
            var row = new char[bits.Width];
            for (var x = 0; x < bits.Width; x++) row[x] = bits[x, y] ? '1' : '0';
            rows.Add(new string(row));
        }
        return rows;
    }

    private object MyCode(string? phone)
    {
        var p = _profile!;
        if (phone is not null)
        {
            if (!ShareCode.IsPhone(phone)) return new { phone, error = "Enter your mobile number, with the area code." };
            p.MyPhone = ShareCode.CleanPhone(phone);
        }
        if (!ShareCode.IsPhone(p.MyPhone)) return new { phone = p.MyPhone ?? "" };
        if (p.ShareKey is null || phone is not null)
        {
            p.ShareKey ??= ShiftPacket.NewKey();   // made once, on this device
            _config.Save(p);
        }
        return new { phone = p.MyPhone, qr = Qr(new ShareCode(p.PrintedName, p.MyPhone!, p.ShareKey).ToText()), under = $"{p.PrintedName} · {p.MyPhone}" };
    }

    private object NewKey()
    {
        _profile!.ShareKey = ShiftPacket.NewKey();
        _config.Save(_profile);
        return MyCode(null);
    }

    private object Paste(string pasted)
    {
        var p = _profile!;
        var packet = ShiftPacket.TryDecode(pasted, p.ShareKey);
        if (packet.Outcome == ShiftPacket.Outcome.NoCode)
            return new { title = "No shifts found", message = "That text doesn't hold a complete Shift Scanner code. Copy the whole message and try again." };
        if (packet.Outcome == ShiftPacket.Outcome.WrongKey)
            return new { title = "Not made with your key", message = "That text wasn't made with your current key, so it was refused. Ask the sender to scan your code again." };
        var week = ShiftPacket.ToWeek(packet.WeekStart, packet.Days, p, null);
        var when = packet.WeekStart.ToString("MMM d", Inv);
        return _weeks.SaveReceived(week, DateTime.Now) is null
            ? new { title = "Already scanned", message = $"You scanned the week of {when} yourself, so your own scan was kept." }
            : new { title = "Week added", message = $"The week of {when} is on your home screen." };
    }

    private object Followers() => new { people = _profile!.Followers.Select(f => new { name = f.Name, phone = f.Phone }).ToList() };

    private object FollowerRemove(string phone)
    {
        _profile!.Followers.RemoveAll(f => f.Phone == phone);
        _config.Save(_profile);
        return Followers();
    }

    private object FollowerScan()
    {
        ShareCode? code;
        try { code = _photo is null || _photo.Empty() ? null : ShareCode.TryParse(QrCode.Read(_photo)); }
        catch (Exception) { code = null; }
        if (code is null)
            return new { title = "No code found", message = "That photo doesn't show a Shift Scanner code clearly. Fill most of the picture with the code, hold steady, and try again." };
        if (NameMatcher.Score(_profile!.PrintedName, code.Name) >= NameMatcher.Threshold)
            return new { title = "That's your own code", message = "Scan a coworker's code, shown on their phone." };
        return new
        {
            confirm = new { name = code.Name, phone = code.Phone, key = code.Key },
            title = $"Text {code.Name} their shifts?",
            message = $"After each schedule you scan, you'll get a button to text their shifts to {code.Phone}. The message opens in your texting app and you press send. Your carrier's usual text charges apply.",
        };
    }

    private object FollowerAdd(JsonElement a)
    {
        var (name, phone, key) = (Str(a, "name") ?? "", Str(a, "phone") ?? "", Str(a, "key") ?? "");
        _profile!.Followers.RemoveAll(f => f.Phone == phone || NameMatcher.Score(f.Name, name) >= 0.95);
        _profile.Followers.Add(new Follower(name, phone, key));
        _config.Save(_profile);
        return Followers();
    }
}
