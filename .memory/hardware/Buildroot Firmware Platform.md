---
title: Buildroot Firmware Platform
type: note
permalink: galdrun/hardware/buildroot-firmware-platform
revision: d47b250
tags:
- hardware
- buildroot
- firmware
---
# Buildroot Firmware Platform (`hardware/buildroot/`)

External Buildroot tree producing client appliance firmware. Boards: [[Raumfeld Connector 2]], [[Raumfeld Connector 3]], [[Raspberry Pi Appliances]] (rpi1/3/4/5). [[ESP32 Client Boards]] are not Buildroot (ESP-IDF). Docs: `hardware/buildroot/README.md`, `docs/hardware/`.

## Observations
- [baseline] Buildroot 2025.02.18 LTS, Linux 6.12.112 LTS, Bootlin ARMv7 hf glibc 2024.05-1 (GCC 13.3); downloads SHA256-checked
- [layout] `configs/raumfeld_<board>_defconfig`, `board/<board>/`, shared `board/common/` (overlay init scripts, network, LEDs, client service, SSH switch, busybox.config, captive portal); `external.mk`
- [build] `scripts/build-client.{ps1,sh} -Target <board>` (Windows runs WSL); firmware-only `hardware\buildroot\Build.ps1 -Boards <b>`; bundles a prebuilt `releases/client/linux-armv*` client
- [uniform] All appliances behave the same: read-write root, client in `/opt/galdrun-client` self-updated from server, self-installing USB image (Raumfeld), LAN-only time, same tools (chrony, `galdrun-restart`, curl, rsync, strace, tcpdump, BusyBox `timeout`/`nc`). No per-device read-only root / SSH-driven install variants
- [time] chrony: LAN sources only (`usr/sbin/galdrun-time-sources` -> router via DHCP/gateway, else core SNTP on UDP 4721). Steps only first 3 updates, slew capped 50 ppm. Why: default slew made CLOCK_MONOTONIC drift look like thousands of ppm -> repeated rejoins
- [security] No root password, no SSH keys shipped; sshd off until enabled from client page (`raumfeld-ssh`, `SshSettings.cpp`); never ship vendor bytes or credentials (Teufel libs contain TIDAL client id)
- [logs] Logs in RAM tmpfs (`/run/log`), nothing logged to flash
- [tests] Host-only: `hardware/buildroot/scripts/test-*.py`, `verify-images.py`; host/QEMU checks never prove physical boot, audio or radio
- [pitfall] Buildroot overrides kernel compression: use `BR2_LINUX_KERNEL_XZ`; set `CONFIG_INITRAMFS_COMPRESSION_*` via `LINUX_KCONFIG_FIXUP_CMDS` (dropped from fragments)
- [pitfall] CRLF from Windows writes breaks device shell scripts (`#!/bin/sh\r` not found): write with `\n`
- [pitfall] `wsl -d Ubuntu -- bash -lc '...'` re-parses `$(...)`/`$var` in WSL; Git Bash needs `MSYS_NO_PATHCONV=1` for `/mnt/c` paths
- [pitfall] BusyBox sed rejects `s/\\/\\\\/g`; use `s/[\]/&&/g`
- [patches] Shared package patches in `board/common/patches/<package>/` apply to C2, Pis and C3 (all `BR2_GLOBAL_PATCH_DIR` list it). Buildroot does not rebuild on a patch-only change: `build.sh` (openssh, bluez5_utils) and `scripts/build-connector3-ram.sh` (bluez5_utils) hash the patches and dirclean
- [patches] `bluez5_utils` (BlueZ 5.79) for AVRCP absolute volume (phone slider = room volume): 0001 = upstream "avrcp: Fix not marking AVRCP_EVENT_VOLUME_CHANGED as supported" (inverted `avrcp_volume_supported` in `target_init`, BlueZ issue #1007); 0002 = own: volume registration before A2DP transport answered with 127 instead of rejected (upstream later fixed as 121e5ca using API 5.79 lacks). Without them Android sets AbsVol false and scales its own audio. Drop both when Buildroot ships a BlueZ with these fixes. Verified on C2 + Motorola edge 60 neo 2026-12-17
- [new-board] Add defconfig + `board/<board>/`, reuse `board/common/`; prove via UART dump -> RAM boot -> check mode -> install. Full guide: [[Porting a new Raumfeld device]]
- [private-inputs] C2 needs none. C3: `scripts/fetch-connector3-inputs.py` (run by build-client.sh) fetches radio blob from official connect3.img, generates builder SSH key, checks FIT key (not fetchable since 2026-11-23)

## Relations
- part_of [[Project Overview]]
- related_to [[Critical Implementation Constraints]]
