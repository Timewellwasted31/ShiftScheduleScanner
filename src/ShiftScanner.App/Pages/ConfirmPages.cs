using Microsoft.Maui.Controls.Shapes;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Setup;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>Step 3: the table as found — numbered preview, what was left out, adjustable bounds.</summary>
public sealed class LayoutPage : ContentPage
{
    private readonly Image _preview = new() { Aspect = Aspect.AspectFit };
    private readonly Label _boundsText = Body("");

    public LayoutPage()
    {
        var p = AppState.Current.Proposal!;
        var columns = p.Assumptions.First(a => a.Id == "columns").Statement;
        var leftOut = new VerticalStackLayout { Spacing = 4 };
        foreach (var r in p.Removed) leftOut.Children.Add(Small($"•  {r.What}: {r.Why}", Text));
        if (p.Removed.Count == 0) leftOut.Children.Add(Small("Nothing — the whole table is in the photo.", Text));

        var cols = Stepper("Columns", p.FirstBand + 1, p.LastBand + 1, 1, p.Bands, (a, b) => p.SetBounds(a, b, null, null));
        var rows = Stepper("Rows", Math.Max(1, p.FirstRow), p.LastRow, 1, p.Rows - 1, (a, b) => p.SetBounds(null, null, a, b));

        Refresh();
        Ui.Page(this, Stack(
                Steps(3, 4, "Check what I found"),
                Title("Is this your schedule?"),
                Body("I kept the part of the table that's fully in the photo. Rows and columns are numbered so you can adjust them.", Muted),
                new Border { Content = _preview, StrokeThickness = 1, Stroke = Divider, StrokeShape = new RoundRectangle { CornerRadius = 12 }, BackgroundColor = Colors.White },
                new FlexLayout
                {
                    Wrap = Microsoft.Maui.Layouts.FlexWrap.Wrap, JustifyContent = Microsoft.Maui.Layouts.FlexJustify.Start,
                    Children = { Pad(Legend(Color.FromArgb("#28AA28"), "kept")), Pad(Legend(Color.FromArgb("#E64646"), "left out")),
                                 Pad(Legend(Color.FromArgb("#FF9600"), "hangs off the edge")), Pad(Legend(Color.FromArgb("#E650E6"), "your row")) },
                },
                Card(new VerticalStackLayout { Spacing = 10, Children = { Heading("The table"), _boundsText, cols, rows } }),
                Card(new VerticalStackLayout { Spacing = 6, Children = { Heading("What each column is"), Small(columns.Replace("Columns: ", ""), Text) } }),
                Card(new VerticalStackLayout { Spacing = 6, Children = { Heading("Left out"), leftOut } })),
            PrimaryButton("Looks right", () => Navigation.PushAsync(new CheckPage())),
            SecondaryButton("Use a different photo", () => Navigation.PopToRootAsync().ContinueWith(_ => MainThread.InvokeOnMainThreadAsync(() => Navigation.PushAsync(new PhotoPage()))).Unwrap()));

        View Stepper(string name, int from, int to, int min, int max, Action<int, int> apply)
        {
            var a = from; var b = to;
            var label = new Label { FontSize = 15, TextColor = Text, FontAttributes = FontAttributes.Bold };
            void Show() => label.Text = $"{name} {a} to {b}";
            Button Btn(string t, Action act) { var x = new Button { Text = t, WidthRequest = 46, HeightRequest = 40, CornerRadius = 20, BackgroundColor = OkSoft, TextColor = Primary, FontAttributes = FontAttributes.Bold, Padding = 0 }; x.Clicked += (_, _) => { act(); Show(); apply(a, b); Refresh(); }; return x; }
            Show();
            View Pair(string caption, Action left, Action right) => new HorizontalStackLayout
            {
                Spacing = 6,
                Children = { new Label { Text = caption, FontSize = 13, TextColor = Muted, VerticalOptions = LayoutOptions.Center, WidthRequest = 36 }, Btn("‹", left), Btn("›", right) },
            };
            return new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    label,
                    new HorizontalStackLayout
                    {
                        Spacing = 22,
                        Children =
                        {
                            Pair("start", () => { if (a > min) a--; }, () => { if (a < b) a++; }),
                            Pair("end", () => { if (b > a) b--; }, () => { if (b < max) b++; }),
                        },
                    },
                },
            };
        }
    }

    private static View Pad(View v) { v.Margin = new Thickness(0, 0, 14, 4); return v; }

    private void Refresh()
    {
        var p = AppState.Current.Proposal!;
        using var img = p.RenderPreview(1400);
        _preview.Source = AppState.ToImage(img);
        _boundsText.Text = $"Columns {p.FirstBand + 1}–{p.LastBand + 1}, rows {Math.Max(1, p.FirstRow)}–{p.LastRow} " +
                           $"({p.LastRow - Math.Max(1, p.FirstRow) + 1} people). Use the arrows to move an edge if I got it wrong.";
    }
}

/// <summary>Step 4: the remaining assumptions, each with a proposed answer the user can change.</summary>
public sealed class CheckPage : ContentPage
{
    private readonly List<Action> _apply = new();

    public CheckPage()
    {
        var s = AppState.Current;
        var p = s.Proposal!;
        var cards = new VerticalStackLayout { Spacing = 12 };

        foreach (var a in p.Assumptions)
        {
            switch (a.Id)
            {
                case "bounds" or "columns":
                    break;   // handled on the previous screen
                case "myrow":
                    cards.Children.Add(MyRowCard(p));
                    break;
                case "dateorder":
                {
                    var dm = new RadioButton { Content = "Day / month  (03/01 = 3 January)", IsChecked = p.DayFirst, GroupName = "order", TextColor = Text };
                    var md = new RadioButton { Content = "Month / day  (03/01 = March 1)", IsChecked = !p.DayFirst, GroupName = "order", TextColor = Text };
                    _apply.Add(() => p.DayFirst = dm.IsChecked);
                    cards.Children.Add(Question("How are dates written?", a.Statement, dm, md));
                    break;
                }
                case "weekstart":
                {
                    var picker = new Picker { ItemsSource = Enum.GetNames<DayOfWeek>(), SelectedIndex = (int)p.WeekStartsOn, TextColor = Text };
                    _apply.Add(() => p.WeekStartsOn = (DayOfWeek)picker.SelectedIndex);
                    cards.Children.Add(Question("First day of the week", "The leftmost day column.", picker));
                    break;
                }
                case "weekline":
                    cards.Children.Add(Question("The week's date", a.Statement));
                    break;
                case "usualstart":
                {
                    var tp = new TimePicker { Time = new TimeSpan(9, 0, 0), TextColor = Text };
                    _apply.Add(() => p.UsualStart = DateTime.Today.Add(tp.Time ?? new TimeSpan(9, 0, 0)).ToString("h:mmtt").ToLowerInvariant());
                    cards.Children.Add(Question("When do your shifts start?", "Your schedule shows hours, not times. Events will start at this time (marked as assumed).", tp));
                    break;
                }
                default:
                    if (a.Id.StartsWith("role:"))
                    {
                        var printed = a.Id[5..];
                        var (v, e) = Field($"Calendar label for \"{printed}\"", "short label", p.RoleLabels[printed]);
                        _apply.Add(() => { if (!string.IsNullOrWhiteSpace(e.Text)) p.RoleLabels[printed] = e.Text.Trim(); });
                        cards.Children.Add(Card(v));
                    }
                    else if (a.Id.StartsWith("shift:"))
                    {
                        var shift = a.Id[6..];
                        var (v, e) = Field($"Times of a \"{shift}\" shift", "e.g. 7am-3pm, or off", p.ShiftTimes.GetValueOrDefault(shift, ""),
                            "Until you fill this in, those days are flagged for review.");
                        _apply.Add(() =>
                        {
                            var t = e.Text?.Trim() ?? "";
                            if (t.Equals("off", StringComparison.OrdinalIgnoreCase) || TimeRangeParser.TryParse(t) is not null) p.ShiftTimes[shift] = t;
                        });
                        cards.Children.Add(Card(v));
                    }
                    else
                        cards.Children.Add(Question("Noticed", a.Statement));
                    break;
            }
        }

        Ui.Page(this, Stack(
                Steps(4, 4, "A few questions"),
                Title("Just checking"),
                Body("I've filled in what I could see. Change anything that's wrong.", Muted),
                cards),
            PrimaryButton("Show me my week", async () =>
            {
                if (p.MyRow is null) { await DisplayAlert("Your row", "Pick your row number first, so I know which shifts are yours.", "OK"); return; }
                foreach (var apply in _apply) apply();
                p.ApplyTo(s.Profile!);
                p.Reparse(s.Profile!);
                await Navigation.PushAsync(new WeekPage(p.ExampleWeek!, setup: true));
            }));
    }

    private static View Question(string head, string text, params View[] controls)
    {
        var stack = new VerticalStackLayout { Spacing = 6, Children = { Heading(head), Small(text, Text) } };
        foreach (var c in controls) stack.Children.Add(c);
        return Card(stack);
    }

    /// <summary>Your row: found by name, or picked by its number in the preview.</summary>
    private View MyRowCard(SetupProposal p)
    {
        var s = AppState.Current;
        var found = Body("");
        var rows = Enumerable.Range(1, p.Rows - 1).Select(r => $"Row {r}").ToList();
        var picker = new Picker { Title = "Pick your row", ItemsSource = rows, SelectedIndex = p.MyRow is { } r0 ? r0 - 1 : -1, TextColor = Text };
        var card = Card(new VerticalStackLayout());
        void Show()
        {
            var ok = p.MyRow is not null;
            found.Text = ok ? $"Row {p.MyRow}: \"{p.MyRowPrintedName}\"" : $"I couldn't find \"{s.Profile!.PrintedName}\" (best match {p.MyRowScore:P0}). Find your row number in the picture on the previous screen.";
            found.TextColor = ok ? Text : Warn;
            card.BackgroundColor = ok ? OkSoft : WarnSoft;
        }
        picker.SelectedIndexChanged += async (_, _) =>
        {
            var row = picker.SelectedIndex + 1;
            if (row < 1 || row == p.MyRow) return;
            found.Text = "Reading that row…";
            await Task.Run(() => s.Analyzer!.UseRow(p, row, s.Photo!));
            Show();
        };
        Show();
        card.Content = new VerticalStackLayout { Spacing = 6, Children = { Heading("Your row"), found, Small("Not you? Pick your row:"), picker } };
        return card;
    }
}

/// <summary>A week as read: the setup example (before saving) or a weekly scan.</summary>
public sealed class WeekPage : ContentPage
{
    public WeekPage(WeekResult week, bool setup)
    {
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
            if (role.Length > 0)
                row.Add(new Border { BackgroundColor = OkSoft, StrokeThickness = 0, Padding = new Thickness(10, 4), StrokeShape = new RoundRectangle { CornerRadius = 12 }, VerticalOptions = LayoutOptions.Center,
                                     Content = new Label { Text = role, TextColor = Primary, FontSize = 13, FontAttributes = FontAttributes.Bold } }, 2, 0);
            list.Children.Add(row);
            list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
        }

        var flags = week.Flags.Where(f => f.Severity != FlagSeverity.Info).ToList();
        var flagStack = new VerticalStackLayout { Spacing = 6, Children = { Heading(flags.Count == 0 ? "Everything checks out" : "Needs a look") } };
        if (flags.Count == 0) flagStack.Children.Add(Small("The printed total matches the shifts I read.", Text));
        foreach (var f in flags.Take(8))
            flagStack.Children.Add(Small("•  " + (f.DayIndex is { } i && i < week.Days.Count ? $"{week.Days[i].Date:ddd}: " : "") + f.Message, Text));

        var total = week.PrintedNetHours is { } ph
            ? $"Printed total {ph:0.##} h · I count {week.CalculatedNetHours:0.##} h"
            : $"I count {week.CalculatedNetHours:0.##} h";

        Ui.Page(this, Stack(
                setup ? Steps(4, 4, "Your week") : Small("THIS WEEK", Primary),
                Title(setup ? "Here's your week" : $"Week of {week.WeekStart:MMM d}"),
                Body(setup ? "As I read it from your photo. If it's right, I'll remember how to read your schedule." : total, Muted),
                Card(list, stroke: Divider),
                setup ? Small(total) : new BoxView { HeightRequest = 0 },
                Card(flagStack, background: flags.Count == 0 ? OkSoft : WarnSoft, stroke: flags.Count == 0 ? OkSoft : WarnSoft)),
            setup
                ? PrimaryButton("Save my setup", async () =>
                {
                    var p = s.Proposal!;
                    s.Template = p.BuildTemplate();
                    s.Config.Save(s.Profile!);
                    s.Config.Save(s.Template);
                    Application.Current!.Windows[0].Page = new NavigationPage(new HomePage(justSetUp: true));
                    await Task.CompletedTask;
                })
                : PrimaryButton("Done", () => Navigation.PopToRootAsync()),
            setup ? SecondaryButton("Something's wrong", () => Navigation.PopAsync()) : new BoxView { HeightRequest = 0 });
    }
}

/// <summary>After setup: scan each week's schedule.</summary>
public sealed class HomePage : ContentPage
{
    public HomePage(bool justSetUp = false)
    {
        var s = AppState.Current;
        var t = s.Template!;
        var first = s.Profile!.PrintedName.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries) is { Length: > 1 } parts && s.Profile.PrintedName.Contains(',') ? parts[1] : s.Profile.PrintedName.Split(' ')[0];
        var kind = t.CellKind switch
        {
            CellKind.ShiftName => "shift names (with the times you gave)",
            CellKind.Hours => $"hours, starting at {t.UsualStart}",
            _ => t.TimesWithoutAmPm ? "times without am/pm" : "times and roles",
        };
        Ui.Page(this, Stack(
                new BoxView { HeightRequest = 20, Color = Colors.Transparent },
                justSetUp
                    ? Card(new VerticalStackLayout { Spacing = 4, Children = { Heading("✓ You're set up"), Small("From now on, just photograph each new week.", Text) } }, OkSoft, OkSoft)
                    : new BoxView { HeightRequest = 0 },
                Title($"Hi {first}"),
                Body("Photograph this week's schedule to read your shifts.", Muted),
                Card(new VerticalStackLayout
                {
                    Spacing = 4,
                    Children =
                    {
                        Heading("Your schedule"),
                        Small($"Week starts {t.WeekStartsOn} · dates {(t.DayFirst ? "day/month" : "month/day")} · cells hold {kind}" +
                              (t.HasTotalColumn ? " · has a total-hours column" : ""), Text),
                        Small($"Looking for \"{s.Profile.PrintedName}\" · {s.Profile.EmployerLabel} · {s.Profile.TimeZoneId}"),
                    },
                })),
            PrimaryButton("Scan this week's schedule", () => Pick(true)),
            SecondaryButton("Choose a photo", () => Pick(false)),
            new Button { Text = "Redo setup", BackgroundColor = Colors.Transparent, TextColor = Muted, FontSize = 14 }.With(b => b.Clicked += async (_, _) =>
                await Navigation.PushAsync(new ProfilePage())));
    }

    private async Task Pick(bool camera)
    {
        var file = camera && MediaPicker.Default.IsCaptureSupported ? await MediaPicker.Default.CapturePhotoAsync() : await MediaPicker.Default.PickPhotoAsync();
        if (file is null || !await AppState.Current.UsePhotoAsync(file)) return;
        await Navigation.PushAsync(new ReadingPage(ReadingPage.Mode.Scan));
    }
}

internal static class Fluent
{
    public static T With<T>(this T v, Action<T> act) { act(v); return v; }
}
