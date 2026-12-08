---
title: Architecture and Components
type: note
permalink: galdrun/architecture/architecture-and-components
revision: d47b250
tags:
- architecture
---
# Architecture and Components

Guide: `docs/agents/overview.md`.

| Folder | Lang | Owns |
|---|---|---|
| `server/` | .NET 11 | Catalog/providers (local, SMB, Tidal, Qobuz, TuneIn, web radio), queues, persistent desired state, users, REST/MCP/AI, updates |
| `server-core/` | C++23 | Decode once per zone, zone media timeline, per-room format/DSP/resample/sync/output |
| `client/` | C++17 | Room identity/settings, device capability probe, PCM buffering/render, HW clock measurement, self update; Windows/Linux/Pi/ESP32/Raumfeld |
| `shared/` | C++17 + web | MATP (`shared/matp/`), discovery beacons, JSON, time, system sampling, branding, shared web theme/i18n |
| `server-gui/www/` | JS | Browser GUI, copied into server release `gui/` |
| `mobile-gui/` | Avalonia | Remote app (desktop/Android/iOS) on REST API |
| `hardware/buildroot/` | Buildroot | Firmware: Connector 2, Connector 3, Pi rpi1/3/4/5 boards |

## Observations
- [concept] Room = client keyed by stable `clientId`; TCP connection / MATP `sessionId` is temporary
- [concept] Zone = one queue in .NET + one shared media timeline in core, separate output stream per room
- [concept] .NET `ZoneKeeper` keeps one zone per room initially, moves memberships, deletes empty zones; core exposes lower-level zone commands
- [ownership] .NET `DesiredState`: memberships, audio control, latency, EQ, room levels, zone mutes. Client config: identity/name, device, buffer, volume control, drift actuator, inputs, HW settings
- [ownership] Zone has no own volume (Raumfeld model): it is the loudest member's; setting shifts all member positions by same dB, unclamped
- [deploy] Minimal setup: server + core on one machine, one client per room; server discovers clients itself
- [versioning] Server and core share version from `shared/branding/server-version.txt` (0.1.0); client version is CMake `project(VERSION)` in `client/CMakeLists.txt`

## Relations
- part_of [[Project Overview]]
- detailed_in [[Entry Points and Key Classes]]
- connects_via [[Communication Protocols]]
