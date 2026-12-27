---
title: UPnP rooms
type: note
permalink: galdrun/decisions/upn-p-rooms
tags:
- upnp
- raumfeld
- client
---

# UPnP rooms

Status 2026-12-27: phase 1 (throwaway probe outside the repo) of `TODO_UPNP.md`; no product code. Measured at revision b55abcd on one Raumfeld virtual renderer (Stereo M behind it).

## Observations
- [requirement] Owner: a delay of 6 s is too long; if it cannot be clearly lower, do not implement #latency
- [decision] Planned shape: a UPnP `IAudioBackend` in the existing C++ client, not a separate client; renderer is its own zone, marked not in sync
- [finding] Endless 44.1/16 WAV (Content-Length ~2 GiB) and endless chunked FLAC both play on one connection
- [finding] Delay = audio sent minus the reported position (not measured by ear, whole-second position averaged): about 0.9 s with 0.1 s sent ahead (6 s run), 1.4 s with 0.3 s (60 s run, no stall), 6 s with 2 s ahead (first run, slow start) #latency
- [finding] More data per second does not help: 96/24 about 2 s; 192/24 dropped its connection once
- [finding] Play to PLAYING 1.0-1.4 s, pause 0.5 s, stop 0.3 s; Play after a pause opens a new connection
- [finding] After a 10 s connection cut the device did not reconnect in the 10 s that followed; the client has to start it again
- [gotcha] A Raumfeld virtual renderer starts playing by itself on SetAVTransportURI. Restoring a URI must happen at volume 0, then Stop, then volume #safety
- [finding] One hour at volume 0, 0.3 s ahead, 44.1/16 WAV: one connection, always PLAYING, no jump in the delay; delay grew evenly from 1.5 to 1.9 s, i.e. the speaker runs about 106 ppm slower than the PC (0.38 s/h) #drift
- [implemented] Phase 2, uncommitted on top of b55abcd: `client/src/audio/upnp/` (`UpnpBackend`, `UpnpRenderer`, `ReserveKeeper`), setting `upnpRenderer` in `client.json`; no core, protocol or server change. Details: `docs/agents/client.md`, "UPnP renderer as output"
- [decision] The backend reports its own feeding clock as `Estimated`: a room with `clockQuality` unavailable can never start (`TimelineSource::scheduleStart` refuses)
- [decision] Volume on the samples, the renderer's own volume is never touched: it cannot get louder than the owner set it, but a change is heard only after the delay #safety
- [finding] Whole chain against a fake renderer: Galdrun adds little (pause in the stream after 0.2 s, volume 0.1 s, play 1.5 s, next 1.6 s); the renderer's delay comes on top
- [finding] 2026-12-27, three minutes on the real Raumfeld renderer with a separate core and server: found by UDN, PLAYING 2.7 s after the play request (2.3 s when started again), holds 1.1 s, never left PLAYING through pause, next, seek and volume, 0 underruns, let go after 30 s of silence. Judged by the device's reports, not by ear
- [gotcha] Windows Firewall: the renderer fetches the stream from the client, so the client's exe path needs an inbound rule
- [open] Longer real runs, trimming on a real renderer, other makes; the core still shows such a room as synchronized and `bitPerfect` (phase 3 flag)
- [open] Audible delay, grouped rooms, Galdrun's own buffer on top, IRD30 (owner has not agreed to play on it)

- [setup] 2026-12-27: client with the UPnP backend is in `releases/client/windows-x64` on the local testbench (uncommitted, on b55abcd). Room "Büro (UPnP)" runs from `scripts/.run/config/client-buero-upnp.json`, controlPort 4731; `scripts/start-local.ps1` starts one more client per `config/client-*.json`.

- [implemented] 2026-12-27, phase 3, uncommitted on b55abcd: MATP capability `unsynchronized` (label and grouping warning in both GUIs); speakers added in web and mobile; the server runs one hidden client per speaker (`UpnpRooms.cs`, `docs/agents/server.md`). Supersedes the hand-made `config/client-*.json` start in `scripts/start-local.ps1` (reverted)
- [decision] Owner: Galdrun's own devices offer no UPnP, so nothing is hidden for them; of a Raumfeld system only its rooms are offered
- [finding] Isolated chain with two fake speakers: rooms connected 2.6 s after adding; survives killed client, core restart, server restart; a killed server leaves no client
- [gotcha] Client beacons always go to UDP 4721: a test core on another discoveryPort needs a client built for that port
- [decision] Owner: speakers are found automatically (both Clients pages search while shown); each is still added by hand
- [setup] Installed on the testbench 2026-12-27; "Büro (UPnP)" (client 47d9106e91840386) moved into the server's list with its id and queue
- [gotcha] Windows creates a Block rule for `releases/server/windows-x64/galdrun-client.exe` when its prompt is not allowed; a Block rule beats any Allow rule, so it has to be changed, not supplemented

- [decision] 2026-12-27, mobile Clients page: found UPnP speakers are rows of the same list as every client, differing only in a "UPnP" badge; attaching one adds its room. No volume/mute on that page (user's wish). Web page still has the separate list. (`mobile-gui/src/Multiroom.App/ClientsViewModel.cs`)
- [fix] 2026-12-27: core `client.forget` drops a room's beacon entry even when heard a moment ago; before, a removed UPnP room stayed in `clients/discovered` for good. (`server-core/src/control/ControlApi.cpp`)
- [decision] 2026-12-27: a UPnP room's settings page (mobile and web) offers only volume, max volume, normalization, equalizer, listener and diagnostics. Output device, volume/drift/audio control, buffer, latency, sync, device, network, Bluetooth, updates and capabilities are hidden: they act on the hidden client process on the server, not on the speaker. (`ClientDetailViewModel.IsUpnp`, `roomSettings` in `server-gui/www/app.js`)
