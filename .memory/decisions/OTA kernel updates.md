---
title: OTA kernel updates
type: decision
permalink: galdrun/decisions/ota-kernel-updates
tags:
- buildroot
- kernel
- updates
---

# OTA kernel updates (Buildroot appliances)

Implemented 2026-12-18 (uncommitted at time of writing, base 0535d02). Docs: `hardware/buildroot/README.md` "OTA kernel updates".

## Observations
- [decision] Kernel updates go server -> client (`POST /api/kernel-update`, `updateKernel`) -> `handOver("kernel")` exec()s `/usr/sbin/galdrun-kernel-update install`; same channel/UI as client updates (server `ClientUpdates.UpdateKernelAsync`, `POST /api/v1/rooms/{client}/kernel-update`, server-gui room "Kernel" field, mobile-gui `<room> kernel` row)
- [decision] Version = `<linux>.<revision>` from `uname -r` `<linux>-galdrun<rev>`; revision in `hardware/buildroot/kernel-revision`, set via `external.mk` LOCALVERSION fixup (C3: `build-connector3-persistent.sh`). Bump for every kernel change at same Linux version
- [decision] Bundle `galdrun-kernel-v<ver>-<board>.tar.gz` (`scripts/kernel-bundle.py`), published via `releases/kernel/` (build-client.sh export_kernel; local package.py copies)
- [decision] C2/C3: single slot written in place (C2 mtd6+mtd7, C3 MTD4 FIT), no boot fallback, recovery = USB installer. C3 MTD4 made writable in persistent DT (user decision 2026-12-18); needs one USB install
- [decision] Pi: `os_prefix` slots a/ b/ on FAT (`overlays/README` per slot), `tryboot.txt` + flag via `/dev/vcio` mailbox (`galdrun-tryboot`), plain `reboot` keeps flag; client confirm on first session commits to config.txt; 600 s unconfirmed -> reboot -> fallback (`S01galdrun-kernel`)
- [decision] C2 kernel switched to XZ (5.17 MB -> 3.62 MB, 57% of 6 MiB); builds fail above 90% of kernel limits (verify-images.py, verify-connector3-persistent.py)
- [pitfall] Pi4/5 bundle ~32 MB (Image 28 MB + xz modules ~19 MB gz): client kernel upload limit 96 MiB; FAT 64 MiB fits legacy root kernel + one slot only, inactive slot deleted before write
- [pitfall] Buildroot `LINUX_KCONFIG_FIXUP_CMDS +=` joins defines with a space: start an appended define with a blank line
- [fix] C3 ram defconfig DTS name had `galdrun-galdrun` (from 21a15b3), so external.mk C3 hooks never matched; surfaced on clean kernel rebuild 2026-12-18
- [build] 2026-12-18 built: C2 bundle 4.2 MB, Pi4 29.2 MB, C3 5.7 MB (FIT only); C3 installer check now protected_mtd [0,1,2,3]
- [hw-test] 2026-12-19 C2: USB base (XZ kernel) ok; OTA 6.12.112.1->.2 via server-gui ok (write+readback 5 s, reboot, S01 commit, modules pruned); wrong-board bundle refused, client back, error shown
- [hw-test] 2026-12-19 C3: USB install ok; OTA wrote signed FIT, but plain `reboot` ignored (C3 PID 1 is a shell) -> device stayed on old kernel until `reboot -f`; then U-Boot verified FIT, 6.12.112-galdrun2 booted, client confirm committed. Fix: updater falls back to `reboot -f` after 10 s (as galdrun-restart). Updater script only changes with a full firmware install, not via OTA
- [hw-test] 2026-12-19 C3 after reinstall with fixed updater: OTA 6.12.112.2->.3 restarted by itself (reboot -f fallback), U-Boot verified FIT, galdrun3 booted, committed. Second USB install restarted by itself at 96 s (UART captured)
- [open] First C3 USB install hung after INSTALL COMPLETE (user power-cycled); not reproduced on the second install; no UART capture of the hang. Suspect: installer DT has no PSCI node (watchdog restart) while persistent restarts via PSCI
- [status] Host tests + C2/C3 hardware OTA; Pi tryboot untested on hardware (`scripts/test-kernel-update.py`, client/server/mobile tests); no hardware qualification yet

## Relations
- part_of [[Buildroot Firmware Platform]]
- related_to [[Raumfeld Connector 3]]
