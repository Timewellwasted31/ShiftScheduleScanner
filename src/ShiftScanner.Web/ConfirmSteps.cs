using System.Globalization;
using System.Text.Json;
using OpenCvSharp;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Setup;

namespace ShiftScanner.Web;

/// <summary>
/// Setup's questions, one at a time on the photo: the same list, wording and answers as the phone app's
/// confirm screen, described as data. The page draws the picture, the labels and the drag dots.
/// </summary>
internal sealed partial class Session
{
    private sealed class Step
    {
        public required string Question { get; init; }
        public string? Detail { get; init; }
        public required List<FocusRange> Lit { get; init; }
        public Rect? Crop { get; init; }
        public Rect? LitRect { get; init; }
        public List<(string Text, Point2f At)> Chips { get; init; } = new();
        public bool Handles { get; init; }
        /// <summary>"text" or "time", with the starting value and the greyed hint.</summary>
        public string? Input { get; init; }
        public string InputValue { get; init; } = "";
        public string InputHint { get; init; } = "";
        /// <summary>Main answer, given what was typed: null to go on, or the problem to show.</summary>
        public Func<string, string?>? OnYes { get; init; }
        public string Yes { get; init; } = "✓   Yes";
        public bool Finish { get; init; }
        public List<(string Text, Action Pick)> Choices { get; init; } = new();
        public string? Alt { get; init; }
        /// <summary>"photo" (start over with another photo), "pickRow" or "firstDay".</summary>
        public string? AltKind { get; init; }
        public bool Tap { get; init; }
    }

    private bool _pickRow;
    private FocusView? _view;

    private object Confirm(int index)
    {
        var p = _proposal!;
        var steps = BuildSteps();
        index = Math.Clamp(index, 0, steps.Count - 1);
        var step = steps[index];
        _view?.Image.Dispose();
        _view = p.RenderFocus(step.Lit, step.Crop, step.LitRect);
        Image = Rgba(_view.Image);

        var handles = new List<object>();
        if (step.Handles)
        {
            static Point2f Mid(Point2f a, Point2f b) => new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            var g = p.Grid;
            int l = p.FirstBand, r = p.LastBand + 1, t = p.FirstRow, b = p.LastRow + 1;
            foreach (var (edge, at) in new (string, Point2f)[]
                     {
                         ("left", Mid(g.Corner(l, t), g.Corner(l, b))), ("right", Mid(g.Corner(r, t), g.Corner(r, b))),
                         ("top", Mid(g.Corner(l, t), g.Corner(r, t))), ("bottom", Mid(g.Corner(l, b), g.Corner(r, b))),
                     })
            {
                var i = _view.ToImage(at);
                handles.Add(new { edge, x = i.X, y = i.Y });
            }
        }
        return new
        {
            index,
            count = steps.Count,
            question = step.Question,
            detail = step.Detail,
            image = new { width = _view.Image.Width, height = _view.Image.Height },
            chips = step.Chips.Select(c => { var i = _view.ToImage(c.At); return new { text = c.Text, x = i.X, y = i.Y }; }).ToList(),
            handles,
            input = step.Input, inputValue = step.InputValue, inputHint = step.InputHint,
            yes = step.OnYes is null ? null : step.Yes,
            choices = step.Choices.Select(c => c.Text).ToList(),
            alt = step.Alt, altKind = step.AltKind,
            tap = step.Tap,
            days = step.AltKind == "firstDay" ? Enum.GetNames<DayOfWeek>() : null,
        };
    }

    /// <summary>An answer to the step on screen. Says where to go next: a step number, the week, or back to the photo.</summary>
    private object ConfirmAct(JsonElement a)
    {
        var p = _proposal!;
        var steps = BuildSteps();
        var index = Math.Clamp(Int(a, "index") ?? 0, 0, steps.Count - 1);
        var step = steps[index];
        switch (Str(a, "action"))
        {
            case "yes" when step.OnYes is { } yes:
                if (yes(Str(a, "text") ?? "") is { } problem) return new { stay = true, problem };
                return step.Finish ? new { go = "week" } : new { go = "step", index = index + 1 };
            case "choice" when Int(a, "choice") is { } c && c >= 0 && c < step.Choices.Count:
                step.Choices[c].Pick();
                return new { go = "step", index = index + 1 };
            case "alt" when step.AltKind == "photo":
                return new { go = "photo" };
            case "alt" when step.AltKind == "pickRow":
                _pickRow = true;
                break;
            case "firstDay" when Enum.TryParse<DayOfWeek>(Str(a, "day"), out var chosen):
                p.WeekStartsOn = chosen;
                break;
            case "tap" when step.Tap && _view is not null && Num(a, "x") is { } x && Num(a, "y") is { } y:
                if (p.CellAt(_view.ToPage(x, y)) is { Row: >= 1 } cell)
                {
                    _analyzer!.UseRow(p, cell.Row, _photo!);
                    _pickRow = p.MyRow != cell.Row;
                }
                break;
            case "edge" when step.Handles && _view is not null && Num(a, "x") is { } ex && Num(a, "y") is { } ey:
                var dropped = _view.ToPage(ex, ey);
                switch (Str(a, "edge"))
                {
                    case "left": p.FirstBand = Math.Clamp(p.NearestColumnLine(dropped.X), 0, p.LastBand); break;
                    case "right": p.LastBand = Math.Clamp(p.NearestColumnLine(dropped.X) - 1, p.FirstBand, p.Bands - 1); break;
                    case "top": p.FirstRow = Math.Clamp(p.NearestRowLine(dropped.Y), 0, p.LastRow); break;
                    case "bottom": p.LastRow = Math.Clamp(p.NearestRowLine(dropped.Y) - 1, Math.Max(p.FirstRow, 1), p.Rows - 1); break;
                }
                break;
        }
        return new { go = "step", index };
    }

    private object ConfirmBack(int index)
    {
        if (_pickRow && _proposal!.MyRow is not null) { _pickRow = false; return new { go = "step", index }; }
        return index > 0 ? new { go = "step", index = index - 1 } : new { go = "photo" };
    }

    private List<Step> BuildSteps()
    {
        var p = _proposal!;
        var profile = _profile!;
        var steps = new List<Step>();
        var firstRow = Math.Max(p.FirstRow, 1);
        var table = new FocusRange(p.FirstBand, p.LastBand, p.FirstRow, p.LastRow);
        var wholeTable = p.BoundsOf(0, p.Bands - 1, 0, p.Rows - 1, 0.06);
        static string? Next(string _) => null;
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
            Alt = "Use a different photo", AltKind = "photo",
        });

        // 2. Names.
        if (p.Layout.NameBand is { } nb)
            steps.Add(new Step
            {
                Question = "Are these the names?",
                Lit = [new(nb, nb, firstRow, p.LastRow)],
                Crop = p.BoundsOf(nb, Math.Min(nb + 1, p.LastBand), p.FirstRow, p.LastRow),
                Chips = [("Names", TopOf(nb))], OnYes = Next,
                Alt = "No, use a different photo", AltKind = "photo",
            });

        // 3. Days, with the first day of the week.
        var days = Enumerable.Range(0, 7).Where(d => p.Layout.DayBands[d] is { } b && b >= p.FirstBand && b <= p.LastBand).ToList();
        if (days.Count > 0)
        {
            DayOfWeek DayName(int d) => (DayOfWeek)(((int)p.WeekStartsOn + d) % 7);
            var dayBands = days.Select(d => p.Layout.DayBands[d]!.Value).ToList();
            var header = p.BoundsOf(dayBands.Min(), dayBands.Max(), p.FirstRow, Math.Min(p.LastRow, p.FirstRow + 4), 0.15);
            steps.Add(new Step
            {
                Question = "Are these the days?",
                Detail = $"The week starts on {p.WeekStartsOn}." + (days.Count < 7 ? $" {7 - days.Count} day column(s) aren't in this photo." : ""),
                Lit = days.Select(d => new FocusRange(p.Layout.DayBands[d]!.Value, p.Layout.DayBands[d]!.Value, p.FirstRow, p.LastRow)).ToList(),
                Crop = header,
                Chips = days.Select(d => (DayName(d).ToString()[..3], TopOf(p.Layout.DayBands[d]!.Value))).ToList(),
                OnYes = Next,
                Alt = "Change the first day", AltKind = "firstDay",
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
                Alt = "No, use a different photo", AltKind = "photo",
            });

        // 5. Your row: confirm it, or tap the right one.
        if (p.Layout.NameBand is { } nameBand)
        {
            if (p.MyRow is { } mine && !_pickRow)
                steps.Add(new Step
                {
                    Question = "Is this you?",
                    Detail = $"\"{p.MyRowPrintedName}\"",
                    Lit = [new(p.FirstBand, p.LastBand, mine, mine)],
                    Crop = p.BoundsOf(nameBand, Math.Min(nameBand + 2, p.LastBand), Math.Max(mine - 2, 0), Math.Min(mine + 2, p.Rows - 1)),
                    OnYes = Next,
                    Alt = "No, let me pick my row", AltKind = "pickRow",
                });
            else
                steps.Add(new Step
                {
                    Question = "Tap your row",
                    Detail = p.MyRow is null ? $"I couldn't find \"{profile.PrintedName}\" in the names. Tap your name and I'll use that row." : "Tap your name and I'll use that row.",
                    Lit = [new(nameBand, nameBand, 1, p.Rows - 1)],
                    Crop = p.BoundsOf(nameBand, Math.Min(nameBand + 1, p.Bands - 1), 0, p.Rows - 1),
                    Tap = true,
                    Alt = "Use a different photo", AltKind = "photo",
                });
        }

        // 6. Which number in the header dates is the day.
        var raws = Enumerable.Range(0, 7).Select(d => (Day: d, Raw: HeaderParser.ParseDayHeaderRaw(p.Layout.DayHeaderTexts[d])))
            .Where(x => x.Raw is not null && p.Layout.DayBands[x.Day] is not null).ToList();
        if (raws.Count > 0)
        {
            static string Month(int m) => m is >= 1 and <= 12 ? CultureInfo.InvariantCulture.DateTimeFormat.GetMonthName(m) : "?";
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
                    Alt = "No, use a different photo", AltKind = "photo",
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
                ? new Rect(text.X - 30, text.Y - 20, text.Width + 60, text.Height + 40)
                : new Rect((int)left.X, top - height, (int)(right.X - left.X), height);
            steps.Add(new Step
            {
                Question = $"Is this the week of {weekBegin.ToString("MMMM d, yyyy", Inv)}?",
                Detail = $"Read from the line above the table: \"{p.WeekBeginText?.Trim()}\".",
                Lit = [], LitRect = above,
                Crop = new Rect(above.X - above.Width / 4, above.Y - above.Height, above.Width * 3 / 2, above.Height * 3),
                OnYes = Next, Alt = "No, use a different photo", AltKind = "photo",
            });
        }

        // 8. What the cells hold, asked against one of the user's own cells.
        if (p.MyRow is { } row && p.ExampleWeek is { } week && p.ExampleReading is { } reading)
        {
            Step OnCell(int? day, string question, string? detail, string? input, string value, string hint, Func<string, string?> yes, string yesText)
            {
                var band = day is { } d && p.Layout.DayBands[d] is { } bb ? bb : (int?)null;
                return new Step
                {
                    Question = question, Detail = detail, Input = input, InputValue = value, InputHint = hint, OnYes = yes, Yes = yesText,
                    Lit = band is { } b1 ? [new(b1, b1, row, row)] : [new(p.FirstBand, p.LastBand, row, row)],
                    Crop = band is { } b2 ? p.BoundsOf(b2, b2, row, row, 0.6) : p.BoundsOf(p.FirstBand, p.LastBand, row, row, 0.4),
                };
            }
            int? DayWhere(Func<int, bool> match) => Enumerable.Range(0, Math.Min(7, week.Days.Count)).Cast<int?>().FirstOrDefault(d => match(d!.Value));

            foreach (var printed in p.RoleLabels.Keys.ToList())
            {
                var day = DayWhere(d => TextFuzz.Similarity(printed, week.Days[d].PrintedRole ?? CellParser.RoleText(week.Days[d].RawText) ?? "") >= 0.85);
                steps.Add(OnCell(day, "What should I call this role?", $"Printed as \"{printed}\". This short name goes in your calendar.",
                    "text", p.RoleLabels[printed], "short label", typed =>
                    {
                        if (!string.IsNullOrWhiteSpace(typed)) p.RoleLabels[printed] = typed.Trim();
                        return null;
                    }, "✓   Use this"));
            }
            foreach (var shift in p.ShiftTimes.Keys.ToList())
            {
                var day = DayWhere(d => TextFuzz.Similarity(TextFuzz.Squash(shift), TextFuzz.Squash(reading.Cells[d].Text ?? "")) >= 0.8);
                steps.Add(OnCell(day, $"When is a \"{shift}\" shift?", "Type the times, or \"off\". Leave it empty and those days are flagged for you to check.",
                    "text", p.ShiftTimes.GetValueOrDefault(shift, ""), "e.g. 7am-3pm, or off", typed =>
                    {
                        var t = typed.Trim();
                        if (t.Length == 0) return null;
                        if (!t.Equals("off", StringComparison.OrdinalIgnoreCase) && TimeRangeParser.TryParse(t) is null)
                            return "I couldn't read that. Try something like 7am-3pm.";
                        p.ShiftTimes[shift] = t;
                        return null;
                    }, "✓   Use this"));
            }
            if (p.CellKind == CellKind.Hours)
            {
                var start = TimeRangeParser.TryParse(p.UsualStart + "-11:59pm")?.Start ?? new TimeOnly(9, 0);
                steps.Add(OnCell(null, "When do your shifts start?", "Your schedule shows hours, not times, so calendar events start at this time.",
                    "time", start.ToString("HH:mm", Inv), "", typed =>
                    {
                        var at = TimeOnly.TryParseExact(typed, "HH:mm", Inv, DateTimeStyles.None, out var picked) ? picked : start;
                        p.UsualStart = at.ToString("h:mmtt", Inv).ToLowerInvariant();
                        return null;
                    }, "✓   Use this"));
            }
            if (p.TimesWithoutAmPm)
            {
                var day = DayWhere(d => TimeRangeParser.TryParseNoMeridiem(reading.Cells[d].Text ?? "") is not null);
                var r = day is { } d0 ? TimeRangeParser.TryParseNoMeridiem(reading.Cells[d0].Text ?? "") : null;
                steps.Add(OnCell(day, r is null ? "Times have no am or pm" : $"Is this {Clock(r.Start)} to {Clock(r.End)}?",
                    "Times here have no am or pm, so I read them as daytime shifts.", null, "", "", Next, "✓   Yes"));
            }
        }

        // Last: everything together.
        steps.Add(new Step
        {
            Question = "That's everything",
            Detail = "Next is your week, as I read it from this photo.",
            Lit = p.MyRow is { } my ? [table, new(p.FirstBand, p.LastBand, my, my)] : [table],
            Crop = wholeTable, Yes = "Show me my week", Finish = true,
            OnYes = _ =>
            {
                p.ApplyTo(profile);
                p.Reparse(profile);
                return null;
            },
        });
        return steps;
    }

    /// <summary>A picture as plain RGBA bytes for the page's canvas.</summary>
    private static byte[] Rgba(Mat image)
    {
        using var rgba = new Mat();
        Cv2.CvtColor(image, rgba, image.Channels() switch { 1 => ColorConversionCodes.GRAY2RGBA, 4 => ColorConversionCodes.BGRA2RGBA, _ => ColorConversionCodes.BGR2RGBA });
        var bytes = new byte[rgba.Width * rgba.Height * 4];
        for (var y = 0; y < rgba.Height; y++)
            System.Runtime.InteropServices.Marshal.Copy(rgba.Ptr(y), bytes, y * rgba.Width * 4, rgba.Width * 4);
        return bytes;
    }
}
