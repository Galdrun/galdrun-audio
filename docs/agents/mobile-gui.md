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
  volume and mute reuse `RoomVolume`. It also holds the Diagnostics text.
- `src/Multiroom.App/ClientDetailView.axaml` and `ClientDetailViewModel.cs`:
  one client's page (page "Client", opened by a tap on a Clients row), as the
  server GUI's room page: a header (rename, volume, rejoin, wake, picture,
  forget) and its sections as rows, each opened as a page of its own
  (`Section`; back closes it first). Settings are sent as they change, one
  `PATCH rooms/{client}` field each; Device reads `rooms/{client}/network`,
  `leds`, `power`, `bluetooth` and `update` when it opens. Sliders and arrow
  fields (buffer in 500 ms steps, max volume, output latency) send a moment
  after the last move (`SendDelay`). The equalizer (`EqualizerViewModel.cs`,
  `EqCurve.cs`) is the web interface's: Basic and Advanced bands, profiles,
  preamp with automatic headroom, the response computed with the core's
  biquads; it sends the whole equalizer. The buttons stay in the web interface.
  Sync & buffer follows the server's `rooms.sync` event and Diagnostics its
  `system.metrics` (CPU, memory, temperature), each once a second and
  dispatched only while a client's page shows; each measure is drawn with
  `Sparkline.cs` over the samples since the page opened. Capabilities shows
  the same features and format grid for every client, marked where it has them.
- Android's volume keys (`MainActivity.DispatchKeyEvent` → `App.VolumeKey` →
  `ShellViewModel.StepZoneVolume`) set the selected zone's volume while the
  app is in front; with no zone the phone sets its own.
- The menu (`ShellViewModel.MenuPages`) lists only Home, Clients, Settings and
  Servers for now; the other pages stay reachable from the header, zone bar
  and Home. The hamburger opens `MainView`'s `MenuRail` (icons from
  `MenuIcons.cs`), open from page to page until the hamburger closes it (back
  only folds its names), and narrows `BodyHost` and
  `ChooserHost` by its width (a margin: a render shift cut the page's right
  side off); the rail's arrow slides the names (`MenuPanel`) out beside it.
  The Servers and manual pages have the plain GALDRUN chrome only before a
  server is connected (`IsSetup`), the usual header and menu after.
  Its lists use a plain `StackPanel`: a virtualizing panel realized while the
  drawer was hidden kept only its first row until scrolled.
- Settings (`SettingsView`/`SettingsViewModel`) and Providers
  (`ProvidersView`/`ProvidersViewModel`) are pages of sections like a
  client's page (`SectionedViewModel.cs`, `SectionOverview`), in the shared
  `SettingsStyles.axaml`; ranges use `StepSlider`/`StepValue` (slider with -
  and +). They read their server routes when opened and send each change on
  its own (sliders a moment after the last move). The client page's
  Network, Bluetooth and the CPU/SSH/DAC/audio profile/active/restart
  settings go through the server's `rooms/{client}/control` relay
  (`ClientDetailViewModel.Firmware.cs`).
- Updates (`UpdatesView`/`UpdatesViewModel`): the server (`GET/POST
  server/update`) and every online client (`GET clients/updates`,
  `POST rooms/{client}/update`) in one list; read when the page opens, and
  every 5 s only while it shows and one is updating. The menu's Updates
  icon carries the count available (`Available`), read quietly on connect
  and when the menu opens (at most once a minute), never on a timer.
- `ShellViewModel.Notify` shows a short note over the page (`NoticeToast`),
  e.g. AI proposals (AutoFill) switched on or off.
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

## Buttons

The app's own button is the **Galdrun button**: class `galdrun` (style in
`src/Multiroom.App/App.axaml`). Flat and square (no corner radius, no
border), background `#2C372F`, text `#CBEC97` SemiBold 16, height 48; no
hover or press change (on touch it would stick); disabled: `#1B2123` with
`#5A6462` text. Use it for a page's actions (Zone Setup's "Update zone", the
Manual page's Connect and Back, the connecting page's Manual); stretch side
by side ones in equal columns. Icon buttons (transport, header, marks) are
transparent with a coloured icon instead.

## Android build and device test

Not built by the scripts. Needs the `android` workload of the SDK in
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
pins a 12.2 nightly and turns it on by reflection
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
  its content and rebuilds the item template. Use `RecyclingRowPanel` for long
  lists of one row height (the queue; Home's "See all" grid, as rows of covers
  whose height it re-measures when the width changes), and give rows what they need from their owner once
  (`QueueRowView`'s constructor) instead of `$parent[...]` bindings.
- **Pictures at the size drawn.** `ArtworkView` asks for the server's
  thumbnail size (`ArtworkCache.SizeFor`) and decodes at device pixels;
  never decode an original for a list row.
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
