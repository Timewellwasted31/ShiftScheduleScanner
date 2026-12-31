using ShiftScanner.App.Services;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>Choose which of the phone's calendars the shifts go into.</summary>
public sealed class CalendarPage : ContentPage
{
    private readonly VerticalStackLayout _list = new() { Spacing = 10 };
    private readonly Action? _changed;

    public CalendarPage(Action? changed = null)
    {
        _changed = changed;
        Ui.Page(this, Stack(
                Title("Your calendar"),
                Body("Pick where your shifts should go. Samsung Calendar, Google Calendar and other calendar apps all show whichever one you choose.", Muted),
                _list),
            SecondaryButton("Back", () => Navigation.PopAsync()));
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        await Fill();
    }

    private async Task Fill()
    {
        var s = AppState.Current;
        _list.Children.Clear();
        if (!await CalendarService.HasPermissionAsync())
        {
            _list.Children.Add(Card(new VerticalStackLayout
            {
                Spacing = 8,
                Children =
                {
                    Heading("Allow calendar access"),
                    Small("The app needs your permission to see the phone's calendars and add your shifts. It only ever changes the events it added itself.", Text),
                    PrimaryButton("Allow", async () =>
                    {
                        if (!await CalendarService.EnsurePermissionAsync())
                            await DisplayAlert("Calendar", "Calendar access wasn't allowed. You can turn it on in the phone's Settings › Apps › Shift Scanner › Permissions.", "OK");
                        await Fill();
                    }),
                },
            }));
            return;
        }

        var current = s.Profile?.TargetCalendarId;
        List<PhoneCalendar> calendars;
        try { calendars = await Task.Run(CalendarService.List); }
        catch (Exception ex) { _list.Children.Add(Small("The phone's calendars couldn't be read: " + ex.Message, Warn)); return; }

        if (current is not null && calendars.FirstOrDefault(c => c.Id == current) is { } now)
            _list.Children.Add(Card(new VerticalStackLayout { Spacing = 2, Children = { Heading("✓ Connected"), Small($"{now.Name} · {now.Where}", Text) } }, OkSoft, OkSoft));

        foreach (var c in calendars)
            _list.Children.Add(Choice(c.Name, c.Where + (c.OnThisPhoneOnly ? "" : " · the phone syncs it to that account"), c.Id == current, () => Task.FromResult(c)));

        if (!calendars.Any(c => c.OnThisPhoneOnly && c.Account == "Shift Scanner"))
            _list.Children.Add(Choice("Keep it on this phone only", "A new calendar that is never synced anywhere. It shows in your calendar apps like any other.", false,
                () => Task.Run(CalendarService.EnsureLocalCalendar)));

        if (current is not null)
            _list.Children.Add(TextButton("Disconnect the calendar", async () =>
            {
                s.Profile!.TargetCalendarId = null; s.Profile.TargetCalendarName = null;
                s.Config.Save(s.Profile);
                _changed?.Invoke();
                await Fill();
            }));
    }

    private View Choice(string name, string detail, bool selected, Func<Task<PhoneCalendar>> get)
    {
        var card = Card(new VerticalStackLayout { Spacing = 2, Children = { Heading((selected ? "✓ " : "") + name), Small(detail) } },
            selected ? OkSoft : null, selected ? Primary : null);
        card.GestureRecognizers.Add(new TapGestureRecognizer
        {
            Command = new Command(async () =>
            {
                var s = AppState.Current;
                try
                {
                    var c = await get();
                    s.Profile!.TargetCalendarId = c.Id;
                    s.Profile.TargetCalendarName = c.Name;
                    s.Config.Save(s.Profile);
                    _changed?.Invoke();
                    await Navigation.PopAsync();
                }
                catch (Exception ex) { await DisplayAlert("Calendar", "That calendar couldn't be used: " + ex.Message, "OK"); }
            }),
        });
        return card;
    }
}
