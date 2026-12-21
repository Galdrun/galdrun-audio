---
title: Sleeping rooms restored after core restart
type: decision
permalink: galdrun/decisions/sleeping-rooms-restored-after-core-restart
tags:
- server-core
- server
- deep-sleep
---

# Sleeping rooms restored after core restart

- [problem] After a restart the core had no record of rooms in deep sleep (Connector 2/3), so `zone.play` sent no magic packet; the server's post-play `RetryWakes` only starts after a successful `ZonePlay` -> play failed until the room was up #why
- [decision] New core command `client.asleep {client, wakeOnLan}` (ControlApi::clientAsleep): holds a not-connected room as powerState sleep with that MAC, publishes `room.powerState`; `unavailable` for a connected room #core
- [decision] `DesiredState.Diff` sends `ClientAsleep` (was `ClientWake`) for a room with `DesiredRoom.WakeOnLan` that the core holds neither connected nor asleep -> a server restart no longer wakes every sleeping room #server
- [decision] `DesiredRoom.Mac` = last announced WakeOnLan, kept for good in playback.json (old files: migrated from WakeOnLan on first reconnect). Used by `POST rooms/{client}/wake`, MCP `wake_room` and `QueueEngine.Wake` retries for rooms away for any reason #server
- [limit] Only rooms that once announced `powerState: sleep` (Ethernet WoL) have a MAC; protocol still allows `wakeOnLan` only with sleep #protocol
- [tests] test_control_api `control_api_holds_a_room_asleep_that_the_caller_kept`; CoreLinkTests `A_sleeping_room_is_held_asleep_again_by_a_core_that_restarted_and_its_mac_is_kept`
- [docs] docs/protocol/MATP-AudioTransferProtocol.md power-state paragraph
