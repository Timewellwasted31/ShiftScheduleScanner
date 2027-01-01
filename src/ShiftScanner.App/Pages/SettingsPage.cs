using ShiftScanner.App.Services;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Setup;
using ShiftScanner.Core.Storage;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>The profile: your details, how the schedule is read, the calendar, and coworkers' shifts.</summary>
public sealed class SettingsPage : ContentPage
{
    private readonly VerticalStackLayout _body = new() { Spacing = 14 };

    public SettingsPage()
    {
        Ui.Page(this, _body, SecondaryButton("Back", () => Navigation.PopAsync()));
    }

    protected override void OnAppearing()
    {
        base.OnAppearing();
        Fill();
    }

    private Border Tappable(string heading, IEnumerable<string> lines, string action, Func<Task> go)
    {
        var stack = new VerticalStackLayout { Spacing = 4, Children = { Heading(heading) } };
        foreach (var l in lines) stack.Children.Add(Small(l, Text));
        stack.Children.Add(new Label { Text = action + "  ›", TextColor = Primary, FontSize = 15, FontAttributes = FontAttributes.Bold, Margin = new Thickness(0, 6, 0, 0) });
        var card = Card(stack);
        card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await go()) });
        return card;
    }

    private void Fill()
    {
        var s = AppState.Current;
        var p = s.Profile!;
        var t = s.Template!;
        _body.Children.Clear();
        _body.Children.Add(Small("PROFILE", Primary));
        _body.Children.Add(Title("Your profile"));

        var reminders = p.Reminders.Count + p.ClockReminders.Count;
        _body.Children.Add(Tappable("Your details",
        [
            $"Name on the schedule: {p.PrintedName}",
            $"Workplace: {p.EmployerLabel}",
            $"Time zone: {p.TimeZoneId.Replace('_', ' ')}",
            reminders == 0 ? "No reminders" : $"{reminders} reminder{(reminders == 1 ? "" : "s")} per shift",
        ], "Change your details", () => Navigation.PushAsync(new ProfilePage(edit: true))));

        var kind = t.CellKind switch
        {
            CellKind.ShiftName => "shift names (with the times you gave)",
            CellKind.Hours => $"hours, starting at {t.UsualStart}",
            _ => t.TimesWithoutAmPm ? "times without am/pm" : "times and roles",
        };
        _body.Children.Add(Tappable("How your schedule is read",
        [
            $"Week starts {t.WeekStartsOn} · dates written {(t.DayFirst ? "day/month" : "month/day")}",
            $"Each day holds {kind}" + (t.HasTotalColumn ? " · has a total-hours column" : ""),
            "Learned from the example photo you confirmed. If the schedule's layout changes, set it up again with a new photo.",
        ], "Redo setup with a new photo", () => Navigation.PushAsync(new PhotoPage())));

        var connected = p.TargetCalendarId is not null;
        _body.Children.Add(Tappable("Calendar",
            [connected ? $"Shifts go to \"{p.TargetCalendarName}\"." : "No calendar is connected."],
            connected ? "Change the calendar" : "Connect a calendar", () => Navigation.PushAsync(new CalendarPage())));

        // Shifts by text, between two people who both have the app.
        _body.Children.Add(Tappable("Get your shifts by text",
        [
            "Show your code to a coworker who has this app. Each time they scan the schedule, they can text you your shifts.",
        ], "Show my code", () => Navigation.PushAsync(new MyCodePage())));
        var followers = p.Followers;
        _body.Children.Add(Tappable("Text coworkers their shifts",
        [
            followers.Count == 0 ? "Nobody yet. Scan a coworker's code to add them."
                : "After each scan you can text: " + string.Join("; ", followers.Select(f => f.Name)) + ".",
        ], followers.Count == 0 ? "Scan a coworker's code" : "Add or remove people", () => Navigation.PushAsync(new FollowersPage())));

        // Coworkers' shifts.
        var weeks = s.Coworkers.Weeks().Count;
        var size = s.Coworkers.SizeBytes;
        var keep = new Switch { IsToggled = p.KeepCoworkerShifts, OnColor = OkSoft, ThumbColor = Primary, VerticalOptions = LayoutOptions.Center };
        var head = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        head.Add(Heading("Keep coworkers' shifts"), 0, 0);
        head.Add(keep, 1, 0);
        var stored = Small(weeks == 0 ? "Nothing stored yet."
            : $"Stored now: {weeks} week{(weeks == 1 ? "" : "s")}, {(size < 1024 ? $"{size} bytes" : $"{size / 1024.0:0.#} KB")}.", Text);
        var cw = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                head,
                Small("After your own week is read, the other rows' names and shift times are read too and kept on this phone only. They never go to a calendar and are never sent anywhere.", Text),
                stored,
            },
        };
        if (weeks > 0)
            cw.Children.Add(TextButton("Delete the stored coworker shifts", async () =>
            {
                if (!await DisplayAlert("Coworkers' shifts", "Delete all the coworker shifts stored on this phone? Your own weeks are kept.", "Delete", "Cancel")) return;
                await s.CoworkerTask;
                s.Coworkers.Clear();
                Fill();
            }));
        keep.Toggled += (_, e) =>
        {
            p.KeepCoworkerShifts = e.Value;
            s.Config.Save(p);
        };
        _body.Children.Add(Card(cw));

        // Updates: the app's only use of the internet.
        if (!UpdateService.Supported) return;
        var auto = new Switch { IsToggled = p.CheckForUpdates, OnColor = OkSoft, ThumbColor = Primary, VerticalOptions = LayoutOptions.Center };
        auto.Toggled += (_, e) => { p.CheckForUpdates = e.Value; s.Config.Save(p); };
        var updateHead = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) } };
        updateHead.Add(Heading("Check for updates"), 0, 0);
        updateHead.Add(auto, 1, 0);
        var status = Small(UpdateService.Available is { } v ? $"Version {v.ToString(3)} is available. You have {UpdateService.Installed}." : $"You have version {UpdateService.Installed}.", Text);
        _body.Children.Add(Card(new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                updateHead,
                Small("Once a day the app asks the project's public release page for the newest version number. This is the only time it goes online, and it sends nothing about you or your schedule. Switch it off and the app never goes online.", Text),
                status,
                TextButton("Check now", async () =>
                {
                    status.Text = "Checking…";
                    var latest = await UpdateService.CheckNowAsync();
                    status.Text = latest is null ? "Couldn't reach the release page. Check your connection and try again."
                        : UpdateService.Available is { } found ? $"Version {found.ToString(3)} is available. You have {UpdateService.Installed}."
                        : $"You have the newest version ({UpdateService.Installed}).";
                    if (UpdateService.Available is not null && await DisplayAlert("Update available", "Download the new version in your browser now? Open the downloaded file to install it.", "Download", "Later"))
                        await UpdateService.OpenDownloadAsync();
                }),
            },
        }));
    }
}

/// <summary>Who is working each day of a scanned week, from the stored coworker shifts.</summary>
public sealed class CoworkersPage : ContentPage
{
    private readonly WeekResult _week;
    private readonly IReadOnlyList<CoworkerRow> _rows;
    private readonly VerticalStackLayout _list = new() { Spacing = 0 };
    private readonly List<Button> _dayButtons = new();
    private int _day;

    /// <param name="day">The day to open on; today when it is in this week, else the first day.</param>
    /// <param name="saved">The stored week, so a swipe left can open the whole week.</param>
    public CoworkersPage(WeekResult week, DateOnly? day = null, SavedWeek? saved = null)
    {
        _week = week;
        _rows = AppState.Current.Coworkers.Load(week.WeekStart);
        var open = day ?? DateOnly.FromDateTime(DateTime.Today);
        _day = Math.Max(0, week.Days.ToList().FindIndex(d => d.Date == open));

        var days = new Grid { ColumnSpacing = 4 };
        for (var i = 0; i < week.Days.Count; i++)
        {
            var index = i;
            days.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var b = new Button
            {
                Text = week.Days[i].Date.ToString("ddd") + "\n" + week.Days[i].Date.Day, FontSize = 13, Padding = 0, HeightRequest = 52, CornerRadius = 12,
                LineBreakMode = LineBreakMode.WordWrap, FontAttributes = FontAttributes.Bold,
            };
            b.Clicked += (_, _) => { _day = index; Show(); };
            _dayButtons.Add(b);
            days.Add(b, i, 0);
        }
        // The other stored weeks: a swipe moves to the one after or before, on the same weekday.
        var all = AppState.Current.Weeks.Recent(60).OrderBy(w => w.Week.WeekStart).ToList();
        var later = all.FirstOrDefault(w => w.Week.WeekStart > week.WeekStart);
        var earlier = all.LastOrDefault(w => w.Week.WeekStart < week.WeekStart);
        async Task Go(SavedWeek? to)
        {
            if (to is null) return;
            Navigation.InsertPageBefore(new CoworkersPage(to.Week, to.Week.Days[Math.Min(_day, to.Week.Days.Count - 1)].Date, to), this);
            await Navigation.PopAsync(false);
        }
        var title = Title($"Week of {week.WeekStart:MMM d}");
        if (saved is not null)
            title.GestureRecognizers.Add(new TapGestureRecognizer
            {
                NumberOfTapsRequired = 2,
                Command = new Command(async () => await Navigation.PushAsync(new WeekPage(week, setup: false, saved))),
            });
        var hints = new List<string>();
        if (earlier is not null || later is not null)
            hints.Add(earlier is not null && later is not null ? "Swipe left or right for the next or previous week."
                : later is not null ? "Swipe left for the next week." : "Swipe right for the previous week.");
        if (saved is not null) hints.Add("Double-tap the week title for your whole week.");
        Ui.Page(this, Stack(
                Small("WHO'S WORKING", Primary),
                title,
                days,
                Card(_list),
                hints.Count == 0 ? new BoxView { HeightRequest = 0 } : Small(string.Join(" ", hints), Primary),
                Small("Read once from the photo and not double-checked like your own row. \"Couldn't read\" means something was printed that wasn't a clear shift.")),
            SecondaryButton("Back", () => Navigation.PopAsync()));
        OnSwipe(this, SwipeDirection.Left, () => Go(later));
        OnSwipe(this, SwipeDirection.Right, () => Go(earlier));
        Show();
    }

    private void Show()
    {
        for (var i = 0; i < _dayButtons.Count; i++)
        {
            _dayButtons[i].BackgroundColor = i == _day ? Primary : OkSoft;
            _dayButtons[i].TextColor = i == _day ? Colors.White : Primary;
        }
        var mine = _week.Days[_day];
        _list.Children.Clear();
        _list.Children.Add(Row("You", mine.Kind == DayKind.Shift ? $"{mine.Start:h:mm tt} – {mine.End:h:mm tt}" : "Not working", null, bold: true));

        var working = _rows.Where(r => r.Days[_day].IsShift).OrderBy(r => r.Days[_day].Start).ThenBy(r => r.Name).ToList();
        foreach (var r in working)
        {
            var d = r.Days[_day];
            var together = mine.Kind == DayKind.Shift && mine.Start is { } ms && mine.End is { } me && !mine.EndsNextDay && d.Start < me && d.End > ms;
            _list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            _list.Children.Add(Row(r.Name, $"{d.Start:h:mm tt} – {d.End:h:mm tt}", together ? "With you" : null));
        }
        var unread = _rows.Where(r => r.Days[_day].Unread).Select(r => r.Name).ToList();
        if (working.Count == 0)
        {
            _list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            _list.Children.Add(Small("No coworker shifts were read for this day.", Text).With(l => l.Margin = new Thickness(0, 12)));
        }
        if (unread.Count > 0)
        {
            _list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            _list.Children.Add(Small("Couldn't read: " + string.Join("; ", unread)).With(l => l.Margin = new Thickness(0, 12, 0, 4)));
        }
    }

    private static View Row(string name, string time, string? chip, bool bold = false)
    {
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(0, 10), ColumnSpacing = 8 };
        row.Add(new VerticalStackLayout
        {
            Children =
            {
                new Label { Text = name, FontSize = 15, TextColor = Text, FontAttributes = bold ? FontAttributes.Bold : FontAttributes.None, LineBreakMode = LineBreakMode.TailTruncation },
                Small(time, bold ? Text : Muted),
            },
        }, 0, 0);
        if (chip is not null)
            row.Add(new Border
            {
                BackgroundColor = OkSoft, StrokeThickness = 0, Padding = new Thickness(10, 4), VerticalOptions = LayoutOptions.Center,
                StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 12 },
                Content = new Label { Text = chip, TextColor = Primary, FontSize = 13, FontAttributes = FontAttributes.Bold },
            }, 1, 0);
        return row;
    }
}
