# The app on Google Play

What the Play Console asks for, and the answers for this app. Policies read on
2027-01-01; the [policy center](https://play.google.com/about/developer-content-policy/) decides.

## Fixed for good

- **Package name:** `audio.galdrun.controller`. It can never change once uploaded.
- **Signing key:** the release key of the GitHub APKs (RSA 4096, SHA-256 `d6430f7a…27c2c8`).
  Before the first release, choose your own key under *App signing* and upload it with Google's PEPK tool.
  With a key made by Google instead, Play and GitHub versions could not update each other.
- **Version code:** must rise with every upload; `scripts/release/app.ps1` does that.

## Every release

`scripts/release/app.ps1` leaves `galdrun-app-v<version>-play.aab` beside the APK in
`releases/github/app-v<version>/`. Upload it in the Play Console by hand.

## Open before the first submission

1. **TIDAL and Qobuz.** Play forbids "apps that access or use a service or API in a manner that violates its
   terms of service" ([Device and Network Abuse](https://support.google.com/googleplay/android-developer/answer/9888379)).
   Both integrations are unofficial ([details](../server/StreamingServices.md)). They run on the server and are off
   until the owner activates them there; the app neither shows nor sets up a service that is not activated, and has
   no switch for it. This lowers the risk but does not remove it: once one is activated, the app signs in to it and
   plays from it. Say so in the review notes if asked; never deny it.
2. **Access for the reviewers.** Reviewers must reach every part
   ([rules](https://support.google.com/googleplay/android-developer/answer/15748846)), and a server must not be put on
   the Internet. The app's demo mode works without one; give the [review notes](#review-notes) with it.
3. **AI answers.** Apps that generate content with AI need a way to report it without leaving the app
   ([policy](https://support.google.com/googleplay/android-developer/answer/13985936)). Google's examples are apps with
   the chatbot as a central feature; here it is a side feature, off by default. A reviewer may still ask for it.
4. **Screenshots:** 2 to 8 of a phone, the long side at most 2.3 times the short one. No covers, artist photos or
   station logos without permission, and no test rooms. The ones in `screenshots/`
   show the demo mode: its music and covers are invented.
5. **Closed test:** required here, as for every personal account created after 13 November 2023: 12 testers, opted in
   for 14 days in a row, before production access can be requested
   ([rules](https://support.google.com/googleplay/android-developer/answer/14151465)).

## App content

| Question | Answer |
|---|---|
| Privacy policy | https://galdrun.github.io/galdrun-webpage/privacy.html (in the app: Settings → App) |
| Ads | No |
| Sign-in details | Parts are restricted: needs a Galdrun server; give the [review notes](#review-notes) |
| Target audience | 18 and over |
| News, health, finance, government | No |
| Category | Music & Audio |

### Review notes

For *Sign-in details*. No user name or password is needed.

> Galdrun is a remote control for a music server that the user runs in their own home network. Without such a server the
> app finds nothing to control. To try it without one, tap "Try the demo" on the first screen (wait a few seconds until the
> search has found no server). The demo simulates a home with five rooms inside the app: no network, no sound, invented
> music. The bar on top marks it as a demo, and "Leave demo" ends it.
>
> Actions that need a real server, such as updates or adding a music folder, answer "Not available in the demo". The
> assistant gives one fixed example answer there; with a real server it uses the AI provider the user set up on it.
>
> Music services that an owner adds on their own server are not part of the demo.

### Data safety

The project receives nothing, but Google counts all data that leaves the phone as collected, also when it goes to
the user's own server. The careful answer:

| Question | Answer |
|---|---|
| Collects or shares data | Yes, collects; shares none |
| Encrypted in transit | No (HTTP in the home network) |
| Types | Personal info: name (people in the settings), user IDs (e.g. the user of a network share). Photos (own picture of a room). App activity: in-app search history; other user-generated content (what is said to the assistant, playlists) |
| Required or optional | Optional |
| Purpose | App functionality |
| Processed ephemerally | No |
| Accounts | The app creates none and has no login of its own, also not with accounts made elsewhere |
| Can users request deletion | No: the project holds no data; users delete it on their own server |

## Store listing

Graphics: `icon-512.png`, `feature-1024x500.png`, `screenshots/en` and `screenshots/de` (1080x2160).

### English

**Name:** Galdrun

**Short description:** Remote control for your own Galdrun multiroom audio server.

**Full description:**

Galdrun turns Raspberry Pis, PCs and ESP32 boards into rooms that play music in sync. This app controls them from your phone.

You need a Galdrun server in your home network. The app is a remote control and plays nothing by itself.

- Play your own music library and internet radio in any room
- Group rooms into zones that play together
- Set the volume of each room or of a whole zone
- Queue, playlists, favourites and timed plays
- Equalizer and settings for each room
- Optional: tell Galdrun what to do, with an AI provider you set up on your server

No account, no ads, no tracking. The connection to your server is not encrypted: use it only in a home network you trust.

### Deutsch

**Name:** Galdrun

**Kurzbeschreibung:** Fernbedienung für deinen eigenen Galdrun-Multiroom-Server.

**Vollständige Beschreibung:**

Galdrun macht aus Raspberry Pis, PCs und ESP32-Boards Räume, die Musik synchron abspielen. Mit dieser App steuerst du sie vom Telefon aus.

Du brauchst einen Galdrun-Server in deinem Heimnetz. Die App ist eine Fernbedienung und spielt selbst nichts ab.

- Eigene Musiksammlung und Internetradio in jedem Raum abspielen
- Räume zu Zonen gruppieren, die gemeinsam spielen
- Lautstärke pro Raum oder für die ganze Zone
- Warteschlange, Playlists, Favoriten und zeitgesteuerte Wiedergabe
- Equalizer und Einstellungen für jeden Raum
- Auf Wunsch: Galdrun sagen, was es tun soll, mit einem KI-Anbieter, den du auf deinem Server einrichtest

Kein Konto, keine Werbung, kein Tracking. Die Verbindung zum Server ist nicht verschlüsselt: Verwende sie nur in einem Heimnetz, dem du vertraust.
