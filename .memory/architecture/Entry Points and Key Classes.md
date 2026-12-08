---
title: Entry Points and Key Classes
type: note
permalink: galdrun/architecture/entry-points-and-key-classes
revision: d47b250
tags:
- architecture
- navigation
---
# Entry Points and Key Classes

Full maps: `docs/agents/{server-core,server,client,mobile-gui}.md`.

## server-core (paths under `server-core/`)
- `src/main.cpp` — composition + startup/shutdown order (authoritative comments)
- `src/control/ControlApi.cpp`, `ControlListener.cpp` — .NET JSON control API on 4713
- `src/control/RoomDirectory.cpp` — room desired settings + last reported facts
- `src/matp/ControlServer.cpp`, `AudioServer.cpp`, `src/client/ClientSession.cpp` — MATP listeners
- `src/zone/ZoneManager.cpp`, `include/zone/Zone.h`/`src/zone/Zone.cpp` — membership, decode pipeline, seek/rejoin
- `src/zone/StartScheduler.cpp` — start barrier, common playhead, late join
- `src/audio/BlockPool`, `NativePcmStore` — immutable PCM blocks, memory budget, reader eviction
- `include/core/Units.h`, `src/timeline/SourceTimeline.cpp` — axes and source<->timeline mapping
- `src/client/OutputPlanner.cpp`, `FormatMatch.cpp`, `include/client/OutputPlan.h` — per-room format/correction plan
- `src/client/ClientOutput.cpp`, `OutputClock.cpp`, `OutputPacketizer.cpp` — per-room pacing/packets
- `src/client/ClientClockModel.cpp`, `ClientSyncController.cpp` — drift/offset
- `src/decode/ffmpeg/FfmpegDecoder.cpp`, `src/source/http/HttpMediaSource.cpp` — decode/media fetch
- `src/discovery/DiscoveryListener.cpp` — UDP 4721 beacons + SNTP

## server (paths under `server/src/`)
- `Multiroom.Server/Program.cs` -> `ServerHost.cs` (explicit DI + hosted-service order), `Configuration/ConfigLoader.cs`
- `Multiroom.Server.Playback/`: `QueueEngine.cs`, `ZoneSession.cs`, `ZoneKeeper.cs`, `House.cs` (shared REST/MCP ops), `PlaybackStore.cs`, `Core/CoreLink.cs` (+`CoreCommands/Replies/Events/Model.cs`), `DesiredState.cs`, `TimedPlays.cs`, `SleepTimers.cs`
- `Multiroom.Server.Providers/`: `ProviderRegistry.cs`, `UnifiedSearch.cs`, `Streaming/StreamWindow.cs`
- `Multiroom.Server.Web/`: `Api/ApiEndpoint.*.cs`, `Media/MediaEndpoint.cs`, `Gui/GuiEndpoint.cs`, `Updates/{Client,Server}Updates.cs`
- `Multiroom.Server.Mcp/MultiroomTools.cs`; `Multiroom.Server.Ai/Agent/MultiroomAgent.cs`
- `Multiroom.Server.Library/`: SQLite, `Migrations/*.sql`, `LibraryIndexer`

## client (paths under `client/`)
- `src/main.cpp` (desktop `main()`, ESP32 `clientMain()`), `esp32/main/app_main.cpp`
- `src/app/SessionHooks.cpp` — MATP state machine -> room/playback behavior
- `src/app/StreamPlayback.cpp` — device prep, audio conn, ring, scheduled transport, reports, recovery, volume
- `src/matp/Session.cpp`, `AudioStream.cpp`, `TimelineMap.cpp`, `ClockModel.cpp`
- `src/audio/TimelineSource.cpp`, `AudioEngine.cpp`, `PlaybackSupervisor.cpp`; backends `windows/WasapiBackend`, `linux/AlsaBackend`, `esp32/I2sBackend`
- `src/app/ClientCommandHandler.cpp`, `src/control/*` — device HTTP/TCP API on 4720
- `src/app/SelfUpdate.cpp` + `release/galdrun-update.{sh,ps1}`; `src/app/BluetoothPlayback.cpp`

## shared
- `shared/matp/include/matp/Protocol.h` (`kProtocolVersion = 2`), `ClientBeacon.h`, `CoreBeacon.h`

## Relations
- part_of [[Project Overview]]
- implements [[Architecture and Components]]
