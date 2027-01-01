using Microsoft.Maui.Controls.Shapes;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Calendar;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Setup;
using ShiftScanner.Core.Storage;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>A week as read: the setup example (before saving), a new scan, or one from the history.</summary>
public sealed class WeekPage : ContentPage
{
    private readonly WeekResult _week;
    private readonly SavedWeek? _saved;
    private readonly Border _calendarCard = Card(new VerticalStackLayout());
    private readonly Border _coworkerCard = Card(new VerticalStackLayout());
    private readonly VerticalStackLayout _bottom = new() { Spacing = 2 };
    /// <summary>Opens the question for the first day that still needs the user's answer; null when none does.</summary>
    private readonly Func<Task>? _decide;

    public WeekPage(WeekResult week, bool setup, SavedWeek? saved = null)
    {
        _week = week;
        _saved = saved;
        var s = AppState.Current;
        var list = new VerticalStackLayout { Spacing = 0 };
        foreach (var d in week.Days)
        {
            var (what, color) = d.Kind switch
            {
                DayKind.Shift => ($"{d.Start:h:mm tt} – {d.End:h:mm tt}{(d.EndsNextDay ? " (next day)" : "")}", Text),
                DayKind.Off => ("Off", Muted),
                DayKind.Blank => ("—", Muted),
                DayKind.Closed => ($"Closed{(d.HolidayName is null ? "" : $" · {d.HolidayName}")}", Muted),
                _ => ("Needs a look", Warn),
            };
            var role = d.Kind == DayKind.Shift && d.PrintedRole is { } pr ? s.Profile!.LabelFor(pr) : "";
            var row = new Grid
            {
                ColumnDefinitions = { new ColumnDefinition(74), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) },
                Padding = new Thickness(4, 12),
            };
            row.Add(new VerticalStackLayout { Children = { new Label { Text = d.Date.ToString("ddd"), FontAttributes = FontAttributes.Bold, TextColor = Text, FontSize = 16 }, Small(d.Date.ToString("MMM d")) } }, 0, 0);
            row.Add(new Label { Text = what, TextColor = color, FontSize = 16, VerticalOptions = LayoutOptions.Center }, 1, 0);
            if (d.Kind == DayKind.Unresolved && !setup && saved is not null)
            {
                var index = week.Days.ToList().IndexOf(d);
                row.Add(Chip("Decide  ›", WarnSoft, Warn), 2, 0);
                row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Navigation.PushAsync(new DecisionPage(saved, index))) });
            }
            if (role.Length > 0)
                row.Add(Chip(role, OkSoft, Primary), 2, 0);
            list.Children.Add(row);
            list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
        }

        var flags = week.Flags.Where(f => f.Severity != FlagSeverity.Info).ToList();
        var flagStack = new VerticalStackLayout { Spacing = 6, Children = { Heading(flags.Count == 0 ? "Everything checks out" : "Needs a look") } };
        if (flags.Count == 0) flagStack.Children.Add(Small(saved?.ReceivedByText == true
            ? "Sent by text from a coworker's photo of the schedule. The posted schedule is the one that counts."
            : "The printed total matches the shifts I read.", Text));
        foreach (var f in flags.Take(8))
            flagStack.Children.Add(Small("•  " + (f.DayIndex is { } i && i < week.Days.Count ? $"{week.Days[i].Date:ddd}: " : "") + f.Message, Text));

        // Days waiting for the user's answer: the red card, and the red line under the calendar, open the question.
        var undecided = !setup && saved is not null ? ShiftScanner.Core.Parsing.WeekDecision.Pending(week) : [];
        if (undecided.Count > 0)
        {
            flagStack.Children.Add(new Label
            {
                Text = $"Tap to decide {string.Join(", ", undecided.Select(i => week.Days[i].Date.ToString("ddd")))}  ›",
                TextColor = Warn, FontSize = 15, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 6, 0, 0),
            });
            _decide = () => Navigation.PushAsync(new DecisionPage(saved!, undecided[0]));
        }

        var total = week.PrintedNetHours is { } ph
            ? $"Printed total {ph:0.##} h · I count {week.CalculatedNetHours:0.##} h"
            : $"I count {week.CalculatedNetHours:0.##} h";

        var content = Stack(
            setup ? Steps(4, 4, "Your week") : Small("YOUR WEEK", Primary),
            Title(setup ? "Here's your week" : week.Days.Count > 0 ? $"Week of {week.WeekStart:MMM d}" : "Couldn't read this photo"),
            Body(setup ? "As I read it from your photo. If it's right, I'll remember how to read your schedule." : total, Muted),
            Card(list, stroke: Divider),
            setup ? Small(total) : new BoxView { HeightRequest = 0 },
            Card(flagStack, background: flags.Count == 0 ? OkSoft : WarnSoft, stroke: flags.Count == 0 ? OkSoft : WarnSoft)
                .With(c => { if (_decide is { } go) c.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await go()) }); }));
        if (_decide is { } open) _calendarCard.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await open()) });
        if (!setup && saved is not null) content.Children.Add(_calendarCard);
        if (!setup && saved is not null && (s.Profile!.KeepCoworkerShifts || s.Profile.Followers.Count > 0))
        {
            content.Children.Add(_coworkerCard);
            _coworkerCard.GestureRecognizers.Add(new TapGestureRecognizer
            {
                Command = new Command(async () =>
                {
                    if (s.Profile!.KeepCoworkerShifts && s.Coworkers.Load(week.WeekStart).Count > 0) await Navigation.PushAsync(new CoworkersPage(week, null, saved));
                }),
            });
        }

        if (setup)
        {
            _bottom.Children.Add(PrimaryButton("Save my setup", async () =>
            {
                var p = s.Proposal!;
                s.Template = p.BuildTemplate();
                s.Config.Save(s.Profile!);
                s.Config.Save(s.Template);
                if (week.Days.Count == 7) s.Weeks.Save(week, DateTime.Now);   // the example is a real week: keep it in the history
                s.Analyzer?.Forget();   // nothing read from other rows outlives setup
                s.Analyzer = null;
                Application.Current!.Windows[0].Page = new NavigationPage(new HomePage(justSetUp: true));
                await Task.CompletedTask;
            }));
            _bottom.Children.Add(SecondaryButton("Something's wrong", () => Navigation.PopAsync()));
        }
        Ui.Page(this, content, _bottom);
        if (!setup) ShowCalendar();
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        if (_saved is not null) ShowCalendar();   // the calendar may have been connected on another screen
        ShowCoworkers();
    }

    private void ShowCoworkers()
    {
        var s = AppState.Current;
        var followers = s.Profile!.Followers;
        if (_saved is null || !(s.Profile.KeepCoworkerShifts || followers.Count > 0)) return;
        var reading = s.CoworkerWeekBeingRead == _week.WeekStart && !s.CoworkerTask.IsCompleted;
        var rows = s.Coworkers.Load(_week.WeekStart);
        var card = new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Heading("Coworkers"),
                Small(reading ? "Reading the other rows in the background…"
                    : rows.Count == 0 ? "No coworker shifts are stored for this week."
                    : !s.Profile.KeepCoworkerShifts ? "Only the people you text were read."
                    : $"{rows.Count} people · {rows.Sum(r => r.Days.Count(d => d.IsShift))} shifts stored on this phone. Tap to see who's working.", Text),
            },
        };
        _coworkerCard.Content = card;
        // People who showed their code: a text with their shifts, opened in the phone's texting app.
        foreach (var f in reading ? [] : followers)
        {
            var first = f.Name.Contains(',') ? f.Name[(f.Name.IndexOf(',') + 1)..].Trim().Split(' ')[0] : f.Name.Split(' ')[0];
            if (ShiftScanner.Core.Sharing.ShiftPacket.KeyBytes(f.Key) is null)
                card.Children.Add(Small($"{first}'s code has no key. Remove them in Profile and scan their code again.", Text));
            else if (!_saved.TextReadyFor.Contains(f.Phone))
                card.Children.Add(Small($"{first} was added after this week was scanned. Scan it again to text them.", Text));
            else if (ShiftScanner.Core.Sharing.ShiftMessage.RowFor(f, rows) is not { } row)
                card.Children.Add(Small($"{f.Name} isn't on this schedule, so there is nothing to text.", Text));
            else
                card.Children.Add(SecondaryButton($"Text {first} their shifts", async () =>
                {
                    var body = ShiftScanner.Core.Sharing.ShiftMessage.Compose(_week.WeekStart, row, f.Key);
                    try { await Sms.Default.ComposeAsync(new SmsMessage(body, f.Phone)); }
                    catch (Exception) { await DisplayAlert("Text message", "This phone has no texting app to open.", "OK"); }
                }));
        }
        if (reading)
            _ = s.CoworkerTask.ContinueWith(_ => MainThread.BeginInvokeOnMainThread(ShowCoworkers));
    }

    private static Border Chip(string text, Color background, Color ink) => new()
    {
        BackgroundColor = background, StrokeThickness = 0, Padding = new Thickness(10, 4), StrokeShape = new RoundRectangle { CornerRadius = 12 },
        VerticalOptions = LayoutOptions.Center, Content = new Label { Text = text, TextColor = ink, FontSize = 13, FontAttributes = FontAttributes.Bold },
    };

    // ---- calendar ----

    private void ShowCalendar()
    {
        var s = AppState.Current;
        _bottom.Children.Clear();
        if (_saved is null)
        {
            _bottom.Children.Add(PrimaryButton("Done", () => Navigation.PopToRootAsync()));
            return;
        }
        var shifts = CalendarPlanner.Plan(_week, s.Profile!).Count;
        var held = CalendarPlanner.HeldBack(_week);
        var connected = s.Profile!.TargetCalendarId is not null;
        var lines = new VerticalStackLayout { Spacing = 4, Children = { Heading(_saved.InCalendar ? "✓ In your calendar" : "Calendar") } };
        lines.Children.Add(Small(
            _saved.InCalendar ? $"{_saved.EventCount} shift(s) in \"{_saved.CalendarName}\", added {_saved.AddedToCalendarAt:MMM d, h:mm tt}."
            : !connected ? "No calendar is connected yet."
            : shifts == 0 ? "This week has no shifts to add."
            : $"{shifts} shift(s) ready to add to \"{s.Profile.TargetCalendarName}\".", Text));
        if (held.Count > 0)
            lines.Children.Add(Small($"{string.Join(", ", held.Select(d => d.ToString("ddd")))} need{(held.Count == 1 ? "s" : "")} a look and won't be added. Tap to decide  ›", Warn));
        _calendarCard.Content = lines;
        _calendarCard.BackgroundColor = _saved.InCalendar ? OkSoft : CardColor;
        _calendarCard.Stroke = _saved.InCalendar ? OkSoft : Divider;

        if (!connected)
            _bottom.Children.Add(PrimaryButton("Connect a calendar", () => Navigation.PushAsync(new CalendarPage())));
        else if (shifts > 0)
            _bottom.Children.Add(PrimaryButton(_saved.InCalendar ? "Update the calendar" : $"Add {shifts} shift(s) to my calendar", AddToCalendar));
        _bottom.Children.Add(SecondaryButton("Done", () => Navigation.PopToRootAsync()));
        if (_saved.EventCount > 0)
            _bottom.Children.Add(TextButton("Remove these from my calendar", async () =>
            {
                if (!await CalendarService.EnsurePermissionAsync()) return;
                await Task.Run(() => CalendarService.Remove(_saved));
                s.Weeks.Save(_saved);
                ShowCalendar();
            }));
    }

    private async Task AddToCalendar()
    {
        var s = AppState.Current;
        if (!await CalendarService.EnsurePermissionAsync())
        {
            await DisplayAlert("Calendar", "Calendar access wasn't allowed, so nothing was added.", "OK");
            return;
        }
        try
        {
            var calendar = (await Task.Run(CalendarService.List)).FirstOrDefault(c => c.Id == s.Profile!.TargetCalendarId);
            if (calendar is null)
            {
                await DisplayAlert("Calendar", "The calendar you connected isn't on this phone any more. Pick one again.", "OK");
                await Navigation.PushAsync(new CalendarPage());
                return;
            }
            var events = CalendarPlanner.Plan(_week, s.Profile!);
            await Task.Run(() => CalendarService.Write(_saved!, events, calendar, s.Profile!.TimeZoneId));
            s.Weeks.Save(_saved!);
        }
        catch (Exception ex)
        {
            await DisplayAlert("Calendar", "The shifts couldn't be added: " + ex.Message, "OK");
        }
        ShowCalendar();
    }
}

/// <summary>After setup: scan each week's schedule, see the weeks already scanned, and the calendar connection.</summary>
public sealed class HomePage : ContentPage
{
    private readonly bool _justSetUp;
    private readonly VerticalStackLayout _body = new() { Spacing = 14 };

    private UpcomingShift? _next;
    private Label? _shiftHead, _countdown;
    private bool _showing;

    public HomePage(bool justSetUp = false)
    {
        _justSetUp = justSetUp;
        Ui.Page(this, _body,
            PrimaryButton("Scan this week's schedule", () => Pick(true)),
            SecondaryButton("Choose a photo", () => Pick(false)));
        OnSwipe(this, SwipeDirection.Left, () => Navigation.PushAsync(new OptionsPage()));
    }

    /// <summary>Keeps the time to the shift current while the screen is open.</summary>
    private void Tick()
    {
        if (_next is null || _shiftHead is null || _countdown is null) return;
        var now = DateTimeOffset.Now;
        if (now >= _next.End) { Fill(); return; }   // that shift is over: show the one after it
        _shiftHead.Text = _next.OnNow(now) ? "YOUR SHIFT · ON NOW" : "YOUR NEXT SHIFT";
        _countdown.Text = NextShift.When(_next, now);
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        AppState.WeeksChanged += OnWeeksChanged;
        Fill();
        _showing = true;
        _ = LookForUpdate();
        Dispatcher.StartTimer(TimeSpan.FromSeconds(20), () => { if (_showing) Tick(); return _showing; });
    }

    protected override void OnDisappearing()
    {
        AppState.WeeksChanged -= OnWeeksChanged;
        _showing = false;
        base.OnDisappearing();
    }

    /// <summary>Once a day, in the background; the notice appears if a newer version was found.</summary>
    private async Task LookForUpdate()
    {
        if (AppState.Current.Profile?.CheckForUpdates != true) return;
        if (await UpdateService.CheckIfDueAsync() && _showing) Fill();
    }

    /// <summary>A week arrived by text while this screen was open.</summary>
    private void OnWeeksChanged() => MainThread.BeginInvokeOnMainThread(Fill);

    private void Fill()
    {
        var s = AppState.Current;
        var profile = s.Profile!;
        var first = profile.PrintedName.Contains(',')
            ? profile.PrintedName[(profile.PrintedName.IndexOf(',') + 1)..].Trim().Split(' ')[0]
            : profile.PrintedName.Split(' ')[0];
        _body.Children.Clear();

        // Greeting, with the way into the profile and setup.
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Margin = new Thickness(0, 8, 0, 0) };
        top.Add(Title($"Hi {first}"), 0, 0);
        var profileButton = Pill("Profile");
        profileButton.VerticalOptions = LayoutOptions.Center;
        profileButton.Clicked += async (_, _) => await Navigation.PushAsync(new SettingsPage());
        top.Add(profileButton, 1, 0);
        _body.Children.Add(top);
        if (profile.CheckForUpdates && UpdateService.Available is { } newer)
        {
            var update = Card(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    Heading($"Update available · version {newer.ToString(3)}"),
                    Small($"You have {UpdateService.Installed}. Tap to download it in your browser, then open the downloaded file to install. Your setup and weeks are kept.", Text),
                },
            }, OkSoft, Primary);
            update.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await UpdateService.OpenDownloadAsync()) });
            _body.Children.Add(update);
        }
        if (_justSetUp)
            _body.Children.Add(Card(new VerticalStackLayout { Spacing = 4, Children = { Heading("✓ You're set up"), Small("From now on, just photograph each new week.", Text) } }, OkSoft, OkSoft));

        // The next shift, from the weeks scanned so far.
        var weeks = s.Weeks.Recent(8);
        var now = DateTimeOffset.Now;
        Label White(string text, double size, bool bold = false, double opacity = 1) => new()
        {
            Text = text, FontSize = size, TextColor = Colors.White, Opacity = opacity, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None,
            LineBreakMode = LineBreakMode.WordWrap,
        };
        if (NextShift.Find(weeks.Select(w => w.Week), profile, now) is { } next)
        {
            var d = next.Day;
            var role = d.PrintedRole is { } pr ? profile.LabelFor(pr) : null;
            var holiday = d.HolidayName is { } h ? $" · {h}" : "";
            var card = Card(new VerticalStackLayout
            {
                Spacing = 2,
                Children =
                {
                    (_shiftHead = White("", 13, bold: true, opacity: 0.85)),
                    White(d.Date.ToString("dddd, MMM d"), 26, bold: true),
                    White($"{d.Start:h:mm tt} – {d.End:h:mm tt}{(d.EndsNextDay ? " (next day)" : "")}", 20),
                    White((role ?? profile.EmployerLabel) + holiday, 14, opacity: 0.85),
                    (_countdown = White("", 22, bold: true)),
                    White("Double-tap to see who you work with that day", 12, opacity: 0.75),
                },
            }, Primary, Primary);
            card.Padding = new Thickness(18, 16);
            _next = next;
            Tick();
            if (weeks.FirstOrDefault(w => w.Week.Days.Contains(d)) is { } inWeek)
                card.GestureRecognizers.Add(new TapGestureRecognizer
                {
                    NumberOfTapsRequired = 2,
                    Command = new Command(async () => await Navigation.PushAsync(new CoworkersPage(inWeek.Week, d.Date, inWeek))),
                });
            _body.Children.Add(card);
        }
        else
        {
            _next = null;
            _body.Children.Add(Card(new VerticalStackLayout
            {
                Spacing = 2,
                Children = { Heading("No upcoming shift"), Small(weeks.Count == 0 ? "Scan this week's schedule to see your next shift here." : "The weeks scanned so far have no shift still to come. Scan the new schedule when it's posted.", Text) },
            }));
        }
        _body.Children.Add(SwipeHint("Swipe left for options  ›", () => Navigation.PushAsync(new OptionsPage())));

        // Calendar connection.
        var connected = profile.TargetCalendarId is not null;
        var calendar = Card(new VerticalStackLayout
        {
            Spacing = 2,
            Children =
            {
                Heading(connected ? "✓ Calendar connected" : "Calendar not connected"),
                Small(connected ? $"Shifts go to \"{profile.TargetCalendarName}\". Tap to change." : "Tap to choose a calendar on this phone for your shifts.", Text),
            },
        }, connected ? OkSoft : WarnSoft, connected ? OkSoft : WarnSoft);
        calendar.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Navigation.PushAsync(new CalendarPage())) });
        _body.Children.Add(calendar);

        // Weeks scanned so far.
        var history = new VerticalStackLayout { Spacing = 0, Children = { Heading("Recent weeks") } };
        if (weeks.Count == 0) history.Children.Add(Small("No weeks scanned yet. Photograph this week's schedule to start.", Text));
        foreach (var w in weeks)
        {
            var needsLook = w.Week.NeedsReview && w.Week.Flags.Any(f => f.Severity == FlagSeverity.NeedsDecision);
            var (status, background, ink) = w.InCalendar ? ("In calendar", OkSoft, Primary)
                : needsLook ? ("Needs a look", WarnSoft, Warn)
                : ("Not in calendar", Divider, Text);
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(0, 12) };
            row.Add(new VerticalStackLayout
            {
                Children =
                {
                    new Label { Text = $"Week of {w.Week.WeekStart:MMM d, yyyy}", FontSize = 16, FontAttributes = FontAttributes.Bold, TextColor = Text },
                    Small($"{w.ShiftCount} shift(s) · {w.Week.CalculatedNetHours:0.##} h · {(w.ReceivedByText ? "by text" : "scanned")} {w.ScannedAt:MMM d}"),
                },
            }, 0, 0);
            row.Add(new Border
            {
                BackgroundColor = background, StrokeThickness = 0, Padding = new Thickness(10, 4), StrokeShape = new RoundRectangle { CornerRadius = 12 },
                VerticalOptions = LayoutOptions.Center, Content = new Label { Text = status, TextColor = ink, FontSize = 13, FontAttributes = FontAttributes.Bold },
            }, 1, 0);
            row.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Navigation.PushAsync(new WeekPage(w.Week, setup: false, w))) });
            history.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            history.Children.Add(row);
        }
        _body.Children.Add(Card(history));
    }

    private async Task Pick(bool camera)
    {
        FileResult? file;
        try { file = camera && MediaPicker.Default.IsCaptureSupported ? await MediaPicker.Default.CapturePhotoAsync() : await MediaPicker.Default.PickPhotoAsync(); }
        catch (PermissionException) { await DisplayAlert("Camera", "Camera permission is needed to take the photo. You can choose one from the gallery instead.", "OK"); return; }
        if (file is null || !await AppState.Current.UsePhotoAsync(file)) return;
        await Navigation.PushAsync(new ReadingPage(ReadingPage.Mode.Scan));
    }
}

internal static class Fluent
{
    public static T With<T>(this T v, Action<T> act) { act(v); return v; }
}
