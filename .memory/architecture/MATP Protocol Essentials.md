---
title: MATP Protocol Essentials
type: note
permalink: galdrun/architecture/matp-protocol-essentials
revision: d47b250
tags:
- protocol
- matp
- sync
---
# MATP Protocol Essentials

Spec: `docs/protocol/MATP-AudioTransferProtocol.md` (~3900 lines; §62 is the concrete wire reference and wins over older prose). Interactive explainer: `docs/protocol/MATP-interactive.html`. Code: `shared/matp/` (single copy), client `client/src/matp/`, core `server-core/src/matp/`, `server-core/src/client/`.

## Connection model
- [wire] Two TCP connections per room: control 4711 (framed messages) and audio 4712 (`STREAM_ATTACH` once, then `AUDIO_PCM` packets). Losing audio socket ≠ losing control session
- [wire] Control framing: `uint32 length, uint16 type, payload`; never assume one recv = one message
- [wire] Handshake: HELLO/HELLO_ACK (version agreed, mismatch ends connection) -> AUDIO_CAPABILITIES/SESSION_CONFIG -> CLOCK_SYNC_REQUEST/REPLY/RESULT (repeated) -> PREPARE_STREAM/STREAM_READY -> AUDIO -> BUFFER_STATUS -> START_AT
- [wire] Protocol version 2 (`kProtocolVersion`); v1 withdrawn. New messages (FLUSH §54, SYSTEM_REPORT §55, AUDIO_DEVICES §56...) kept version 2
- [wire] HELLO/HELLO_ACK carry `features` (§11, since client v0.2.3): `flush`, `discardStream`. Absent = both (clients from before the field), empty array = none, unknown names ignored. Name a new feature there only when a peer that does not know it could not simply ignore it. Code: `PeerFeatures` in `shared/matp/include/matp/Protocol.h`; core seek moves a room without `flush` as a rejoin (`Zone::seek`)
- [rule] Trusted LAN only (§3): no authentication or encryption; `clientId`/`sessionId` are not credentials
- [wire] `s24le` = low three bytes of 32 bits, padding ignored by receivers (ALSA S24_LE). FFmpeg's `s24le` is packed = MATP `s24le3`

## Audio packet header (§14)
- [wire] 72 bytes, big endian: magic 'MATP', protocolVersion, headerSize, sessionId (128 bit), sequenceNumber, timelineStartNs, timelineDurationNs, sampleRate, channels, sampleFormat, outputFrameCount, payloadBytes, flags, headerCrc (over first 68 bytes, 0 = none). Receivers skip unknown header tail via `headerSize`
- [rule] Two axes per packet: timeline span (ns) vs room's frames. Next start = start + duration; NEVER derive timeline from frames/sampleRate
- [rule] All wire positions are timeline ns (`timelineNs`, `applyAtTimelineNs`, `playheadTimelineNs`, ...); only frame counts on wire: `outputFrameCount`, `periodFrames` (STREAM_READY), `deviceFramePosition` (PLAYBACK_REPORT)

## Sync model (§48-49)
- [rule] Sync on zone timeline ns + server/client monotonic clock mapping + actual hardware playback position. Never on packet receive time or frames submitted to ALSA/WASAPI
- [rule] Client measures drift (PLAYBACK_REPORT + CLOCK_SYNC_RESULT); server corrects (resample, or DRIFT_FEEDBACK to HW clock trim); hard resync as last resort
- [rule] Late START_AT (§20, uncommitted at d47b250): client starts at first fillable device frame (+20 ms) at its line position, skips the gap; >2 s late still refused. Server repeats unconfirmed START_AT with same instant
- [rule] Pause reached late: device plays past pause point, reports pause point as playhead, resumes from oldest held audio (≤1 s)

## Message groups (§47)
- [msgs] Transport: PREPARE_STREAM, STREAM_READY, START_AT, PAUSE_AT, STOP_AT, FLUSH, DISCARD_STREAM, TRACK_INFO, TRACK_BOUNDARY
- [msgs] Telemetry: BUFFER_STATUS, PLAYBACK_REPORT, SYSTEM_REPORT, PING/PONG
- [msgs] Room controls: AUDIO_DEVICES/SET_AUDIO_DEVICE/RESCAN_AUDIO, INPUT_CONTROLS/INPUT_ACTION/SET_INPUT_BINDINGS, SET_BUFFER/BUFFER_CONFIG, SET_VOLUME_CONTROL/VOLUME_CONFIG, SET_ROOM_NAME/ROOM_NAME, SET_DRIFT_CORRECTION/DRIFT_FEEDBACK, SET_VOLUME, ERROR

## Core timing defaults (`server-core/include/config/ServerConfig.h`)
- [config] packet 20 ms, targetBuffer 1500 ms, minimumStartBuffer 1000 ms, clientReadyTimeout 5000 ms, startDelay 1000 ms (300..30000), pauseDelay 100 ms, seekFlushLead 100 / seekFillLead 150 ms, driftWindow 20 s, correction limit 100 ppm, convergence 500 ppm, ping 5 s, silence timeout 20 s
- [config] Spec hard-resync thresholds: 30 ms resampled room, 10 ms bitperfect room

## Relations
- part_of [[Communication Protocols]]
- related_to [[Threading and Synchronization]]
- related_to [[Design Decisions and Invariants]]
