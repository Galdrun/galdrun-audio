---
title: Raumfeld Connector 3
type: note
permalink: galdrun/hardware/raumfeld-connector-3
revision: d47b250
tags:
- hardware
- connector3
- raumfeld
- teufel-streamer
---
# Raumfeld Connector 3 / Teufel Streamer (board `connector3`)

Docs (large, grep headings): `docs/hardware/connector3.md` (top notice first; "Remaining work and retest" table), current state `docs/hardware/connector3-handover-2026-11-05.md`, earlier handovers 10-31/11-03, early diagnostics `docs/hardware/raumfeld/connector3.md`. Board: `hardware/buildroot/board/connector3/` (`ram/`, `persistent/`, `installer/`, `monitor/`, `diagnostic/`, `storage-check/`). Status: persistent NAND image installed on the one test unit; many features qualified, some not.

## Hardware
- [hw] NXP i.MX7D (S810 board), 512 MiB RAM (508 usable), AXP152 PMIC, board revision 0 only qualified; client `linux-armv7`
- [hw] NAND Toshiba TC58NVG2S0H 512 MiB SLC, 4096 page, 256 OOB, 256 KiB EB, BCH8/512 (`fsl,use-minimum-ecc`)
- [hw] MTD: 0 bootloader 8 MiB, 1 env, 2 constants, 3 factory settings 128 MiB, 4 FIT 12 MiB, 5 rootfs 363 MiB (UBI `RootFS` 768 LEBs + `GaldrunSettings` 128 LEBs at `/settings`). Only MTD4/MTD5 written by Galdrun
- [hw] Wi-Fi+BT Marvell 88W8897 PCIe (`mwifiex`, firmware `/lib/firmware/mrvl/pcie8897_uapsta.bin`); BT is H4 UART5 `ttymxc4` 3 Mbit/s RTS/CTS
- [hw] Front-panel MCU on UART3 `/dev/ttymxc2` 115200: buttons (9 touch controls), LEDs, volume/mute, sample-rate setup. Service `board/connector3/ram/mcu-buttons.cpp`, socket `/run/galdrun-connector3-mcu.sock`; console UART `ttymxc0` (COM5 CP210x on host)
- [hw] Audio: ASoC driver `board/connector3/ram/galdrun-connector3-audio.c`; DEV=0 "Analog + Digital" (default) drives SAI1 (RCA) + SAI2 (TOSLINK) from one buffer; since 2026-12-29 also DEV=1 "Analog" and DEV=2 "Digital" (`board/common/galdrun-outputs.h`, shared with Connector 1; compiled, not yet run on a device); `Drift compensator` ±500 ppm; MCU volume affects RCA only
- [hw] CPU 792/996 MHz exposed; image ships `CPU_MHZ=792` (996 kept closed box ~70 °C)

## Boot / install
- [boot] Factory U-Boot verifies signed FIT (`sha256,rsa4096`) with OP-TEE; reads ≤12 MiB of `connect3.img` from USB; bootm ≤8 MiB kernel. Galdrun FIT signed with Teufel's verified-boot key from Teufel's GPL legal-info archive member `uboot-signed-b1065599341` (its certificate verifies the official image; `hardware/buildroot/private/connector3/fit-signing`, private, never committed/bundled). Teufel removed that member 2026-11-23: key no longer publicly fetchable; same tarball also held i.MX HAB SRK/CSF/IMG keys. Unsigned FIT never tried on the device; U-Boot source enables FIT/RSA verification
- [install] Build `scripts/build-client.ps1 -Target connector3` (needs private inputs; not in `all`). USB: copy `connect3.img` to FAT32, hold Reset at power-on; self-installs (no backup), writes `galdrun-install.log`, reboots. Clean install by default (`KEEP_SETTINGS` in `installer/install-usb.sh`)
- [install] Recovery = factory bootloader in MTD0 (never written). Each reinstall creates new SSH host key
- [boot] Boot ~8 s to first light: mostly factory U-Boot FIT read + sig check, ~3 s XZ decompression. User decision: keep XZ (gzip kernel too close to 8 MiB limit)
- [release] Each firmware release needs GPL source bundle published as pre-release `connector3-sources-<hash>` (`scripts/source-bundle-connector3.py`). `release.ps1` publishes the build's tar from `output/connector3-sources/` (named in the release's `licenses/SOURCE.txt`; never regenerated, it holds a working-tree snapshot) and fills `{{C3_SOURCES_TAG}}`; needs a prior `build-client.ps1 -Target connector3`

## Qualified vs open (per remaining-work table, 2026-11-08/16)
- [done] RCA 44.1 kHz audio, MCU rate/volume/mute, standby + deep sleep (Ethernet magic packet + touch wake), Wi-Fi fallback + 10 min WLAN playback, chrony time, client self-update, BT phone receive + headphone room
- [open] TOSLINK listening, 88.2–192 kHz/long/grouped playback, LED brightness `0x22` range (assumed 0–100), AP-loss reconnect, failed-start recovery, phone+headphones together stutter, factory `bt_addr`, AVRCP volume (implemented 2026-12-17 for all Buildroot devices: client + `board/common/patches/bluez5_utils`; tested on C2 only, C3 needs a rebuild + test)
- [power] Measured (confirmed by user 2026-12-08): deep sleep ~1.9 W, standby ~2.7 W, playing ~3.4 W

## Decisions / pitfalls
- [decision] Approved Marvell radio blob `15.87.19.p14` (user, 2026-10-30); upstream generic firmware fails; no OEM runtime files in image (`connector3_content.py` audit)
- [decision] Root read-write since 2026-11-08; read-only root + SSH-driven installs reverted and must not return
- [decision] MCU volume = slider position (0..100 linear-in-dB), not linear gain; samples muted until first SET_VOLUME (MCU boots at 100)
- [decision] Deep-sleep idle timer only with wired wake path (WLAN can't wake; stock never suspends)
- [decision] Bluetooth headphones = second client process (port 4730 localhost, `--board-file {"bluetoothOutput":true}`, raw `type bluealsa` PCM); LEXON headphones need 175 ms output latency
- [pitfall] START_AT takes ~200 ms to reach/schedule -> core `startDelayMs` ≥300; ALSA buffer ~105 ms renders past pause point
- [pitfall] Mainline i.MX7 init clears ENET2 ref-clock direction (needs RMII patch); Wi-Fi PCIe needs CLKO2 32768 Hz sleep clock
- [pitfall] `bluetoothctl` eats stdin (use `</dev/null`), quits in background; `bluetoothd` reads BD address at power-up (extra `hciconfig up/down`); `bluealsa` alias is plug-wrapped
- [pitfall] UART first command may be lost: send `echo UART_ALIVE` first; `iw dev mlan0 disconnect` refused by mwifiex
- [pitfall] No RTC: clock reads 1970 until chrony syncs
- [workflow] Record every build/install (hashes) in the current handover immediately

## Relations
- part_of [[Buildroot Firmware Platform]]
- derived_from [[Raumfeld Connector 2]]
