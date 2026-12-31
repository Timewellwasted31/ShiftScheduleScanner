using Microsoft.Maui.Controls.Shapes;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Setup;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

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
                    s.Analyzer?.Forget();   // nothing read from other rows outlives setup
                    s.Analyzer = null;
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
