---
title: Diagnostics export
type: note
permalink: galdrun/decisions/diagnostics-export
tags:
- server
- client
- api
- diagnostics
---

# Diagnostics export

- [api] `GET /api/v1/diagnostics` (server) answers a zip: manifest.json, logs/, config/, server/, core/, clients/<nn>-<id>/ (beacon.json, state.json, client.log) #http
- [api] New client route `GET /api/log` (control port 4720): last 1 MiB of log file + `.1`; 404 without `--log-file`, on ESP32 and on older clients #client
- [decision] Server asks clients directly on their control port (address from `discovery.clients`), as ClientUpdates does, not through the core #clients
- [decision] A failing part is listed in manifest `problems`, the export still succeeds #robustness
- [decision] Never includes credential stores; config secrets blanked by key name (`ConfigSecretKey`), URL logins too; `ai.request` events left out (prompts) #secrets
- [verified] 2026-12-25: tests plus real core/server/client run; base revision badf228, uncommitted #test
- [ui] Both GUIs: button in Settings > Logging & diagnostics, under the log level (owner's choice, 2026-12-25); server-gui `downloadZip` in app.js, mobile `ExportDiagnosticsAsync` + `SaveZipAsync` #gui
- [source] server/src/Multiroom.Server.Web/Api/DiagnosticsExport.cs, ApiEndpoint.Diagnostics.cs; client/src/control/ControlHttp.cpp, client/src/util/Logger.cpp; tests ApiTests.Diagnostics.cs

## Relations
- relates_to [[System backup export and import]]
