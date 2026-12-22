---
title: Known Issues and Technical Debt
type: note
permalink: galdrun/status/known-issues-and-technical-debt
revision: d47b250
tags:
- bugs
- tech-debt
---
# Known Issues and Technical Debt

Findings reports (root): `BugFindingsServerCore.md`, `BugFindingsClient.md`, `BugFindingsServer.md` (empty). Maintained by `bug-analyst` agent. Backlog: `TODOS.md`. Statuses below are as recorded in those reports; verify against current code before acting.

## Core (review 2026-11-26 at `f63d7f9`, reported open)
## Core (review and fix pass 2026-12-22 on `d5d2de1`)
## Core (review and fix passes 2026-12-22)
- [fixed] N15, N17, N18, N20 in `0b8818e`; N21 on top of it, uncommitted at time of writing. No open core finding in `BugFindingsServerCore.md`
- [decision] N16, N19, N22 are wontfix (user, 2026-12-22), like N10; do not report them again
- [architecture] N21: `ControlApi::route` runs zone.play/seek/stop/delete and client calls on background threads, ordered per zone or client (`server-core/src/control/ControlListener.cpp` lanes); answers may come out of order, matched by `id`. A stop cancels media I/O via `Zone::fetch_` (`std::stop_token` into `HttpMediaSource`)
- [constraint] New blocking control commands belong in `ControlApi::route`; background handlers may touch only thread-safe classes
- [constraint] `targetBufferMs` max is (4999 - 2 x packetDurationMs) / 2 (2479 at 20 ms), from the 5 s zone retention; larger saved values are lowered on load because an invalid config stops the core

## Client (review 2026-11-23 at `0e2e7fd`, reported open)
- [issue] CL-20261123-01 P1: pause right after seek cancels FLUSH cut, drops audio conn (`TimelineSource` end slot)
- [issue] CL-20261123-02 P1: failed HW mute + readback leaves music playing
- [issue] CL-20261123-03..06 P2: feedback click bypasses software volume/mute; brief phone sound takes room; BT timeout vs power-on race leaves room silent; BT opens shared output under `exclusive-only`
- [issue] Note: working tree at `d47b250` has uncommitted edits to `TimelineSource`, `StreamPlayback`, `Session.cpp` — some may be fixes in progress

## Debt / unqualified
- [debt] Code identifiers still `Multiroom`; product renamed Galdrun
- [debt] Connector 3: audible MCU volume/mute effect and cold boot/playback partly unqualified on hardware; MCU `0x22` brightness range assumed
- [debt] Some `client/tests/*.cjs` keep pre-rename paths
- [debt] Phone (BT) and card clocks unlocked: 500 ms ring drops/underruns rarely
- [todo] TODOS.md: multi-language, Pi buttons on custom firmware, install/download pages, "harden the core"

## Relations
- part_of [[Project Overview]]
- related_to [[Design Decisions and Invariants]]
