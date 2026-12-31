# Installing Shift Scanner on an iPhone (free Apple ID, re-signed weekly)

The iPhone build is an unsigned `.ipa` file made by the "iPhone build" workflow (Actions tab › iPhone
build › latest run › Artifacts › `ShiftScanner-unsigned-ipa`). Apple only lets signed apps run, so a
tool on a PC signs it with your Apple ID and copies it to the phone.

**Limits of the free route**
- The app stops opening after 7 days until it is signed again from the PC.
- A free Apple ID can have 3 such apps on a phone at a time.
- Each iPhone has to be plugged into the PC (or be on the same Wi-Fi for refreshes) and signed with an Apple ID.

**One-time setup on the Windows PC**
1. Install iTunes and iCloud for Windows from Apple's own website (the Microsoft Store versions do not
   work with the signing tool).
2. Install Sideloadly (sideloadly.io). AltStore works the same way if you prefer it.

**Each install**
1. Plug the iPhone into the PC with a cable, unlock it, and tap "Trust" when it asks.
2. Open Sideloadly, drag the `.ipa` onto it, and choose the iPhone.
3. Enter an Apple ID and press Start. Sideloadly asks for that Apple ID's password and sends it to Apple
   to sign the app; many people use a separate Apple ID for this.
4. On the iPhone: Settings › General › VPN & Device Management › tap the Apple ID › Trust.
5. On iOS 16 or later, also turn on Settings › Privacy & Security › Developer Mode and restart the phone.
6. Open Shift Scanner.

**Every week**
Repeat steps 1–3 (or leave Sideloadly's automatic refresh on with the phone on the same Wi-Fi). Your
setup and weeks stay on the phone as long as the app isn't deleted.

**What differs from Android**
- A shift text can't be picked up automatically (iOS doesn't let apps read texts): copy the message and
  use Options › My code › Paste a shift text.
- No update notice: a new version means a new `.ipa`, signed the same way.
