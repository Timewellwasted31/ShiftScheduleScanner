using Microsoft.Maui.Controls.Shapes;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Setup;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>First screen of a first-time user.</summary>
public sealed class WelcomePage : ContentPage
{
    public WelcomePage()
    {
        var badge = new Border
        {
            WidthRequest = 84, HeightRequest = 84, BackgroundColor = Primary, StrokeThickness = 0, HorizontalOptions = LayoutOptions.Start,
            StrokeShape = new RoundRectangle { CornerRadius = 22 },
            Content = new Label { Text = "📅", FontSize = 40, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
        };
        View Point(string icon, string head, string text) => new HorizontalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new Label { Text = icon, FontSize = 22, VerticalOptions = LayoutOptions.Start },
                new VerticalStackLayout { Spacing = 2, WidthRequest = 280, Children = { Heading(head), Small(text) } },
            },
        };
        Ui.Page(this, Stack(
                new BoxView { HeightRequest = 30, Color = Colors.Transparent },
                badge,
                Title("Shift Scanner"),
                Body("Photograph the schedule posted at work. Get your shifts, ready for your calendar.", Muted, 17),
                new BoxView { HeightRequest = 6, Color = Colors.Transparent },
                Point("👤", "Only your row", "It finds your name and reads your shifts. Coworkers' hours are never saved."),
                Point("📵", "Works offline", "Reading happens on this phone. No account, no internet."),
                Point("✅", "You confirm everything", "Nothing is saved until you've checked it.")),
            PrimaryButton("Set up", () => Navigation.PushAsync(new ProfilePage())));
    }
}

/// <summary>Step 1: who you are.</summary>
public sealed class ProfilePage : ContentPage
{
    public ProfilePage()
    {
        var s = AppState.Current;
        var (nameView, name) = Field("Your name, as it's printed on the schedule", "e.g. Jordan Lee", s.Profile?.PrintedName ?? "",
            "Any order works: \"Lee, Jordan\" or \"Jordan Lee\".");
        var (empView, employer) = Field("Where you work", "e.g. Corner Market", s.Profile?.EmployerLabel ?? "", "Shown in your calendar: \"Corner Market Shift – CSR\".");
        var tz = AppConfig.LocalIanaTimeZone();
        var dayBefore = new CheckBox { IsChecked = true, Color = Primary };
        var hourBefore = new CheckBox { IsChecked = true, Color = Primary };
        View Check(CheckBox c, string text) => new HorizontalStackLayout { Spacing = 4, Children = { c, new Label { Text = text, FontSize = 15, TextColor = Text, VerticalOptions = LayoutOptions.Center } } };
        var error = Small("", Warn);

        Ui.Page(this, Stack(
                Steps(1, 4, "You"),
                Title("About you"),
                nameView, empView,
                Card(new VerticalStackLayout { Spacing = 4, Children = { Heading("Reminders"), Check(dayBefore, "1 day before each shift"), Check(hourBefore, "1 hour before each shift") } }),
                Card(new VerticalStackLayout { Spacing = 2, Children = { Heading("Time zone"), Body(tz), Small("From this phone. Shifts follow daylight saving automatically.") } }),
                error),
            PrimaryButton("Next", async () =>
            {
                if (string.IsNullOrWhiteSpace(name.Text) || name.Text.Count(char.IsLetter) < 2)
                {
                    error.Text = "Enter your name so I can find your row.";
                    return;
                }
                var p = s.Profile ?? AppConfig.NewProfile(name.Text.Trim(), "");
                p.PrintedName = name.Text.Trim();
                p.EmployerLabel = string.IsNullOrWhiteSpace(employer.Text) ? "Work" : employer.Text.Trim();
                p.TimeZoneId = tz;
                p.Reminders.Clear();
                if (dayBefore.IsChecked) p.Reminders.Add(TimeSpan.FromDays(1));
                if (hourBefore.IsChecked) p.Reminders.Add(TimeSpan.FromHours(1));
                s.Profile = p;
                await Navigation.PushAsync(new PhotoPage());
            }));
    }
}

/// <summary>Step 2: the example schedule photo.</summary>
public sealed class PhotoPage : ContentPage
{
    public PhotoPage()
    {
        View Tip(string n, string text) => new HorizontalStackLayout
        {
            Spacing = 12,
            Children =
            {
                new Border { WidthRequest = 28, HeightRequest = 28, BackgroundColor = OkSoft, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 14 },
                             Content = new Label { Text = n, TextColor = Primary, FontAttributes = FontAttributes.Bold, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center } },
                new Label { Text = text, FontSize = 15, TextColor = Text, WidthRequest = 290, VerticalOptions = LayoutOptions.Center },
            },
        };
        Ui.Page(this, Stack(
                Steps(2, 4, "Your schedule"),
                Title("Show me your schedule"),
                Body("Take a photo of a full week's schedule. I'll learn its layout from this one, so later weeks need just a snap.", Muted),
                Card(new VerticalStackLayout
                {
                    Spacing = 12,
                    Children =
                    {
                        Heading("For the best result"),
                        Tip("1", "Get the whole table in, including the row of day names."),
                        Tip("2", "Hold steady and tap the schedule to focus."),
                        Tip("3", "An angle or a curled page is fine. Magnets too."),
                    },
                })),
            PrimaryButton("Take photo", () => Pick(camera: true)),
            SecondaryButton("Choose from gallery", () => Pick(camera: false)));
    }

    private async Task Pick(bool camera)
    {
        FileResult? file;
        try
        {
            file = camera && MediaPicker.Default.IsCaptureSupported
                ? await MediaPicker.Default.CapturePhotoAsync()
                : await MediaPicker.Default.PickPhotoAsync();
        }
        catch (PermissionException) { await DisplayAlert("Camera", "Camera permission is needed to take the photo. You can choose one from the gallery instead.", "OK"); return; }
        if (file is null) return;
        if (!await AppState.Current.UsePhotoAsync(file)) { await DisplayAlert("Photo", "That photo couldn't be opened.", "OK"); return; }
        await Navigation.PushAsync(new ReadingPage(ReadingPage.Mode.Setup));
    }
}

/// <summary>While the photo is read. Setup and weekly scans both use it.</summary>
public sealed class ReadingPage : ContentPage
{
    public enum Mode { Setup, Scan }
    private readonly Mode _mode;
    private readonly Label _stage = Body("Getting ready…", Muted);
    private readonly Label _elapsed = Small("");
    private bool _started;

    public ReadingPage(Mode mode)
    {
        _mode = mode;
        Ui.Page(this, new VerticalStackLayout
        {
            Spacing = 18, Padding = new Thickness(0, 120, 0, 0),
            Children =
            {
                new ActivityIndicator { IsRunning = true, Color = Primary, WidthRequest = 56, HeightRequest = 56 },
                new Label { Text = "Reading your schedule", FontSize = 22, FontAttributes = FontAttributes.Bold, TextColor = Text, HorizontalOptions = LayoutOptions.Center },
                new VerticalStackLayout { HorizontalOptions = LayoutOptions.Center, Children = { _stage, _elapsed } },
                Small("Everything stays on this phone.").Center(),
            },
        });
    }

    protected override async void OnAppearing()
    {
        base.OnAppearing();
        if (_started) return;
        _started = true;
        var s = AppState.Current;
        var stages = new[] { "Straightening the photo", "Finding the table lines", "Reading the day headers", "Looking for your name", "Reading your row" };
        var clock = System.Diagnostics.Stopwatch.StartNew();
        using var cts = new CancellationTokenSource();
        _ = Task.Run(async () =>
        {
            while (!cts.IsCancellationRequested)
            {
                var i = Math.Min(stages.Length - 1, (int)(clock.Elapsed.TotalSeconds / 6));
                MainThread.BeginInvokeOnMainThread(() => { _stage.Text = stages[i] + "…"; _elapsed.Text = $"{clock.Elapsed.TotalSeconds:0} s"; });
                await Task.Delay(500);
            }
        });
        try
        {
            var ocr = await s.GetOcrAsync();
            if (_mode == Mode.Setup)
            {
                s.Analyzer = new SetupAnalyzer(s.Profile!, ocr);
                s.Proposal = await Task.Run(() => s.Analyzer.Analyze(s.Photo!));
                cts.Cancel();
                await Navigation.PushAsync(new LayoutPage());
            }
            else
            {
                var scanner = new ShiftScanner.Core.Scanning.ScheduleScanner(s.Profile!, ocr, s.Template);
                var result = await Task.Run(() => scanner.Scan(s.Photo!, DateOnly.FromDateTime(DateTime.Today)));
                cts.Cancel();
                await Navigation.PushAsync(new WeekPage(result.Week, setup: false));
            }
            Navigation.RemovePage(this);
        }
        catch (Exception ex) when (ex is SetupException or InvalidDataException)
        {
            cts.Cancel();
            await DisplayAlert("Can't use this photo", ex.Message, "Try another photo");
            await Navigation.PopAsync();
        }
        catch (Exception ex)
        {
            cts.Cancel();
            await DisplayAlert("Something went wrong", ex.Message, "OK");
            await Navigation.PopAsync();
        }
    }
}

internal static class ViewExtensions
{
    public static Label Center(this Label l) { l.HorizontalOptions = LayoutOptions.Center; l.HorizontalTextAlignment = TextAlignment.Center; return l; }
}
