---
title: Critical Implementation Constraints
type: note
permalink: galdrun/decisions/critical-implementation-constraints
revision: d47b250
tags:
- constraints
- rules
---
# Critical Implementation Constraints

Source: former root AGENTS.md change rules (at d47b250 kept in untracked `AGENTS_OLD.md`/`SAVED_AGENTS.md`; tracked `AGENTS.md` now only points to this memory project) + `docs/agents/*.md`.

## Observations
- [constraint] Inspect `git status` first; preserve staged/unstaged work. Smallest correct change
- [constraint] MATP numbers/fields/layout only in `shared/matp/`; update `docs/protocol/MATP-AudioTransferProtocol.md` in same change
- [constraint] `shared/` stays C++17 (client is C++17, ARMv6 supported); core is C++23
- [constraint] Core control API change = edit `server-core/src/control/ControlApi.cpp` AND `server/src/Multiroom.Server.Playback/Core/*`; test both sides (`test_control_api.cpp` + `CoreLinkTests`)
- [constraint] New MATP enum values (e.g. `InputAction`) must land in .NET `Core/CoreReplies.cs` with the client, or whole `status` read fails
- [constraint] New common client `.cpp` -> `client/cmake/ClientSources.cmake` (also used by ESP-IDF); shared sources may need ESP-IDF explicit list
- [constraint] Core source/test lists explicit in `server-core/CMakeLists.txt`, `tests/CMakeLists.txt`
- [constraint] New .NET config keys: add to `ServerOptions`, resolve/validate in `ConfigLoader` (unknown keys fail)
- [constraint] Library schema: next numbered `server/src/Multiroom.Server.Library/Migrations/*.sql`
- [constraint] Server GUI text by key: add to both `server-gui/www/app.en.js` and `app.de.js`
- [constraint] After `server-gui/www/` or `shared/web/*` change: `powershell -ExecutionPolicy Bypass -File scripts/copy-server-gui.ps1` then refresh browser (no rebuild)
- [constraint] Client devices never contact the Internet; time from router else core SNTP (UDP 4721)
- [constraint] No per-device "safety" variants on Raumfeld/Pi images (see [[Design Decisions and Invariants]])
- [constraint] Keep secrets out of records' `ToString()`, logs, sample configs
- [constraint] Update matching `docs/agents/*.md` when moving entry points / changing ownership, build, cross-component behavior; `python scripts/check-agent-docs.py` validates paths (CI `.github/workflows/docs.yml`; Stop hook `.claude/hooks/doc-reminder.py`)
- [constraint] Upload scripts (`scripts/upload/*`) touch real devices: not covered by local-process permission
- [constraint] Don't treat old test binaries as verification; rebuild first
- [constraint] Treat `BugFindings*.md`, `TODOS.md` as background; verify against current code

## Relations
- part_of [[Project Overview]]
- related_to [[Build and Test]]
