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
- [issue] N16 P2: short first track skipped when next needs device reopen (`Zone::advanceTransitions`, `server-core/src/zone/Zone.cpp`)
- [issue] N17 P2: BUFFER_STATUS can restart zone while Stop completes (race with pipeline pass)
- [issue] N18 P2: `targetBufferMs` ≥ ~2480 ms (20 ms packets) accepted by config but zone creation fails (retention 5000 ms)
- [issue] N19 P2: `startDelayMs` 4000 blocks late join (`Zone::joinPosition` vs `StartScheduler::placeOnLine`)
- [issue] N15 still open per report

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
