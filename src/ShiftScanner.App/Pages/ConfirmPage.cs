using Microsoft.Maui.Controls.Shapes;
using Microsoft.Maui.Layouts;
using OpenCvSharp;
using ShiftScanner.App.Services;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Setup;
using static ShiftScanner.App.Services.Ui;
using Point2f = OpenCvSharp.Point2f;
using CvRect = OpenCvSharp.Rect;
using Rect = Microsoft.Maui.Graphics.Rect;
using Point = Microsoft.Maui.Graphics.Point;

namespace ShiftScanner.App.Pages;

/// <summary>
/// Steps 3 and 4: everything setup found, confirmed one question at a time on the photo itself.
/// The part each question is about is lit and the rest dimmed, so the user sees what they agree to.
/// </summary>
public sealed class ConfirmPage : ContentPage
{
    private sealed class Step
    {
        public required string Question { get; init; }
        public string? Detail { get; init; }
        public required List<FocusRange> Lit { get; init; }
        public CvRect? Crop { get; init; }
        public CvRect? LitRect { get; init; }
        public List<(string Text, Point2f At)> Chips { get; init; } = new();
        public bool Handles { get; init; }
        public View? Input { get; init; }
        /// <summary>Main answer; returns false to stay on this step. Null when the answer is a tap or a choice.</summary>
        public Func<Task<bool>>? OnYes { get; init; }
        public string Yes { get; init; } = "✓   Yes";
        /// <summary>Answers offered as buttons instead of a single yes (the first is the app's guess).</summary>
        public List<(string Text, Action Pick)> Choices { get; init; } = new();
        public string? Alt { get; init; }
        public Func<Task>? OnAlt { get; init; }
        public Func<int, int, Task>? OnTapCell { get; init; }
    }

    private readonly SetupProposal _p = AppState.Current.Proposal!;
    private readonly AbsoluteLayout _stage = new() { BackgroundColor = Stage };
    private readonly Image _image = new() { Aspect = Aspect.Fill };
    private readonly ActivityIndicator _busy = new() { Color = Highlight, IsRunning = false, IsVisible = false, WidthRequest = 48, HeightRequest = 48 };
    private readonly Label _count = new() { FontSize = 13, TextColor = Colors.White, VerticalOptions = LayoutOptions.Center, FontAttributes = FontAttributes.Bold };
    private readonly VerticalStackLayout _panel = new() { Spacing = 8, Padding = new Thickness(20, 16, 20, 16) };
    private readonly List<View> _overlays = new();
    private List<Step> _steps = new();
    private FocusView? _view;
    private int _index;
    private bool _pickRow;
    private double _fit = 1, _ox, _oy;

    public ConfirmPage()
    {
        BackgroundColor = Stage;
        NavigationPage.SetHasNavigationBar(this, false);

        var back = new Button { Text = "‹  Back", BackgroundColor = Colors.Transparent, TextColor = Colors.White, FontSize = 15, Padding = new Thickness(0), HeightRequest = 40 };
        back.Clicked += async (_, _) => await GoBack();
        var top = new Grid { ColumnDefinitions = { new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star) }, Padding = new Thickness(16, 6, 20, 2) };
        top.Add(back, 0, 0);
        _count.HorizontalTextAlignment = TextAlignment.End;
        top.Add(_count, 1, 0);

        var tap = new TapGestureRecognizer();
        tap.Tapped += async (_, e) =>
        {
            if (_view is null || _steps.ElementAtOrDefault(_index)?.OnTapCell is not { } onTap || e.GetPosition(_image) is not { } at) return;
            if (_p.CellAt(_view.ToPage(at.X / _fit, at.Y / _fit)) is { } cell) await onTap(cell.Band, cell.Row);
        };
        _image.GestureRecognizers.Add(tap);
        _stage.Children.Add(_image);
        _stage.Children.Add(_busy);
        _stage.SetLayoutFlags(_busy, AbsoluteLayoutFlags.PositionProportional);
        _stage.SetLayoutBounds(_busy, new Rect(0.5, 0.5, 48, 48));
        _stage.SizeChanged += (_, _) => PlaceOverlays();

        var panel = new Border
        {
            Content = _panel, BackgroundColor = Ui.Background, StrokeThickness = 0,
            StrokeShape = new RoundRectangle { CornerRadius = new CornerRadius(22, 22, 0, 0) },
        };
        var grid = new Grid { RowDefinitions = { new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star), new RowDefinition(GridLength.Auto) } };
        grid.Add(top, 0, 0);
        grid.Add(_stage, 0, 1);
        grid.Add(panel, 0, 2);
        Content = grid;
        _ = Show(0);
    }

    protected override bool OnBackButtonPressed()
    {
        _ = GoBack();
        return true;
    }

    private async Task GoBack()
    {
        if (_pickRow && _p.MyRow is not null) { _pickRow = false; await Show(_index); }
        else if (_index > 0) await Show(_index - 1);
        else await Navigation.PopAsync();
    }

    private Task UseAnotherPhoto() => Navigation.PopAsync();

    // ---- showing a step ----

    private async Task Show(int index)
    {
        _steps = BuildSteps();
        _index = Math.Clamp(index, 0, _steps.Count - 1);
        var step = _steps[_index];
        _count.Text = $"CHECK {_index + 1} OF {_steps.Count}";

        _panel.Children.Clear();
        _panel.Children.Add(new Label { Text = step.Question, FontSize = 21, FontAttributes = FontAttributes.Bold, TextColor = Text, LineBreakMode = LineBreakMode.WordWrap });
        if (step.Detail is { Length: > 0 } detail) _panel.Children.Add(Body(detail, Muted, 14));
        if (step.Input is not null) _panel.Children.Add(step.Input);
        // The keyboard's own "done" key answers the question, so the user needn't reach past the keyboard.
        if (step.OnYes is { } onDone && FindEntry(step.Input) is { } typed)
        {
            typed.ReturnType = ReturnType.Done;
            typed.Completed += async (_, _) => { if (await onDone()) await Show(_index + 1); };
        }
        var firstChoice = true;
        foreach (var (text, pick) in step.Choices)
        {
            Func<Task> act = async () => { pick(); await Show(_index + 1); };
            _panel.Children.Add(firstChoice ? PrimaryButton(text, act) : SecondaryButton(text, act));
            firstChoice = false;
        }
        if (step.OnYes is { } yes)
            _panel.Children.Add(PrimaryButton(step.Yes, async () => { if (await yes()) await Show(_index + 1); }));
        if (step.Alt is { } alt && step.OnAlt is { } onAlt) _panel.Children.Add(TextButton(alt, onAlt));

        await Render(step);
    }

    private static Entry? FindEntry(View? v) => v switch
    {
        Entry e => e,
        Border { Content: View inner } => FindEntry(inner),
        Layout l => l.Children.OfType<View>().Select(FindEntry).FirstOrDefault(e => e is not null),
        _ => null,
    };

    private async Task Render(Step step)
    {
        var view = await Task.Run(() => _p.RenderFocus(step.Lit, step.Crop, step.LitRect));
        _view?.Image.Dispose();
        _view = view;
        _image.Source = AppState.ToImage(view.Image);
        PlaceOverlays();
    }

    /// <summary>Fits the picture into the stage and puts the labels and drag dots where they belong on it.</summary>
    private void PlaceOverlays()
    {
        if (_view is null || _stage.Width <= 0 || _stage.Height <= 0) return;
        var step = _steps[_index];
        double iw = _view.Image.Width, ih = _view.Image.Height;
        _fit = Math.Min(_stage.Width / iw, _stage.Height / ih);
        _ox = (_stage.Width - iw * _fit) / 2;
        _oy = (_stage.Height - ih * _fit) / 2;
        _stage.SetLayoutBounds(_image, new Rect(_ox, _oy, iw * _fit, ih * _fit));

        foreach (var v in _overlays) _stage.Children.Remove(v);
        _overlays.Clear();
        foreach (var (text, at) in step.Chips)
        {
            var chip = new Border
            {
                BackgroundColor = Highlight, StrokeThickness = 0, Padding = new Thickness(6, 2), StrokeShape = new RoundRectangle { CornerRadius = 8 },
                Content = new Label { Text = text, FontSize = 12, FontAttributes = FontAttributes.Bold, TextColor = Ui.Text },
                InputTransparent = true,
            };
            chip.SizeChanged += (_, _) => { chip.TranslationX = -chip.Width / 2; chip.TranslationY = -chip.Height / 2; };
            var pos = OnStage(at);
            _stage.SetLayoutBounds(chip, new Rect(pos.X, pos.Y, AbsoluteLayout.AutoSize, AbsoluteLayout.AutoSize));
            _stage.Children.Add(chip);
            _overlays.Add(chip);
        }
        if (step.Handles) AddHandles();
    }

    private Point OnStage(Point2f page)
    {
        var i = _view!.ToImage(page);
        return new Point(_ox + i.X * _fit, _oy + i.Y * _fit);
    }

    private Point2f OnPage(double stageX, double stageY) => _view!.ToPage((stageX - _ox) / _fit, (stageY - _oy) / _fit);

    // ---- dragging the table's edges ----

    private void AddHandles()
    {
        const double size = 40;
        Point2f Mid(Point2f a, Point2f b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        var g = _p.Grid;
        int l = _p.FirstBand, r = _p.LastBand + 1, t = _p.FirstRow, b = _p.LastRow + 1;
        var edges = new (string Edge, Point2f At)[]
        {
            ("left", Mid(g.Corner(l, t), g.Corner(l, b))), ("right", Mid(g.Corner(r, t), g.Corner(r, b))),
            ("top", Mid(g.Corner(l, t), g.Corner(r, t))), ("bottom", Mid(g.Corner(l, b), g.Corner(r, b))),
        };
        foreach (var (edge, at) in edges)
        {
            var sideways = edge is "left" or "right";
            var dot = new Border
            {
                WidthRequest = size, HeightRequest = size, BackgroundColor = Colors.White, Stroke = Highlight, StrokeThickness = 5,
                StrokeShape = new RoundRectangle { CornerRadius = size / 2 },
                Content = new Label { Text = sideways ? "↔" : "↕", FontSize = 16, TextColor = Ui.Text, HorizontalOptions = LayoutOptions.Center, VerticalOptions = LayoutOptions.Center },
            };
            var home = OnStage(at);
            _stage.SetLayoutBounds(dot, new Rect(home.X - size / 2, home.Y - size / 2, size, size));
            double dx = 0, dy = 0;
            var pan = new PanGestureRecognizer();
            pan.PanUpdated += async (_, e) =>
            {
                switch (e.StatusType)
                {
                    case GestureStatus.Running:
                        dx = sideways ? e.TotalX : 0; dy = sideways ? 0 : e.TotalY;
                        dot.TranslationX = dx; dot.TranslationY = dy;
                        break;
                    case GestureStatus.Completed:
                    case GestureStatus.Canceled:
                        var dropped = OnPage(home.X + dx, home.Y + dy);
                        MoveEdge(edge, dropped);
                        await Show(_index);   // the lit block is rebuilt from the new edges
                        break;
                }
            };
            dot.GestureRecognizers.Add(pan);
            _stage.Children.Add(dot);
            _overlays.Add(dot);
        }
    }

    private void MoveEdge(string edge, Point2f dropped)
    {
        switch (edge)
        {
            case "left": _p.FirstBand = Math.Clamp(_p.NearestColumnLine(dropped.X), 0, _p.LastBand); break;
            case "right": _p.LastBand = Math.Clamp(_p.NearestColumnLine(dropped.X) - 1, _p.FirstBand, _p.Bands - 1); break;
            case "top": _p.FirstRow = Math.Clamp(_p.NearestRowLine(dropped.Y), 0, _p.LastRow); break;
            default: _p.LastRow = Math.Clamp(_p.NearestRowLine(dropped.Y) - 1, Math.Max(_p.FirstRow, 1), _p.Rows - 1); break;
        }
    }

    // ---- the questions ----

    private List<Step> BuildSteps()
    {
        var p = _p;
        var s = AppState.Current;
        var steps = new List<Step>();
        var firstRow = Math.Max(p.FirstRow, 1);
        var table = new FocusRange(p.FirstBand, p.LastBand, p.FirstRow, p.LastRow);
        var wholeTable = p.BoundsOf(0, p.Bands - 1, 0, p.Rows - 1, 0.06);
        Task<bool> Next() => Task.FromResult(true);
        Point2f TopOf(int band)
        {
            var a = p.Grid.Corner(band, p.FirstRow); var b = p.Grid.Corner(band + 1, p.FirstRow);
            return new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
        }

        // 1. The table, with anything the photo cut off.
        var notes = p.CutOffNotes();
        steps.Add(new Step
        {
            Question = "Is this the whole table?",
            Detail = (notes.Count > 0 ? notes[0] + (notes.Count > 1 ? $" (and {notes.Count - 1} more like it.) " : " ") : "") + "Drag a dot if an edge is in the wrong place.",
            Lit = [table, .. p.CutOffCells()],
            Crop = wholeTable, Handles = true, OnYes = Next,
            Alt = "Use a different photo", OnAlt = UseAnotherPhoto,
        });

        // 2. Names.
        if (p.Layout.NameBand is { } nb)
            steps.Add(new Step
            {
                Question = "Are these the names?",
                Lit = [new(nb, nb, firstRow, p.LastRow)],
                Crop = p.BoundsOf(nb, Math.Min(nb + 1, p.LastBand), p.FirstRow, p.LastRow),
                Chips = [("Names", TopOf(nb))], OnYes = Next,
                Alt = "No, use a different photo", OnAlt = UseAnotherPhoto,
            });

        // 3. Days, with the first day of the week.
        var days = Enumerable.Range(0, 7).Where(d => p.Layout.DayBands[d] is { } b && b >= p.FirstBand && b <= p.LastBand).ToList();
        if (days.Count > 0)
        {
            DayOfWeek Day(int d) => (DayOfWeek)(((int)p.WeekStartsOn + d) % 7);
            var dayBands = days.Select(d => p.Layout.DayBands[d]!.Value).ToList();
            var header = p.BoundsOf(dayBands.Min(), dayBands.Max(), p.FirstRow, Math.Min(p.LastRow, p.FirstRow + 4), 0.15);
            steps.Add(new Step
            {
                Question = "Are these the days?",
                Detail = $"The week starts on {p.WeekStartsOn}." + (days.Count < 7 ? $" {7 - days.Count} day column(s) aren't in this photo." : ""),
                Lit = days.Select(d => new FocusRange(p.Layout.DayBands[d]!.Value, p.Layout.DayBands[d]!.Value, p.FirstRow, p.LastRow)).ToList(),
                Crop = header,
                Chips = days.Select(d => (Day(d).ToString()[..3], TopOf(p.Layout.DayBands[d]!.Value))).ToList(),
                OnYes = Next,
                Alt = "Change the first day", OnAlt = async () =>
                {
                    var pick = await DisplayActionSheet("Which day is the first column?", "Cancel", null, Enum.GetNames<DayOfWeek>());
                    if (Enum.TryParse<DayOfWeek>(pick, out var chosen)) { p.WeekStartsOn = chosen; await Show(_index); }
                },
            });
        }

        // 4. The weekly total.
        if (p.Layout.TotalBand is { } tb && tb >= p.FirstBand && tb <= p.LastBand)
            steps.Add(new Step
            {
                Question = "Is this the weekly total?",
                Lit = [new(tb, tb, firstRow, p.LastRow)],
                Crop = p.BoundsOf(Math.Max(tb - 1, p.FirstBand), tb, p.FirstRow, p.LastRow),
                Chips = [("Total hours", TopOf(tb))], OnYes = Next,
                Alt = "No, use a different photo", OnAlt = UseAnotherPhoto,
            });

        // 5. Your row: confirm it, or tap the right one.
        if (p.Layout.NameBand is { } nameBand)
        {
            Func<int, int, Task> pick = async (_, row) =>
            {
                if (row < 1) return;
                _busy.IsVisible = _busy.IsRunning = true;
                _panel.IsEnabled = false;
                try { await Task.Run(() => s.Analyzer!.UseRow(p, row, s.Photo!)); }
                finally { _busy.IsVisible = _busy.IsRunning = false; _panel.IsEnabled = true; }
                _pickRow = p.MyRow != row;
                await Show(_index);
            };
            if (p.MyRow is { } mine && !_pickRow)
                steps.Add(new Step
                {
                    Question = "Is this you?",
                    Detail = $"\"{p.MyRowPrintedName}\"",
                    Lit = [new(p.FirstBand, p.LastBand, mine, mine)],
                    Crop = p.BoundsOf(nameBand, Math.Min(nameBand + 2, p.LastBand), Math.Max(mine - 2, 0), Math.Min(mine + 2, p.Rows - 1)),
                    OnYes = Next,
                    Alt = "No, let me pick my row", OnAlt = async () => { _pickRow = true; await Show(_index); },
                });
            else
                steps.Add(new Step
                {
                    Question = "Tap your row",
                    Detail = p.MyRow is null ? $"I couldn't find \"{s.Profile!.PrintedName}\" in the names. Tap your name and I'll use that row." : "Tap your name and I'll use that row.",
                    Lit = [new(nameBand, nameBand, 1, p.Rows - 1)],
                    Crop = p.BoundsOf(nameBand, Math.Min(nameBand + 1, p.Bands - 1), 0, p.Rows - 1),
                    OnTapCell = pick,
                    Alt = "Use a different photo", OnAlt = UseAnotherPhoto,
                });
        }

        // 6. Which number in the header dates is the day.
        var raws = Enumerable.Range(0, 7).Select(d => (Day: d, Raw: HeaderParser.ParseDayHeaderRaw(p.Layout.DayHeaderTexts[d])))
            .Where(x => x.Raw is not null && p.Layout.DayBands[x.Day] is not null).ToList();
        if (raws.Count > 0)
        {
            static string Month(int m) => m is >= 1 and <= 12 ? System.Globalization.CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m) : "?";
            // Settled by a number above 12, or by which number goes up by one from day to day.
            var decided = !p.DayFirstReason.StartsWith("can't tell");
            var sample = raws.Where(x => x.Raw!.Value.First > 12 || x.Raw!.Value.Second > 12).DefaultIfEmpty(raws[0]).First();
            var (a, b) = (sample.Raw!.Value.First, sample.Raw!.Value.Second);
            var band = p.Layout.DayBands[sample.Day]!.Value;
            var crop = p.BoundsOf(Math.Max(band - 1, p.FirstBand), Math.Min(band + 1, p.LastBand), p.FirstRow, p.FirstRow, 0.5);
            var asDayFirst = $"{a} {Month(b)}";
            var asMonthFirst = $"{Month(a)} {b}";
            if (decided)
                steps.Add(new Step
                {
                    Question = $"{a:00}/{b:00} is {(p.DayFirst ? asDayFirst : asMonthFirst)}",
                    Detail = $"Dates here are written {(p.DayFirst ? "day/month" : "month/day")}: {p.DayFirstReason}.",
                    Lit = [new(band, band, p.FirstRow, p.FirstRow)], Crop = crop, OnYes = Next, Yes = "✓   Right",
                    Alt = "No, use a different photo", OnAlt = UseAnotherPhoto,
                });
            else
            {
                var options = new List<(string, Action)> { (asDayFirst, () => p.DayFirst = true), (asMonthFirst, () => p.DayFirst = false) };
                if (!p.DayFirst) options.Reverse();
                steps.Add(new Step
                {
                    Question = $"What date is {a:00}/{b:00}?",
                    Detail = "It can be read two ways, and this week doesn't settle it.",
                    Lit = [new(band, band, p.FirstRow, p.FirstRow)], Crop = crop, Choices = options,
                });
            }
        }

        // 7. The week's date, printed above the table.
        if (p.WeekBegin is { } weekBegin)
        {
            // Zoom to the printed lines above the table; if they can't be located, show the whole strip.
            var left = p.Grid.Corner(p.FirstBand, p.FirstRow); var right = p.Grid.Corner(p.LastBand + 1, p.FirstRow);
            var top = (int)Math.Min(left.Y, right.Y);
            var height = (int)Math.Min(top, Math.Max(120, p.Grid.CellHeight(p.FirstBand, p.FirstRow) * 4));
            var above = p.TextAboveTable() is { } text
                ? new CvRect(text.X - 30, text.Y - 20, text.Width + 60, text.Height + 40)
                : new CvRect((int)left.X, top - height, (int)(right.X - left.X), height);
            steps.Add(new Step
            {
                Question = $"Is this the week of {weekBegin:MMMM d, yyyy}?",
                Detail = $"Read from the line above the table: \"{p.WeekBeginText?.Trim()}\".",
                Lit = [], LitRect = above,
                Crop = new CvRect(above.X - above.Width / 4, above.Y - above.Height, above.Width * 3 / 2, above.Height * 3),
                OnYes = Next, Alt = "No, use a different photo", OnAlt = UseAnotherPhoto,
            });
        }

        // 8. What the cells hold, asked against one of the user's own cells.
        if (p.MyRow is { } row && p.ExampleWeek is { } week && p.ExampleReading is { } reading)
        {
            Step OnCell(int? day, string question, string? detail, View? input, Func<Task<bool>> yes, string yesText)
            {
                var band = day is { } d && p.Layout.DayBands[d] is { } bb ? bb : (int?)null;
                return new Step
                {
                    Question = question, Detail = detail, Input = input, OnYes = yes, Yes = yesText,
                    Lit = band is { } b1 ? [new(b1, b1, row, row)] : [new(p.FirstBand, p.LastBand, row, row)],
                    Crop = band is { } b2 ? p.BoundsOf(b2, b2, row, row, 0.6) : p.BoundsOf(p.FirstBand, p.LastBand, row, row, 0.4),
                };
            }
            int? DayWhere(Func<int, bool> match) => Enumerable.Range(0, Math.Min(7, week.Days.Count)).Cast<int?>().FirstOrDefault(d => match(d!.Value));

            foreach (var printed in p.RoleLabels.Keys.ToList())
            {
                var day = DayWhere(d => TextFuzz.Similarity(printed, week.Days[d].PrintedRole ?? CellParser.RoleText(week.Days[d].RawText) ?? "") >= 0.85);
                var (box, entry) = Box("short label", p.RoleLabels[printed]);
                steps.Add(OnCell(day, "What should I call this role?", $"Printed as \"{printed}\". This short name goes in your calendar.", box, () =>
                {
                    if (!string.IsNullOrWhiteSpace(entry.Text)) p.RoleLabels[printed] = entry.Text.Trim();
                    return Task.FromResult(true);
                }, "✓   Use this"));
            }
            foreach (var shift in p.ShiftTimes.Keys.ToList())
            {
                var day = DayWhere(d => TextFuzz.Similarity(TextFuzz.Squash(shift), TextFuzz.Squash(reading.Cells[d].Text ?? "")) >= 0.8);
                var (box, entry) = Box("e.g. 7am-3pm, or off", p.ShiftTimes.GetValueOrDefault(shift, ""));
                var problem = Small("", Warn);
                steps.Add(OnCell(day, $"When is a \"{shift}\" shift?", "Type the times, or \"off\". Leave it empty and those days are flagged for you to check.",
                    new VerticalStackLayout { Spacing = 4, Children = { box, problem } }, () =>
                    {
                        var t = entry.Text?.Trim() ?? "";
                        if (t.Length == 0) return Task.FromResult(true);
                        if (!t.Equals("off", StringComparison.OrdinalIgnoreCase) && TimeRangeParser.TryParse(t) is null)
                        { problem.Text = "I couldn't read that. Try something like 7am-3pm."; return Task.FromResult(false); }
                        p.ShiftTimes[shift] = t;
                        return Task.FromResult(true);
                    }, "✓   Use this"));
            }
            if (p.CellKind == CellKind.Hours)
            {
                var start = TimeRangeParser.TryParse(p.UsualStart + "-11:59pm")?.Start ?? new TimeOnly(9, 0);
                var picker = new TimePicker { Time = start.ToTimeSpan(), TextColor = Text, FontSize = 18, BackgroundColor = Colors.Transparent };
                var box = new Border { Content = picker, Padding = new Thickness(10, 0), Stroke = Divider, StrokeThickness = 1, BackgroundColor = Colors.White, StrokeShape = new RoundRectangle { CornerRadius = 10 } };
                steps.Add(OnCell(null, "When do your shifts start?", "Your schedule shows hours, not times, so calendar events start at this time.", box, () =>
                {
                    p.UsualStart = DateTime.Today.Add(picker.Time ?? start.ToTimeSpan()).ToString("h:mmtt", System.Globalization.CultureInfo.InvariantCulture).ToLowerInvariant();
                    return Task.FromResult(true);
                }, "✓   Use this"));
            }
            if (p.TimesWithoutAmPm)
            {
                var day = DayWhere(d => TimeRangeParser.TryParseNoMeridiem(reading.Cells[d].Text ?? "") is not null);
                var r = day is { } d0 ? TimeRangeParser.TryParseNoMeridiem(reading.Cells[d0].Text ?? "") : null;
                steps.Add(OnCell(day, r is null ? "Times have no am or pm" : $"Is this {r.Start:h:mm tt} to {r.End:h:mm tt}?",
                    "Times here have no am or pm, so I read them as daytime shifts.", null, Next, "✓   Yes"));
            }
        }

        // Last: everything together.
        steps.Add(new Step
        {
            Question = "That's everything",
            Detail = "Next is your week, as I read it from this photo.",
            Lit = p.MyRow is { } my ? [table, new(p.FirstBand, p.LastBand, my, my)] : [table],
            Crop = wholeTable, Yes = "Show me my week",
            OnYes = async () =>
            {
                p.ApplyTo(s.Profile!);
                p.Reparse(s.Profile!);
                await Navigation.PushAsync(new WeekPage(p.ExampleWeek!, setup: true));
                return false;
            },
        });
        return steps;
    }
}
