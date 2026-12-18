---
title: New Room Volume
type: decision
permalink: galdrun/decisions/new-room-volume
tags:
- volume
- server
- client
- bluetooth
---

# New Room Volume

- [decision] A room the server has never seen starts at volume 0.5 (slider position, = -30 dB), not 1.0 #volume
- [why] Clients default to gain 1.0; a new Connector on an amp turned up started at full volume
- [server] `DesiredState.NewRoomVolume`; `RememberName` returns true for a room not in `_rooms` and in no zone, and `CoreLink.RememberRooms` then requests a resync so `Diff` sends `client.setVolume` (server/src/Multiroom.Server.Playback/Core)
- [server] Rooms already known (named in playback.json) keep their volume; the `?? 1.0` fallbacks stay because they mirror what an unset client actually plays
- [client] `BluetoothPlayback::localGain_` = gainForPosition(0.5) is the room volume until a SET_VOLUME arrives (`volumeSet`); phone slider moves update it, so BT before any server contact is controllable; Hardware path now sets the control to it (a Disabled-path mute switch is still left alone)
- [tests] CoreLinkTests.A_new_room_starts_at_half_volume_and_a_known_room_keeps_its_own; test_bluetooth_playback half-volume tests
