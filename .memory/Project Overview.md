---
title: Project Overview
type: hub
permalink: galdrun/project-overview
revision: d47b250
tags:
- hub
- onboarding
---
# Project Overview

Galdrun: self-hosted multiroom audio. A .NET server owns music/queues; a C++ core decodes once per zone and streams PCM to C++ clients (rooms) that play in sync, bit-perfect where possible. Code identifiers still say `Multiroom`/`multiroom`; product/executables are Galdrun. Licence: PolyForm Noncommercial. Verified at git `d47b250` (2026-12-08).

Source of truth: code + repo guides `AGENTS.md`, `docs/agents/*.md`. These notes summarize; check source before acting.

## Read next
- [[Architecture and Components]] — folders, ownership, languages
- [[Entry Points and Key Classes]] — where to start per area
- [[Communication Protocols]] — ports, MATP, core JSON control API, REST/MCP
- [[MATP Protocol Essentials]] — handshake, packet header, sync rules, message groups, timing defaults
- [[Listeners and Users]] — household/listener model and its API
- [[Playback Data Flow]] — queue entry -> audible sound
- [[Threading and Synchronization]] — thread ownership per component
- [[Design Decisions and Invariants]] — rules with rationale
- [[Critical Implementation Constraints]] — change rules agents must follow
- [[Build and Test]] — commands, presets, verification matrix
- [[Known Issues and Technical Debt]] — where findings live, open themes
- [[Mobile App]] — Avalonia app specifics and Android perf rules

## Hardware
- [[Buildroot Firmware Platform]] — shared appliance firmware rules and pitfalls
- [[Raumfeld Connector 2]] — AM335x, production firmware, USB installer
- [[Raumfeld Connector 3]] — i.MX7D Teufel Streamer, signed FIT, MCU, qualification state
- [[Raspberry Pi Appliances]] — rpi1/3/4/5 client + server images
- [[ESP32 Client Boards]] — ESP-IDF client (A1S, S3, S31 prototypes)
- [[Device Testbench]] — tested devices/sound cards, measured power, research list

## Observations
- [stack] server .NET 11 (`server/`), core C++23 (`server-core/`), client C++17 (`client/`), shared C++17 (`shared/`), app Avalonia .NET 10 (`mobile-gui/`), firmware Buildroot (`hardware/buildroot/`)
- [workflow] Large docs (`docs/protocol/MATP-AudioTransferProtocol.md` ~3900 lines, `docs/hardware/`) are references: grep the heading, read that section only
- [workflow] Agents may stop local Galdrun processes without asking (`scripts/stop-local.ps1`); not remote devices

## Relations
- documents [[Architecture and Components]]
- documents [[Critical Implementation Constraints]]
