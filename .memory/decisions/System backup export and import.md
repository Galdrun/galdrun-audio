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
