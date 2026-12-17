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
- [gap] Not in MCP on purpose or still open: playlist/station folder CRUD (name ban "folder"), station import/move, users create/delete, room power/standby/wake (device), backup export/import, AI/MCP settings
- [rule] Stored things deleted = destructive tier; undoing marks (unlike, remove_favorite, forget_book_position) = modify
