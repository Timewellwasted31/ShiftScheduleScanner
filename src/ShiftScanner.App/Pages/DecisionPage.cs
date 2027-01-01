using OpenCvSharp;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Storage;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>
/// One day the reader would not decide: shows the cell from the photo and what was read, and lets the
/// user say what it is. Nothing here is guessed; the day only becomes a shift when the user says so.
/// </summary>
public sealed class DecisionPage : ContentPage
{
    public DecisionPage(SavedWeek saved, int dayIndex)
    {
        var s = AppState.Current;
        var profile = s.Profile!;
        var week = saved.Week;
        var day = week.Days[dayIndex];
        var pending = WeekDecision.Pending(week);
        var flags = week.Flags.Where(f => f.DayIndex == dayIndex && f.Severity != FlagSeverity.Info).ToList();
        var printedRole = WeekDecision.PrintedRoleText(day);
        var unknownRole = printedRole is not null && flags.Any(f => f.Code == FlagCode.UnknownRole);

        // The cell as it is in the photo.
        View picture;
        if (s.Weeks.LoadPicture(week.WeekStart, dayIndex) is { } p)
        {
            using var mat = Mat.FromPixelData(p.Height, p.Width, MatType.CV_8UC3, p.Bgr);
            picture = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Small($"{day.Date:dddd} in your row, from your photo", Text),
                    new Image { Source = AppState.ToPng(mat), Aspect = Aspect.AspectFit, HeightRequest = Math.Clamp(300.0 * p.Height / p.Width, 80, 240) },
                },
            };
        }
        else
            picture = Small(saved.ReceivedByText ? "This week came by text, so there is no photo of it. Check the posted schedule."
                                                 : "The picture of this cell isn't kept any more. Check the posted schedule, or scan the week again.", Text);

        var why = new VerticalStackLayout { Spacing = 4, Children = { Heading("Why I didn't decide") } };
        foreach (var f in flags) why.Children.Add(Small("•  " + f.Message, Text));
        if (flags.Count == 0) why.Children.Add(Small("•  This day could not be read clearly.", Text));
        if (!string.IsNullOrWhiteSpace(day.RawText))
            why.Children.Add(Small("I read: \"" + string.Join(" / ", day.RawText.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) + "\"", Muted));

        // The answer: times (as read, when there were any) and the role.
        TimePicker Picker(TimeOnly? time, int fallbackHour) => new()
        {
            Time = (time ?? new TimeOnly(fallbackHour, 0)).ToTimeSpan(), Format = "h:mm tt", TextColor = Text, FontSize = 18, BackgroundColor = Colors.Transparent,
        };
        View Boxed(string label, View inner) => new VerticalStackLayout
        {
            Spacing = 4,
            Children =
            {
                Small(label, Primary),
                new Border { Content = inner, Padding = new Thickness(10, 0), Stroke = Divider, StrokeThickness = 1, BackgroundColor = Colors.White,
                             StrokeShape = new Microsoft.Maui.Controls.Shapes.RoundRectangle { CornerRadius = 10 } },
            },
        };
        var start = Picker(day.Start, 9);
        var end = Picker(day.End, 17);
        var times = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star) }, ColumnSpacing = 10 };
        times.Add(Boxed("Starts", start), 0, 0);
        times.Add(Boxed("Ends", end), 1, 0);
        var (roleBox, role) = Box("optional", printedRole ?? "");
        var remember = new Switch { IsToggled = true, OnColor = OkSoft, ThumbColor = Primary, VerticalOptions = LayoutOptions.Center };
        var rememberRow = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, IsVisible = unknownRole };
        var alsoSettles = unknownRole ? WeekDecision.SameRoleOnly(week, dayIndex) : [];
        rememberRow.Add(Small($"Remember \"{printedRole}\" as a role, so it isn't asked again"
            + (alsoSettles.Count > 0 ? $". This also settles {string.Join(", ", alsoSettles.Select(i => week.Days[i].Date.ToString("ddd")))}, which wait{(alsoSettles.Count == 1 ? "s" : "")} only on this role." : ""), Text).With(l => l.VerticalOptions = LayoutOptions.Center), 0, 0);
        rememberRow.Add(remember, 1, 0);
        var answer = new VerticalStackLayout
        {
            Spacing = 10,
            Children =
            {
                Heading("If you work that day"),
                Small(day.Start is null ? "I couldn't read the times. Set them from the schedule." : "These are the times I read. Change them if they're wrong.", Text),
                times,
                new VerticalStackLayout { Spacing = 4, Children = { Small("Role, as it should show in your calendar", Primary), roleBox } },
                rememberRow,
            },
        };

        async Task Finish(WeekResult decided)
        {
            saved.Week = decided;
            // A changed week is not "in the calendar" until it is added again; its old events are replaced then.
            saved.AddedToCalendarAt = null;
            s.Weeks.Save(saved);
            s.Weeks.DeletePicture(week.WeekStart, dayIndex);
            var nav = Navigation;
            var old = nav.NavigationStack.OfType<WeekPage>().LastOrDefault();
            nav.InsertPageBefore(new WeekPage(decided, setup: false, saved), this);
            if (old is not null) nav.RemovePage(old);
            // Straight on to the next day that needs an answer, if there is one.
            if (WeekDecision.Pending(decided) is { Count: > 0 } left) nav.InsertPageBefore(new DecisionPage(saved, left[0]), this);
            await nav.PopAsync();
        }

        Ui.Page(this, Stack(
                Small(pending.Count > 1 ? $"NEEDS A LOOK · {pending.IndexOf(dayIndex) + 1} OF {pending.Count}" : "NEEDS A LOOK", Warn),
                Title($"What's on {day.Date:dddd, MMM d}?"),
                Card(picture, stroke: Divider),
                Card(why, background: WarnSoft, stroke: WarnSoft),
                Card(answer, stroke: Divider)),
            PrimaryButton("I work this shift", async () =>
            {
                TimeOnly At(TimePicker picker) => TimeOnly.FromTimeSpan(picker.Time is TimeSpan t ? t : TimeSpan.Zero);
                var (from, to) = (At(start), At(end));
                if (from == to) { await DisplayAlert("Shift times", "The start and end are the same. Set the times from the schedule.", "OK"); return; }
                if (to < from && !await DisplayAlert("Shift times", $"{from:h:mm tt} to {to:h:mm tt} ends the next day. Is that right?", "Yes, overnight", "No, fix it")) return;
                var typed = role.Text?.Trim() ?? "";
                var roleName = typed;
                var learned = unknownRole && remember.IsToggled && typed.Length > 0;
                if (learned)
                {
                    // Learned the same way setup learns a role: the printed text, and the short name to show.
                    profile.Roles.RemoveAll(r => string.Equals(r.Printed, printedRole, StringComparison.OrdinalIgnoreCase));
                    profile.Roles.Add(new RoleMapping(printedRole!, typed));
                    s.Config.Save(profile);
                    roleName = printedRole!;
                }
                var decided = WeekDecision.Shift(week, dayIndex, from, to, roleName, profile, s.Template);
                if (learned)
                {
                    decided = WeekDecision.SettleSameRole(decided, alsoSettles, roleName, profile, s.Template);
                    foreach (var i in alsoSettles) s.Weeks.DeletePicture(week.WeekStart, i);
                }
                await Finish(decided);
            }),
            SecondaryButton("I'm off that day", () => Finish(WeekDecision.Off(week, dayIndex, profile, s.Template))),
            TextButton("Decide later", () => Navigation.PopAsync()));
    }
}

internal static class ListIndex
{
    public static int IndexOf(this IReadOnlyList<int> list, int value)
    {
        for (var i = 0; i < list.Count; i++) if (list[i] == value) return i;
        return -1;
    }
}
