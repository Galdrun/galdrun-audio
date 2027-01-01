Galdrun is a self-hosted multiroom audio system: a server on your network plays your music, and every room of a zone plays it in sync, bit-perfect where the sound card allows.

> **Pre-release.** This is an early 0.x version. Expect rough edges, and back up your config before you update.

## Changes

{{CHANGES}}

## What's in it

- **Music sources:** local folders and SMB shares, Tidal ([unofficial](https://github.com/Galdrun/galdrun-audio/blob/main/docs/server/StreamingServices.md#tidal), bring your own client ID), TuneIn and your own stations (My stations), one search across all of them.
- **Zones and rooms:** one queue per zone, per-room volume and equalizer.
- **In sync:** each room's clock is measured and its drift corrected.
- **Control:** browser UI, REST API, or an AI assistant via MCP.

## Which files do I need?

A minimal setup is **one server + one core** on the same machine, plus **one client per room**. The **server bundle** has both in one archive with a start script: take it unless the core runs on another machine, then take the separate server and core archives.

| You want to run… | On | Download |
|---|---|---|
| **Server + core** (bundle) | Windows x64 / ARM64 | `galdrun-server-bundle-{{TAG}}-windows-x64.zip` / `-windows-armv8.zip` |
| | Linux x64 / ARMv7 / ARMv8 / ARMv9 | `galdrun-server-bundle-{{TAG}}-linux-<arch>.tar.gz` |
| **Server + core** (ready SD card image, [below](#raspberry-pi-images)) | Raspberry Pi 3 B/B+ / Pi 4 / Pi 5 | `galdrun-server-{{TAG}}-rpi3.zip` / `-rpi4.zip` / `-rpi5.zip` |
| **Server** (library, web UI, API) | Windows x64 / ARM64 | `galdrun-server-{{TAG}}-windows-x64.zip` / `-windows-armv8.zip` |
| | Linux x64 / ARMv7 (Pi 3 or newer, 32-bit OS) / ARMv8 (Pi 3/4/5, 64-bit OS) / ARMv9 | `galdrun-server-{{TAG}}-linux-<arch>.tar.gz` |
| **Core** (decoding, streaming) | Windows x64 / ARM64 | `galdrun-server-core-{{TAG}}-windows-x64.zip` / `-windows-armv8.zip` |
| | Linux x64 / ARMv7 / ARMv8 / ARMv9 | `galdrun-server-core-{{TAG}}-linux-<arch>.tar.gz` |
| **Client** (a room) | Windows x64 | `galdrun-client-{{TAG}}-windows-x64.zip` |
| | Linux x86 / x64 / ARMv6 (Pi 1, Zero) / ARMv7 / ARMv8 / ARMv9 | `galdrun-client-{{TAG}}-linux-<arch>.tar.gz` |
| | ESP32 audio boards (ESP32-A1S, ESP32-S3-DevKitC; no Bluetooth) | `galdrun-client-{{TAG}}-esp32-a1s.zip` / `-esp32-s3-devkitc.zip` |
| | ESP32-S31-Function-CoreBoard (plays from phones or to headphones over Bluetooth) | `galdrun-client-{{TAG}}-esp32-s31-coreboard.zip` |
| | Raumfeld Connector 1 | `galdrun-client-{{TAG}}-connector1.zip` |
| | Teufel Raumfeld Connector 2 | `galdrun-client-{{TAG}}-connector2.zip` |
| | Raumfeld Connector 3 / Teufel Streamer | `galdrun-client-{{TAG}}-connector3.zip` |
| | Raspberry Pi (ready SD card image, [below](#raspberry-pi-images)): Pi 1 / Zero / Zero W | `galdrun-client-{{TAG}}-rpi1.zip` |
| | Pi 2 B / Pi 3 B, B+, A+ / Zero 2 W | `galdrun-client-{{TAG}}-rpi3.zip` |
| | Pi 4 B / Pi 5 B | `galdrun-client-{{TAG}}-rpi4.zip` / `-rpi5.zip` |
| **Mobile app** (remote control, nearly complete, in testing) | Android 7.0 or newer | `galdrun-app-v<version>-android.apk` from the newest [app release](https://github.com/Galdrun/galdrun-audio/releases?q=app-v) |
| **Migration app** (copies playlists and favourites from a Teufel Raumfeld system; run it before you replace the software on your Raumfeld devices) | Windows x64 / ARM64 | `galdrun-migration-{{TAG}}-windows-x64.zip` / `-windows-armv8.zip` |
| | Linux x64 / ARMv8 (64-bit desktop) | `galdrun-migration-{{TAG}}-linux-x64.tar.gz` / `-linux-armv8.tar.gz` |

Every archive has a `README.md` that says how to install and start it (Linux: `tar -xzf <file>`). The server builds are self-contained: no .NET install needed. 32-bit x86 Linux gets the client only: .NET has no runtime for it, so there is no server or core for it. The Windows ARM64 core is cross-compiled and not yet tested on an ARM64 device.

### Raumfeld Connector 1

`galdrun-client-{{TAG}}-connector1.zip` contains `connect.img`, which goes on a FAT32 USB stick. Follow the README in the zip. Installing it **replaces** the Raumfeld software; Teufel's official reinstallation brings it back. The image contains no Teufel software. The license texts of everything in the image are in the zip's `licenses/` folder. The source of its GPL and LGPL packages is [`{{C1_SOURCES_TAG}}.tar`](https://github.com/Galdrun/galdrun-audio/releases/download/{{C1_SOURCES_TAG}}/{{C1_SOURCES_TAG}}.tar) (see `licenses/SOURCE.txt`).

### Raumfeld Connector 2

`galdrun-client-{{TAG}}-connector2.zip` contains `connect2.img`, which goes on a FAT32 USB stick. Follow the README in the zip. Installing it **replaces** the Raumfeld software; Teufel's official reinstallation brings it back. The image contains no Teufel software. The license texts of everything in the image are in the zip's `licenses/` folder. The source of its GPL and LGPL packages is [`{{SOURCES_TAG}}.tar`](https://github.com/Galdrun/galdrun-audio/releases/download/{{SOURCES_TAG}}/{{SOURCES_TAG}}.tar) (see `licenses/SOURCE.txt`).

### Raumfeld Connector 3 / Teufel Streamer

`galdrun-client-{{TAG}}-connector3.zip` contains `connect3.img`, which goes on a FAT32 USB stick. Follow the README in the zip: hold Reset while switching it on, and it installs itself and restarts into Galdrun. Installing it **replaces** the Teufel software (a clean install, no settings are kept); Teufel's official reinstallation brings it back. Its analog and optical outputs play together; Bluetooth receive and headphones work. Later client updates come from the Galdrun server, without the stick. The image contains no Teufel software; its license texts are in `licenses/`, and the source of its GPL and LGPL packages is [`{{C3_SOURCES_TAG}}.tar`](https://github.com/Galdrun/galdrun-audio/releases/download/{{C3_SOURCES_TAG}}/{{C3_SOURCES_TAG}}.tar) (see `licenses/SOURCE.txt`).

### Raspberry Pi images

Each `-rpi<N>.zip` contains one `.img.gz` SD card image: write it with Raspberry Pi Imager's **Use custom** option (this erases the card) and follow the README in the zip. The device appears on the network as `galdrun-rpi<N>-<id>` (the server image as `galdrun-server-rpi<N>`); its settings page is at `http://<device>:4720/`, the server image's web UI at `http://<device>:4723/`. Without Ethernet it opens the setup Wi-Fi `Galdrun-RPi<N>-<id>` (server image `Galdrun-Server-RPi<N>-<id>`), password `galdrun-setup`. Bluetooth needs a USB adapter. Later client updates come from the Galdrun server. The license texts of everything in the image are in the zip's `licenses/` folder. The source of its GPL and LGPL packages is [`{{RPI_SOURCES_TAG}}.tar`](https://github.com/Galdrun/galdrun-audio/releases/download/{{RPI_SOURCES_TAG}}/{{RPI_SOURCES_TAG}}.tar) (see `licenses/SOURCE.txt`).

## License

[PolyForm Noncommercial 1.0.0](https://github.com/Galdrun/galdrun-audio/blob/main/LICENSE.md): free for any noncommercial use. Third-party components keep their own licenses (see the [list](https://github.com/Galdrun/galdrun-audio/blob/main/THIRD_PARTY.md)).

Galdrun is not affiliated with Lautsprecher Teufel GmbH or TIDAL.
