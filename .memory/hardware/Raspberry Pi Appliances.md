---
title: Raspberry Pi Appliances
type: note
permalink: galdrun/hardware/raspberry-pi-appliances
revision: d47b250
tags:
- hardware
- raspberry-pi
- buildroot
---
# Raspberry Pi Appliances (boards `rpi1`, `rpi3`, `rpi4`, `rpi5`)

Doc: `hardware/buildroot/board/rpi/README.md`. Shared files `board/rpi/` (`audio-profiles.json`, `inputs.json`, `server/`), per-family `board/rpi{1,3,4,5}/`. Status: images build + QEMU-validated; physical tests only on Pi 3 B and Pi 1 B+.

## Images
- [image] `rpi1`: ARMv6 hf — Pi 1 A/B/A+/B+, Zero/W/WH. `rpi3`: ARMv7 — Pi 2 B (both SoCs), Pi 3 B/B+/A+, Zero 2 W. `rpi4`/`rpi5`: ARM64 `linux-armv8` client, 4 KiB pages
- [image] RPi Linux 6.12.112 (commit `9cf0f5c0...`); Pi 1–4 bundled boot firmware, Pi 5 boots from EEPROM
- [image] Output `releases/client/raspberrypi/rpi{1,3,4,5}/galdrun-rpi<N>-sdcard.img.gz`; install by writing SD card; settings page `http://<host>:4720/`, hostname `galdrun-rpi<N>-<id>` (see [[Device Naming]])
- [release] GPL/LGPL source bundle `rpi-sources-<hash>` for all Pi client + server images (`source-bundle.py <cache> --tag|--write <tar> rpi`; hash over rpi1/3/4/5 legal-info). `release.ps1` writes each Pi image's `licenses/SOURCE.txt` (`--note rpi`) after the full build, publishes it like connector2-sources, fills `{{RPI_SOURCES_TAG}}`. Server images add no GPL packages (ICU, .NET apps)
- [server] Server images (`scripts/build-server.sh rpi3 rpi4 rpi5`): same system + core + server (4723), 3 GB root, assembled by `hardware/buildroot/scripts/build-server-image.sh`; Pi 3+ only; chrony uses router then public pool, core answers SNTP only once clock past 2026

## Hardware specifics
- [audio] Output never auto-selected; missing output doesn't redirect. HAT catalogue in `audio-profiles.json` (32 profiles: HiFiBerry, IQaudio, JustBoom, Allo, INNO-MAKER as BossDAC...); profile change reboots and invalidates device cache (`S41galdrun-audio-profile`); 26-pin Pi 1 A/B rejected
- [audio] DAC mixer volumes need dB metadata, capped 0 dB; settings stored per ALSA card id
- [gpio] `/dev/galdrun-gpio` resolved from controller label each boot (`S42galdrun-gpio`), never fixed gpiochip number; inputs seeded only when `/etc/galdrun/client.json` absent (`S94galdrun-inputs`); 3.3 V only
- [network] No Ethernet on Pi 3 A+, Zero 2 W, Zero W: setup AP `Galdrun-RPi<N>-<id>` (password `galdrun-setup`) + captive portal; Pi 1 A/A+/Zero need USB adapter
- [zero] Zero family: no analogue out; USB DAC via OTG adapter on "USB" port

## Pitfalls
- [pitfall] Onboard VCHIQ audio didn't coldplug as module -> now built into kernel
- [pitfall] Test Pi 3 reported undervoltage/throttling (`0x50005`): fix power before audio qualification
- [pitfall] ARM32 QEMU validation needs `DOTNET_EnableWriteXorExecute=0` (QEMU 10.2.1 crash); device keeps W^X default
- [pitfall] Don't clone client id or SSH host keys between Pis
- [open] Pi 4/5, Zero 2 W, Pi 2, A/A+, B+/A+ physical boot, Wi-Fi/AP association, HAT audio, 24 h grouped soak untested

## Relations
- part_of [[Buildroot Firmware Platform]]
