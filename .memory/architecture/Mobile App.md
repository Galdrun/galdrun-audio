---
title: Mobile App
type: note
permalink: galdrun/architecture/mobile-app
revision: d47b250
tags:
- mobile-gui
- avalonia
- android
---
# Mobile App (`mobile-gui/`)

Guide: `docs/agents/mobile-gui.md` (design, perf, invariants). Avalonia 12.2 nightly, net10.0, projects `src/Multiroom.App{,.Android,.Api,.Desktop,.iOS}`, tests `tests/Multiroom.App.Tests/`.

## Observations
- [arch] Talks only to server REST API (4725) like any client; no core/MATP access
- [arch] Shell: `MainView.axaml` + `ShellViewModel.cs`; pages toggled by `IsVisible`, never removed. Menu `ShellViewModel.MenuPages`, rail icons `MenuIcons.cs`
- [arch] Sectioned pages (Settings, Providers, client detail) share `SectionedViewModel.cs`, `SettingsStyles.axaml`; changes sent one field at a time, sliders debounced (`SendDelay`)
- [arch] Client settings beyond room fields go through `rooms/{client}/control` relay (`ClientDetailViewModel.Firmware.cs`)
- [arch] Drag reorder shared: `RowReorder.cs`; Browse lazy-loads near list end, fast scroller on `letters` when total > 60
- [perf] Android: no `DispatcherTimer` for repeating ticks (~30 ms UI thread each); use `UiTimer`. Never `DispatcherPriority.Background` timer (UI spin)
- [perf] EGL partial presentation enabled via `src/Multiroom.App.Android/PartialPresentation.cs`; `InputStarvationTimeout` 50 ms in `MainActivity.cs`
- [perf] Measure in Release on device (simpleperf); desktop/headless tests hide costs. Use `RecyclingRowPanel` for long lists
- [net] Stale kept-alive socket: request resent once (`MultiroomClient.SendOnceMoreAsync`); AI commands wait up to 10 min
- [build] After Android build property/manifest changes delete `src/Multiroom.App.Android/obj` and `bin`

- [design] Colours: page `#101315`, text `#EEF1ED`, muted `#9BA6A3`, accent `#CBEC97`, warning `#EBCB8B`, danger `#F4BA9D`, lines `#2E3638`, fields `#1B2123`, selected/buttons `#2C372F`; own button class `galdrun`; popups = dimmed page + `Border.dialog` near top, Cancel/OK equal columns; badges round pills; full rules in guide "Design"
- [design] Sliders move only by knob (seek bars keep tap-to-seek, `SliderTouchTests`); menu swipes skip controls with class `ownswipe`
- [design] Slider knob grabbed across 44 px: thumb thick across the track (`SliderHorizontalThumbHeight`/`SliderVerticalThumbWidth` = 44 in `App.axaml`), 20 px knob drawn centred, negative thumb margin keeps slider size. A margin past the thumb's bounds is never hit (Avalonia hit-tests children only inside parent bounds); thumb-style overrides need the same `:horizontal`/`:vertical` pseudo-class (zone bar seek bar). Volume sliders send while sliding (`LatestValue`), keep that. Zone bar seek bar (`ZoneBar.axaml`, 2026-12-22): touched across 33 px, 19 over the page above; its `Clip` ends it at the play button's top.
- [decision] Own stations (provider `webradio`) are called "My stations" in every UI, MCP and AI text, to tell them apart from TuneIn; ids/code names stay `webradio`. Mobile page `StationsView`/`StationsViewModel` (menu after Playlists): folders, add/import (M3U/PLS paste or file); Playlists and My stations rows (no chevrons, owner's choice 2026-12-21): tap = details page, long press = play sheet (`PlayRow`). `GET stations` (and MCP list_stations) answer streamUrl/logo without login (`StoredStation.WithoutLogin`); unchanged URLs not re-sent so the login stays. Server GUI has the same edit dialog
- [design] Page create actions are top-bar icons (`Button.queueaction` in `MainView.axaml` Grid.Column 2): Playlists/My stations overview (new playlist/station, import, new folder), Timed plays (+ on list, trash with "Sure?" on open one), Assistant (+ new chat), Updates (check). No intro/info texts on list pages (owner 2026-12-21)
- [design] Assistant page = list of server chats (`ai/chats`); tap/+ opens talk (`AssistantViewModel.IsChatOpen`, title in header, Back to list). Long press on chat or timed play row -> shell's delete sheet (`ShellViewModel.ShowDeleteSheet`, `DeleteSheet` in MainView), deletes at once
- [build] Android not built by scripts: `dotnet publish src/Multiroom.App.Android -f net10.0-android -c Release -p:AndroidPackageFormat=apk ...`, then `adb install -r`

## Relations
- part_of [[Project Overview]]
- uses [[Communication Protocols]]
