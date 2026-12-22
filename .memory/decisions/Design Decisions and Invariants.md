---
title: Design Decisions and Invariants
type: note
permalink: galdrun/decisions/design-decisions-and-invariants
revision: d47b250
tags:
- decisions
- invariants
---
# Design Decisions and Invariants

Authoritative lists with full reasoning: "Invariants" sections in `docs/agents/server-core.md`, `client.md`, `server.md`, `mobile-gui.md`. New invariants go there (with reason).

## Audio pipeline
- [decision] Decode once per zone; rooms share immutable source-native PCM with own cursor/format/processor/socket. Why: scale + per-room format freedom
- [decision] Bit-perfect forbids sample-changing conversion; drift fixed by verified client clock trim, else resampled path where permitted; EQ only on resampled path
- [decision] `TimelineNs`, `SourceFrame`, `OutputFrame` are distinct axes (`server-core/include/core/Units.h`); keep absolute-origin/grid arithmetic; packet frame count ≠ timeline duration under correction
- [decision] Zone timeline continues across tracks/membership; format boundary handled per room; same-format gapless must keep flowing
- [decision] Room incompatibility fails that room, not the zone; reopened device with unservable format is parked (`refusedReopen`, `Zone::onStreamReady`)
- [decision] Client device loss (2026-12-22, on `d5d2de1`): recovery rescan (`runtime.recoverAudio`) keeps the selected device's cache entry, manual Rescan drops an absent one, startup scans if the configured device is not cached. Refused PREPARE_STREAM re-reports capabilities at 0/1/2/5/10/30 s (`client/src/matp/Session.cpp`), since the core answers each report with a new prepare. Windows "Automatic" not following the default output: wontfix
- [decision] Loudness normalization never touches core samples; `gainDb` rides `TRACK_BOUNDARY`/`TRACK_INFO`, applied client-side (MATP §59). Attenuation only
- [decision] Client track gain is a second `VolumeControl` (`trackGain_`), never the volume's one-slot mailbox; normalization never changes volume path. Why: Connector 3 MCU level ramps caused full-volume bursts
- [decision] `audio.startDelayMs` 300..30000, `pauseDelayMs` ≤ it (`server-core/src/config/ServerConfig.cpp`). Why: START_AT takes ~200 ms to reach/schedule on Connector 3; 100 ms made every start late
- [decision] Client heals late START_AT (≤2 s): starts at first free device frame +20 ms at matching line position (`TimelineSource::scheduleStart`)
- [decision] Paused device reports pause point as playhead; resume starts from oldest held audio. Why: otherwise rejoin as latecomer skipped audio each resume
- [decision] Moved non-playing room gets MATP §62 `DISCARD_STREAM` before moved output produces (`Zone::discardBeforeMove`). Why: full-buffer room couldn't drain, deadlock (Connector 3, 2026-11-16)
- [decision] `ClientOutput` paces on BUFFER_STATUS only if report lies on its current stream. Why: stale "full" report hung zone on rapid prev
- [decision] `FfmpegDecoder`: skips ≤16 consecutive invalid packets (MP3 padding/ID3v1 tail); MP4 opened with `AVFMT_FLAG_IGNIDX` (fragmented Tidal FLAC took ~3 s/open); `protocol_whitelist=none` (media can't open files/URLs)
- [decision] Final clip shorter than start minimum still starts: `Zone::publishEndLocked` -> `StartScheduler::setEnd`

## Server
- [decision] Strict core-reply parsing; config JSON -> `GALDRUN_` env -> CLI, unknown keys fail
- [decision] Media endpoint: don't restore Kestrel min response-rate timeout (paused core holds response open)
- [decision] DRM streams refused, never decrypted (no Deezer provider)
- [decision] Quick commands (`Web/Api/QuickCommands.cs`) bypass AI (~5 s/round); AI commands not cancelled on caller hangup
- [decision] Wake-on-LAN retried every 5 s for 90 s after a play (`QueueEngine.Wake.cs`); all asleep -> pause zone
- [decision] Bluetooth takeover of a zone's only room pauses the zone; `InputActions` never runs BT room's own inputs (double toggle)
- [decision] Server+core update together from bundle; restart keeps PID on Linux (`execv`) so supervisors keep tracking

## Client / devices
- [decision] Self update on trial (`.update/trial` pending->running); confirms on established session, rolls back after 180 s or crash; one rollback copy -> refuse update while any trial pending
- [decision] All Raumfeld/Buildroot devices: read-write root, client in `/opt/galdrun-client`, same tools. No per-device read-only/SSH-install variants (Connector 3 read-only root reverted 2026-11-08)
- [decision] Connector 3 MCU volume set to slider position (linear-in-dB 0..100), not linear gain; HW path samples muted until first SET_VOLUME on control
- [decision] Connector 3 approved Marvell radio blob `15.87.19.p14` (user decision 2026-10-30); don't research replacements

## Relations
- part_of [[Project Overview]]
- related_to [[Threading and Synchronization]]
- related_to [[Critical Implementation Constraints]]
- [decision] Line follows a lone uncorrected room: Zone::onPlaybackReport calls alignLineToLoneRoom(kFollowLoneRoomNs=20 ms) when !driftCorrected. Why: line bounds the ceiling (line+prebuffer) and store retention, so a lone bitperfect room drifting seconds/day would run dry or be evicted (rejoin), and a joiner (align capped at one prebuffer) found it far off. Corrected rooms keep HardResync. (server-core/src/zone/Zone.cpp, 2026-12-19)