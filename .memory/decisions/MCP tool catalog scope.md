---
title: MCP tool catalog scope
type: note
permalink: galdrun/decisions/mcp-tool-catalog-scope
tags:
- mcp
- server
---

# MCP tool catalog scope

Catalog: `server/src/Multiroom.Server.Mcp/MultiroomTools.cs`; guard test `server/tests/Multiroom.Server.Tests/ApiTests.Mcp.cs` (`NeverTools` bans tool names containing library, folder, credential, login, key, resampler, device, binding, setting).

- [added] 2026-12-17 (after 0e0037a): update_playlist, move_playlist_entry, create_playlist folder param, clear_queue keepCurrent, forget_book_position (modify), remove_station, delete_equalizer_profile (destructive)
- [added] 2026-12-20 (after a914eab): list_stations (read); set_room_user, wake_room, set_room_standby (control); rename_room, dismiss_proposal, update_station, set_timed_play_enabled (modify). CoreLink now injected into MultiroomTools
- [api] 2026-12-20 REST added alongside: PATCH stations/{id} edits name/streamUrl/homepage/genre/logo/folder (id kept, StationStore.Update); DELETE history/{play} and DELETE history?zone=&user= (user's own only, "*" all; PlayHistoryStore.Clear); POST playlists/{id}/entries/remove {entries?} (null = all); PATCH timed-plays/{id} {enabled}
- [gap] Not in MCP on purpose or still open: playlist/station folder CRUD (name ban "folder"), station import, users create/delete, history delete, bulk playlist entry removal, backup export/import, AI/MCP settings, timed play "start now" (scheduler would stop a run outside a block next tick)
- [rule] Stored things deleted = destructive tier; undoing marks (unlike, remove_favorite, forget_book_position) = modify
