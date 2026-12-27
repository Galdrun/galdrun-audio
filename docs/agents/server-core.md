# Server-core implementation map

Paths below are relative to `server-core/` unless stated otherwise. Build/test
commands: [development.md](development.md). Client wire behavior:
[MATP](../protocol/MATP-AudioTransferProtocol.md).

## Entry points and ownership

`src/main.cpp` composes the memory budget, decoder/resampler registries,
planner, rooms, zones, listeners and discovery. Its startup/shutdown comments
are authoritative for lifecycle order. Audio listener starts before MATP
control can advertise it. Fatal listener failure ends the process for the
service manager to restart it.

| Area | Files to inspect first |
| --- | --- |
| CLI/config/defaults | `src/app/CommandLine.cpp`, `include/config/ServerConfig.h`, `src/config/ServerConfig.cpp` |
| .NET control commands and status | `include/control/ControlApi.h`, `src/control/ControlApi.cpp` |
| JSON-line transport/events | `include/control/ControlListener.h`, `src/control/ControlListener.cpp` |
| Room desired settings and last reported facts | `include/control/RoomDirectory.h`, `src/control/RoomDirectory.cpp` |
| Client discovery/attach/device control | `src/discovery/DiscoveryListener.cpp`, `DiscoveredClients.cpp`, `ClientControl.cpp` |
| MATP control listener/handshake | `src/matp/ControlServer.cpp`, `src/client/ClientSession.cpp`, `ClientRegistry.cpp` |
| Audio socket attachment and writes | `src/matp/AudioServer.cpp`, `SocketPacketSink.cpp` |
| Zone membership and lifetime | `src/zone/ZoneManager.cpp` |
| Decode pipeline, source transitions, seek/rejoin | `include/zone/Zone.h`, `src/zone/Zone.cpp` |
| Start barrier, common playhead, late join | `include/zone/StartScheduler.h`, `src/zone/StartScheduler.cpp` |
| Immutable PCM blocks, memory budget, reader eviction | `include/audio/BlockPool.h`, `NativePcmStore.h`, implementations in `src/audio/` |
| Source frames <-> timeline | `include/core/Units.h`, `src/timeline/SourceTimeline.cpp` |
| Per-room plan/format and why it was selected | `src/client/OutputPlanner.cpp`, `FormatMatch.cpp`, `include/client/OutputPlan.h` |
| Per-room pacing/conversion/queue | `include/client/ClientOutput.h`, `src/client/ClientOutput.cpp` |
| Frame totals/packet grid and serialization | `src/client/OutputClock.cpp`, `OutputPacketizer.cpp`; wire layout in root `shared/matp/` |
| Device drift/offset versus server time | `src/client/ClientClockModel.cpp`, `ClientSyncController.cpp` |
| PCM conversion/EQ and resamplers | `src/processing/`, `src/resampler/`, `include/resampler/` |
| Decode/media access/URL restrictions | `src/decode/ffmpeg/FfmpegDecoder.cpp`, `src/source/MediaOrigin.cpp`, `src/source/http/HttpMediaSource.cpp` |

```text
staged SourceSegment -> IMediaSource -> IDecoder -> BlockPool -> NativePcmStore
                                                SourceTimeline      |
                                                     one cursor per room
                                                                    |
ClientOutput -> processor -> OutputClock/OutputPacketizer -> bounded queue -> IPacketSink
```

## Invariants that affect changes

- `client.control {client, command, params}` relays one of the client's own
  control commands (its web page's) over its discovered control port and
  returns the client's answer as `answer`. Only the commands in
  `ControlApi::clientControl`'s allowlist pass (settings, scans, restart);
  identity, server pointing, input bindings and the update have their own
  commands. Reason: the app and server reach every client setting without a
  command per setting, while what a client accepts stays its own check.

- `client.forget` removes a room that is away, and since 2026-11-08 also a
  client known only from its beacons (`DiscoveredClients::remove`) while it is
  silent (not present); a present one is refused, it would come straight
  back. A forgotten room's beacon entry goes too, silent or not: a UPnP room's
  client has only just been stopped, and one still there announces itself again. The .NET
  `ZoneKeeper.ForgetAsync` passes ids it has no room for to the core, and
  ServerGui's clients list enables the trash for such silent entries (a
  device reinstalled under a new id).
- The discovery listener (`src/discovery/DiscoveryListener.cpp`, UDP 4721)
  also answers SNTP requests with the host's wall clock: the appliances' time
  fallback when the router serves none. It stays silent while that clock is
  before 2026 (not set), so a device keeps its time instead of going to 1970.

- Decode once per zone; rooms share immutable source-native PCM, with their
  own cursors, formats, processors and sockets. Slow readers are evicted and
  rejoined, never allowed to stall another room or grow buffers without bound.
- Once the zone's decode has ended, `Zone::publishEndLocked` gives the
  scheduler the end of the audio (`StartScheduler::setEnd`); a room holding
  everything up to it starts below `minimumStartBufferNs`, else a final clip
  shorter than the minimum never starts or ends.
- A stop is never scheduled past that end, and the first source after a stop
  starts one packet later on the timeline (`Zone::afterStop_`). A room sent the
  whole of the old audio would otherwise see the new stream continue it, miss
  where it begins, and drop it all as the stream `DISCARD_STREAM` ended.
- A room moved while not playing or paused on the line (play after stop,
  seek, rejoin, hard resync) is sent MATP section 62's `DISCARD_STREAM`
  after the move and before the moved output produces (`Zone::discardBeforeMove`).
  Such a room does not drain: with a full buffer it cannot read on to the
  moved stream's first packet, and its reports about the old stream are
  correctly ignored by the barrier, so without it neither side moves (seen on
  Connector 3, 2026-11-16). Rooms on the line never get it; they keep the
  flush/rejoin handling.
- Decode demand follows the furthest-ahead streaming room plus lookahead.
  Output pacing follows `bufferedDurationNs` plus frames produced since its
  report; wall-clock-paced sending breaks pause/backpressure.
- `TimelineNs`, `SourceFrame`, `OutputFrame` are different axes (`core/Units.h`).
  Preserve absolute-origin/grid arithmetic and defined rounding. Packet frame
  count and timeline duration are independent when correction is active.
- `OutputPlanner.cpp` decides format and correction actuator. Plan again
  against the format the client actually opened. Room incompatibility fails
  that room, not the whole zone. Inspect the implementation when changing the
  policy: older header/design tables omit later EQ/hardware-clock cases.
  A reopened device whose granted format cannot be served is parked and left
  unscheduled (`Zone::onStreamReady`), so the old format is never sent to it.
  It is marked `refusedReopen`: its next servable STREAM_READY moves it while
  the zone plays, and `restartParkedMembers` (play after stop) skips it, as
  its old converter may not match the device.
- Admission (`ControlApi` `onStreamReady` hook) re-reads the room's desired
  zone after `ZoneManager::assign` records it and releases a room that
  `zone.setClients` removed or moved meanwhile: that command only releases
  members already recorded, so one of the two always sees the other.
- One planner (one resampler) serves the whole server, held in a
  `SharedPlanner` (`include/client/OutputPlanner.h`). Zones take one
  snapshot per planning decision. `resampler.configure` persists
  `audio.resampler`, swaps the planner while zones play, and re-negotiates
  every zoned room whose plan changes (`Zone::planOutdated`); untouched
  bitperfect rooms keep playing. A fixed-ratio resampler (`r8brain`) corrects
  no drift except through a client's own clock trim.
- `log.configure` sets the log level for this run only; the configured
  `logLevel` applies until the .NET server sends its saved level on connect.
- `core.restart` (the .NET server update, after it has replaced the files)
  runs the normal shutdown, then `main()` starts the executable resolved at
  startup again: `execv` on Linux (same PID, same arguments, environment
  kept), a new process with the same command line on Windows. Under
  `--service` it answers `unavailable`; `status.server` reports `executable`
  and `restartable` for that decision.
- BitPerfect forbids sample-changing conversion. Verified client clock trim
  can preserve samples while correcting a grouped room; otherwise correction
  uses a resampled path where permitted. EQ runs on the resampled path.
- The zone timeline continues across tracks and membership changes. A format
  boundary is handled per room, with renegotiation only where its device
  needs reopening. Same-format gapless playback must keep flowing.
- Grouping a room (`client.setGrouped true`) replans it on the stream it has
  (`Zone::replanInPlace`). A room left alone gets its solo plan
  (`Zone::replanAlone`): at once while the line is not playing, otherwise at
  its next track boundary, through the same converter switch or device reopen
  as a format change. Status reports the wait as `output.replanPending`;
  `zone.pause`/`zone.stop` apply it.
- Rejoin is one coordinated move of cursor, packet grid, output clock and
  converter followed by scheduling. Keep packet sequence accounting correct
  when dropping queued packets. Losing an audio socket differs from losing
  the MATP control session.
- `FfmpegDecoder` passes over a packet the codec rejects as invalid data
  (up to 16 in a row, never when the source itself failed), as the ffmpeg
  tool does. Many MP3s end in a last frame cut short by padding and an
  ID3v1 tag; failing there marked a fully played track as failed, and a
  queue repeating that one track then had nothing left to play.
- `ClientOutput` paces on BUFFER_STATUS only when the report lies on its
  stream (playhead at or after the last join/move, end not past what was
  sent). A room moved before it was started keeps the old line, and reports
  it full, until the first moved packet arrives; counting that report held
  the first packet back, and the zone hung (prev pressed rapidly).
- `audio.startDelayMs` is 300..30000 and `audio.pauseDelayMs` at most it
  (`ServerConfig.cpp` validate, which `audio.configure` runs too, so the app,
  GUI and file share one check). Reason: a START_AT spends ~200 ms reaching
  and being scheduled on a Connector 3; at 100 ms every start arrived in the
  past, the room refused each repeat and stayed silent while the zone read
  "playing" with health "ok". The client now heals a start that arrives late
  (up to 2 s): `TimelineSource::scheduleStart` starts at the first free device
  frame plus 20 ms, at that frame's position on the zone's line, skipping the
  late part (logged as a warning); it logs the reason for a start it refuses.
- A PAUSE_AT is placed `audio.pauseDelayMs` (default 100) ahead, not the
  start's `startDelayMs`: a pause only has to reach every room, and a room
  it reaches late pauses at its next callback (client `scheduleEnd`) instead
  of refusing it. A device that renders a buffer ahead (Connector 3's ALSA
  buffer is ~105 ms) is always such a room: it plays past the pause point.
  It reports the pause point as its playhead while paused
  (`StreamPlayback::bufferStatus`) and starts the resume from the oldest
  audio it holds, on the line (`StreamPlayback::start`, up to 1 s). Reason:
  reporting its real playhead made the core join it as a latecomer one start
  delay later, skipping that much audio at every resume. Both are live
  `audio.configure` keys.
- `audio.configure` also takes the startup-only keys (`maxSampleRate`,
  `maxChannels`, `packetDurationMs`, `targetBufferMs`, `driftWindowMs`,
  `correctionLimitPpm`, `convergenceLimitPpm`, `audioControl`, `dither`):
  validated and saved, used after `core.restart`. `ControlApi` keeps
  `audio_` (the file) and `started_` (this run); `audio.settings` lists them
  as `restart` and the ones not in use yet as `restartPending`. The memory
  floor is checked against both ceilings. HTTP: `PATCH core/audio`,
  `POST core/restart`.
- `FfmpegDecoder` opens MP4 (and only MP4) with `AVFMT_FLAG_IGNIDX`. Without
  it, FFmpeg's MP4 demuxer reads every `moof` of a seekable fragmented file
  with no `sidx`/`mfra` before returning: for Tidal's FLAC in fragmented MP4
  that was ~3 s of fetching most of the file per open. A seek past the
  fragments read lands on the last known sample and `seekTo` decodes forward
  (exact). Such a file reports no `totalFrames` (its `mdhd` duration is 0 and
  FFmpeg ignores `mehd`). Matroska/AVI/FLV read the flag as "no index at all".
- `FfmpegDecoder` sets `protocol_whitelist` to `none`: all media bytes come
  through the custom AVIO source, and a nested demuxer (concat, playlists)
  inherits the list, so media content cannot open local files or URLs.
- Loudness normalization never touches the core's samples: `source.stage`'s
  optional `gainDb` rides on `SourceSegment` into `TRACK_BOUNDARY`/
  `TRACK_INFO` (`Zone::announceBoundary`, `announceTracksTo`), and each
  client applies it only where its own setting is on (MATP section 59). A
  bitperfect stream stays bitperfect for every room that has it off.

## Thread boundaries and the .NET contract

MATP control, audio attach, .NET control, and discovery have their own listener
threads. Zones have pipeline threads; each room has an output thread.
`ControlServer::send` carries room commands through the listener mailbox;
session state belongs to that listener. `RoomDirectory` holds copied facts.
Never join an output/pipeline thread while holding a mutex it may need.
Tests can drive `pump()` with `ManualClock`; do not also run the worker thread.

Port `4713` is newline-delimited JSON: `{command, params, id}` requests,
`{ok, command, id, ...}` replies, and `{event, ...}` events. Unknown request
fields are rejected. Answers are matched by `id` and can come out of order:
`ControlApi::route` runs `zone.play`, `zone.seek`, `zone.stop`, `zone.delete`
and the calls to a client (`callClient`) in the background, because they wait
on a network. Commands of one zone, and those calls to one client, keep their
order (`ControlListener` lanes); everything else is answered meanwhile. A new
command that can block belongs in `route`, and its handler may only touch
thread-safe classes. A stop cancels its zone's media I/O (`Zone::fetch_`, a
`std::stop_token` down to `HttpMediaSource`): a source cut off that way has
not failed and a staged one stays staged. `zone.setClients` replaces the complete membership.
Subscribers with overflowing event queues receive `events.lost` and must read
`status` again. The control API is unauthenticated and defaults to loopback.
`room.capabilities` follows every `room.connected` (and every re-sent
AUDIO_CAPABILITIES), so a subscriber that synchronised before a room arrived
learns what it can do (e.g. `bluetoothOutput`) without a re-sync.

Discovery's optional `active` flag defaults to true. Disabled clients keep
announcing `active: false`; `discovery.clients` lists them with that flag so a
GUI can switch them on again (`client.control` relays only `getActive` and
`setActive` to them), while internal `clients`/`status` reports their flag so .NET can hide remembered rooms.
`DiscoveryListener` publishes changes through `ControlApi::clientActiveChanged`
as `room.active`; see the shared beacon definition and protocol wire reference.

For contract changes, update the .NET side under
`server/src/Multiroom.Server.Playback/Core/`: `CoreCommands.cs`,
`CoreReplies.cs`, `CoreEvents.cs`, `CoreModel.cs`, `CoreLink.cs`, and
`DesiredState.cs` as applicable. Its `FakeCore` is a test double, so passing
.NET tests alone does not prove agreement with the real C++ parser.

## Tests and build seams

Use `tests/test_control_api.cpp` and `test_control_server.cpp` for the two
control contracts; `test_audio_server.cpp` for attachment;
`test_output_planner.cpp`, `test_processor.cpp`, `test_real_resamplers.cpp` for
audio plans; `test_zone.cpp`, `test_start_scheduler.cpp`, `test_client_sync.cpp`
for timing; `test_matp_roundtrip.cpp` / `test_integration.cpp` for joined paths;
`test_media_fetch.cpp` for HTTP behavior. Helpers include `ManualClock.h`,
`AudioFixtures.*`, `HttpTestServer.*` and `TestSupport.*`.

Source/test lists are explicit in `CMakeLists.txt` and `tests/CMakeLists.txt`.
Presets enable FFmpeg, soxr and r8brain; a bare configure defaults the resamplers
off. `MULTIROOM_WITH_FFMPEG=OFF` is a reduced build that cannot validate actual
decoding/HTTP playback. Keep `shared/` C++17 despite this component's C++23.
