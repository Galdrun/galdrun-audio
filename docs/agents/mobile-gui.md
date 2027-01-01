# Mobile app (Avalonia) implementation map

Paths below are relative to `mobile-gui/` unless stated otherwise. Overview and
build: [README](../../mobile-gui/README.md); desktop build scripts:
[development.md](development.md). The app talks to the server's REST API
like any client ([server.md](server.md)).

## Entry points

- `src/Multiroom.App/MainView.axaml` and `ShellViewModel.cs`: the shell, its
  pages (shown by `IsVisible`, never removed) and navigation.
- `src/Multiroom.App/ClientsView.axaml` and `ClientsViewModel.cs`: the Clients
  page, as the server GUI's: rooms from the session's snapshots joined by id
  with `GET clients/discovered`, read every 5 s only while the page shows
  (quietly: a failure shows only the rooms). Attach/detach and forget; a room's
  volume is on its own page only. An LED right of the name, over the forget button (`ClientRow.ReachBrush`):
  green connected here, amber heard (beacon) but not connected, grey not heard or inactive.
  A client switched off (`active: false`, `ClientRow.Inactive`) stays listed without attach; its page has only the
  Active switch (`ClientDetailViewModel.IsInactive`).
  UPnP speakers that are no rooms yet are rows of the same list (`ClientRow.IsSpeaker`, id the UDN), attaching one adds its room (`AttachSpeakerAsync`, `upnp/*`):
  searched when the page opens and every 30 s; their rooms can be removed while connected. UPnP rows differ only in a "UPnP" badge and come last;
  `Listed` is what the page shows of `Clients` (filter All, Galdrun, UPnP);
  a UPnP room's page (here and in server-gui) offers only volume, max volume, normalization, equalizer, listener and
  diagnostics (`ClientDetailViewModel.IsUpnp`): its client is a hidden process on the server. Also,
  Zone setup warns when one is ticked with another room (`PlaybackViewModel.GroupsUnsynchronized`).
  Snapshots come several times a second while a volume is dragged (every `room.*` event re-reads all rooms):
  a row sets its chips only when they changed, and the client page follows snapshots only while it shows
  (`DetailShown`) and sets its lists and equalizer curve only when they changed. Reason: both pages' sliders
  were choppy, the volume page's not.
- A switch or choice shows its new value as it is tapped and keeps it over snapshots read before the server or the
  client took it; a refused one goes back: `PlaybackViewModel.ChangeZoneAsync` (shuffle, repeat, mute, AutoFill),
  `ClientDetailViewModel.ChooseAsync` (a client's settings) and `SectionedViewModel.ChooseAsync` (Settings,
  Providers: read again only after the last change). A new control needs one of them, or the old value flashes.
- `src/Multiroom.App/ClientDetailView.axaml` and `ClientDetailViewModel.cs`:
  one client's page (page "Client", opened by a tap on a Clients row), as the
  server GUI's room page: a header (rename, volume, wake, picture,
  forget) and its sections as rows, each opened as a page of its own
  (`Section`; back closes it first). Settings are sent as they change, one
  `PATCH rooms/{client}` field each; Device reads `rooms/{client}/network`,
  `leds`, `power` and `bluetooth` when it opens. Updates (after Device) shows the client's and, on an appliance,
  its kernel's version, state and Update (greyed without one): the Updates page's `UpdateRow`s linked by client
  id (`ClientRow.Update`/`KernelUpdate`), `clients/updates` read when the section opens and polled while the
  client page shows and one updates. Sliders and arrow
  fields (buffer in 500 ms steps, max volume, output latency) send a moment
  after the last move (`SendDelay`). The equalizer (`EqualizerViewModel.cs`,
  `EqCurve.cs`) is the web interface's: Basic and Advanced bands, profiles,
  preamp with automatic headroom, the response computed with the core's
  biquads; it sends the whole equalizer. A profile is applied by copying its
bands and preamp from `GET equalizer/profiles` into that edit, not by the
server's profile apply, which would switch the equalizer on: picking a
profile leaves it on or off. Opening Network starts a Wi-Fi scan in the
background; its scan also lists the chosen network's access points (BSSID)
to pin one. Buttons & encoders (`ClientDetailViewModel.Inputs.cs`) shows only
when the room's `actual.inputs` lists any: one action per gesture, each sent
on its own as `PATCH rooms/{client}/inputs/{input}`. LED brightness shows only
when `getLeds` reports one. Display-only data (Wi-Fi signal chart) stays in the
web interface.
  Sync & buffer follows the server's `rooms.sync` event and Diagnostics its
  `system.metrics` (CPU, memory, temperature), each once a second and
  dispatched only while a client's page shows; each measure is drawn with
  `Sparkline.cs` over the samples since the page opened. Capabilities shows
  the same features and format grid for every client, marked where it has them.
- Show offline rooms (Settings → App, `OfflineRooms`: `Yes`, `No`, `GreyedOut` by default, in `Preferences`) is for the
  zone switcher (`PlaybackViewModel.SwipeZones`, `ZoneGreyed`) and Zone Setup (`ShownRooms`). Offline: `RoomActual.CanPlay`
  false (deep sleep is not); a zone: all its rooms. Hidden rooms stay in `Membership`, since saving sends the whole list.
  With no zone remembered, the first online one opens.
- Demo mode (`ShellViewModel.IsDemo`, `StartDemoCommand`, `LeaveDemoCommand`), offered where no server is connected: the
  app talks to `DemoServer.cs` (an `HttpMessageHandler` at `http://demo`, all state in memory, events as SSE) with the
  invented music of `DemoMusic.cs` (covers drawn by code). Nothing of it is saved, and leaving it restores the saved
  preferences. The bar on top always says that it is a demo without sound. A route the app newly uses needs an answer in
  `DemoServer`; what needs a real server is refused with `Demo.NotAvailable`. Never offer TIDAL or Qobuz there. Reason:
  Google's reviewers must reach every part ([play-store](../play-store/README.md)). `DemoTests` opens every page; build
  the view with `new MainView(model, …)`, as a view given the model only as `DataContext` never opens the sliding pages.
- Android's volume keys (`MainActivity.DispatchKeyEvent` → `App.VolumeKey` →
  `ShellViewModel.StepZoneVolume`) set the selected zone's volume while the
  app is in front; with no zone the phone sets its own.
- Browse in the menu (`BrowserViewModel` `Sources`/`Source`, `BrowseSource`) starts at the providers that
  browse (capability `browse`, not disabled) as Settings' rows; one opened shows its root lists (`ProviderView.Root`,
  no request) as rows, the same page for every provider; a list opens as Browse's pages. Back climbs
  the same way (`BrowserViewModel.Up`); picking Browse in the menu returns to the providers. A list page has its title once
  (the pages above it and its count beneath, play beside it when it plays whole), no content
  heading and no action bar: a tap opens a node or gives a track's or station's sheet, a long press
  the sheet (play beside the title too, for any list that plays whole); covers are Home's (title on a
  shade over the artwork), other rows as an artist page's. No sort, filter or letter panel, no Load
  more: the next part loads by itself as a list's end comes near (`BrowserView.LoadMoreNearEnd`). A
  list has one scroll bar, Browse's own (`BrowserView` `FastScroll`; the list's is hidden), drawn as
  every other (Fluent's resting bar, as the queue's: 2 px `#858585`, 9 px from the edge, as long as
  the part shown) and dragged in a 44 px strip. On a long sorted list (the server's `letters`, `total` over 60,
  `BrowserViewModel.JumpTo`) it stands where the loaded rows are in the whole list; only while it is
  dragged, a bubble names the letter under the finger and the list moves to it, or
  loads from that letter when its rows are not loaded (scrolling up then stops at that letter). Albums and
  artists opened from Home or Search go back to where they came from.
- The menu (`ShellViewModel.MenuPages`) lists Home, Browse, Playlists, My stations, Timed plays, Assistant,
  Clients, Providers, Updates, Settings and Servers; the other pages stay reachable from the header, zone bar
  and Home. The hamburger opens `MainView`'s `MenuRail` (icons from
  `MenuIcons.cs`), open from page to page until the hamburger closes it (back
  only folds its names), and narrows `BodyHost` and
  `ChooserHost` by its width (a margin: a render shift cut the page's right
  side off); the rail's arrow slides the names (`MenuPanel`) out beside it.
  The Servers and manual pages have the plain GALDRUN chrome only before a
  server is connected (`IsSetup`), the usual header and menu after. The
  connected server's row (`Servers.Current`) has a disabled "Connected" button.
  Its lists use a plain `StackPanel`: a virtualizing panel realized while the
  drawer was hidden kept only its first row until scrolled.
- TIDAL and Qobuz are sections of Providers only while `GET providers` lists them: they are activated on the
  server (its page `/activation.html`), never in the app.
- Settings (`SettingsView`/`SettingsViewModel`) and Providers
  (`ProvidersView`/`ProvidersViewModel`) are pages of sections like a
  client's page (`SectionedViewModel.cs`, `SectionOverview`), in the shared
  `SettingsStyles.axaml`; ranges use `StepSlider`/`StepValue` (slider with -
  and +). They read their server routes when opened and send each change on
  its own (sliders a moment after the last move). The client page's
  Network, Bluetooth, LED brightness and the CPU/SSH/DAC/audio profile/active/restart
  settings go through the server's `rooms/{client}/control` relay
  (`ClientDetailViewModel.Firmware.cs`).
- Timed plays (`TimedPlaysViewModel`/`TimedPlaysView`, menu page): the server GUI's timed plays
  (`GET/POST/PUT/DELETE timed-plays`). The list shows each one's playlist, rooms, week strip and
  times in words, with its active switch; one opens as a page of its own (back closes it): rooms,
  playlist, volume, repeat/shuffle/AutoFill, fades and a row per day with its blocks as chips
  A chip tapped (or a day's +) opens a popup sized to fit without scrolling: From/To tiles set by an
  hour grid and a 5-minute grid, active, resume, own volume, remove; OK keeps it. A chip held opens
  a popup copying it to other days (a day where it would overlap is left out and named). Every
  change PUTs the whole definition a moment after the last; `timedPlay.changed` reads the list
  again while no save waits and no popup is open.
- Settings → Listeners adds and removes the household's listeners (`users`; removing asks whether
  their marks move to the household or are deleted). A room's listener stays on its client page.
- Settings → Logging & diagnostics saves the server's diagnostics zip (`GET diagnostics`,
  `ExportDiagnosticsAsync`) through the same save picker as a backup.
- Settings → Backup (`SettingsViewModel.Backup.cs`, `MultiroomClient.Backup.cs`), as the web
  interface's, as two rows (Save a backup, Restore a backup), each a page of its own
  (`BackupPage`; back returns to the rows, `ShellViewModel.GoBack` asks `CloseBackupPage` first):
  the server's `backup/parts` as switches by group (secrets off), Save makes the zip
  (`GET backup?parts=`) and then asks where to save it; a file picked is read whole and sent to
  `backup/inspect`, which lists only its parts and its rooms, each with the room here that takes it
  (same id, else not restored). Import asks once more, sends `backup/import`, shows the warnings and,
  when the server restarts, polls `backup/parts` until `importPending` is gone, then reads Settings
  again. Pickers are the view's (`SettingsView.axaml.cs`). A backup's refusal shows the server's own
  message (`ApiException.ServerMessage`); other pages keep their generic ones.
- Sliders move only by their knob; the knob is grabbed across 44 px (`App.axaml`: the thumb is
  that thick across the track, `SliderHorizontalThumbHeight`/`SliderVerticalThumbWidth`, the 20 px
  knob drawn in its middle, a negative margin so the slider keeps its size) and `MainView` stops
  gesture recognition on its press, so a finger drifting up or down keeps the slider instead of
  scrolling the page. Not a margin past the thumb: Avalonia hit-tests a child only inside its
  parent's bounds, so that zone was never hit. An override of that thumb style needs the same
  `:horizontal`/`:vertical` pseudo-class (it outranks a plain selector; the zone bar's seek bar).
  That seek bar is touched across 33 px: 19 over the page above, 14 down to the play button's top
  (its `Clip` ends it there; below, a tap on the button would seek).
  Reason: sliders were "hard to move", then missed on drag.
- The AI's defaults and proposals are sections of Settings, shown from the
  Providers view model's AI (`DataContext="{Binding Shell.ProviderSettings}"`
  in `SettingsView`), which also holds the AI providers: one reader of
  `ai/settings` and `ai/providers` for both pages, so the default provider's
  marks and Proposals' "needs an AI" follow the providers.
- AI defaults' processing tier: the default provider's `serviceTiers` (from
  `GET ai/providers`) as segments, sent as `ai/settings` `serviceTiers`.
- Providers' AI providers: each provider's login methods as badges, the key
  and a local provider's address (`ai/settings` `baseUrls`) only while it is
  on. An interactive login (`POST ai/providers/{id}/login`) returns to the
  server's own `/api/v1/ai/login/callback` at the address the app uses, not
  the web interface's page (its port is the server's config, unknown here).
- Updates (`UpdatesView`/`UpdatesViewModel`): the server (`GET/POST
  server/update`) and every online client (`GET clients/updates`,
  `POST rooms/{client}/update`) in one list, a group per device (`UpdatesViewModel.Groups`): its client's
  line and an appliance's kernel as its own line (`POST rooms/{client}/kernel-update`), each with its Update.
  UPnP devices are never listed (`ClientsViewModel.PlaysUpnp`; the web page's `playsUpnp`).
  Rooms here the server could not ask (deep sleep, offline; `clients/updates` lists only those answering) show
  too, with the version from `clients/discovered`; one in deep sleep has Update anyway (`CanPress`, not
  counted in `Available`): `POST rooms/{client}/wake`, read again every `WakePoll` until it answers (`WakeWait`,
  page shown or not), then its update if it has one. Lines show only versions (no build target); names are set
  anew with every read (the first, on connect, can precede the rooms). While the page shows, a room connecting,
  dropping or changing power state reads it again (`ApplyRooms`). "Check for updates" (`CheckCommand`) sends
  `POST updates/check` (the server lists its releases again, else kept an hour), reads anew, then wakes the rooms in
  deep sleep and reads until they answer (`WakeAsync`, `WakeWait` at most; the server GUI does the same). Read when the page opens, and
  every 5 s only while it shows and one is updating. The menu's Updates
  icon carries the count available (`Available`), read quietly on connect
  and when the menu opens (at most once a minute), never on a timer. The first connect since the app started
  with any available says so in a note (`ShellViewModel.AnnounceUpdatesAsync`).
- Playlists (`PlaylistsView`/`PlaylistsViewModel`), as the web interface's:
  folders (`playlist-folders`) and playlists as rows (no chevrons), a folder opened in
  place (back leaves it), a playlist held gives its play sheet (`PlayRow`); an open playlist as the queue: numbered rows (a tap
  opens the entry's sheet, as Search's), its play (Home's item sheet), move to
  a folder and Edit in the header bar (marking, delete marked, the grip to
  move a row, as the queue's), renamed in place by the pencil beside its title (as a client's
  name) and deleted beside it.
- My stations (`StationsView`/`StationsViewModel`, menu page), as the web interface's: the household's own stations
  (provider `webradio`, named "My stations" so it is not taken for TuneIn) and their folders (`stations`,
  `station-folders`) as rows, a folder opened in place. A tap on a station opens its page (a long press Home's item
  sheet, to play): play, move to a folder, delete, and its fields saved together (`PATCH stations/{id}`, only what changed). `GET stations` answers each
  station's stream and logo URL without a login (`StoredStation.WithoutLogin`); an unchanged URL is not sent, so the
  login stays. Add and Import (M3U/PLS pasted or picked as a file, `stations/import`) are popups; both go into the
  folder shown.
- Drag-to-reorder (the queue, an open playlist) is `RowReorder.cs`, one for
  both: the grip's press taken before the scroll viewer (tunnel handlers, no
  gesture recognition), the row following the finger over the others sliding
  aside, the list scrolling by itself near its top or bottom edge, and the
  owner moving the row in its collection at once when let go (then the
  server; back when it refuses), so it stays where it was dropped.
- The header microphone tapped while a command runs stops it (the request,
  and the server by `POST ai/commands/{commandId}/cancel`) and listens anew.
- A request whose kept-alive connection was closed meanwhile ("socket
  closed": Android sends a write on it and gives up, retrying only reads) is
  sent once more on a new one (`MultiroomClient.SendOnceMoreAsync`); the
  server also keeps idle connections 10 minutes, longer than Android's 5.
  Reason: likes and favourites failed with "Cannot reach the server".
- `EventStream.RunAsync` retries after any exception, not only network ones: Android's stream throws
  `Java.Lang.IllegalStateException` ("Unbalanced enter/exit") when closed while a read waits. Let through, it left
  the shell without a session, and every request then opened Servers (`ShellViewModel.OnSessionAsync`).
- A dropped event stream shows the connecting page only after `LostGrace` (4 s) without the
  connection back; meanwhile only the header says "Reconnecting…". Reason: Motorola's freezer
  (`moto_freezer` in logcat) stops the app while another screen, such as the system file picker, is
  in front, and its stream failed once on return: the page flashed over Settings → Backup.
- An AI command (`MultiroomClient.CommandAsync`) waits up to 10 minutes, not
  the 30 s of other requests: its rounds take tens of seconds, and hung up
  early it looked failed while the server still worked on it. Something to add waiting from Browse
  (`PendingMedia`) goes to the playlist tapped. Favourites and
  Recommendations stay on `CollectionsView`.
- Assistant (`AssistantView`/`AssistantViewModel`), as the web interface's:
  talking to Galdrun's AI, in the menu. The header's right-most microphone
  (shown when Settings → App switches it on, `Preferences.ShowAssistant`)
  only takes a command (`AssistantViewModel.CommandAsync`): no chat, the page
  stays; its steps (the server's `ai.commandAction` for its `commandId`) show
  in `MainView`'s half-transparent `CommandSteps` panel at the top (its last
  three, gone by itself a few seconds after the answer, or by its X) (Settings → App "Show what Galdrun does", `ShowCommandSteps`; off:
  what was said and the answer as notes), and the answer is read aloud. On the page, what is said or typed goes to `POST
  ai/commands` with the selected zone and the chat's id, so the server keeps
  it as a chat (`ai/chats`: listed, reopened, deleted on the page); the answer
  is shown and, after speech, read aloud. Speech is the platform's:
  `App.Listen`/`App.Speak`, set by `MainActivity` before its view is made
  (Android's speech recognizer intent and `TextToSpeech`; the manifest's
  `<queries>` lets Android 11+ find them); null elsewhere, typing only.
- Navigation: on a sub-page (a section of Settings, Providers or a client,
  a client's page, an open playlist or folder, a Home shelf's "See all", the queue, Search, Now
  Playing, Volume, Zone Setup: `ShellViewModel.ShowBack`)
  the hamburger is a green back arrow, one step back as the phone's back
  (`GoBack`). A page picked in the menu closes it (Settings → App,
  `Preferences.CloseMenuOnPick`, on by default; the rail's arrow only
  unfolds the names). Menu swipes (`MainView.axaml.cs`) drag it with the
  finger: from the left edge rightwards the rail, then the names come out as
  far as the finger goes; with it open, sideways anywhere moves it out or
  in; let go, drawn leftwards it closes whole, drawn rightwards it settles
  on the rail or (past a third of the names) rail and names. The rail has
  no arrow: its names come out by the swipe. `ShellViewModel.MenuDragging` keeps it shown meanwhile. Not on
  what has its own gesture (sliders, text boxes, grips, the volume dial, class
  `ownswipe`: the zone swipes). Queue rows have no swipe of their own:
  deleting is Edit's.
- `ShellViewModel.Notify` shows a short note over the page (`NoticeToast`),
  e.g. AI proposals (AutoFill) switched on or off.
- Languages (`Loc.cs`): every text is a key in `src/Multiroom.App/Lang/<code>.json` (embedded; `_name` is the
  language's own name in the picker); a new language is one more file with all of `en.json`'s keys
  (`LanguageTests` checks keys and `{0}` placeholders). XAML uses `{vm:Tr Key}` (follows a switch live),
  `Converter={x:Static vm:Fmt.Instance}, ConverterParameter=Key` for a bound value in a text, and `vm:LocKey`
  for ids shown as text (`Page.`, `Kind.`); code uses `Loc.T(key, args)`. Page, section and kind ids stay
  English (logic compares them); only their display is translated. Settings → App's first setting picks
  the language (`ShellViewModel.Language`, saved as `Preferences.Language`, read synchronously in the shell's
  constructor before any text is made); none saved is the phone's language (`Loc.SystemLanguage`), else
  English. On a switch `Loc.Watch` callbacks (held weakly) re-read the XAML texts, and the shell raises every
  page model's properties again (`Relocalize`); a `SettingOption`'s text is a key too (`Label` reads it, raised
  again while shown). Texts already stored from a server answer or a status change update on their next
  refresh. Tests pin the UI culture to English (`EnglishTexts.cs`).
- `src/Multiroom.App/QueueView.axaml.cs`: the queue (drag, swipe, tap) on
  `RecyclingRowPanel.cs`, one `QueueRowView` per visible row. Its Clear, Save
  and Edit are icons in `MainView`'s header while the queue shows (beside
  AutoFill; while editing: delete marked, mark all, Done). Clear and Save ask
  in `MainView`'s `ClearDialog` and
  `SaveDialog` (state in `PlaybackViewModel`); Clear and Edit's delete send one
  `DELETE` per item (no bulk API). Edit (class `editing` on the list) shows a
  check box instead of the number and the grip; only then can rows be moved.
- `src/Multiroom.App/SearchView.axaml` and `SearchViewModel.cs`: the Search
  page. It searches one kind at a time (`types`/`mediaType` of `/api/v1/search`)
  as you type, in all sources or one (`providers=`). Audiobooks use `types=books`:
  the library answers whole books as albums with their `book:` node id. A tap
  opens albums, artists, books and playlists in Browse, and tracks and stations
  in Home's sheet. Its results stay when you come back from Browse.
- `src/Multiroom.App/ArtworkView.cs` and `src/Multiroom.App.Api/ArtworkCache.cs`:
  pictures, fetched at the size they are drawn (`?size=`), kept in memory and
  on disk.
- `src/Multiroom.App.Android/MainActivity.cs`: Android entry point and the
  app builder options; enables EGL partial presentation
  (`PartialPresentation.cs`).

## Design

Follow these for every new or changed page; check a page against the others
before calling it done. Colours: page `#101315`, text `#EEF1ED`, muted
`#9BA6A3`, accent `#CBEC97`, warning `#EBCB8B`, danger `#F4BA9D`, lines
`#2E3638`, fields/unselected `#1B2123`, selected/buttons `#2C372F`.

### Buttons

The app's own button is the **Galdrun button**: class `galdrun` (style in
`src/Multiroom.App/App.axaml`). Flat and square (no corner radius, no
border), background `#2C372F`, text `#CBEC97` SemiBold 16, height 48; no
hover or press change (on touch it would stick); disabled: `#1B2123` with
`#5A6462` text. Use it for a page's actions (Zone Setup's "Update zone", the
Manual page's Connect and Back, the connecting page's Manual, dialogs);
stretch side by side ones in equal columns; `galdrun danger` (danger text)
for one that deletes, replaces or reconnects. On settings pages a setting's
own action (Rescan, Scan, Apply, Change password) is `action`
(`SettingsStyles.axaml`): the same look, height 44 to line up with a text
box, `action danger` for the danger text. Icon buttons (transport, header,
marks, the round `-`/`+` of a slider) are transparent with a coloured icon
instead; so are a room's actions on its page (wake, picture, remove
picture, forget), each with a tooltip and automation name. No button has its
own colours or corner radius. Work that refreshes a group (Rescan) dims it
under an `Arc.busy` spinner until the result arrives.

### Settings pages

A client's page, Settings and Providers share `SettingsStyles.axaml`:

- **Overview:** a row per section (`Button.sectionrow`: icon, name, a
  summary line, chevron). Rows give no touch feedback (no background or
  scale on press): a finger scrolling the list would light the row it
  started on.
- **A section's page:** its settings one under the other, each a
  `Border.setting` (a line above, no panel). A setting is a muted `label`
  above its control and a `note` below; an on/off setting is a SemiBold name
  with a note at the left and a `ToggleSwitch` (no on/off text) at the right.
- **Choices:** a short fixed choice is a row of segments (`ListBox.segments`:
  every choice in view, the picked one `#2C372F` with accent text);
  `segments stacked` puts one per line for long names (output devices). Tabs
  (`Button.tab`, the equalizer's Basic/Advanced) look the same there. A long
  list (Wi-Fi country) is a `sectionrow picker` field with its value and a
  chevron that opens a popup with a filter box. A `ComboBox` only for lists
  that are neither (equalizer profiles).
- **Lists of things** (Clients, Updates, Servers, AI providers, playlists,
  Zone Setup's rooms): rows with a line between them, none above the first,
  no cards or panels, no touch feedback on a row. A row to tick (Zone Setup's
  rooms, the queue's and a playlist's rows in Edit) has the queue's check box
  at its end (22 px, rounded 6, accent when ticked). A page's title is its
  name in 22 px bold with a muted note beneath (Zone Setup, an open playlist).
- **Pages moved aside by the menu's rail** (`shifted`: a left margin). A page
  over the zone bar (Zone Setup) stays whole and moves only its content (it
  would leave the zone bar showing below the rail); the menu (`MenuDrawer`,
  ZIndex 3) is above it, the dialogs, item sheet and connecting page (4)
  above the menu.
- **Long or open lists to pick from** (Wi-Fi country, default model): a
  `sectionrow picker` field opening a popup with a filter box; for a model,
  what is typed can be used as it is.
- **Popups:** a dimmed page (`#A6000000`, a tap on it cancels) with a
  `Border.dialog` near the top (the keyboard must not cover it), a title,
  its fields, and Cancel and OK as Galdrun buttons in equal columns.
  Passwords are asked only in a popup and only when needed (SSH: the current
  one once one is set, a new one to switch on the first time or to change it).
- **Ranges:** a slider with its value at the label's right; a value set
  exactly gets `-` and `+` beside it (`StepSlider`).
  A slider moves only by its knob (`App.axaml` turns off its track's
  buttons): a finger landing on the track to scroll set it. Seek bars (class
  `seek`) keep tap-to-seek. `SliderTouchTests` checks both and the knob's 44 px grab.
- **Badges:** a small round pill (`Border.badge`), never square, so it is
  not taken for a button or segment; lit (`on`: accent background, dark
  text) where it is the one in use, e.g. an AI provider's login methods
  (one word each, side by side).
- **Work in progress:** a button that starts something running disables
  itself, shows an `Arc.busy` over it and a short note beside it until the
  server says it finished; a toast (`ShellViewModel.Notify`) says it started.
- **Nothing to set:** a page whose settings need something else first shows
  only a note saying what (Proposals without an AI provider).
- **Measures:** `FigureTile` (value large, graph below); facts `FactRow`.

## Android build and device test

Released with `scripts/release/app.ps1` (signed with the release key; the APK built here has the debug
key, and neither installs over the other). To build one for a test: needs the `android` workload of the SDK in
`global.json` and an Android SDK/JDK (`-t:InstallAndroidDependencies` once).
From `mobile-gui/`:

```powershell
dotnet publish src/Multiroom.App.Android -f net10.0-android -c Release -p:AndroidPackageFormat=apk "-p:AndroidSdkDirectory=$env:LOCALAPPDATA\Android\Sdk" "-p:JavaSdkDirectory=$env:LOCALAPPDATA\Android\jdk"
adb install -r src/Multiroom.App.Android/bin/Release/net10.0-android/publish/audio.galdrun.controller-Signed.apk
```

Delete `src/Multiroom.App.Android/obj` and `bin` after changing Android build
properties (`AndroidEnableProfiler`, the manifest): an incremental build keeps
stale native glue and the app dies at start with `UnsatisfiedLinkError`.
Measure in Release on a device; the desktop and headless tests hide every cost
below.

## Performance rules (Android)

A frame has a fixed cost however little changed. Verified against Avalonia
12.1.3 and a native profile (simpleperf) on a MediaTek/Mali phone: Android
renders with EGL (`AndroidPlatformOptions.RenderingMode` default); the EGL target
never reports a retained frame, so `ServerCompositionTarget` draws the dirty
area into an offscreen layer and blits the whole layer each frame (GPU work).
The render thread's CPU per frame goes mostly to Android's buffer hand-off
(`eglSwapBuffers` -> `queueBuffer`/`dequeueBuffer`, SurfaceFlinger binder,
vendor frame hooks) and Skia's GPU flush, then Mono GC and Avalonia's walk of
the visual tree (a full page costs about twice an empty one). Vulkan costs the
same, software rendering 2.5 times more, and region dirty-rect clipping or full
AOT change nothing measurable. EGL partial presentation (AvaloniaUI/Avalonia#22501,
Avalonia 12.2: buffer age, damage regions) removes the layer copy: for the playing bars
55% less GPU time and about 6% less render thread CPU; Avalonia has no Android option for it, so the app
turns it on by reflection
(`src/Multiroom.App.Android/PartialPresentation.cs`). Evidence, measurements and the
Avalonia update procedure: [android-rendering.md](../../mobile-gui/docs/android-rendering.md).
On the UI thread, each re-arm of Avalonia's
Android timer (`DispatcherTimer`) makes several calls into Java. So the number
of frames and timer ticks decides the cost. Hence:

- **Nothing hidden runs.** An endless animation must stop while its control is
  not shown, its page and the viewport included. Avalonia keeps its frame
  timer going for a hidden or paused animation (measured: a hidden progress
  bar kept the UI thread at ~100% of a core). Mark such a control with
  `VisibilityWatch.TrackShown` in its style and run the animation only on the
  class `shown` (see `Arc.busy` in `App.axaml`); in code, use
  `VisibilityWatch.Attach`. An indeterminate `ProgressBar` is indeterminate
  only while its work runs. Rows of `RecyclingRowPanel` report
  `IsInView`; a row's decoration animates only in view.
- **No `DispatcherTimer` for a repeating tick.** Each tick re-arms an Android
  `Handler` through Java (~30 ms of UI thread per tick, profiled). Use
  `UiTimer` (thread-pool timer that posts the tick). Never a
  `DispatcherPriority.Background` timer: on Android it waits for an idle
  looper, its overdue timer re-posts at once, and the UI thread spins.
- **Few frames for decoration.** A compositor animation runs at the display's
  120 Hz (the queue's four playing bars: ~47% of the render thread). Drive
  decorative motion with `UiTimer` at a low rate and set the compositor visual
  (`ElementComposition.GetElementVisual(...).Scale`), which needs no layout
  (`QueueRowView`: 10 frames a second). Update text and progress at the rate
  they visibly change (`SeekSlider`: once a second).
- **Long lists keep their rows.** Avalonia's `VirtualizingStackPanel` removes
  and re-adds a recycled row and restyles it each time; `ListBox` also clears
  its content and rebuilds the item template. Every list derives from
  `MediaList` (`VirtualListPanel`: controls kept per row kind, one height per
  kind, covers as cells; fast scroll bar (`ShowScrollBar` turns it off),
  letter bubble where letters exist, tap/long press, near-end paging; rows in
  `ListRows.axaml`): `BrowseList` (also Collections), `SearchList`,
  `CoverGrid`, `PlaylistList`. An open playlist's entries use the queue's
  `RecyclingRowPanel` and `RowReorder`. Measured on a phone (4684 rows): a scroll-bar drag
  held 120 fps where `ListBox` dropped to 15 frames a drag. Only the queue keeps
  `RecyclingRowPanel` (rows of one height; give rows what they need from their
  owner once, `QueueRowView`'s constructor, instead of `$parent[...]` bindings).
- **Pictures at the size drawn.** `ArtworkView` asks for the server's
  thumbnail size (`ArtworkCache.SizeFor`) and decodes at device pixels;
  never decode an original for a list row. A list row's picture that changes
  again within 150 ms (scrolling past) loads only once it stays; its
  placeholder and image controls stay and are only shown or hidden.
- **App builder:** `InputStarvationTimeout` is 50 ms (`MainActivity.cs`): with
  Avalonia's 1 s default a fling's glide starved behind rendering and stopped
  for a second (glide steps run at `Input` priority; cause and
  AvaloniaUI/Avalonia#22749 in
  [android-rendering.md](../../mobile-gui/docs/android-rendering.md#measurements)).
  Avalonia 12.1 already leaves `UseRegionDirtyRectClipping`
  off (AvaloniaUI/Avalonia#21538); do not turn it on.

### Measuring

- In the app: Settings → Show performance shows, once a second over every
  page, the whole app's CPU in % of all cores and the UI and render threads
  in % of one core with their core's clock
  (`src/Multiroom.App/PerformanceView.cs`, from `/proc/self/task` and
  `/sys`). A thread's % is time at that clock, not work. For numbers to
  compare between builds, use the tools below.

- CPU cycles per thread (independent of clock speed, which drops between
  sparse frames and makes "% of a core" misleading):
  `simpleperf stat --app audio.galdrun.controller -e cpu-cycles --per-thread --duration 5`
  (needs the `profileable` manifest entry below). Runs vary by tens of percent
  as threads move between big and little cores: compare repeated runs.
- CPU time per thread: read `/proc/<pid>/task/*/stat` (utime+stime) twice, e.g.
  over 5 s; `top -H` output must not be cut with `tail`, or the main thread
  goes missing. Idle with nothing moving should be about 0%.
- Frames: `adb shell dumpsys SurfaceFlinger --latency-clear`, flick with
  `input swipe`, then `dumpsys SurfaceFlinger --latency '<BLAST layer>'`;
  gaps above 8 ms (120 Hz) are dropped frames.
- Managed profile: build with `-p:AndroidEnableProfiler=true`, set
  `debug.mono.profile` to `127.0.0.1:9000,nosuspend,connect`, run
  `dotnet-dsrouter android` and `dotnet-trace collect -p <dsrouter pid>`.
  Clear the property afterwards, or the next start waits for a tracer.
- GPU active time per app, without root: Perfetto with the ftrace event
  `power/gpu_work_period` (config and query in
  [android-rendering.md](../../mobile-gui/docs/android-rendering.md#measurements)).
- Native profile (all threads, waits included): add
  `<profileable android:shell="true" />` to the manifest temporarily and run
  `simpleperf record --app audio.galdrun.controller --call-graph fp --trace-offcpu`.

## Invariants

- A request's work never starts another request through `Execute`/`WriteAsync`:
  they run one at a time (`ShellViewModel._writes`), so the inner one waits
  for the outer forever. Reason: Settings reading the AI's sections that way
  hung the Settings and Providers pages. Pass the request's `api` on instead
  (`ProvidersViewModel.LoadAiAsync(api, ct)`).

- What only waits or reads (a scan, a sign-in's poll) is a read
  (`ShellViewModel.ReadAsync`: no lock, ends when its page is left), never a
  `WriteAsync`. A change runs through `WriteAsync` or `KeepAsync`, which go on
  when the page is left and end with the session. Reason: a Wi-Fi scan held
  play and volume for 30 s, and "Play now" was cut off between replacing the
  queue and playing it.
- A change takes its zone, client and values when it is pressed, not when its
  turn comes. Reason: it went to the zone or client chosen since.

- Only a start, a server picked or a manual address opens Home. The same
  server found again after the connection dropped (`ShellViewModel`
  `ConnectCoreAsync(resume)`) keeps the page shown and what the pages hold,
  and reads the page again. Reason: the phone sleeping must not lose the
  user's place.

- A settings value sends nothing until the server's value has been loaded,
  and a slider gets its range before its value (`StepValue`, `StepSlider`).
  Reason: a slider clamps a value outside its range as soon as it is bound;
  taken as a change, it sent defaults over the server's settings when a page
  was only built.

- No endless animation, repeating timer or polling runs while its control is
  not shown. Reason: on Android every frame and every timer tick costs the UI
  and render threads far more than the work itself (measurements above).
- Every Avalonia package uses `AvaloniaVersion` from `Directory.Build.props`.
  Reason: the partial presentation enabler sets Avalonia internals; after a
  version change, `PartialPresentationTests` and the device log line
  `partial presentation: surface enabled` show whether it still works
  ([procedure](../../mobile-gui/docs/android-rendering.md#updating-avalonia)).
- Every "Play now" (item sheet, Play in room, Browse, collections) goes
  through `src/Multiroom.App/PlayNow.cs`. Reason: the Settings switch
  `PlayNowKeepsQueue` decides whether it replaces the zone's queue or adds after
  the playing track and plays that; separate code paths would disagree.
  "Play in room" ignores the switch and always replaces (stop, new queue, play).
- The queue's Clear and Edit's "Delete (N)" are one
  `POST /api/v1/zones/{zone}/queue/clear` (`keepCurrent`, or `items`), never
  one DELETE per row. The Settings switch `ClearStopsPlaying` decides whether
  Clear removes the playing track too.
