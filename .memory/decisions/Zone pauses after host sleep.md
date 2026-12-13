---
title: Zone pauses after host sleep
type: decision
permalink: galdrun/decisions/zone-pauses-after-host-sleep
tags:
- core
- zone
- power
- windows
---
# Zone pauses after host sleep

Incident 2026-12-13: Windows host (local stack) went to idle standby mid-play on Connector 3; on wake (5 h later) the core played on by itself and raced the queue (QPC counts through sleep -> timeline hours ahead; ~100 bogus history entries).

## Observations
- [decision] Zone pipeline thread (`Zone::run`, `server-core/src/zone/Zone.cpp`) keeps the host awake while transport is Playing (`keepSystemAwake` -> `SetThreadExecutionState`, Windows only)
- [decision] Same loop detects a sleep via `systemSuspendedNs()` (Win: GetTickCount64 - QueryUnbiasedInterruptTime; Linux: CLOCK_BOOTTIME - CLOCK_MONOTONIC), >2 s -> `pausePlayback(beforeNs)` at the pre-sleep instant; .NET follows via `zone.transport`
- [decision] Uses real OS time, not injected IClock, so ManualClock jumps in tests never trigger it
- [code] `server-core/include/util/Power.h`, `src/util/Power.cpp`; test `a_pause_after_a_sleep_lands_where_the_line_stood_before_it`
- [gotcha] Diagnose such cases with Windows System log (Kernel-Power 42/107, Power-Troubleshooter 1) + `/api/v1/history` bursts; server/core logs are WARN-level

## Relations
- relates_to [[Known Issues and Technical Debt]]
