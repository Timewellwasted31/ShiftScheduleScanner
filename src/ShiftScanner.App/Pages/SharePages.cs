using OpenCvSharp;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Sharing;
using static ShiftScanner.App.Services.Ui;

namespace ShiftScanner.App.Pages;

/// <summary>The user's own code: their printed name and mobile number, for a coworker's phone to photograph.</summary>
public sealed class MyCodePage : ContentPage
{
    public MyCodePage()
    {
        var s = AppState.Current;
        var p = s.Profile!;
        var (phoneBox, phone) = Box("e.g. 555 010 2030", p.MyPhone ?? "", Keyboard.Telephone);
        var problem = Small("", Warn);
        var code = new Image { WidthRequest = 300, HeightRequest = 300, HorizontalOptions = LayoutOptions.Center, IsVisible = false };
        var under = Small("", Text).Center();
        under.IsVisible = false;

        void Show()
        {
            problem.Text = "";
            if (!ShareCode.IsPhone(phone.Text))
            {
                code.IsVisible = under.IsVisible = false;
                problem.Text = "Enter your mobile number, with the area code.";
                return;
            }
            p.MyPhone = ShareCode.CleanPhone(phone.Text);
            s.Config.Save(p);
            phone.Unfocus();
            using var qr = QrCode.Render(new ShareCode(p.PrintedName, p.MyPhone).ToText());
            code.Source = AppState.ToPng(qr);
            under.Text = $"{p.PrintedName} · {p.MyPhone}";
            code.IsVisible = under.IsVisible = true;
        }

        // Picking the texts up automatically needs the phone's "receive SMS" permission.
        var pickup = Card(new VerticalStackLayout());
        async Task ShowPickup()
        {
            var allowed = await Permissions.CheckStatusAsync<ReceiveSmsPermission>() == PermissionStatus.Granted;
            var stack = new VerticalStackLayout
            {
                Spacing = 6,
                Children =
                {
                    Heading(allowed ? "✓ Shift texts are picked up automatically" : "Pick the texts up automatically"),
                    Small(allowed ? "When a coworker's text with your shifts arrives, the week appears on your home screen. Other texts are ignored."
                        : "Allow the app to receive texts, and a coworker's text with your shifts puts the week straight onto your home screen. Only texts carrying the app's code are used; every other text is ignored and nothing is kept from it.", Text),
                },
            };
            if (!allowed)
                stack.Children.Add(SecondaryButton("Allow", async () =>
                {
                    if (await Permissions.RequestAsync<ReceiveSmsPermission>() != PermissionStatus.Granted)
                        await DisplayAlert("Text messages", "Receiving texts wasn't allowed. You can turn it on in the phone's Settings › Apps › Shift Scanner › Permissions › SMS.", "OK");
                    await ShowPickup();
                }));
            pickup.Content = stack;
            pickup.BackgroundColor = allowed ? OkSoft : CardColor;
            pickup.Stroke = allowed ? OkSoft : Divider;
        }
        _ = ShowPickup();

        Ui.Page(this, Stack(
                Small("PROFILE", Primary),
                Title("Get your shifts by text"),
                Body("A coworker who has this app photographs this code once. After that, each time they scan the schedule, their app offers to text you your shifts.", Muted),
                new VerticalStackLayout { Spacing = 6, Children = { Body("Your mobile number", size: 14), phoneBox, problem } },
                Card(new VerticalStackLayout { Spacing = 10, Children = { code, under, Small("The code holds only your name as printed on the schedule and this number. It is shown here and nowhere else; nothing is sent by this phone.") } }),
                pickup),
            PrimaryButton("Show my code", () => { Show(); return Task.CompletedTask; }),
            SecondaryButton("Back", () => Navigation.PopAsync()));
        phone.Completed += (_, _) => Show();
        if (ShareCode.IsPhone(p.MyPhone)) Show();
    }
}

/// <summary>The coworkers this phone texts their shifts to: add one by photographing their code, or remove one.</summary>
public sealed class FollowersPage : ContentPage
{
    private readonly VerticalStackLayout _list = new() { Spacing = 0 };

    public FollowersPage()
    {
        Ui.Page(this, Stack(
                Small("PROFILE", Primary),
                Title("Text coworkers their shifts"),
                Body("Ask the coworker to open Profile › Show my code on their phone, then photograph it. After each schedule you scan, you get a button that opens a text to them with their shifts; you press send.", Muted),
                Card(_list),
                Small("Their row is read twice, like your own. A day that isn't clear is sent as \"couldn't be read\", never as a guess.")),
            PrimaryButton("Scan a coworker's code", () => Add(camera: true)),
            SecondaryButton("Choose a photo of a code", () => Add(camera: false)),
            SecondaryButton("Back", () => Navigation.PopAsync()));
        Fill();
    }

    private void Fill()
    {
        var s = AppState.Current;
        var followers = s.Profile!.Followers;
        _list.Children.Clear();
        _list.Children.Add(Heading("People you text"));
        if (followers.Count == 0) _list.Children.Add(Small("Nobody yet.", Text));
        foreach (var f in followers.ToList())
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, Padding = new Thickness(0, 10), ColumnSpacing = 8 };
            row.Add(new VerticalStackLayout { Children = { new Label { Text = f.Name, FontSize = 15, TextColor = Text, LineBreakMode = LineBreakMode.TailTruncation }, Small(f.Phone) } }, 0, 0);
            var x = new Button { Text = "Remove", FontSize = 13, HeightRequest = 34, Padding = new Thickness(10, 0), CornerRadius = 17, BackgroundColor = WarnSoft, TextColor = Warn, VerticalOptions = LayoutOptions.Center };
            x.Clicked += (_, _) => { followers.Remove(f); s.Config.Save(s.Profile); Fill(); };
            row.Add(x, 1, 0);
            _list.Children.Add(new BoxView { HeightRequest = 1, Color = Divider });
            _list.Children.Add(row);
        }
    }

    private async Task Add(bool camera)
    {
        var s = AppState.Current;
        FileResult? file;
        try { file = camera && MediaPicker.Default.IsCaptureSupported ? await MediaPicker.Default.CapturePhotoAsync() : await MediaPicker.Default.PickPhotoAsync(); }
        catch (PermissionException) { await DisplayAlert("Camera", "Camera permission is needed to photograph the code. You can choose a photo instead.", "OK"); return; }
        if (file is null) return;

        ShareCode? code;
        try
        {
            using var stream = await file.OpenReadAsync();
            using var memory = new MemoryStream();
            await stream.CopyToAsync(memory);
            code = await Task.Run(() =>
            {
                using var photo = Cv2.ImDecode(memory.ToArray(), ImreadModes.Color);
                return photo.Empty() ? null : ShareCode.TryParse(QrCode.Read(photo));
            });
        }
        catch (Exception) { code = null; }
        if (code is null)
        {
            await DisplayAlert("No code found", "That photo doesn't show a Shift Scanner code clearly. Fill most of the picture with the code, hold steady, and try again.", "OK");
            return;
        }
        if (NameMatcher.Score(s.Profile!.PrintedName, code.Name) >= NameMatcher.Threshold)
        {
            await DisplayAlert("That's your own code", "Scan a coworker's code, shown on their phone.", "OK");
            return;
        }
        if (!await DisplayAlert($"Text {code.Name} their shifts?",
                $"After each schedule you scan, you'll get a button to text their shifts to {code.Phone}. The message opens in your texting app and you press send. Your carrier's usual text charges apply.",
                "Add", "Cancel")) return;
        s.Profile.Followers.RemoveAll(f => f.Phone == code.Phone || NameMatcher.Score(f.Name, code.Name) >= 0.95);
        s.Profile.Followers.Add(new Follower(code.Name, code.Phone));
        s.Config.Save(s.Profile);
        Fill();
    }
}
