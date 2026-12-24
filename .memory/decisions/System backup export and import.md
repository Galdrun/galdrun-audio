---
title: System backup export and import
type: decision
permalink: galdrun/decisions/system-backup-export-and-import
tags:
- server
- backup
- api
- gui
---

- [decision] Backup zip = manifest.json + table rows as JSON (server/db/<table>.json) + data files (server/files/...) + core/audio.json + clients/rooms.json; never library.db (index rebuilt by scan, rows survive schema changes) #format
- [decision] Import replaces each picked part (owner's choice, 2026-12-17); before-import.zip of the replaced server parts kept in <data>/restore/ #import
- [decision] Server parts staged in <data>/restore/, applied by Backups.ApplyPending in ServerHost.CreateBuilder before any store reads; server self-restarts (Windows service: restart manual). Running stores (PlaybackStore) would otherwise write old state back #restart
- [decision] Secrets (Tidal/Qobuz tokens, AI keys, SMB passwords, chatgpt-host) are their own part, unchecked by default in GUI #secrets
- [decision] Rooms part applied live per setting (one refusal does not stop the rest); backup rooms can be mapped to other room ids (owner's choice) #rooms
- [decision] Core memoryLimitMb sent in its own audio.configure (machine-dependent, may be refused) #core
- [api] GET backup/parts, GET backup?parts=a,b, POST backup/inspect and backup/import (multipart file, parts, rooms JSON) #http
- [ui] server-gui: Settings > Backup, export/import dialogs; import lists only parts in the zip #gui
- [ui] mobile-gui: Settings > Backup section (SettingsViewModel.Backup.cs, MultiroomClient.Backup.cs); system file pickers in SettingsView.axaml.cs; backup refusals show server message via ApiException.ServerMessage #mobile
- [fix] Offline target room: client-kept settings skipped, one warning only if something would change (verified on real server 2026-12-17) #rooms
- [source] server/src/Multiroom.Server.Web/Api/Backups.cs, ApiEndpoint.Backup.cs; test ApiTests.Backup.cs; docs/agents/server.md
- [rule] A new store table or data file must be added to Backups.Definitions

- [decision] Parts that refer to library tracks (`Backups.TrackParts`) carry `server/library-tracks.json` (id, path, fingerprint, added); import translates `track:N` in rows, JSON snapshots and playback files to the target library's ids (`BackupTracks`), and reserves ids in `forgotten_track` for files not scanned yet. Ids already in the target never change. Backups without the entry restore as before (2026-12-24) #tracks
- [decision] The same for local `album:N`, `artist:N` and `book:N`, by name. Final names: `BackupReferences`, `server/library.json`, `Backups.LibraryParts` (not BackupTracks / library-tracks.json / TrackParts). A book is translated through all its discs, as its id is the lowest disc album id #tracks
- [decision] Album and artist rows are never deleted (no RemoveOrphans): the catalog shows only those with a visible track, and their ids stay valid when files return #library
