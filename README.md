<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="docs/branding/02_pure_wordmark_dark.svg">
    <img src="docs/branding/01_pure_wordmark.svg" alt="Galdrun" width="480">
  </picture>
</p>

Galdrun is a self-hosted multiroom audio system: a server on your network plays
your music, and your rooms play it in sync.

[Website](https://galdrun.github.io/galdrun-webpage/) · [Download](https://galdrun.github.io/galdrun-webpage/#server) · [Documentation](https://galdrun.github.io/galdrun-webpage/docs/) · [Roadmap](#roadmap) · [Patreon](https://www.patreon.com/Galdrun)

> **Early 0.x version.** Expect rough edges, and back up your config before you update.

## Features

- **Your music in one place**: local folders, SMB shares, Tidal, Qobuz, TuneIn
  and your own radio stations, with one search across all of them.
- **Rooms and zones**: group rooms, with one queue per zone and volume and
  equalizer per room.
- **In sync**, and bit-perfect where the sound card allows.
- **Bluetooth**: play from your phone to a room, or from a room to Bluetooth
  headphones, on [devices that support it](https://galdrun.github.io/galdrun-webpage/#client).
- **UPnP speakers** can be added as rooms, but do not play in sync with other rooms.
- **Control** in the browser, with the [Android app](mobile-gui/README.md) (nearly
  complete, in testing), with an AI assistant (MCP) or through the
  [API](https://galdrun.github.io/galdrun-webpage/docs/#/api/).

## Supported devices

| Device | As server | As room |
|---|---|---|
| Windows PC | yes | [yes](client/README.md) |
| Linux PC | yes (64-bit) | [yes](client/README.md) |
| Raspberry Pi | yes (Pi 3 or newer) | [yes](docs/client/RPI.md) |
| ESP32 audio board | no | [yes](client/esp32/README.md) |
| Raumfeld Connector 1 | no | [yes](releases/client/raumfeld/connector1/README.md) ¹ |
| Teufel Raumfeld Connector 2 | no | [yes](releases/client/raumfeld/connector2/README.md) |
| Raumfeld Connector 3 / Teufel Streamer | no | [yes](releases/client/raumfeld/connector3/README.md) |

¹ The Connector 1 is picky about USB sticks: install it from an old USB 2.0 stick of
at most 4 GB. [What to do if the stick is not accepted](releases/client/raumfeld/connector1/README.md#if-the-stick-does-not-work)

The info button of each device on the [website](https://galdrun.github.io/galdrun-webpage/#client)
shows its DAC, audio formats, Bluetooth support and more.

On the Raumfeld and Teufel devices, Galdrun **replaces** the original software.
Teufel's official reinstallation brings it back.

## Getting started

1. Download the **server bundle** for your system from the
   [website](https://galdrun.github.io/galdrun-webpage/#server), unpack it
   and run `start.cmd` (Windows) or `./start.sh` (Linux). For a Raspberry Pi 3,
   4 or 5 there is also a ready SD card image.
2. Open `http://127.0.0.1:4723/` on that machine. With the SD card image, open
   `http://<device>:4723/` from any device on your network.
3. Install a **client** on the device in each room. The server finds it by
   itself; attach it to the server, give it a name and add it to a zone.

Every download contains a README with the details. All files of every version are on
the [releases page](https://github.com/Galdrun/galdrun-audio/releases).

## Moving from Teufel Raumfeld

The [migration app](migration/README.md) (Windows and Linux) copies your
playlists, favourites and last played music from a Raumfeld system to Galdrun. You
choose what to copy, and Raumfeld itself is only read. Run it, or save your lists to a file with
it, **before** you replace the software on your Raumfeld devices. The
[Raumfeld guide](https://galdrun.github.io/galdrun-webpage/docs/#/migration/raumfeld) covers the whole move step by step.

## Tidal and Qobuz

Both integrations are **unofficial** and can stop working at any time. You need
your own paid subscription and your own API keys, and you use them at your own
risk. Please read the [details](docs/server/StreamingServices.md) first.

Both are off at first. Enter your keys and activate them on the server's own page
for it: `http://<server>:4723/activation.html`, or **Online services > Service
activation** in the web interface.

## Roadmap

The dates are estimates, not promises: plans can move, change or be dropped.

| Planned | Type | Estimated |
|---|---|---|
| Raumfeld Speaker M "by ADAM Audio" | Device | February 2027 |
| Raumfeld One S | Device | March 2027 |
| Teufel One S | Device | March 2027 |
| Amazon Echo Dot (5th generation), experimental ² | Device | May 2027 |
| Galdrun Player, hardware prototype | Galdrun hardware | December 2027 |
| More music services | Music service | no date yet |
| Official integrations with music services | Music service | no date yet |

² We will try it, but it may turn out not to be possible.

## License

Free for any **noncommercial** use under the
[PolyForm Noncommercial License 1.0.0](LICENSE.md); for commercial use, ask the
author. [Third-party components](THIRD_PARTY.md) keep their own licenses, and
the name and logos are covered by [TRADEMARK.md](TRADEMARK.md).

Galdrun is not affiliated with, endorsed by or supported by Lautsprecher Teufel
GmbH, TIDAL, Qobuz or any other company named here. Their names are trademarks of their owners.

For developers: [components and build](docs/BUILDING.md).
