---
title: Listeners and Users
type: note
permalink: galdrun/architecture/listeners-and-users
revision: d47b250
tags:
- server
- users
- listeners
---
# Listeners and Users

End-user doc: `docs/server/Listeners.md`. Code: `server/src/Multiroom.Server.Library/UserStore.cs`, `server/src/Multiroom.Server.Playback/ZoneUsers.cs` (kept in `playback.json`).

## Observations
- [concept] Listener = household member name only (1–40 chars, case-insensitive unique), no login. Built-in shared listener = household (default)
- [concept] Per listener: likes, favourites, history, AI proposals, audiobook positions
- [rule] Listener belongs to a room. Zone listener derived: one room -> its listener; all rooms same -> that; mixed -> household. Rooms keep their own setting across grouping
- [rule] Zone listener drives: play history, book resume (fallback household position), AutoFill seed likes, AI chat attribution
- [api] `PATCH /api/v1/rooms/{client} {"user": "Anna"}` (`""` = household); events `room.userChanged`, `zone.userChanged`; reads `?user=<name>` (+household), `user=*` all, `&only=true` own only (likes, favorites, history, books/positions)
- [api] `DELETE /api/v1/users/{name}?data=household|delete` (default household); proposals always deleted
- [migration] Zone-level `PATCH zones/{zone} {"user"}` removed; old `playback.json` zone listeners converted to rooms on first start

## Relations
- part_of [[Architecture and Components]]
