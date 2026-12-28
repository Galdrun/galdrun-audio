# Components and build

## Components

| Folder | What it is |
|---|---|
| [`server/`](../server/README.md) | The Galdrun server (.NET): library, sources, zones and queues, web interface, API and MCP. |
| [`server-core/`](../server-core/README.md) | The core (C++): decodes the music and streams it to the rooms on one shared timeline. |
| [`server-gui/`](../server-gui/www) | The server's web interface, packed into every server build. |
| [`client/`](../client/README.md) | The client (C++) that turns a device into a room: Windows, Linux, Raspberry Pi, [ESP32](../client/esp32/README.md). |
| [`hardware/buildroot/`](../hardware/buildroot/README.md) | Firmware that turns a Raumfeld Connector 2 into a Galdrun client. |
| [`mobile-gui/`](../mobile-gui/README.md) | A remote-control app (Avalonia) for desktop, Android and iOS. Early work. |
| [`migration/`](../migration/README.md) | A desktop app that copies playlists and favourites from a Teufel Raumfeld system. |
| [`shared/`](../shared) | Code and web assets shared by the C++ parts: protocol, discovery, JSON, branding. |
| [`docs/`](.) | [MATP](protocol/MATP-AudioTransferProtocol.md), the protocol between core and clients; hardware port notes. |

A minimal setup is the server and the core on one machine, plus one client per
room. The server finds new clients on the network by itself.

## Build

One script per component, run from the repository root. It installs whatever is
missing first (compilers, SDKs, cross toolchains; on Windows inside WSL Ubuntu)
and skips what is already there. Results go to `releases/<component>/<target>/`.

| Component | Linux | Windows |
|---|---|---|
| Server | `scripts/build-server.sh` | `powershell -ExecutionPolicy Bypass -File scripts\build-server.ps1` |
| Core | `scripts/build-server-core.sh` | `powershell -ExecutionPolicy Bypass -File scripts\build-server-core.ps1` |
| Client | `scripts/build-client.sh` | `powershell -ExecutionPolicy Bypass -File scripts\build-client.ps1` |
| App | `scripts/build-mobile-gui.sh` | `powershell -ExecutionPolicy Bypass -File scripts\build-mobile-gui.ps1` |
| Migration app | `dotnet publish` (see its README) | `powershell -ExecutionPolicy Bypass -File scripts\build-migration.ps1` |

Every script takes targets, for example `scripts/build-client.sh connector2` or
`scripts\build-server.ps1 -Target windows-x64`; the component READMEs list them.

**Connector 3 / Teufel Streamer:** its image (`connector3`) is not part of `all`
and cannot be built from this repository alone. The device only starts images
signed with a key that came with Teufel's GPL archive; it is not in this
repository, and Teufel no longer offers it. Without it the build stops
and says what is missing.

[`scripts/upload/`](../scripts/upload) puts a built client onto a Linux device,
an ESP32 or a Connector 2. On Windows, [`scripts/start-local.ps1`](../scripts/start-local.ps1)
starts the built core, server and one client on this PC; `stop-local.ps1` and
`restart-local.ps1` next to it stop or restart them (stop them before a build, which
cannot replace running programs). Their configs and data live in `scripts/.run/`,
which git ignores.
