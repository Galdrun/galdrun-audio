---
title: Build and Test
type: note
permalink: galdrun/dev/build-and-test
revision: d47b250
tags:
- build
- test
- dev
---
# Build and Test

Full guide: `docs/agents/development.md`. No npm/package.json for these components.

## Before building (Windows)
`powershell -ExecutionPolicy Bypass -File scripts/stop-local.ps1` — running exe/DLLs are locked; C++ builds also export to `releases/`.

## Commands
| Component | Dir | Commands |
|---|---|---|
| client | `client/` | `cmake --preset windows-x64`; `cmake --build --preset windows-x64`; `ctest --preset windows-x64` (Linux: `linux-x64`) |
| core | `server-core/` | same presets; Linux needs `ffmpeg/dist/linux-x64-shared` |
| server | `server/` | `dotnet build`; `dotnet test`; focused: `dotnet test --project tests/Multiroom.Server.Tests/Multiroom.Server.Tests.csproj --filter-class <Class>` (MTP, not VSTest `--filter`) |
| app | `mobile-gui/` | `dotnet build`; `dotnet test`; Android publish cmd in `docs/agents/mobile-gui.md` |

Release builds (repo root): `scripts\build-{client,server-core,server,mobile-gui}.ps1 -Target windows-x64` (or `.sh <target>`), output `releases/<component>/<target>/`. Local stack: `scripts/start-local.ps1` / `restart-local.ps1` (no build); configs `scripts/.run/config/*.json`; GUI http://127.0.0.1:4723/.

## Observations
- [test] CTest aggregates: `multiroom_tests` (client), `multiroom_server_tests` (core; accepts substring filter, e.g. `server-core/build/windows-x64/tests/Release/multiroom_server_tests.exe output_planner`)
- [test] Core suites: `test_control_api`, `test_control_server`, `test_audio_server`, `test_output_planner`, `test_zone`, `test_start_scheduler`, `test_client_sync`, `test_matp_roundtrip`, `test_integration`, `test_media_fetch`
- [test] Client suites: `test_stream_playback`, `test_matp_session`, `test_matp_audio_stream`, `test_timeline_source`, `test_client_command_handler`, `test_matp_end_to_end`; Linux-only ALSA tests
- [test] .NET: xUnit v3, `FakeCore`, `FakeProvider`, port 0; `Directory.Build.props` warnings-as-errors, nullable, net11.0; SDK pinned in `global.json` (11.0.100-rc.1)
- [build] Bare CMake differs from presets (resamplers off); `-DMULTIROOM_WITH_FFMPEG=OFF` is not playback verification
- [build] `windows-armv8` core: cross-only, no tests, needs MSVC ARM64 tools
- [build] Connector 3 firmware: `scripts/build-client.ps1 -Target connector3`, needs private inputs `hardware/buildroot/private/connector3/`; not in `all`
- [build] Firmware host checks: `hardware/buildroot/scripts/test-*.py`; host checks don't prove physical boot/playback
- [test] `client/tests/*.cjs` browser helpers are manual, may target real devices; don't run blindly
- [testbench] The user's testbench is this PC: start-local.ps1 runs `releases/<component>/windows-x64/*.exe` (server serves `releases/server/windows-x64/gui/`), not `server/src/.../bin`. Edits under `server-gui/www/` or `shared/web/` are NOT live until `scripts/copy-server-gui.ps1` (no restart, then Ctrl+F5). Server/core/client code changes: `stop-local.ps1` → `build-<component>.ps1 -Target windows-x64` → `start-local.ps1`. Always deploy to the testbench after a change; don't stop at editing source.
- [verify] Matrix: MATP change -> client+core suites; control API -> core tests + .NET CoreLinkTests; GUI -> copy-server-gui + browser; docs -> `python scripts/check-agent-docs.py` + `git diff --check`

## Relations
- part_of [[Project Overview]]
- related_to [[Critical Implementation Constraints]]
