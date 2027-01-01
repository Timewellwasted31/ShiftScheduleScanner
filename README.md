# Shift Schedule Scanner

Reads my row from a photo of the printed weekly staff schedule and turns it into shifts, entirely on the
device. No AI model, no cloud, and no network use except an optional version check: OpenCV finds the table, Tesseract reads characters, and fixed
rules do all the interpretation.

**Status: preview.** The reading pipeline has a desktop console app and tests on Windows; the Android app does first-time setup and weekly scans. Calendar sync is not built yet, and the app has not been tried on many phones.

## Layout

| Project | What it is |
| --- | --- |
| `src/ShiftScanner.Core` | Platform-independent library (net8.0): models, profile, parser, image pipeline, OCR behind `IOcrEngine` |
| `src/ShiftScanner.Cli` | Console runner: `scan`, `synth`, `profile` |
| `src/ShiftScanner.App` | The phone app (.NET MAUI): Android, and an iPhone target |
| `src/ShiftScanner.Web` | The same app as a web page: the Core library compiled to WebAssembly, run in the browser |
| `tests/ShiftScanner.Samples` | The expected-results table as data, plus the synthetic schedule photo generator |
| `tests/ShiftScanner.Tests` | xUnit: parser tests (text only) and image tests (synthetic and real photos) |
| `tessdata/eng.traineddata` | Tesseract English model (tessdata_best) |
| `fixtures/` | Put real photos here; see `fixtures/README.md` |

Pipeline (`Scanning/ScheduleScanner.cs`): load photo → straighten the whole page only if all four page edges
are visible (otherwise just scale up) → trace every table line and fit a gently curved line to each; each
cell is straightened on its own from its four corners, so angle and page curl are handled locally →
find the real header row (the one with day names) → read the header row to identify the columns → find my row by name
(the bracketed codes are ignored) → read the 7 day cells twice (greyscale and binarised) plus the net
hours cell → read the text above the grid (week begin line, notes) → look for holiday writing down each
column → `WeekParser` applies the rules and raises flags.

## First-time setup

```
dotnet run --project src/ShiftScanner.Cli -- setup fixtures/week41.jpg
```

1. **Profile**: your name as printed (any word order), employer label, time zone. Saved to
   `%LOCALAPPDATA%\ShiftScheduleScanner\profile.json` (`--config <dir>` for another folder).
2. **Example schedule**: the first photo teaches the layout. The analyzer keeps the largest block of the
   table that is wholly in the photo: a cell counts only if all four corners are inside the photo and all
   four borders are printed lines. Rows/columns that run off the edge are dropped, lines outside the table
   (page or board edges, no header) are ignored, and writing hanging off past the last row is marked.
   A preview (`setup_preview.png`) numbers every row and column: green kept, red dropped, orange
   hanging off, purple your row.
3. **Assumptions to confirm**, each with a proposed answer (Enter accepts): the bounds ("columns 2-10
   rows 1-9" to change), what each column is, day/month vs month/day (worked out from the numbers), the
   first day of the week, the week start line, your row (type its number if your name wasn't found; the
   name exactly as printed there is then learned), and a short calendar label for each role in your row.

The result is `template.json` (layout only, nobody's shifts) plus your profile with the learned roles.
`scan` then uses both automatically: the template fills in a column whose header is hidden, sets the date
order and the week's first day. In the phone app the same steps become onboarding screens with the
preview image to tap on.

## Android app

`src/ShiftScanner.App` is the phone app (.NET MAUI, Android, arm64), built on the same `ShiftScanner.Core`.
First-time setup: welcome → about you (first, second, third and last name in separate boxes; employer;
a reminder list with clock-time and "before the shift" entries; a changeable time zone) → example photo
(camera or gallery) → reading on the phone → the checks, one question at a time on the photo itself:
the part each question is about is lit and the rest dimmed (the table with draggable edges, names, days,
total, your row, date order, the week's date, each role label, shift-name times or usual start) → your
week as read → save.

The home screen opens on the user's next upcoming shift, scans each new week, lists the weeks already
scanned (the user's own row, one small JSON file per week in the app's private folder) and shows the
calendar connection. A Profile button leads to the user's details (name, workplace, reminders, time
zone), how the schedule is read (with "redo setup"), the calendar, and the coworker switch.

**Coworkers' shifts (optional, on by default, switch in Profile).** After the user's own week is on
screen, the other rows are read in the background: name and shift times only, one read per cell, not
double-checked or flagged like the user's row. They are kept in one binary file (`CoworkerStore`): each
name once, then a name number plus three bytes per day per person per week, about 400 bytes for a week
of ten people. They are shown per day ("who's working, who's with you"), never go to a calendar, never
leave the phone, and can be deleted from Profile. Shifts are written
to a calendar in the phone's own calendar storage (`CalendarContract`), which Samsung Calendar, Google
Calendar and other calendar apps all display: the user picks one of the phone's calendars, or a new one
that never leaves the phone. Only days read as a shift are added; a day that still needs a decision is
held back. Scanning a week again replaces the events the app added for it and touches nothing else.

**Shifts by text (optional).** A user can show a QR code (Profile › Show my code) holding their printed
name, mobile number and a key (16 random bytes made on their phone). A coworker with the app photographs
it once; the code is read on the device (ZXing.Net), so the key passes screen-to-camera and never by
text. After each scan, that coworker's week screen offers "Text <name> their shifts", which opens the
phone's own texting app with the message filled in; the user presses send. The app has no permission to
send texts and sends nothing itself.

The message is one short text (about 125 characters): a plain sentence and a 44-character code
(`ShiftPacket`). The code holds the week start and seven start/end pairs (times only), scrambled with a
keystream from the receiver's key and a fresh 3-byte number, and signed with HMAC-SHA256 (first 6
bytes). Without the key a text can't be read or forged; a text made with any other key is refused.
"Make a new key" ends all earlier subscriptions.

On the receiving phone, if the user allowed "receive SMS" on the Show my code screen, `ShiftTextReceiver`
picks up a text carrying a valid code and stores the week (marked "by text"); every other text is
ignored. Without that permission the message can be pasted in by hand on the same screen. A text never
replaces the user's own scan of the same week, and an unreadable day arrives as "needs a look". A
followed person's row is read twice, like the user's own; a week scanned before the person was added
must be scanned again before it can be texted.

The format is plain text and platform-neutral (all of it is in the core library). iOS does not let any
app read incoming texts, so the iPhone build receives a week by paste, never automatically.

### iPhone (builds, not yet run on a phone)

The app project has an iPhone target (`net10.0-ios26.0`), added on a Mac or with `-p:IncludeIos=true`.
It shares every screen and the whole reading pipeline with Android; the platform pieces are in
`Platforms/iOS`: the calendar through EventKit, permission texts in `Info.plist`, and paste-in for shift
texts. The same Tesseract engine is used (`TesseractOcrMaui` ships iOS code). The OpenCvSharp native
library is built on a Mac (`native/ios/build.sh`).

`.github/workflows/ios.yml` builds both on a GitHub Mac (macOS 26, default Xcode 26) and keeps an
unsigned `.ipa` as the run's artifact. That build succeeds; the `.ipa` contains the app, the OpenCV
framework, Tesseract and the English model. It has not been installed or started on an iPhone yet, so
everything at run time (camera, text reading, calendar, swipes) is untested. Installing needs Apple
signing: see `docs/INSTALL-IPHONE.md` for the free route with automatic renewal.

### Web app (any phone, nothing to install)

`src/ShiftScanner.Web` is the whole app as a web page, for iPhones in particular: Apple has no free way
to install an app that keeps working, but a page added to the Home Screen does. Nothing is rewritten:
the Core library runs in the browser as WebAssembly (.NET 10, `Microsoft.NET.Sdk.WebAssembly`), with
the `OpenCvSharp4.runtime.wasm` build of OpenCV and the Tesseract engine compiled for the browser
(`tesseract.js-core`) using the same English model. The photo is decoded and read on the device; the
page has no server side and sends nothing anywhere.

- `Session.cs` / `ConfirmSteps.cs`: every screen's content and answers, the same wording and rules as
  the phone app (setup questions on the photo, weeks, coworkers, codes, shift texts).
- `wwwroot/worker.js`: runs the reading off the page's main thread and keeps the app's small files
  (profile, layout, weeks, `coworkers.bin`) in the browser's own storage (IndexedDB).
- `wwwroot/app.js`: the screens. `wwwroot/sw.js`: keeps the app's files so it opens offline.

What differs from the phone app: shifts reach the calendar as a calendar file (`.ics`, with the
reminders) that the phone's calendar asks to add; a shift text is pasted in; there is no update check
(the page updates itself). Coworkers' rows are read one row at a time so the page stays usable.

Build and try it locally:

```
dotnet workload install wasm-tools
dotnet publish src/ShiftScanner.Web -c Release -o out/web
python -m http.server 8377 --directory out/web/wwwroot
```

`.github/workflows/web.yml` builds it and publishes it with GitHub Pages (Settings › Pages › Source:
"GitHub Actions" has to be chosen once). A camera and the offline copy need the page served over https,
which Pages does.

Checked in a desktop browser with a real schedule photo: setup, the weekly scan (same week, same 40 h
and the same coworker count as the Android app), the calendar file, a pasted shift text, a share code
read from a picture. A scan takes about 18 s on a desktop PC; a phone will be slower. Not yet opened on
an iPhone or an Android phone, so the camera button, "Add to Home Screen", the calendar file's hand-off
and the speed there are untested.

The full iPhone app can also be kept running for free: SideStore signs it on the phone and renews it
automatically. The steps are in `docs/INSTALL-IPHONE.md` and inside the web app (a small "Advanced" link at the bottom of Profile, behind a warning).

The app goes online for one thing only: once a day it asks the project's public release page for the
newest version number (`UpdateService`: one request that follows no redirect and reads the version from
the address it is pointed to; nothing about the user, phone or schedule is sent, and nothing is
downloaded by the app). A newer version is offered as a link that opens in the phone's browser. The
check has a switch in Profile; with it off the app never goes online. Schedules, shifts, names and
coworkers' data never leave the phone through the app.
If the chosen calendar belongs to an online account, the phone's own account sync carries the events there.

Build (uses a user-local .NET SDK with the `maui-android` workload, Android SDK and JDK 17+):

```
cd src/ShiftScanner.App
dotnet publish -c Release -p:AndroidSdkDirectory=<Android SDK> -o ../../out/apk
```

The result is `out/apk/com.shiftschedulescanner.app-Signed.apk` (about 61 MB, signed with the debug key,
for sideloading). OpenCvSharp has no Android package, so its native library is built from source
(see `native/android/README.md`). The Tesseract Android binding (`TesseractOcrMaui` 1.5.2) can only
read one image per engine as shipped; `AndroidOcrEngine` resets two flags after each page so one engine
reads every cell. The app is kept out of the main solution so the desktop build doesn't need the
Android workload.

## Other schedule layouts

Tested on nine example schedules from the web (kept in `fixtures/online/`, not in git; sources below).
Setup either learns the layout or refuses it with a reason, and never invents columns or saves a
setup without the user's row.

| Layout | Example | Result |
| --- | --- | --- |
| People × days, a time range in each cell (this employer) | real photos | Supported |
| People × days, hours only ("7.50"), Monday start, MM/DD/YYYY dates | Smartsheet weekly | Supported: events start at the usual start time you confirm, marked as assumed |
| People × days, shift names ("Day", "Night", "Swing Shift", "OFF"), white-on-green header | Smartsheet employee | Supported: setup asks the times of each shift name; overnight shifts end the next day |
| People × days split into Shift Start / Shift End / Hours, times without am/pm | FitSmallBusiness 24/7 | Supported: "6:00"–"2:00" read as 6:00 AM–2:00 PM, a rule you confirm |
| Days split by meal period (several shifts a day) | FitSmallBusiness shift | Refused: "each day is split into several columns" |
| Hour-by-hour grids (columns are 7:00 AM, 8:00 AM…) | FitSmallBusiness weekly, Smartsheet shift | Refused: "columns are clock hours" / "no day columns" |
| One-day sheet | FitSmallBusiness daily | Refused: "no day columns… one-day sheet isn't supported" |
| Blank template, cropped app screenshot | Smartsheet Sun–Sat, When I Work | Refused: no names / no day columns |

Other things learned along the way: light-on-dark headers are flipped before reading; a header split over
two rows (day name above, date below) is joined; a name column whose header can't be read is chosen by
its contents (shown as an assumption); "---" cells are empty; a placeholder year ("20XX") becomes the year
in which that date is the week's first day; a printed year in the day headers is used as written.

## Edge cases

- **You're not on the schedule:** setup says your name wasn't found and saves nothing unless you type your
  row number; a later scan says your row wasn't found and creates nothing.
- **A schedule that doesn't match your setup:** each scan compares the photo with the saved layout (first
  day of the week, date order, total column, times vs shift names vs hours). A difference raises
  "This photo doesn't look like the schedule you set up… run setup again", and the dates then disagree
  too, so nothing is accepted.
- **Blurry or unfocused photos:** sharpness is measured on the photo resized to 1600 px wide, as the
  weaker of the horizontal and vertical edge energies (so camera shake counts). Real photos in focus
  score 6,500–7,300; copies that still read correctly scored 2,860 and up; copies that failed scored 950
  and below. Under 1,200 is "blurry, retake" (setup refuses it); 1,200–2,500 is a warning. Writing under
  5 pixels tall in the original photo gives "move closer". A week more than 120 days from the photo's
  date is flagged (a misread "2037" was caught this way). `degrade <photo>` makes blurred, shaken and
  low-resolution copies for testing.

Sources of the example schedules: [FitSmallBusiness](https://fitsmallbusiness.com/employee-schedule-template/),
[Smartsheet](https://www.smartsheet.com/free-work-schedule-templates-word-and-excel),
[When I Work](https://wheniwork.com/employee-scheduling-excel-template).

## Commands

```
dotnet build
dotnet test                                    # everything (~4 min; image tests are slow)
dotnet test --filter "Category!=Image"         # parser tests only (<1 s)
dotnet run --project src/ShiftScanner.Cli -- scan fixtures/week29.jpg --out out/debug
dotnet run --project src/ShiftScanner.Cli -- scan fixtures            # every photo in the folder
dotnet run --project src/ShiftScanner.Cli -- synth fixtures/synthetic
dotnet run --project src/ShiftScanner.Cli -- profile profile.json     # write the default profile to edit
# testing only: scan as other people (names in any order), or as N random names from each photo
dotnet run --project src/ShiftScanner.Cli -- names fixtures --name "Jordan Lee" --role "010 - Store Manager=Store Manager"
dotnet run --project src/ShiftScanner.Cli -- names fixtures --random 5
```

**Name matching:** the name you enter is split into words and each word is matched (fuzzily, any order)
against the words before the "[" in each name cell. "Jordan Lee", "Lee, Jordan" and an OCR
misread like "Lce, Jordan" all find the same row; a different first name with the same surname does not.
If two rows match almost equally, the week is flagged.

`--out` writes crops of my row's cells, the flattened page and a grid overlay (my row in magenta) for checking.

## Assumptions (correct any of these)

1. **Target framework net8.0** for the core library. A .NET 9/10 MAUI app can reference it.
2. **Unpaid break tiers:** 9 h or more → 1 h unpaid; 7 h or more → 0.5 h; under 7 h → none. Checked against
   every printed total on the two real photos (5 h→5, 7 h→6.5, 7.25 h→6.75, 7.5 h→7, 8 h→7.5, 8.5 h→8, 9 h→8).
   Shifts between 5 and 7 hours haven't been seen yet. It can be changed in `profile.BreakRule`.
3. **Holiday names** come from a fixed-date list in the profile (New Year's Day, Canada Day, Remembrance Day,
   Christmas Eve/Day, Boxing Day, New Year's Eve). They are used to tag shifts and to recognise holiday writing.
   Moving holidays (Good Friday, Victoria Day, Thanksgiving…) aren't in the list yet.
4. **Closed day** = handwriting down the whole column. If the writing can't be read, the day is still
   treated as closed, with a warning shown.
5. **A handwritten mark with a slash** (two short parts around "/") is read as N/A, since times use ":" and "-".
6. **Handwritten T by shape:** when the text reader can't make a letter of a mark, a bar across the top with a
   single narrow stroke below counts as T (off). Real T's are thin and Tesseract reads them as "_" or "——".
7. **End time must be after start time.** An overnight shift is flagged, not assumed.
8. **Low-confidence threshold is 50%** of Tesseract's mean word confidence. Tesseract scores correct reads at
   60–70%, so 70% flagged everything. To be re-tuned on the real photos.
9. **Reference date** used to pick the year when the "Week Begin" line is unreadable: the photo file's date.
10. **Week start must be a Sunday;** otherwise it's flagged.
11. **Privacy:** a scan reads other rows' name cells only to compare against my name, and other cells in a day
    column only to check "is this a time range" when looking for a holiday column; `ScanResult` holds my
    row's crops only. Other rows' shift times are read and kept only by the separate coworker step
    (`ReadCoworkers`), which the profile can switch off. (The flattened page is kept in memory for debugging; the app won't store it.)

## Why these libraries, and the Android caveat

C#/.NET, OpenCvSharp and Tesseract are kept as decided. One caveat: the `Tesseract` NuGet package (charlesw)
only ships Windows native binaries, and OpenCvSharp's Android support is community-maintained. So OCR sits
behind `IOcrEngine` and all image code is in one namespace (`Imaging`). For Milestone 3/4 on Android,
the plan is a Tesseract Android binding (or the same engine built for Android) plugged in as a second
`IOcrEngine`, and checking OpenCvSharp's Android runtime early. The parser and rules don't depend on either library.

Third-party components and their licences are listed in `THIRD-PARTY-NOTICES.md`.
