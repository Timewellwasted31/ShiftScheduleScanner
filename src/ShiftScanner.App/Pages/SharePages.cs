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
            p.ShareKey ??= ShiftPacket.NewKey();   // made once, on this phone
            s.Config.Save(p);
            phone.Unfocus();
            using var qr = QrCode.Render(new ShareCode(p.PrintedName, p.MyPhone, p.ShareKey).ToText());
            code.Source = AppState.ToPng(qr);
            under.Text = $"{p.PrintedName} · {p.MyPhone}";
            code.IsVisible = under.IsVisible = true;
        }

        // Picking the texts up automatically needs the phone's "receive SMS" permission.
        var pickup = Card(new VerticalStackLayout());
#if !ANDROID
        // iPhone gives no app access to incoming texts, so a week sent by text is pasted in below.
        pickup.Content = new VerticalStackLayout
        {
            Spacing = 6,
            Children =
            {
                Heading("When a shift text arrives"),
                Small("iPhone doesn't let apps read text messages. Copy the whole message in Messages and use \"Paste a shift text\" below.", Text),
            },
        };
#else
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
#endif

        Ui.Page(this, Stack(
                Small("PROFILE", Primary),
                Title("Get your shifts by text"),
                Body("A coworker who has this app photographs this code once. After that, each time they scan the schedule, their app offers to text you your shifts.", Muted),
                new VerticalStackLayout { Spacing = 6, Children = { Body("Your mobile number", size: 14), phoneBox, problem } },
                Card(new VerticalStackLayout { Spacing = 10, Children = { code, under, Small("The code holds your name as printed on the schedule, this number and your key. The key locks the texts sent to you: only someone who photographed this code can send a week your app accepts. It is shown here and nowhere else."),
                    TextButton("Make a new key", async () =>
                    {
                        if (!await DisplayAlert("Make a new key?", "Everyone who scanned your code before will have to scan the new one. Texts made with the old key will be refused.", "New key", "Cancel")) return;
                        p.ShareKey = ShiftPacket.NewKey();
                        s.Config.Save(p);
                        Show();
                    }) } }),
                pickup,
                Card(new VerticalStackLayout
                {
                    Spacing = 6,
                    Children =
                    {
                        Heading("Add a week from a text by hand"),
                        Small("If the app isn't allowed to receive texts, copy the whole message in your texting app and paste it here.", Text),
                        SecondaryButton("Paste a shift text", async () =>
                        {
                            var pasted = await DisplayPromptAsync("Paste the text", "Paste the whole message you were sent.", "Add", "Cancel", "Here are your shifts…");
                            if (string.IsNullOrWhiteSpace(pasted)) return;
                            var packet = ShiftPacket.TryDecode(pasted, p.ShareKey);
                            if (packet.Outcome == ShiftPacket.Outcome.NoCode) { await DisplayAlert("No shifts found", "That text doesn't hold a complete Shift Scanner code. Copy the whole message and try again.", "OK"); return; }
                            if (packet.Outcome == ShiftPacket.Outcome.WrongKey) { await DisplayAlert("Not made with your key", "That text wasn't made with your current key, so it was refused. Ask the sender to scan your code again.", "OK"); return; }
                            var week = ShiftPacket.ToWeek(packet.WeekStart, packet.Days, p, null);
                            if (s.Weeks.SaveReceived(week, DateTime.Now) is null) { await DisplayAlert("Already scanned", $"You scanned the week of {packet.WeekStart:MMM d} yourself, so your own scan was kept.", "OK"); return; }
                            await DisplayAlert("Week added", $"The week of {packet.WeekStart:MMM d} is on your home screen.", "OK");
                        }),
                    },
                })),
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
        s.Profile.Followers.Add(new Follower(code.Name, code.Phone, code.Key));
        s.Config.Save(s.Profile);
        Fill();
    }
}

/// <summary>Reached by swiping left on the home screen: the codes to show other people, and the settings.</summary>
public sealed class OptionsPage : ContentPage
{
    public OptionsPage()
    {
        Border Option(string icon, string heading, string text, Func<Page> page)
        {
            var row = new Grid { ColumnDefinitions = { new ColumnDefinition(44), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto) }, ColumnSpacing = 8 };
            row.Add(new Label { Text = icon, FontSize = 26, VerticalOptions = LayoutOptions.Center }, 0, 0);
            row.Add(new VerticalStackLayout { Spacing = 2, Children = { Heading(heading), Small(text, Text) } }, 1, 0);
            row.Add(new Label { Text = "›", FontSize = 26, TextColor = Primary, VerticalOptions = LayoutOptions.Center }, 2, 0);
            var card = Card(row);
            card.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await Navigation.PushAsync(page())) });
            return card;
        }
        Ui.Page(this, Stack(
                Small("OPTIONS", Primary),
                Title("Options"),
                Option("🔳", "My code", "Show the code a coworker scans to text you your shifts.", () => new MyCodePage()),
                Option("💬", "People I text", "Coworkers who get their shifts from your scans.", () => new FollowersPage()),
                Option("📲", "Share the app", "Show a code that puts Shift Scanner on another phone, Android or iPhone.", () => new ShareAppPage()),
                Option("👤", "Profile and setup", "Your details, how the schedule is read, calendar, coworkers.", () => new SettingsPage())),
            SecondaryButton("Back", () => Navigation.PopAsync()));
        OnSwipe(this, SwipeDirection.Right, () => Navigation.PopAsync());
    }
}

/// <summary>A code another phone's camera opens to download the app's latest release.</summary>
public sealed class ShareAppPage : ContentPage
{
    /// <summary>Always the newest published build: the release file keeps this exact name.</summary>
    public const string DownloadUrl = UpdateService.DownloadUrl;

    /// <summary>The browser version: the page an iPhone opens in Safari and adds to its Home Screen.</summary>
    public const string WebUrl = "https://timewellwasted31.github.io/ShiftScheduleScanner/";

    public ShareAppPage()
    {
        var code = new Image { WidthRequest = 300, HeightRequest = 300, HorizontalOptions = LayoutOptions.Center };
        var address = Small("").Center();
        var how = Body("", Muted);
        var note = Small("");
        var android = Pill("Android phone", true);
        var iphone = Pill("iPhone");

        void Show(bool forIphone)
        {
            var url = forIphone ? WebUrl : DownloadUrl;
            using var qr = QrCode.Render(url);
            code.Source = AppState.ToPng(qr);
            address.Text = url;
            how.Text = forIphone
                ? "Point the iPhone's camera at this code. It opens Shift Scanner in Safari: nothing to install. Then tap Share and \"Add to Home Screen\" so it opens like an app and keeps its saved weeks."
                : "Point another Android phone's camera at this code. It opens the download of the newest Shift Scanner for Android; tapping the downloaded file installs it.";
            note.Text = forIphone
                ? "This phone sends nothing: the iPhone loads the page from the project's public website, and its photos are read on the iPhone itself."
                : "The first time, Android asks that phone to allow installing from its browser. This phone sends nothing: the other phone downloads the app from the project's public release page.";
            foreach (var (pill, on) in new[] { (android, !forIphone), (iphone, forIphone) })
            {
                pill.BackgroundColor = on ? Primary : OkSoft;
                pill.TextColor = on ? Colors.White : Primary;
            }
        }

        android.Clicked += (_, _) => Show(false);
        iphone.Clicked += (_, _) => Show(true);
        Show(false);
        Ui.Page(this, Stack(
                Small("OPTIONS", Primary),
                Title("Share the app"),
                new HorizontalStackLayout { Spacing = 8, Children = { android, iphone } },
                how,
                Card(new VerticalStackLayout { Spacing = 10, Children = { code, address } }),
                note),
            SecondaryButton("Back", () => Navigation.PopAsync()));
        OnSwipe(this, SwipeDirection.Right, () => Navigation.PopAsync());
    }
}
