using Microsoft.Maui.Controls.Shapes;

namespace ShiftScanner.App.Services;

/// <summary>Colours and small building blocks so every screen looks the same.</summary>
public static class Ui
{
    public static readonly Color Primary = Color.FromArgb("#2E5E4E");
    public static readonly Color Background = Color.FromArgb("#F6F5F1");
    public static readonly Color CardColor = Colors.White;
    public static readonly Color Text = Color.FromArgb("#1F2421");
    public static readonly Color Muted = Color.FromArgb("#5F6B66");
    public static readonly Color Divider = Color.FromArgb("#E2E0D8");
    public static readonly Color Warn = Color.FromArgb("#B3412E");
    public static readonly Color WarnSoft = Color.FromArgb("#FBEDE9");
    public static readonly Color OkSoft = Color.FromArgb("#E7F1EC");
    /// <summary>Behind the schedule photo, and the highlight colour drawn on it.</summary>
    public static readonly Color Stage = Color.FromArgb("#141A17");
    public static readonly Color Highlight = Color.FromArgb("#E8A33D");

    public static Label Title(string text) => new()
    {
        Text = text, FontSize = 26, FontAttributes = FontAttributes.Bold, TextColor = Text, Margin = new Thickness(0, 4, 0, 2),
    };

    public static Label Heading(string text) => new()
    {
        Text = text, FontSize = 17, FontAttributes = FontAttributes.Bold, TextColor = Text,
    };

    public static Label Body(string text, Color? color = null, double size = 15) => new()
    {
        Text = text, FontSize = size, TextColor = color ?? Text, LineBreakMode = LineBreakMode.WordWrap,
    };

    public static Label Small(string text, Color? color = null) => Body(text, color ?? Muted, 13);

    /// <summary>"Step 2 of 4" over a thin progress bar.</summary>
    public static View Steps(int step, int total, string name)
    {
        var bar = new Grid { ColumnSpacing = 6, HeightRequest = 5, Margin = new Thickness(0, 6, 0, 0) };
        for (var i = 0; i < total; i++)
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            var seg = new Border
            {
                BackgroundColor = i < step ? Primary : Divider, StrokeThickness = 0,
                StrokeShape = new RoundRectangle { CornerRadius = 3 },
            };
            bar.Add(seg, i, 0);
        }
        return new VerticalStackLayout
        {
            Spacing = 2,
            Children = { Small($"STEP {step} OF {total} · {name.ToUpperInvariant()}", Primary), bar },
        };
    }

    public static Border Card(View content, Color? background = null, Color? stroke = null) => new()
    {
        Content = content,
        Padding = new Thickness(16, 14),
        BackgroundColor = background ?? CardColor,
        Stroke = stroke ?? Divider,
        StrokeThickness = 1,
        StrokeShape = new RoundRectangle { CornerRadius = 14 },
    };

    public static Button PrimaryButton(string text, Func<Task> onClick) => new Button
    {
        Text = text, BackgroundColor = Primary, TextColor = Colors.White, FontAttributes = FontAttributes.Bold,
        FontSize = 16, CornerRadius = 26, HeightRequest = 52, Margin = new Thickness(0, 4),
    }.OnTap(onClick);

    public static Button SecondaryButton(string text, Func<Task> onClick) => new Button
    {
        Text = text, BackgroundColor = Colors.Transparent, TextColor = Primary, BorderColor = Primary, BorderWidth = 1.5,
        FontSize = 15, CornerRadius = 26, HeightRequest = 48, Margin = new Thickness(0, 2),
    }.OnTap(onClick);

    public static Button OnTap(this Button b, Func<Task> onClick)
    {
        b.Clicked += async (_, _) =>
        {
            if (!b.IsEnabled) return;
            b.IsEnabled = false;
            try { await onClick(); }
            finally { b.IsEnabled = true; }
        };
        return b;
    }

    /// <summary>A quiet text-only button for the less likely answer.</summary>
    public static Button TextButton(string text, Func<Task> onClick) => new Button
    {
        Text = text, BackgroundColor = Colors.Transparent, TextColor = Primary, FontSize = 15, HeightRequest = 44, Padding = 0,
    }.OnTap(onClick);

    /// <summary>A small pill button used for choices inside a card (always dark text on a light pill).</summary>
    public static Button Pill(string text, bool selected = false) => new()
    {
        Text = text, FontSize = 14, HeightRequest = 40, CornerRadius = 20, Padding = new Thickness(14, 0),
        BackgroundColor = selected ? Primary : OkSoft, TextColor = selected ? Colors.White : Primary, FontAttributes = FontAttributes.Bold,
    };

    /// <summary>A text box with colours set explicitly, so it reads the same in light and dark mode.</summary>
    public static (Border Box, Entry Entry) Box(string placeholder, string value, Keyboard? keyboard = null)
    {
        var entry = new Entry
        {
            Placeholder = placeholder, Text = value, FontSize = 16, TextColor = Text, PlaceholderColor = Color.FromArgb("#9AA39F"),
            BackgroundColor = Colors.Transparent, Keyboard = keyboard ?? Keyboard.Default,
        };
        var box = new Border
        {
            Content = entry, Padding = new Thickness(10, 0), Stroke = Divider, StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 }, BackgroundColor = Colors.White,
        };
        return (box, entry);
    }

    /// <summary>A labelled text field.</summary>
    public static (View View, Entry Entry) Field(string label, string placeholder, string value, string? help = null)
    {
        var entry = new Entry { Placeholder = placeholder, Text = value, FontSize = 16, TextColor = Text, PlaceholderColor = Color.FromArgb("#9AA39F") };
        var box = new Border
        {
            Content = entry, Padding = new Thickness(10, 0), Stroke = Divider, StrokeThickness = 1,
            StrokeShape = new RoundRectangle { CornerRadius = 10 }, BackgroundColor = Colors.White,
        };
        var stack = new VerticalStackLayout { Spacing = 6, Children = { Body(label, size: 14) } };
        stack.Children.Add(box);
        if (help is not null) stack.Children.Add(Small(help));
        return (stack, entry);
    }

    /// <summary>A coloured dot and a word, for legends.</summary>
    public static View Legend(Color color, string text) => new HorizontalStackLayout
    {
        Spacing = 6,
        Children =
        {
            new Border { WidthRequest = 12, HeightRequest = 12, BackgroundColor = color, StrokeThickness = 0, StrokeShape = new RoundRectangle { CornerRadius = 6 }, VerticalOptions = LayoutOptions.Center },
            Small(text, Text),
        },
    };

    /// <summary>Standard page shell: scrolling content with a fixed bottom bar of buttons.</summary>
    public static ContentPage Page(ContentPage page, View content, params View[] bottom)
    {
        page.BackgroundColor = Background;
        NavigationPage.SetHasNavigationBar(page, false);
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        grid.Add(new ScrollView { Content = new VerticalStackLayout { Padding = new Thickness(20, 18, 20, 12), Spacing = 14, Children = { content } } }, 0, 0);
        if (bottom.Length > 0)
        {
            var bar = new VerticalStackLayout { Padding = new Thickness(20, 8, 20, 16), Spacing = 2, BackgroundColor = Background };
            foreach (var b in bottom) bar.Children.Add(b);
            grid.Add(bar, 0, 1);
        }
        page.Content = grid;
        return page;
    }

    /// <summary>Raised by the activity for a quick sideways swipe anywhere on the screen.</summary>
    public static event Action<SwipeDirection>? ScreenSwiped;
    public static void RaiseScreenSwiped(SwipeDirection direction) => ScreenSwiped?.Invoke(direction);

    /// <summary>
    /// Runs <paramref name="go"/> when the page is swiped in a direction, wherever on the screen the swipe
    /// starts (over a list, a card or empty space). Only the page on screen listens.
    /// </summary>
    public static void OnSwipe(ContentPage page, SwipeDirection direction, Func<Task> go)
    {
        var busy = false;
        async void Swiped(SwipeDirection d)
        {
            if (d != direction || busy) return;
            busy = true;
            try { await go(); }
            finally { busy = false; }
        }
        page.Appearing += (_, _) => { ScreenSwiped -= Swiped; ScreenSwiped += Swiped; };
        page.Disappearing += (_, _) => ScreenSwiped -= Swiped;
#if !ANDROID
        // No activity-level touch hook here: recognisers on the page and its scrolling content instead.
        var targets = new List<View>();
        if (page.Content is Grid grid)
        {
            targets.Add(grid);
            targets.AddRange(grid.Children.OfType<ScrollView>().Select(sc => sc.Content).OfType<View>());
        }
        foreach (var t in targets)
        {
            var swipe = new SwipeGestureRecognizer { Direction = direction, Threshold = 80 };
            swipe.Swiped += (_, _) => Swiped(direction);
            t.GestureRecognizers.Add(swipe);
        }
#endif
    }

    /// <summary>A quiet line that says where a swipe leads, and does the same when tapped.</summary>
    public static Label SwipeHint(string text, Func<Task> go)
    {
        var hint = new Label { Text = text, TextColor = Primary, FontSize = 14, FontAttributes = FontAttributes.Bold, HorizontalOptions = LayoutOptions.End, Padding = new Thickness(0, 6) };
        hint.GestureRecognizers.Add(new TapGestureRecognizer { Command = new Command(async () => await go()) });
        return hint;
    }

    public static VerticalStackLayout Stack(params View[] views)
    {
        var s = new VerticalStackLayout { Spacing = 14 };
        foreach (var v in views) s.Children.Add(v);
        return s;
    }
}
