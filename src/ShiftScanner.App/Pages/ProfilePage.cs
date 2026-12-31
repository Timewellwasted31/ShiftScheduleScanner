using ShiftScanner.App.Services;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Setup;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>Step 1: who you are, when to be reminded, and your time zone.</summary>
public sealed class ProfilePage : ContentPage
{
    private readonly List<TimeSpan> _before = new();
    private readonly List<ClockReminder> _clock = new();
    private readonly VerticalStackLayout _reminderList = new() { Spacing = 6 };
    private bool _use24;
    private string _timeZone;

    /// <param name="edit">True when opened from the profile screen: saves and goes back instead of continuing setup.</param>
    public ProfilePage(bool edit = false)
    {
        var s = AppState.Current;
        var names = SplitName(s.Profile?.PrintedName ?? "");
        var (firstBox, first) = Box("First", names[0]);
        var (secondBox, second) = Box("optional", names[1]);
        var (thirdBox, third) = Box("optional", names[2]);
        var (lastBox, last) = Box("Last", names[3]);
        var nameGrid = new Grid
        {
            ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) },
            RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto) },
            ColumnSpacing = 10, RowSpacing = 10,
        };
        View Named(string label, View box) => new VerticalStackLayout { Spacing = 4, Children = { Small(label, Text), box } };
        nameGrid.Add(Named("First name", firstBox), 0, 0);
        nameGrid.Add(Named("Second name", secondBox), 1, 0);
        nameGrid.Add(Named("Third name", thirdBox), 0, 1);
        nameGrid.Add(Named("Last name", lastBox), 1, 1);

        var (empBox, employer) = Box("e.g. Corner Market", s.Profile?.EmployerLabel is { Length: > 0 } e && e != "Work" ? e : "");
        var empHint = Small("");
        void ShowHint() => empHint.Text = $"Shown in your calendar: \"{(string.IsNullOrWhiteSpace(employer.Text) ? "Work" : employer.Text.Trim())} Shift – CSR\".";
        employer.TextChanged += (_, _) => ShowHint();
        ShowHint();

        // Reminders: start from the saved ones, or the two usual ones for a new profile.
        if (s.Profile is { } saved) { _before.AddRange(saved.Reminders); _clock.AddRange(saved.ClockReminders); }
        else { _before.Add(TimeSpan.FromDays(1)); _before.Add(TimeSpan.FromHours(1)); }
#if ANDROID
        _use24 = Android.Text.Format.DateFormat.Is24HourFormat(Android.App.Application.Context);
#else
        _use24 = System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern.Contains('H');
#endif
        ShowReminders();

        _timeZone = s.Profile?.TimeZoneId ?? AppConfig.LocalIanaTimeZone();
        var zoneLabel = Body(_timeZone);
        var zoneCard = Card(new VerticalStackLayout
        {
            Spacing = 2,
            Children = { Heading("Time zone"), zoneLabel, Small("Tap to change. Shifts follow daylight saving automatically.") },
        });
        zoneCard.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () => await Navigation.PushAsync(new TimeZonePage(_timeZone, id => { _timeZone = id; zoneLabel.Text = id; }))),
        });

        var error = Small("", Warn);
        Ui.Page(this, Stack(
                edit ? Small("PROFILE", Primary) : Steps(1, 4, "You"),
                Title(edit ? "Your details" : "About you"),
                new VerticalStackLayout { Spacing = 8, Children = { Body("Your name, as it's printed on the schedule", size: 14), nameGrid } },
                new VerticalStackLayout { Spacing = 6, Children = { Body("Where you work", size: 14), empBox, empHint } },
                Card(new VerticalStackLayout { Spacing = 12, Children = { Heading("Reminders"), _reminderList, new BoxView { HeightRequest = 1, Color = Divider }, ReminderAdder() } }),
                zoneCard,
                error),
            [PrimaryButton(edit ? "Save" : "Next", async () =>
            {
                if ((first.Text ?? "").Count(char.IsLetter) < 1 || (last.Text ?? "").Count(char.IsLetter) < 1)
                {
                    error.Text = "Enter your first and last name so I can find your row.";
                    return;
                }
                var printed = JoinName(first.Text, second.Text, third.Text, last.Text);
                var p = s.Profile ?? AppConfig.NewProfile(printed, "");
                p.PrintedName = printed;
                p.EmployerLabel = string.IsNullOrWhiteSpace(employer.Text) ? "Work" : employer.Text.Trim();
                p.TimeZoneId = _timeZone;
                p.Reminders = _before.Distinct().OrderDescending().ToList();
                p.ClockReminders = _clock.Distinct().OrderByDescending(c => c.DaysBefore).ThenBy(c => c.Time).ToList();
                s.Profile = p;
                if (!edit) { await Navigation.PushAsync(new PhotoPage()); return; }
                s.Config.Save(p);
                await Navigation.PopAsync();
            }), .. edit ? new View[] { SecondaryButton("Cancel", () => Navigation.PopAsync()) } : []]);
    }

    // ---- names ----

    /// <summary>"Last, First Second Third" (as schedules print it) or "First Second Last" → first, second, third, last.</summary>
    internal static string[] SplitName(string printed)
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

    internal static string JoinName(string? first, string? second, string? third, string? last)
    {
        var given = string.Join(' ', new[] { first, second, third }.Select(x => (x ?? "").Trim()).Where(x => x.Length > 0));
        return $"{(last ?? "").Trim()}, {given}";
    }

    // ---- reminders ----

    private void ShowReminders()
    {
        _reminderList.Children.Clear();
        if (_before.Count + _clock.Count == 0) _reminderList.Children.Add(Small("No reminders. Add one below."));
        foreach (var c in _clock.OrderByDescending(c => c.DaysBefore).ThenBy(c => c.Time).ToList())
            _reminderList.Children.Add(ReminderRow($"{Clock(c.Time)}, {DayText(c.DaysBefore)}", () => _clock.Remove(c)));
        foreach (var b in _before.OrderDescending().ToList())
            _reminderList.Children.Add(ReminderRow($"{Amount(b)} before the shift starts", () => _before.Remove(b)));
    }

    private View ReminderRow(string text, Action remove)
    {
        var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
        row.Add(new Label { Text = text, FontSize = 15, TextColor = Text, VerticalOptions = LayoutOptions.Center, LineBreakMode = LineBreakMode.WordWrap }, 0, 0);
        var x = new Button { Text = "Remove", FontSize = 13, HeightRequest = 34, Padding = new Thickness(10, 0), CornerRadius = 17, BackgroundColor = WarnSoft, TextColor = Warn };
        x.Clicked += (_, _) => { remove(); ShowReminders(); };
        row.Add(x, 1, 0);
        return row;
    }

    private string Clock(TimeOnly t) => t.ToString(_use24 ? "HH:mm" : "h:mm tt", System.Globalization.CultureInfo.InvariantCulture);

    private static string DayText(int days) => days switch
    {
        0 => "the day of the shift",
        1 => "the day before",
        7 => "1 week before",
        _ when days % 7 == 0 => $"{days / 7} weeks before",
        _ => $"{days} days before",
    };

    private static string Amount(TimeSpan t)
    {
        string N(double n, string unit) => $"{n:0.#} {unit}{(Math.Abs(n - 1) < 1e-9 ? "" : "s")}";
        if (t.TotalDays >= 7 && t.TotalDays % 7 == 0) return N(t.TotalDays / 7, "week");
        if (t.TotalDays >= 1 && t.TotalHours % 24 == 0) return N(t.TotalDays, "day");
        if (t.TotalHours >= 1 && t.TotalMinutes % 60 == 0) return N(t.TotalHours, "hour");
        return N(t.TotalMinutes, "minute");
    }

    /// <summary>The "add a reminder" controls: at a clock time some days ahead, or a set amount before the shift.</summary>
    private View ReminderAdder()
    {
        var atTime = Pill("At a set time", selected: true);
        var beforeStart = Pill("Before the shift");
        var byClock = true;

        // At a set time
        var picker = new TimePicker { Time = new TimeSpan(20, 0, 0), TextColor = Text, FontSize = 18, BackgroundColor = Colors.Transparent };
        var pickerBox = new Border { Content = picker, Padding = new Thickness(10, 0), Stroke = Divider, StrokeThickness = 1, BackgroundColor = Colors.White,
                                     StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } };
        var clockMode = Pill("");
        void ShowClockMode() { picker.Format = _use24 ? "HH:mm" : "h:mm tt"; clockMode.Text = _use24 ? "24-hour" : "AM / PM"; }
        clockMode.Clicked += (_, _) => { _use24 = !_use24; ShowClockMode(); ShowReminders(); };
        ShowClockMode();
        var daysBefore = 1;
        var dayChoices = new (string Text, int Days)[] { ("The day of the shift", 0), ("The day before", 1), ("2 days before", 2), ("3 days before", 3), ("1 week before", 7) };
        var dayPick = Pill("The day before  ▾");
        dayPick.Clicked += async (_, _) =>
        {
            var pick = await DisplayActionSheet("Which day?", "Cancel", null, dayChoices.Select(c => c.Text).ToArray());
            if (dayChoices.FirstOrDefault(c => c.Text == pick) is { Text: not null } chosen) { daysBefore = chosen.Days; dayPick.Text = chosen.Text + "  ▾"; }
        };
        var clockRow = new VerticalStackLayout
        {
            Spacing = 8,
            Children =
            {
                new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 }
                    .With(g => { g.Add(pickerBox, 0, 0); g.Add(clockMode, 1, 0); }),
                dayPick,
            },
        };

        // Before the shift
        var (amountBox, amount) = Box("1", "1", Keyboard.Numeric);
        amountBox.WidthRequest = 90;
        var units = new (string Text, TimeSpan One)[] { ("minutes", TimeSpan.FromMinutes(1)), ("hours", TimeSpan.FromHours(1)), ("days", TimeSpan.FromDays(1)), ("weeks", TimeSpan.FromDays(7)) };
        var unit = units[1];
        var unitPick = Pill("hours  ▾");
        unitPick.Clicked += async (_, _) =>
        {
            var pick = await DisplayActionSheet("Minutes, hours, days or weeks?", "Cancel", null, units.Select(u => u.Text).ToArray());
            if (units.FirstOrDefault(u => u.Text == pick) is { Text: not null } chosen) { unit = chosen; unitPick.Text = chosen.Text + "  ▾"; }
        };
        var beforeRow = new HorizontalStackLayout { Spacing = 8, IsVisible = false, Children = { amountBox, unitPick, new Label { Text = "before", TextColor = Text, FontSize = 15, VerticalOptions = LayoutOptions.Center } } };

        void Mode(bool clock)
        {
            byClock = clock;
            clockRow.IsVisible = clock; beforeRow.IsVisible = !clock;
            foreach (var (b, on) in new[] { (atTime, clock), (beforeStart, !clock) })
            { b.BackgroundColor = on ? Primary : OkSoft; b.TextColor = on ? Colors.White : Primary; }
        }
        atTime.Clicked += (_, _) => Mode(true);
        beforeStart.Clicked += (_, _) => Mode(false);

        var problem = Small("", Warn);
        var add = SecondaryButton("Add reminder", () =>
        {
            problem.Text = "";
            if (byClock)
            {
                var c = new ClockReminder(daysBefore, TimeOnly.FromTimeSpan(picker.Time ?? new TimeSpan(20, 0, 0)));
                if (!_clock.Contains(c)) _clock.Add(c);
            }
            else if (double.TryParse(amount.Text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 && n <= 1000)
            {
                var t = unit.One * n;
                if (!_before.Contains(t)) _before.Add(t);
            }
            else problem.Text = "Enter a number, like 1 or 30.";
            ShowReminders();
            return Task.CompletedTask;
        });

        return new VerticalStackLayout
        {
            Spacing = 10,
            Children = { Small("Add a reminder", Text), new HorizontalStackLayout { Spacing = 8, Children = { atTime, beforeStart } }, clockRow, beforeRow, problem, add },
        };
    }
}

/// <summary>Pick a time zone from the phone's list, with a search box.</summary>
public sealed class TimeZonePage : ContentPage
{
    private sealed record Zone(string Id, string Text);

    public TimeZonePage(string current, Action<string> picked)
    {
        // Reading every zone's offset takes seconds on a phone, so it happens off the screen's thread, once.
        var all = new List<Zone>();
        const int shown = 40;
        var rows = new VerticalStackLayout { Spacing = 0 };
        var more = Small("");
        var (searchBox, search) = Box("Search, e.g. Toronto", "");
        search.IsTextPredictionEnabled = false;   // a city search needs no word suggestions
        search.IsSpellCheckEnabled = false;
        var leaving = false;
        async Task Choose(string id)
        {
            if (leaving) return;
            leaving = true;
            search.Unfocus();
            picked(id);
            await Navigation.PopAsync();
        }
        void Fill()
        {
            var q = (search.Text ?? "").Trim().Replace(' ', '_');
            var hits = q.Length == 0 ? all : all.Where(z => z.Id.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();
            rows.Children.Clear();
            foreach (var z in hits.Take(shown))
            {
                var row = new Button
                {
                    Text = z.Text, FontSize = 16, TextColor = Text, BackgroundColor = CardColor, CornerRadius = 0, HeightRequest = 52,
                    Padding = new Thickness(16, 0), HorizontalOptions = LayoutOptions.Fill,
                };
                row.Clicked += async (_, _) => await Choose(z.Id);
                rows.Children.Add(row);
                rows.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            }
            if (all.Count == 0) return;
            more.Text = hits.Count == 0 ? "No time zone matches that." : hits.Count > shown ? $"Showing {shown} of {hits.Count}. Type a city to narrow it down." : "";
        }
        search.TextChanged += (_, _) => Fill();
        more.Text = "Loading time zones…";
        _ = Task.Run(LoadZones).ContinueWith(t =>
            MainThread.BeginInvokeOnMainThread(() => { all = t.Result; Fill(); }), TaskContinuationOptions.OnlyOnRanToCompletion);
        var list = new ScrollView { Content = rows, BackgroundColor = CardColor };

        BackgroundColor = Ui.Background;
        NavigationPage.SetHasNavigationBar(this, false);
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) }, Padding = new Thickness(20, 18, 20, 16), RowSpacing = 12 };
        grid.Add(new VerticalStackLayout { Spacing = 8, Children = { Title("Time zone"), Small($"Now: {current.Replace('_', ' ')}", Text), searchBox, more } }, 0, 0);
        grid.Add(new Border { Content = list, Stroke = Divider, StrokeThickness = 1, BackgroundColor = CardColor, StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 14 } }, 0, 1);
        grid.Add(SecondaryButton("Keep " + current.Replace('_', ' '), () => Choose(current)), 0, 2);
        Content = grid;
    }

    private static List<Zone>? _zones;

    /// <summary>Every zone on the phone; those on the phone's own offset first, so the likely ones show before any search.</summary>
    private static List<Zone> LoadZones()
    {
        if (_zones is not null) return _zones;
        var now = DateTime.UtcNow;
        var here = TimeZoneInfo.Local.GetUtcOffset(now);
        return _zones = TimeZoneInfo.GetSystemTimeZones()
            .Select(z => (Zone: new Zone(z.Id, $"{z.Id.Replace('_', ' ')}   (UTC{Offset(z.GetUtcOffset(now))})"), Near: z.GetUtcOffset(now) == here))
            .OrderByDescending(z => z.Near).ThenBy(z => z.Zone.Id, StringComparer.OrdinalIgnoreCase).Select(z => z.Zone).ToList();
    }

    private static string Offset(TimeSpan o) => $"{(o < TimeSpan.Zero ? "−" : "+")}{Math.Abs(o.Hours):00}:{Math.Abs(o.Minutes):00}";
}
