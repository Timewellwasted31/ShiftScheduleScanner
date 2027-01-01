# Shift Scanner on an iPhone

There are two ways, both free.

| | Web app | Full iPhone app |
| --- | --- | --- |
| How it gets on the phone | Open the page in Safari, Share › Add to Home Screen | Signed with your own Apple Account, using a computer once |
| Expires | Never | Every 7 days unless renewed; SideStore renews it automatically |
| Calendar | Makes a calendar file; the iPhone asks before adding the shifts | Writes the shifts straight into the calendar |
| Tested | In desktop browsers; not yet on an iPhone | Builds; never run on an iPhone |

Most people only need the web app. The full app is for very experienced users only: it takes a computer,
several other tools and terms like sideloading, VPN profiles and Developer Mode. The same steps as below
are inside the web app, with tick boxes:
Profile, at the very bottom: "Advanced: full iPhone app".

## Web app

1. Open the Shift Scanner page in Safari.
2. Tap the Share button, then "Add to Home Screen".
3. Open Shift Scanner from the new icon and set it up.

Add it to the Home Screen before setting up: the iPhone keeps the Home Screen app's data separate from
Safari's, so a setup done in Safari would have to be done again. The page says so on first opening.
Everything is read on the phone; the photo is never uploaded.

## Full iPhone app, with automatic renewal

Apple only lets an app installed for free run for 7 days per signing. SideStore is an app that lives on
the iPhone, signs Shift Scanner with your Apple Account and renews it in the background, so nothing has
to be done each week. A computer is needed once.

Limits Apple sets for free accounts: 3 such apps on a phone at once (SideStore is one of them).

**Once: put SideStore on the iPhone.** Follow SideStore's own guide, which is kept up to date:
https://docs.sidestore.io/docs/installation/prerequisites. In short:

1. On the iPhone, set up the VPN the guide asks for. It stays on the phone and sends nothing out.
2. On the computer, install iloader (linked from the guide).
3. Plug the iPhone in, open iloader, sign in with your Apple Account, and choose "Install SideStore".
4. On the iPhone: Settings › General › VPN & Device Management › trust your Apple Account; then
   Settings › Privacy & Security › Developer Mode › on (the phone restarts).
5. Turn the VPN on, open SideStore, sign in with the same Apple Account, and tap the "7 DAYS" counter
   beside SideStore once.

**Once: add Shift Scanner.**

1. On the iPhone, download `ShiftScanner.ipa` from the project's newest release.
2. With the VPN on, open SideStore › My Apps › +, and pick the file.

**Make the renewal automatic.**

- SideStore renews its apps in the background when the iPhone is on Wi-Fi with the VPN on.
- To be sure, add a daily automation in the Shortcuts app: Automation › + › Time of Day, daily, run
  without asking; actions "Set VPN" (on) and then SideStore's "Refresh All Apps". If Shortcuts reports
  that the refresh took too long, SideStore › Settings › View Refresh Attempts usually shows it worked.
- After an iOS update the link between SideStore and the phone can expire. SideStore then can't renew
  until the computer is used once more (their guide: replacing the pairing file).

If 7 days pass without a renewal the app stops opening. Nothing is lost: open SideStore with the VPN on
and tap the counter beside Shift Scanner.

### With a Windows PC instead of SideStore

Sideloadly (sideloadly.io) signs and installs the `.ipa` from the PC, and its background service renews
the app when the iPhone is on the same Wi-Fi as the PC with its screen on, or plugged in. It needs
iTunes and iCloud for Windows from Apple's own website (not the Microsoft Store versions).

### What differs from Android

- A shift text can't be picked up automatically (iOS doesn't let apps read texts): copy the message and
  use Options › My code › Paste a shift text.
- No update notice: a new version means adding the new `.ipa` in SideStore.

SideStore, iloader and Sideloadly are separate projects, not part of Shift Scanner. Your Apple Account
password is typed into those tools, never into Shift Scanner.
