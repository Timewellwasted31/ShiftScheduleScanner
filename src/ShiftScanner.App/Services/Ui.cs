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

    private static Button OnTap(this Button b, Func<Task> onClick)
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

    public static VerticalStackLayout Stack(params View[] views)
    {
        var s = new VerticalStackLayout { Spacing = 14 };
        foreach (var v in views) s.Children.Add(v);
        return s;
    }
}
