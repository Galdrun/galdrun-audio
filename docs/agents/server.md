# .NET server implementation map

Paths below are relative to `server/` unless stated otherwise. Under `src/`,
project names start with `Multiroom.Server`; abbreviations such as `Playback/`
below mean `src/Multiroom.Server.Playback/`. Commands: [development.md](development.md).

## Projects and entry points

| Project | Responsibility / first files |
| --- | --- |
| `Multiroom.Server` | Composition root: `Program.cs` -> `ServerHost.cs`; `Configuration/ConfigLoader.cs`, `ServerOptions.cs`; logging and service lifecycle |
| `Multiroom.Server.Abstractions` | Shared contracts: `Result.cs`, `Queue.cs`, `Providers.cs`, `ResolvedStream.cs`, `MediaPublisher.cs`, `ApiError.cs` |
| `Multiroom.Server.Library` | SQLite/indexer/catalog/stores, SQL migrations, local/SMB folders, playlists, users, likes/history/book positions |
| `Multiroom.Server.Providers` | `ProviderRegistry.cs`, `UnifiedSearch.cs`, `SongResolver.cs`; `Local/`, `WebRadio/`, `TuneIn/`, `Tidal/`, `Qobuz/`, `Streaming/`, `Covers/`, `AddIns/` |
| `Multiroom.Server.Playback` | Queues/zone policy/persistence and the `Core/` TCP client |
| `Multiroom.Server.Web` | Independent `Api/ApiEndpoint`, `Media/MediaEndpoint`, and `Gui/GuiEndpoint` Kestrel listeners |
| `Multiroom.Server.Mcp` | `MultiroomMcpServer.cs`, `MultiroomTools.cs`, caller tiers and client store |
| `Multiroom.Server.Ai` | Provider registry/settings/login, `Agent/MultiroomAgent.cs`, `Suggestions/` |

`ServerHost.CreateBuilder` explicitly registers services and their order.
Hosted services start in registration order and stop in reverse. In particular,
library migration precedes providers; media publishing precedes `CoreLink`;
`PlaybackStore` restores before `CoreLink` connects and saves after it stops;
external endpoints start after their dependencies. Preserve these dependencies.

## Playback and persistence

| Concern | First files in `Playback/` |
| --- | --- |
| Queue API, event subscription, source/item IDs | `QueueEngine.cs` |
| Queue edits, staging, transport, shuffle/repeat, groups/chapters, playhead | `ZoneSession.cs` |
| One zone per room, joining, deleting empty zones | `ZoneKeeper.cs` |
| Actual + desired room/zone views and shared operations for REST/MCP | `House.cs` |
| Core request/reply/event shapes | `Core/CoreCommands.cs`, `CoreReplies.cs`, `CoreEvents.cs` |
| Reconnect, serialization, event routing/resync | `Core/CoreLink.cs` |
| Actual snapshot versus desired settings | `Core/CoreModel.cs`, `DesiredState.cs` |
| Selected core and beacon discovery | `Core/CoreDiscovery.cs` |
| Save/restore queues and desired state | `PlaybackStore.cs`, `PlaybackSettings.cs` |
| Playlist playback, AutoFill, history, book progress, room buttons | `PlaylistPlayer.cs`, `AutoFill.cs`, `PlayHistoryRecorder.cs`, `BookPositions.cs`, `InputActions.cs` |
| Timed plays (weekly playlist start/stop) | `TimedPlays.cs`; store `Library/TimedPlayStore.cs`; REST `Web/Api/ApiEndpoint.TimedPlays.cs`; MCP `*_timed_play(s)` tools |
| Sleep timer (per zone) | `SleepTimers.cs` (state, in memory), fired by `TimedPlays.cs`; REST `zones/{zone}/sleep-timer` in `Web/Api/ApiEndpoint.Zones.cs`; MCP `set_sleep_timer`; fade length is the playback setting `sleepFadeSeconds` |

`TimedPlays` ticks every 5 s on server local time. It starts a stretch of
blocks once, only in the timed play's rooms that play nothing (no
playing/starting zone with a current item, no Bluetooth local source), grouped into one zone, and
stops only a zone it started whose queue still holds an item it queued.
Touching blocks (24:00 / 00:00) are one stretch. Only the zone level is set
(fades ramp it; a level set by someone else ends the ramp), never a room's.
A fade in waits for the queue's `NowPlaying` (the rooms really started: the
transport reads stopped/playing before that); after a fade out the level comes
back 2 s after the stop, since the rooms play out what they hold first.
A zone's sleep timer overrides timed plays: while it runs the zone's rooms
count as busy and a block's end leaves the zone playing; when it is due,
`TimedPlays` fades the zone out over `sleepFadeSeconds` (default 30) and stops
it, ending a run there (its resume place kept). Timers live in memory only (a
restart ends them) and fire on the 5 s tick; `zone.sleepTimerChanged` reports
every change.
Its run and resume place are kept in `timed_play`, so a restart neither starts
the stretch again nor misses its stop; a missed start is made late within the
block. Nothing is decided while no core is connected. Every store write
(edits, run, resume) raises `TimedPlayStore.Changed`, published as the SSE
event `timedPlay.changed`, which the GUI page applies instead of polling.

`ZoneSession` serializes operations and core events with its own gate. It
resolves/publishes/stages one source ahead; `zone.sourceNeeded` continues that
loop. A `sourceId` identifies a staging, not a track; reused IDs are treated as
replays by the core. Audible `sourceStarted` events and playhead state differ
from the source currently being decoded. Groups contain parts; chapters of
one file may share one staged source and use seek for navigation.

A start at what is already staged at offset 0 (a next) is `zone.stop` then
`zone.play` on that staged source, with no clear and no re-resolve
(`ZoneSession.StartAtAsync`): `zone.stop` leaves the core's staged list, and a
streamed track's resolve (provider call plus first and last bytes) costs
seconds. If the core opened it in the lookahead before the stop, the play
finds nothing staged and the start falls back to clear, stage, play.

A room's `localSource` (MATP; `bluetooth` while a phone plays on its device)
is a room fact, not a power state (`actual.localSource`, event
`room.localSource`). When it starts on a playing zone's **only** room,
`QueueEngine` pauses the zone (`ZoneSession.BluetoothAsync`) so the next track
does not fail with no room ready; when it ends, the zone plays on. A caller's
play, pause or stop in between cancels that resume. Zones with other rooms play on.

A room that reports `bluetoothOutput` is the second client on a device whose
buttons the device's own room reports too, bound on that room's page.
`InputActions` never runs the Bluetooth room's own input reports; with its
desired `inputsEnabled` (REST room patch, server-only, default off) it runs
the device room's press for it as well (same `actual.address`), a zone
action only once when both share the zone. Running both clients' reports
made one `togglePause` cancel itself.

When the source that played fails and nothing playable is left (every item
failed, e.g. a repeated single track), `ZoneSession.FailedAsync` stops the zone
and keeps the item current: the core would otherwise wait in `starting` for a
source that never comes, and a play would find the zone already starting.

A queue that played to its end (`ZoneSession.EndedAsync`) is stopped, in the
core too, which would report `playing` for good. Its last item stays current at
its start, so a play repeats it; tracks added then become current instead.
`QueueState.PlayedOut` (not in the API) tells this from a caller's stop: a book
is finished, and a timed play's next run starts from the beginning.

The core sends one Wake-on-LAN packet per `zone.play` to the zone's rooms in
`powerState: "sleep"`. A room still going to sleep at that moment (connected, or
its NIC not yet listening) misses it, so `QueueEngine.RetryWakes`
(`Multiroom.Server.Playback/QueueEngine.Wake.cs`) sends `client.wake` again every
5 s for 90 s after each accepted play, until every member is back or the zone
no longer plays. It is tied to a play, never to state alone, so a room put to
sleep while its zone plays on stays asleep. When that leaves no member awake
(at least one in deep sleep, the rest asleep or gone) outside a play's retry
window, `QueueEngine.HandleAsync` pauses the zone (`ZoneSession.AsleepAsync`):
otherwise it played on unheard, every controller showed Pause, and the next
tap paused instead of waking. A room that only drops off leaves its zone
playing.

`CoreLink` connects to the core's JSON-line API, subscribes, reads status and
reconciles `DesiredState` against `CoreModel`. The core can restart without
knowing any previous desired memberships/settings. Model changes happen in
wire order on the reader; event subscribers run through a separate bounded
dispatch queue. Never block the reader on downstream work. Lost events trigger
resynchronization; a stale event for replaced staging must not advance a queue.

Core replies are read strictly into records and enums (`CoreLink.Json`). A value
the server does not know -- e.g. a new MATP input action in a room's bindings --
fails the whole `status` read, and with it every room's live sync, buffer and
system figures (`SystemMonitor` reports `coreUnavailable`). Add new MATP enum
values (`InputAction` in `Core/CoreReplies.cs`) together with the client.

The core's `clients[].active` (default true for older cores) comes from client
discovery, including disabled clients that have not connected since a restart.
`House` hides inactive rooms and zones containing only inactive rooms, while
retaining their desired settings for reactivation. `GET clients/discovered`
lists inactive clients with `active: false` (the GUIs offer only switching them
on), client updates leave them out; an ordinary disconnected room remains visible.

UPnP rooms (`Playback/Upnp/UpnpRooms.cs`, search in `UpnpSearch.cs`, REST in
`ApiEndpoint.Upnp.cs`): the server runs one hidden `galdrun-client` per added
speaker. The list is `<dataDirectory>/upnp/rooms.json`, each room's client files
in `<dataDirectory>/upnp/<client>/`; neither is in the backup.

- `GET upnp/renderers` searches (about 3 s; one found stays listed 100 s), `GET upnp/rooms` lists,
  `POST upnp/rooms {udn, name}` adds, `DELETE upnp/rooms/{client}` stops the
  client and forgets the room, connected or not.
- The client executable is expected beside the server's; `scripts/build-server.*`
  copy it from `releases/client/<target>`, so build the client first. Without it
  `supported` is false and nothing starts.
- The client is stopped by closing its stdin, restarted after 5 to 60 s when it
  ends by itself, and pointed at the core with `ClientAttach` once per start.
  That needs its beacon: it always goes to UDP 4721, so a core with another
  `network.discoveryPort` never finds these clients.
- Both GUIs search by themselves while their Clients page shows (every 30 s) and list
  what is no room yet; nothing becomes a room unasked.
- A Raumfeld system announces its rooms and the devices in them; only the rooms
  are offered (`UpnpSearch.Choices`).
- Windows Firewall: the speaker fetches from the client, so the copy beside the
  server needs its own inbound rule (Windows asks at the first start).

Keep ownership straight when changing settings:

- `.NET DesiredState`: requested memberships, audio control, latency, EQ, room
  levels and zone mutes. A zone has no volume of its own (Raumfeld's model):
  it is its loudest member's, and setting it moves every member's position by
  the same amount, kept unclamped so the balance survives silence; positions
  are linear in dB, so this is the same dB shift. Effective volume clamps the
  position to 0..1 and applies the maximum level. A room is
  grouped exactly while its zone's wanted list names another room; the core
  decides when a room left alone changes plan (next track while playing).
- Client config: identity/name, device, buffer, Volume Control, drift actuator,
  inputs and hardware settings. Commands go through the core; returned client
  reports update the actual view. Remembered names are not replayed as intent.
- Listeners (`Library/UserStore.cs`): each room has one (`Playback/ZoneUsers.cs`,
  kept in `playback.json`); a zone's is its active rooms' shared listener,
  else the household. Plays, book positions and AutoFill's seed use the
  zone's. End-user behaviour: [docs/server/Listeners.md](../server/Listeners.md).
- `<dataDirectory>/playback.json`: queues/positions and desired state, written
  atomically by `PlaybackStore` on changes only; while a queue plays, only its
  place goes to `playback-positions.json` (matched by generation). SQLite
  `library.db`: library and store data (WAL, `synchronous=NORMAL`, one
  connection kept open by `LibraryIndexer` so closes do not checkpoint);
  `core.json`: selected core; `logging.json`: the one log level set through
  `settings/logging` (`Playback/LogSettings.cs`), applied to the server's
  `ServerLoggerProvider` and sent to the core (`log.configure`) on every
  connect. Inspect each store before changing persistence.

## Media, API and feature changes

- Track insertion through REST or MCP fills missing durations by provider and item ID.
  `Playback/TrackDurationBackfill.cs` applies the same lookup to restored queue items and
  stored playlist entries. Fill only missing values so entry IDs, order and the playhead
  survive the update. A missing duration never prevents playback.
- Providers return `ResolvedStream`, not decoded PCM. `KnownLength` must
  provide independent seekable readers with stable bytes/length per URL;
  `Live` provides nonseekable readers. Keep stream/cache release lifetimes.
- Loudness normalization: the indexer reads ReplayGain/R128 tags into
  `track.loudness_lufs` (`LibraryIndexer.LoudnessOf`), the local provider
  attaches it with `ResolvedStream.WithLoudness`, and `ZoneSession` stages
  `gainDb = min(0, -18 - LUFS)` (`NormalizationGainDb`). Attenuation only:
  clients have no headroom. The per-room on/off is the client's setting,
  `normalization` in `client.setVolumeControl` / room PATCH, off by default.
- On-demand streaming providers (Tidal, Qobuz) resolve through
  `Providers/Streaming/StreamWindow.cs`, one per provider: it holds only a
  window of pieces around each reader (memory or disk, top-level `streaming`
  config), renews expired signed URLs through the provider's manifest
  function, and frees a track on release. New streaming providers must use
  it instead of buffering or caching whole files themselves.
  `Web/Media/MediaHandles.cs` retires handles after the core is done.
- Online service providers take their app credentials from the config file
  (`providers.tidal`, `providers.qobuz`; it wins and is read-only) or through REST
  (`Providers/ProviderCredentials.cs`, kept in `<dataDirectory>/provider-credentials.json`,
  owner-only): `GET providers/setup` names each field and whether it is set, never its
  value; `PUT providers/{id}/setup {"values": {…}}` takes effect at once (a field left out
  stays, an empty one is cleared). The account is linked through REST
  (`Web/Api/ApiEndpoint.Tidal.cs` device code; `ApiEndpoint.Qobuz.cs` Qobuz's own
  sign-in page, as its web player: `POST providers/qobuz/login` starts it, Qobuz
  returns to `GET providers/qobuz/login/callback` (no bearer token; our single-use
  `state` authorises it) with `code_autorisation`, or the app posts the pasted
  address to `providers/qobuz/login/complete`; the code is traded with
  `providers.qobuz.privateKey` via `oauth/callback`, and only Qobuz's user token is
  kept in `<dataDirectory>/qobuz/token.json`). Qobuz no longer accepts email and
  password sign-in.
  Both need activating first (`ProviderRegistration.LinkedBefore`, `Providers/ProviderActivation.cs`, kept in
  `<dataDirectory>/providers.json`): until then `ProviderRegistry` leaves them out of every list and answers
  `unavailable`, login included. `GET providers/activation` lists them, `PUT providers/{id}/activation
  {"active": true}` switches one, event `provider.activationChanged`; the GUI has a page of its own
  for it, without menus, where the credentials are entered too, which win over the config's as a whole (`www/activation.html`, opened by a button in Online
  services, not in the menu); the app only offers what `GET providers` lists. An account linked before activation existed counts as activated.
  Without its credentials (Tidal: client id; Qobuz: app id and secret) a provider cannot be activated. Encrypted (DRM) streams are refused,
  never decrypted: that is why Deezer, whose full streams are all encrypted, has
  no provider.
- `Web/Media/MediaEndpoint.cs` serves `/media/{handle}` on its own listener:
  Range for seekable media, streaming/backpressure for live media. A paused
  core may hold an unread response open; do not restore Kestrel's minimum
  response-rate timeout. Match its token/origin with core `media` config.
- REST routes are in `Web/Api/ApiEndpoint.*.cs`; DTOs/validation in
  `ApiRequests.cs`, `ApiJson.cs`; SSE in `ApiEvents.cs` and `ApiEndpoint.cs`.
  Start with the suffix matching the feature. Add shared house operations
  where REST and MCP need the same behavior.
- `GET /api/v1/artwork/{id}?size=tiny|small|medium|large` answers the picture
  at most 96/192/384/768 px on its longest side
  (`Providers/Covers/ArtworkThumbnails.cs`, SkiaSharp; the only image library,
  with the Linux assets that need no fontconfig). Made on demand, kept in
  memory (32 MB, least recently used out), and forgotten where `ArtworkService`
  raises `Changed`. No size, a picture no larger, or one SkiaSharp cannot
  decode answers the original. Clients ask for the size they draw, so a list
  row never decodes a 1200 px cover.
- The browser source is root `server-gui/www/`. `Multiroom.Server.csproj`
  copies it to output/publish `gui/`. After GUI or shared web asset changes,
  run `powershell -ExecutionPolicy Bypass -File scripts/copy-server-gui.ps1`
  from the repo root to update the existing Windows x64 release (or pass
  `-Target <target>`). Refresh the browser; no rebuild/restart is needed.
  `Web/Gui/GuiEndpoint.cs` serves it and proxies API/device requests. Its own
  text is by key through `tt()`/`data-i18n`, with English in
  `server-gui/www/app.en.js` and German in `app.de.js` (`shared/web/STYLE.md`,
  Languages); add the key to both when adding text. Diagnostics › Clients
  (`#/clientStats`) is a table of every client's live measures; a column is one
  `CLIENT_STATS` entry in `app.js` plus its `clientStats.*` label and hint.
  The page's own settings (Settings › Web interface, `GUI_DEFAULTS`) are kept
  whole by `/gui/settings`; each key is the id of its `select`. `offlineRooms`
  (`yes`, `no`, `greyedOut` by default) means the same as in the app. What the
  zone track's children stand for is `trackZones`, not `S.zones`.
- Provider work starts with `Abstractions/Providers.cs` and the nearest
  existing provider; register in `ServerHost.cs`. Library schema changes add
  the next numbered `Library/Migrations/*.sql`, embedded by the library
  project and applied transactionally by `LibraryDatabase.Migrate()`.
- Agent commands (`POST ai/commands`, `Web/Api/ApiEndpoint.Suggestions.cs`):
  a plain command on a zone outside a conversation (pause, weiter, stop,
  next, lauter, "volume 30", ...: `Web/Api/QuickCommands.cs`) runs at once,
  without the AI, answered in its language. Reason: each model round costs
  about 5 s. Otherwise the agent's instructions get the house as it is
  (`HouseNow`, the instructions' `agent.house`) so it need not call
  `list_zones` first (one round less). Each tool call is announced as
  `ai.commandAction`; a caller's `commandId` is echoed on the command's
  events, so an app can show its own command's steps. A command is not
  cancelled when its caller hangs up (only by the agent's own timeout or
  `POST ai/commands/{commandId}/cancel`, answered `stoppedBy: "cancelled"`):
  cut off, it had read the queue and found songs but added nothing.
- Playing the paused current item by its id resumes it
  (`ZoneSession.PlayAsync`): a book's saved place is used once, so it went
  back there or to its beginning. Played by id while playing, it starts over
  (a tap in the queue).
- Processing tiers: a provider lists the vendor's `service_tier` values
  (`IAiProvider.ServiceTiers`: OpenAI with a key, Groq); the one chosen per
  provider (`ai/settings` `serviceTiers`, empty back to the default) is added
  to every request to it (`AiProviderRegistry.CompleteAsync`) and answered
  in `GET ai/providers` as `serviceTiers`/`serviceTier`.
- Tidal search leaves out artists with no picture, no album cover and no
  popularity (`TidalProvider.HasMusic`): only credited elsewhere, their page
  (top tracks, albums, singles) is empty. It catches about half of them with
  no request more; the rest have a picture or cover, likely for releases not
  available in the account's country.
- AI providers (`Multiroom.Server.Ai`): a key or base URL in the config's
  `ai.providers` wins and is read-only through the API. A local provider (auth
  method `none`, e.g. Ollama) also takes its address from `ai/settings`
  `baseUrls` (`{"ollama": "http://host:11434/v1"}`, empty back to the
  default), read on each call (`AiProviderContext.BaseUrl`); `GET
  ai/providers` answers it as `baseUrl`/`baseUrlFixed`. Reason: an address is
  no secret and the apps must set it without editing the config file.
- A client's own settings that only its web page reached (Wi-Fi and
  addresses, CPU, SSH, DAC, audio profile, Bluetooth headphones, active,
  restart): `POST /api/v1/rooms/{client}/control {command, params}` sends the
  core's `client.control` (`ClientControl` in `CoreCommands.cs`), which relays
  the client's own control command whole; the answer is the client's. The
  core holds the allowlist; the client checks the params.
- Client updates: `Web/Updates/ClientUpdates.cs` behind
  `GET/POST /api/v1/rooms/{client}/update`, and `GET /api/v1/clients/updates`
  for the clients list (each client asked at most every 10 min, sooner when
  its beacon version changes, after 10 s while it updates, is on trial or did not answer; 5 s per client, silent ones left out). The server lists GitHub releases
  (cached 1 h) plus packages dropped into `<dataDirectory>/client-updates/`,
  downloads the asset for the client's `target`, checks GitHub's published
  SHA-256, and uploads it to the client's control port (`POST /api/update`,
  found through the core's `discovery.clients`), never through the core.
  A client whose `getUpdate` names an `image` (ESP32 boards:
  `galdrun-client.bin`, target = board name) gets only that entry of the
  `.zip`, with the entry's own SHA-256. Clients never reach the Internet; client side: [client.md](client.md),
  Self update. An update runs on when its request is aborted (one per client at a time);
  a download deletes the older ones for its target. Version comparison uses the release tag against the client's
  CMake `project(VERSION)`, so bump that for every release. The release list,
  local packages and checked downloads are `Web/Updates/ReleasePackages.cs`,
  shared with the server update. A Buildroot appliance's `getUpdate` also
  names its `kernel`; the view's `kernel` compares it with the newest
  `galdrun-kernel-v<x.y.z.revision>-<board>.tar.gz` (releases or the same
  local folder), and `POST /api/v1/rooms/{client}/kernel-update` uploads that
  bundle to the client's `POST /api/kernel-update`
  (`ClientUpdates.UpdateKernelAsync`); the device writes it and reboots.
  `POST /api/v1/updates/check` (the apps' refresh) drops the cached server, client and kernel release lists so
  the next read asks GitHub again; not within `CheckAgainAfter` (1 min) of the last listing, for GitHub's 60
  unauthenticated requests an hour (`ReleasePackages.CheckAgain`).
- Server updates: `Web/Updates/ServerUpdates.cs` behind
  `GET/POST /api/v1/server/update`. Server and core always update together
  from the release's `galdrun-server-bundle-<tag>-<target>` archive (local
  packages in `<dataDirectory>/server-updates/`). The core must be on this
  machine and report `executable`/`restartable` in `status`. The server
  unpacks the bundle into each folder's `.update/staged`, runs both new
  binaries with `--version`, then renames each package entry over the
  installed one (old entries go to `.update/previous`; a bundle folder with
  `start.*` gets its root files too). Next it sends `core.restart` and stops
  normally; `Program.cs`/`SelfRestart.cs` starts the server again.
  Invariant: the restart keeps the process where its supervisor can find it.
  Linux `execv()`s in place, so systemd, the Pi image's PID files and
  `start.sh` keep the same PID. Windows starts a new process on the same
  console; the bundle's `start.ps1` follows the programs by path. A Windows
  service, a core elsewhere or an unwritable folder reports `supported: false`
  with a reason, while `available` still says that a newer bundle exists.
  Renaming running executables and DLLs is allowed on Windows (verified),
  so no external updater script is needed.
- Backup (`Web/Api/Backups.cs`, `ApiEndpoint.Backup.cs`): `GET backup?parts=`
  answers a zip of the parts picked (`GET backup/parts` lists them): table
  rows as JSON (`server/db/<table>.json`, not `library.db`), data files as
  they are, the core's `audio.settings` and each room's settings. `POST
  backup/inspect` and `backup/import` take it as multipart `file`; import
  replaces each part. Rooms (mapped by `rooms`, backup room -> room) and
  core are sent at once; server parts are staged in `<data>/restore/` and
  written by `Backups.ApplyPending` at the next start, before any store reads
  them (running stores would write their state back), then the server
  restarts as after an update (not as a Windows service: `restart: manual`).
  Library references are translated on import to the target's ids
  (`BackupReferences`, `library.json` in the zip's `server/`): tracks by fingerprint, then
  path; albums, artists and books by name.
  A new store table or data file belongs in `Backups.Definitions`, and in
  `Backups.LibraryParts` if it refers to the library.
- Diagnostics (`Web/Api/DiagnosticsExport.cs`, `ApiEndpoint.Diagnostics.cs`):
  `GET /api/v1/diagnostics` answers a zip for a bug report: the logs of
  `gui.logs` and the server's own (with `.1`), the config, the live server and
  core views, the last API events, and per client its beacon, its answers to
  read-only commands and its log (`GET /api/log` on its control port).
  Invariants: a failing part is a line in `manifest.json`'s `problems`, never
  a failed export; no credential store goes in, config secrets are blanked by
  key name (`ConfigSecretKey`: a new secret key must match it).
- Configuration is JSON -> `GALDRUN_` environment -> CLI. Unknown keys fail;
  add keys to `ServerOptions` and resolve/validate in `ConfigLoader`. Explicit
  `--config` must exist; absent it, loader looks for executable-adjacent
  `appsettings.json`, then defaults. Relative paths resolve against the config.

## Tests

`tests/Multiroom.Server.Tests/` uses xUnit v3. Match the feature name:
`CoreLinkTests`/`CoreDiscoveryTests`, `QueueEngineTests*`, `ApiTests*`,
`MediaEndpointTests`, `ConfigLoaderTests`, `LibraryTests`, provider tests.
Reuse `FakeCore`, `FakeProvider`, temporary directories and port `0`; API tests
compose the real host with these doubles. A control-contract change also needs
the real core's parser/event tests, described in [server-core.md](server-core.md).

SDK comes from `global.json`; target/analyzer policy from `Directory.Build.props`
(.NET 11, nullable, warnings as errors). Keep secrets out of records' generated
`ToString()`, request logs and checked-in sample configs; existing token option
classes and credential stores show the pattern.
