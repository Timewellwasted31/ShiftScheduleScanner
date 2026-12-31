using System.Globalization;
using OpenCvSharp;
using ShiftScanner.Core.Model;
using ShiftScanner.Core.Ocr;
using ShiftScanner.Core.Parsing;
using ShiftScanner.Core.Profile;
using ShiftScanner.Core.Scanning;
using ShiftScanner.Core.Setup;
using ShiftScanner.Samples;

CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
Console.OutputEncoding = System.Text.Encoding.UTF8;

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine("""
        Shift Schedule Scanner — Milestone 1 reading proof

          setup <example photo> [--config dir] [--name "First Last"] [--employer X] [--yes]
                                                               create your profile and learn the schedule layout
          scan <photo|folder> [--profile p.json] [--out dir]   read my row from schedule photo(s) (uses your setup)
          synth [folder]                                       write synthetic photos (default fixtures/synthetic)
          profile [path]                                       write an example profile JSON (invented person)
          names <photo|folder> [--name "First Last"]... [--random N] [--seed S] [--role "Printed=Label"]...
                                                               testing: scan as if the profile name were each name
        """);
    return 0;
}

string? Opt(string name) { var i = Array.IndexOf(args, name); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }

switch (args[0])
{
    case "synth":
    {
        var folder = args.Length > 1 ? args[1] : Path.Combine("fixtures", "synthetic");
        foreach (var p in SyntheticSchedule.GenerateAll(folder)) Console.WriteLine(p);
        return 0;
    }
    case "profile":
    {
        var json = SampleProfile.Create().ToJson();
        if (args.Length > 1) File.WriteAllText(args[1], json); else Console.WriteLine(json);
        return 0;
    }
    case "readqr":   // testing: the text of a share code in a picture
    {
        using var picture = OpenCvSharp.Cv2.ImRead(args[1]);
        Console.WriteLine(ShiftScanner.Core.Sharing.QrCode.Read(picture) ?? "(no code)");
        return 0;
    }
    case "newkey":   // testing: a share key
        Console.WriteLine(ShiftScanner.Core.Sharing.ShiftPacket.NewKey());
        return 0;
    case "packet":   // testing: the text for a week — packet 2027-01-10 09:00-17:00 - ? 13:00-21:00 - - - <key>
    {
        if (args.Length < 10) { Console.Error.WriteLine("packet needs a week start, seven days (HH:mm-HH:mm, - or ?) and a key"); return 2; }
        var days = args[2..9].Select(a => a == "?" ? ShiftScanner.Core.Storage.CoworkerDay.Unreadable
            : a == "-" ? ShiftScanner.Core.Storage.CoworkerDay.None
            : new ShiftScanner.Core.Storage.CoworkerDay(TimeOnly.Parse(a.Split('-')[0]), TimeOnly.Parse(a.Split('-')[1]))).ToArray();
        Console.WriteLine(ShiftScanner.Core.Sharing.ShiftMessage.Compose(DateOnly.Parse(args[1]), new ShiftScanner.Core.Storage.CoworkerRow("x", days), args[9]));
        return 0;
    }
    case "qr":   // testing: write a share code picture — qr "Last, First" 5551234567 out.png
    {
        if (args.Length < 5) { Console.Error.WriteLine("qr needs a name, a phone number, an output file and a key"); return 2; }
        using var code = ShiftScanner.Core.Sharing.QrCode.Render(new ShiftScanner.Core.Sharing.ShareCode(args[1], args[2], args[4]).ToText());
        OpenCvSharp.Cv2.ImWrite(args[3], code);
        return 0;
    }
    case "setup":
        return RunSetup(args, Opt);
    case "scan":
    {
        if (args.Length < 2) { Console.Error.WriteLine("scan needs a photo or folder"); return 2; }
        var config = new AppConfig(Opt("--config") ?? AppConfig.DefaultFolder);
        var profile = Opt("--profile") is { } pp ? UserProfile.Load(pp) : config.LoadProfile();
        if (profile is null) { Console.Error.WriteLine("No setup found. Run `setup` with a first photo, or pass --profile."); return 2; }
        var template = Opt("--profile") is null ? config.LoadTemplate() : null;
        var outDir = Opt("--out");
        var photos = Directory.Exists(args[1])
            ? Directory.GetFiles(args[1], "*.jpg").Concat(Directory.GetFiles(args[1], "*.png")).Order().ToArray()
            : [args[1]];
        using var ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
        var scanner = new ScheduleScanner(profile, ocr, template);
        foreach (var photo in photos)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = scanner.Scan(photo);
            Print(Path.GetFileName(photo), r, profile, sw.Elapsed);
            if (outDir is not null) SaveCrops(r, outDir, Path.GetFileNameWithoutExtension(photo));
        }
        return 0;
    }
    case "names":
    {
        if (args.Length < 2) { Console.Error.WriteLine("names needs a photo or folder"); return 2; }
        var basis = Opt("--profile") is { } pp ? UserProfile.Load(pp) : UserProfile.Defaults();
        var wanted = args.Select((a, i) => (a, i)).Where(x => x.a == "--name" && x.i + 1 < args.Length).Select(x => args[x.i + 1]).ToList();
        var roles = args.Select((a, i) => (a, i)).Where(x => x.a == "--role" && x.i + 1 < args.Length).Select(x => args[x.i + 1].Split('=', 2)).ToList();
        var random = int.TryParse(Opt("--random"), out var nr) ? nr : 0;
        var seed = int.TryParse(Opt("--seed"), out var sd) ? sd : Environment.TickCount & 0xffff;
        var photos = Directory.Exists(args[1]) ? Directory.GetFiles(args[1], "*.jpg").Order().ToArray() : [args[1]];
        using var ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
        var rng = new Random(seed);
        if (random > 0) Console.WriteLine($"(random seed {seed})");
        foreach (var photo in photos)
        {
            var names = new List<string>(wanted);
            if (random > 0)
            {
                using var img = Cv2.ImRead(photo);
                var all = ListNames(new ScheduleScanner(basis, ocr), img);
                Console.WriteLine($"## {Path.GetFileName(photo)}: {all.Count} names in the name column");
                names.AddRange(all.OrderBy(_ => rng.Next()).Take(random));
            }
            foreach (var name in names)
            {
                var p = UserProfile.FromJson(basis.ToJson());
                p.PrintedName = name;
                foreach (var r in roles) p.Roles.Add(new RoleMapping(r[0], r.Length > 1 ? r[1] : r[0]));
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var result = new ScheduleScanner(p, ocr).Scan(photo);
                Print($"{Path.GetFileName(photo)} as \"{name}\"", result, p, sw.Elapsed);
                if (Opt("--out") is { } od)
                    SaveCrops(result, od, Path.GetFileNameWithoutExtension(photo) + "_" + new string(name.Where(char.IsLetter).ToArray()));
            }
        }
        return 0;
    }
    case "rows":   // debugging: text of the first rows of the detected grid
    {
        using var ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
        using var img = Cv2.ImRead(args[1]);
        var (page, _, grid, hm, vm) = ScheduleScanner.Prepare(img);
        hm.Dispose(); vm.Dispose();
        if (grid is null) { Console.WriteLine("no grid"); return 1; }
        Console.WriteLine($"{grid.Bands} columns, {grid.RowLines - 1} rows, page {page.Width}x{page.Height}");
        var sc = new ScheduleScanner(UserProfile.Defaults(), ocr);
        for (var r = 0; r < Math.Min(4, grid.RowLines - 1); r++)
            Console.WriteLine($"row {r}: " + string.Join(" | ", Enumerable.Range(0, grid.Bands).Select(b => sc.ReadCell(page, grid, b, r, OcrMode.Block).Text.Replace('\n', '/'))));
        return 0;
    }
    case "degrade":   // testing: write blurred / shaken / low-resolution copies and print their sharpness
    {
        var outDir = args.Length > 2 ? args[2] : Path.Combine("fixtures", "degraded");
        Directory.CreateDirectory(outDir);
        using var img = Cv2.ImRead(args[1]);
        var stem = Path.GetFileNameWithoutExtension(args[1]);
        Console.WriteLine($"{stem} original: sharpness {ShiftScanner.Core.Imaging.ImageQuality.Sharpness(img):0}");
        foreach (var (name, m) in ShiftScanner.Samples.Degrade.Variants(img))
        {
            using (m)
            {
                var path = Path.Combine(outDir, $"{stem}_{name}.jpg");
                Cv2.ImWrite(path, m, new ImageEncodingParam(ImwriteFlags.JpegQuality, 90));
                Console.WriteLine($"{stem} {name}: sharpness {ShiftScanner.Core.Imaging.ImageQuality.Sharpness(m):0}  -> {path}");
            }
        }
        return 0;
    }
    case "ocr":   // debugging: every read mode on one crop
    {
        using var ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
        using var img = Cv2.ImRead(args[1]);
        foreach (var bin in new[] { false, true })
            foreach (var scale in new[] { 1.0, 2.2, 3.0 })
            {
                using var prepped = ShiftScanner.Core.Imaging.CellAnalyzer.PrepareForOcr(img, scale, bin);
                foreach (var mode in Enum.GetValues<OcrMode>())
                {
                    var r = ocr.Read(prepped, mode);
                    Console.WriteLine($"bin={bin} scale={scale} {mode,-7}: \"{r.Text.Replace('\n', '|')}\" ({r.Confidence:P0})");
                }
            }
        return 0;
    }
    default:
        Console.Error.WriteLine($"Unknown command {args[0]}");
        return 2;
}

// Testing only: every printed name in the photo, to try the scanner as other people. The app has no such step.
static IReadOnlyList<string> ListNames(ScheduleScanner scanner, Mat photo)
{
    var (page, _, grid, hm, vm) = ScheduleScanner.Prepare(photo);
    hm.Dispose(); vm.Dispose();
    if (grid is null) return [];
    var layout = scanner.FindHeader(page, grid);
    if (layout.NameBand is null) return [];
    return scanner.NameCells(page, grid, layout.NameBand.Value).Select(x => NameMatcher.PrintedName(x.Text)).Where(n => n.Length > 2).ToList();
}

static void Print(string name, ScanResult r, UserProfile profile, TimeSpan elapsed)
{
    var w = r.Week;
    Console.WriteLine($"== {name}  ({elapsed.TotalSeconds:0.0}s)  row {r.RowIndex?.ToString() ?? "-"} name match {r.NameMatchScore:P0}");
    if (w.Days.Count > 0)
    {
        Console.WriteLine($"   Week of {w.WeekStart:ddd MMM d, yyyy}   net hours printed {w.PrintedNetHours?.ToString("0.00") ?? "?"} / calculated {w.CalculatedNetHours:0.00}");
        foreach (var d in w.Days)
        {
            var what = d.Kind switch
            {
                DayKind.Shift or DayKind.Unresolved when d.Start is not null =>
                    $"{d.Start:h:mmtt}-{d.End:h:mmtt} {d.RoleLabel ?? "?"}  → \"{profile.EventTitle(d.PrintedRole ?? "?", d.HolidayName)}\" " +
                    $"{ShiftTimes.Instants(d, profile)?.Start:zzz}",
                DayKind.Closed => $"closed ({d.HolidayName})",
                _ => "",
            };
            Console.WriteLine($"   {d.Date:ddd MMM dd}  {d.Kind,-10} {what}");
        }
    }
    foreach (var f in w.Flags.Where(f => f.Severity != FlagSeverity.Info))
        Console.WriteLine($"   ! {f.Severity} {f.Code}{(f.DayIndex is { } i ? $" [{(DayOfWeek)i}]" : "")}: {f.Message}");
    var info = w.Flags.Count(f => f.Severity == FlagSeverity.Info);
    if (info > 0) Console.WriteLine($"   ({info} info notes: {string.Join("; ", w.Flags.Where(f => f.Severity == FlagSeverity.Info).Select(f => f.Message))})");
    Console.WriteLine(w.NeedsReview ? "   → NEEDS REVIEW" : "   → OK");
}

static void SaveCrops(ScanResult r, string outDir, string stem)
{
    Directory.CreateDirectory(outDir);
    for (var i = 0; i < r.RowCrops.Count; i++)
        if (!r.RowCrops[i].Empty())
            Cv2.ImWrite(Path.Combine(outDir, $"{stem}_{(i < 7 ? ((DayOfWeek)i).ToString()[..3] : "net")}.png"), r.RowCrops[i]);
    if (r.FlatPage is { } page)
    {
        using var overlay = page.Clone();
        if (r.Grid is { } g)
        {
            for (var v = 0; v <= g.Bands; v++)
                for (var h = 0; h + 1 < g.RowLines; h++)
                    Cv2.Line(overlay, g.Corner(v, h).ToPoint(), g.Corner(v, h + 1).ToPoint(), Scalar.Blue, 3);
            for (var h = 0; h < g.RowLines; h++)
                for (var v = 0; v < g.Bands; v++)
                    Cv2.Line(overlay, g.Corner(v, h).ToPoint(), g.Corner(v + 1, h).ToPoint(),
                        r.RowIndex is { } ri && (h == ri || h == ri + 1) ? Scalar.Magenta : Scalar.Red, 3);
        }
        using var small = new Mat();
        Cv2.Resize(overlay, small, new Size(), 0.4, 0.4);
        Cv2.ImWrite(Path.Combine(outDir, $"{stem}_grid.jpg"), small);
        Cv2.Resize(page, small, new Size(), 0.4, 0.4);
        Cv2.ImWrite(Path.Combine(outDir, $"{stem}_flat.jpg"), small);
    }
}

static int RunSetup(string[] args, Func<string, string?> opt)
{
    if (args.Length < 2 || !File.Exists(args[1])) { Console.Error.WriteLine("setup needs an example schedule photo"); return 2; }
    var yes = args.Contains("--yes");
    var config = new AppConfig(opt("--config") ?? AppConfig.DefaultFolder);

    string Ask(string question, string proposed)
    {
        Console.WriteLine($"  {question}");
        if (yes) { Console.WriteLine($"  > {proposed}  (accepted)"); return proposed; }
        Console.Write($"  [{proposed}] > ");
        var line = Console.ReadLine();
        return string.IsNullOrWhiteSpace(line) ? proposed : line.Trim();
    }

    // 1. Profile: who you are.
    Console.WriteLine("Step 1 of 3 — your profile");
    var profile = config.LoadProfile();
    var name = opt("--name") ?? Ask("Your name as it is printed on the schedule (any order is fine, e.g. \"Jordan Lee\"):", profile?.PrintedName ?? "");
    var employer = opt("--employer") ?? Ask("Employer name for calendar titles:", profile?.EmployerLabel is { Length: > 0 } e ? e : "Work");
    if (string.IsNullOrWhiteSpace(name)) { Console.Error.WriteLine("A name is needed to find your row."); return 2; }
    profile ??= AppConfig.NewProfile(name, employer);
    profile.PrintedName = name;
    profile.EmployerLabel = employer;
    profile.TimeZoneId = Ask("Time zone:", profile.TimeZoneId);

    // 2. Example schedule: what it looks like.
    Console.WriteLine();
    Console.WriteLine("Step 2 of 3 — reading your example schedule (this takes a little while)");
    using var ocr = new TesseractOcrEngine(TesseractOcrEngine.FindTessdata());
    using var photo = Cv2.ImRead(args[1]);
    var analyzer = new SetupAnalyzer(profile, ocr);
    SetupProposal p;
    try { p = analyzer.Analyze(photo); }
    catch (Exception ex) when (ex is InvalidDataException or SetupException)
    {
        Console.WriteLine($"  Setup can't use this photo: {ex.Message}");
        Console.WriteLine("  Nothing was saved.");
        return 1;
    }

    void SavePreview()
    {
        Directory.CreateDirectory(config.Folder);
        using var preview = p.RenderPreview();
        Cv2.ImWrite(config.PreviewPath, preview);
    }
    SavePreview();
    Console.WriteLine($"  Preview with numbered rows and columns: {config.PreviewPath}");
    Console.WriteLine("  (green = kept, red = cut off and ignored, orange = writing hanging off the edge, purple = your row)");
    if (p.Removed.Count > 0)
    {
        Console.WriteLine("  Left out:");
        foreach (var r in p.Removed) Console.WriteLine($"   - {r.What}: {r.Why}");
    }

    // 3. Confirm each assumption.
    Console.WriteLine();
    Console.WriteLine("Step 3 of 3 — check what I assumed");
    foreach (var a in p.Assumptions.ToList())
    {
        Console.WriteLine();
        Console.WriteLine($"  * {a.Statement}");
        var answer = Ask(a.HowToChange, "ok");
        if (answer.Equals("ok", StringComparison.OrdinalIgnoreCase) || answer.Equals("y", StringComparison.OrdinalIgnoreCase)) continue;
        switch (a.Id)
        {
            case "bounds":
                int? Num(string key, int group)
                {
                    var m = System.Text.RegularExpressions.Regex.Match(answer, key + @"\s*(\d+)\s*-\s*(\d+)", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
                    return m.Success ? int.Parse(m.Groups[group].Value) : null;
                }
                p.SetBounds(Num("col\\w*", 1), Num("col\\w*", 2), Num("rows?", 1), Num("rows?", 2));
                SavePreview();
                Console.WriteLine($"  Bounds now columns {p.FirstBand + 1}-{p.LastBand + 1}, rows {Math.Max(1, p.FirstRow)}-{p.LastRow}. Preview updated.");
                break;
            case "dateorder":
                p.DayFirst = !answer.StartsWith("m", StringComparison.OrdinalIgnoreCase);
                break;
            case "weekstart":
                if (Enum.GetNames<DayOfWeek>().FirstOrDefault(d => d.StartsWith(answer, StringComparison.OrdinalIgnoreCase)) is { } day)
                    p.WeekStartsOn = Enum.Parse<DayOfWeek>(day);
                break;
            case "myrow":
                if (int.TryParse(answer, out var row))
                {
                    analyzer.UseRow(p, row, photo);
                    SavePreview();
                    Console.WriteLine($"  Using row {row}: \"{p.MyRowPrintedName}\".");
                    foreach (var (printed, label) in p.RoleLabels)
                        p.RoleLabels[printed] = Ask($"Short label for role \"{printed}\":", label);
                }
                break;
            case "usualstart":
                if (ShiftScanner.Core.Parsing.TimeRangeParser.TryParse(answer + "-11:59pm") is not null) p.UsualStart = answer;
                else Console.WriteLine("  (couldn't read that time; keeping " + p.UsualStart + ")");
                break;
            default:
                if (a.Id.StartsWith("role:")) p.RoleLabels[a.Id[5..]] = answer;
                if (a.Id.StartsWith("shift:"))
                {
                    if (answer.Equals("off", StringComparison.OrdinalIgnoreCase) || ShiftScanner.Core.Parsing.TimeRangeParser.TryParse(answer) is not null)
                        p.ShiftTimes[a.Id[6..]] = answer;
                    else Console.WriteLine("  (couldn't read those times; left for later)");
                }
                break;
        }
    }

    if (p.MyRow is null)
    {
        Console.WriteLine();
        Console.WriteLine("Setup not saved: your row wasn't found in this photo. Check the name, or type your row number when asked.");
        return 1;
    }

    // Save.
    analyzer.Forget();
    p.ApplyTo(profile);
    p.Reparse(profile);
    var template = p.BuildTemplate();
    config.Save(profile);
    config.Save(template);
    Console.WriteLine();
    Console.WriteLine($"Saved your profile and the schedule layout in {config.Folder}");
    if (p.ExampleWeek is { Days.Count: 7 } week)
    {
        Console.WriteLine("Your example week, as I read it:");
        foreach (var d in week.Days)
            Console.WriteLine($"   {d.Date:ddd MMM dd}  {d.Kind,-10} {(d.Start is null ? "" : $"{d.Start:h:mmtt}-{d.End:h:mmtt} {(d.PrintedRole is { } pr ? profile.LabelFor(pr) : CellParserRole(d.RawText, p))}")}");
        Console.WriteLine($"   Net hours printed {week.PrintedNetHours?.ToString("0.00") ?? "?"}, calculated {week.CalculatedNetHours:0.00}");
        foreach (var f in week.Flags.Where(f => f.Severity != ShiftScanner.Core.Model.FlagSeverity.Info))
            Console.WriteLine($"   ! {f.Code}{(f.DayIndex is { } di ? $" [{week.Days.ElementAtOrDefault(di)?.Date:ddd}]" : "")}: {f.Message}");
    }
    return 0;
}

static string CellParserRole(string raw, SetupProposal p)
{
    var t = ShiftScanner.Core.Parsing.CellParser.RoleText(raw) ?? "?";
    var match = p.RoleLabels.FirstOrDefault(kv => ShiftScanner.Core.Parsing.TextFuzz.Similarity(kv.Key, t) >= 0.85);
    return match.Value ?? t;
}
