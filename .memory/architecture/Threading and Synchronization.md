---
title: Threading and Synchronization
type: note
permalink: galdrun/architecture/threading-and-synchronization
revision: d47b250
tags:
- threading
- sync
- realtime
---
# Threading and Synchronization

## Core (`server-core/`)
- [threads] MATP control, audio attach, .NET control, discovery each have their own listener thread; each zone has pipeline thread(s); each room has an output thread
- [threads] `ControlServer::send` carries room commands through the listener mailbox; session state belongs to that listener. `RoomDirectory` holds copied facts
- [rule] Never join an output/pipeline thread while holding a mutex it may need
- [test] Tests drive `pump()` with `ManualClock` (`tests/ManualClock.h`); do not also run the worker thread
- [rule] Slow readers are evicted + rejoined; never stall another room or grow buffers unbounded
- [sync] Client measures drift; core chooses correction (`ClientClockModel`, `ClientSyncController`, `OutputPlanner`). Actuators: resampling path, or verified client HW clock trim (keeps bit-perfect)
- [sync] Fixed-ratio resampler (`r8brain`) corrects no drift except through client clock trim; one `SharedPlanner` for whole server

## Client (`client/`)
- [threads] Owner/main loop owns config, device cache, session decisions, command handling. MATP `onData()` only buffers; `poll()` processes on owner loop. Clock-sync receive timestamps come from actual socket receive
- [threads] Audio connection thread parses packets = sole ring producer. Full ring backpressures TCP; never discards arbitrary PCM. Only other exit: MATP §62 `DISCARD_STREAM` (via control conn, `AudioStream::discard`, under same lock as pushes)
- [threads] Backend render thread = sole ring consumer. No allocation, I/O, sync logging, or unbounded lock/wait in render callback
- [rule] Reconfigure ring only after producer and consumer are quiesced
- [rule] Shut down `CommandQueue` before joining control listener; preserve stop/recovery ordering in `StreamPlayback`/`PlaybackSupervisor`
- [rule] ARMv6 supported: keep 32-bit atomic/wrap handling of ring indices/render counters
- [axes] `TimelineMap`: zone ns -> stream frames; `TimelineSource`: stream frames -> device frames. Never mix axes or compare frame positions across rooms
- [timing] Starts/pauses/volume scheduled on device frames; underrun silence advances device time, so stale audio must be discarded
- [timing] `TimelineSource` has one end slot; PAUSE_AT/STOP_AT during open FLUSH held and placed by `placeDeferredEnd()`

## .NET server
- [threads] `ZoneSession` serializes operations and core events with its own gate
- [threads] `CoreLink`: model changes in wire order on reader thread; subscribers via separate bounded dispatch queue. Never block the reader. Lost events -> resync; stale event for replaced staging must not advance a queue
- [lifecycle] Hosted services start in `ServerHost` registration order, stop reverse: library migration < providers; media publishing < CoreLink; PlaybackStore restores before CoreLink connects, saves after it stops

## Mobile app
- [threads] No `DispatcherTimer` for repeating ticks on Android; use `UiTimer` (see [[Mobile App]])

## Relations
- part_of [[Project Overview]]
- refines [[Design Decisions and Invariants]]
