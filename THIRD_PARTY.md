# Third-party components

These parts of the repository keep their own licenses; the
[Galdrun license](LICENSE.md) does not cover them.

| Component | Where | License |
|---|---|---|
| [FFmpeg](https://ffmpeg.org/) 9.0.2, prebuilt Windows x64 libraries and headers | [`server-core/third_party/ffmpeg/`](server-core/third_party/ffmpeg/README.md) | LGPL-2.1-or-later ([`LICENSE.txt`](server-core/third_party/ffmpeg/LICENSE.txt)). Built without GPL parts by [`server-core/ffmpeg/`](server-core/ffmpeg/README.md), which rebuilds it from source. |
| [libsoxr](https://sourceforge.net/projects/soxr/) | [`server-core/third_party/soxr/`](server-core/third_party/soxr) | LGPL-2.1-or-later ([`LICENCE`](server-core/third_party/soxr/LICENCE)) |
| [r8brain-free-src](https://github.com/avaneev/r8brain-free-src) | [`server-core/third_party/r8brain/`](server-core/third_party/r8brain) | MIT ([`LICENSE`](server-core/third_party/r8brain/LICENSE)) |
| TI AM335x power-management firmware (`am335x-pm-firmware.elf`) | [`hardware/buildroot/board/connector2/firmware/`](hardware/buildroot/board/connector2/firmware/README.md) | TI Technology and Software Publicly Available License ([`TI-LICENSE.txt`](hardware/buildroot/board/connector2/firmware/TI-LICENSE.txt)) |
| Connector 2 device tree and kernel driver (`am335x-raumfeld-connector2.dts`, `raumfeld-connector2.c`) | [`hardware/buildroot/board/connector2/`](hardware/buildroot/board/connector2) | GPL-2.0-only, as marked in each file |
| Connector 1 device tree and kernel driver (`pxa300-galdrun-connector1.dts`, `galdrun-connector1-audio.c`) | [`hardware/buildroot/board/connector1/`](hardware/buildroot/board/connector1) | GPL-2.0-only, as marked in each file |
| Patches for Linux, OpenSSH and BusyBox configuration | [`hardware/buildroot/board/`](hardware/buildroot/board) | The license of the project they patch (Linux: GPL-2.0-only) |

Downloaded at build time and not stored here: Buildroot, the Linux kernel, the
Bootlin toolchain, ESP-IDF and its components, and the NuGet packages of the .NET
projects. Each comes under its own license. The Connector 1 and 2 USB images contain
no Teufel software; they are built entirely from these sources.
