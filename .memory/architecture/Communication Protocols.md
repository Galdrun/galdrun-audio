---
title: Communication Protocols
type: note
permalink: galdrun/architecture/communication-protocols
revision: d47b250
tags:
- protocol
- matp
- ports
---
# Communication Protocols

## Default ports (verified: `server-core/include/config/ServerConfig.h`, `shared/matp/include/matp/*Beacon.h`, `server/.../ServerOptions.cs`)
| Initiator -> listener | Transport | Purpose |
|---|---|---|
| .NET -> core 4713 | TCP newline JSON | control/replies/events (NOT MATP) |
| core -> .NET 4714 | HTTP `/media/{handle}` | original media bytes for FFmpeg |
| client -> core 4711 | TCP framed MATP | handshake, scheduling, telemetry, room controls |
| client -> core 4712 | TCP | `STREAM_ATTACH` then binary PCM |
| client -> core 4721 | UDP broadcast | client beacons; same socket answers SNTP |
| core -> .NET 4722 | UDP broadcast | core beacons |
| browser -> .NET 4723 | HTTP | GUI, proxies API |
| API/MCP -> .NET 4725 | HTTP | REST `/api/v1`, SSE events, MCP |
| browser/core -> client 4720 | HTTP / line TCP JSON | device settings/control |
| BT headphone client | 127.0.0.1:4730 | second client process control |

## Observations
- [matp] Spec `docs/protocol/MATP-AudioTransferProtocol.md`; protocol version 2 (`kProtocolVersion`); v1 withdrawn
- [matp] Key sections: 12 negotiation, 14-16 packets/framing, 18-25 buffering/START_AT/telemetry, 33 axes, 37-38 pause/stop, 43-44 reconnect/late join, 54 FLUSH seek, 55 SYSTEM_REPORT, 56-61 room controls, 62 concrete wire reference. Don't infer wire details from older design prose
- [matp] Single copy of message numbers/fields/layout in `shared/matp/`; change there + update protocol doc in same change
- [matp] `PREPARE_STREAM` opens device and reports granted format; only scheduled `START_AT` makes PCM audible
- [control-api] 4713: `{command, params, id}` -> `{ok, command, id, ...}`, events `{event, ...}`. Unknown request fields rejected. `zone.setClients` replaces full membership. Overflow -> `events.lost`, subscriber must re-read `status`. Unauthenticated, loopback default
- [control-api] Change both `server-core/src/control/ControlApi.cpp` and `server/src/Multiroom.Server.Playback/Core/*` (CoreCommands/Replies/Events/Model/Link, DesiredState). .NET `FakeCore` passing ≠ agreement with C++ parser
- [control-api] .NET reads core replies strictly into records/enums (`CoreLink.Json`): an unknown enum value (e.g. new MATP `InputAction`) fails the whole `status` read -> add enum values in both at once
- [relay] `client.control` relays client's own control commands through core allowlist (`ControlApi::clientControl`); REST `POST /api/v1/rooms/{client}/control`
- [updates] Server uploads client updates to client `POST /api/update` on 4720, never via core; clients never touch the Internet
- [network] Core control and .NET listeners default to loopback; API and media tokens are separate settings

## Relations
- part_of [[Project Overview]]
- used_by [[Playback Data Flow]]
- constrained_by [[Critical Implementation Constraints]]
