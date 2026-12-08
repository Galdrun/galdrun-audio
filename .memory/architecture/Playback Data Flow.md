---
title: Playback Data Flow
type: note
permalink: galdrun/architecture/playback-data-flow
revision: d47b250
tags:
- dataflow
- playback
---
# Playback Data Flow

1. REST/MCP/room input -> .NET `QueueEngine`/`ZoneSession` resolve queue entry via `ProviderRegistry`.
2. Provider returns `ResolvedStream` (original media, not PCM). `MediaEndpoint` publishes a handle; `source.stage` sends URL + unique staging `sourceId` to core via `CoreLink`.
3. Core `Zone` fetches (`HttpMediaSource`), decodes (`FfmpegDecoder`) into `NativePcmStore`; `SourceTimeline` maps source frames -> zone ns timeline.
4. Each `ClientOutput` reads with own cursor + plan, converts only as required, packetizes, sends on room's audio socket (4712).
5. Client `AudioStream` fills `AudioRingBuffer`; `StreamPlayback` schedules `TimelineSource` on device frame axis after `START_AT`.
6. Client telemetry (BUFFER_STATUS, PLAYBACK_REPORT, clock sync) feeds core sync; core events (`zone.sourceNeeded`, `sourceStarted`) drive staging and now-playing in .NET.

```
core: SourceSegment -> IMediaSource -> IDecoder -> BlockPool -> NativePcmStore (+SourceTimeline)
      -> per room: ClientOutput -> processor -> OutputClock/OutputPacketizer -> bounded queue -> IPacketSink
client: ServerConnection -> AudioStream -> AudioRingBuffer -> TimelineSource -> AudioEngine -> IAudioBackend
```

## Observations
- [rule] Arrival time never decides audibility; only scheduled START_AT on device frames
- [staging] `ZoneSession` stages one source ahead; `zone.sourceNeeded` continues the loop. `sourceId` = a staging, not a track; reused ids = replay
- [staging] Next at offset 0 of already-staged = `zone.stop` + `zone.play` (no clear/re-resolve; `ZoneSession.StartAtAsync`)
- [demand] Decode demand follows furthest-ahead streaming room + lookahead; pacing follows client `bufferedDurationNs` + frames since report, never wall clock
- [streaming] Tidal/Qobuz resolve through `Providers/Streaming/StreamWindow.cs` (window of pieces, renews signed URLs); new streaming providers must use it
- [loudness] `gainDb = min(0, -18 - LUFS)` staged per source; applied only on clients with `normalization` on; core samples untouched
- [persistence] `<dataDirectory>/playback.json` (queues + desired state, atomic, on change), `playback-positions.json` (place while playing), `library.db` SQLite WAL, `core.json`, `logging.json`

## Relations
- part_of [[Project Overview]]
- uses [[Communication Protocols]]
- governed_by [[Design Decisions and Invariants]]
