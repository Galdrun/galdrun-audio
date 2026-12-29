---
title: Raumfeld Connector 2
type: note
permalink: galdrun/hardware/raumfeld-connector-2
revision: d47b250
tags:
- hardware
- connector2
- raumfeld
---
# Raumfeld Connector 2 (board `connector2`)

Docs: `docs/hardware/raumfeld/connector2.md` (boot path, installer, test sequence), `hardware/buildroot/README.md` (features, NAND). Board: `hardware/buildroot/board/connector2/`. Status: production firmware, installed and working.

## Hardware
- [hw] TI AM335x Cortex-A8, capped 720 MHz; 256 MiB DDR2; client build `linux-armv6`
- [hw] NAND Toshiba 256 MiB SLC, 2048 page, 128-byte OOB, 128 KiB EB, BCH8 (GPMC+ELM)
- [hw] Ethernet CPSW + AR8030 (RMII, 100 Mbit); Wi-Fi Marvell SD8787 SDIO (`mwifiex_sdio`)
- [hw] Audio: CS4271 codec (I2C) + AK4104 S/PDIF (SPI) on one McASP0, Si5351A clock; one stereo PCM for analog+S/PDIF (`raumfeld-connector2.c`); 22.05–192 kHz, 16/24-in-32
- [audio] Since 2026-12-29 (uncommitted, not yet run on a device): three PCMs as on Connector 1 and 3, DEV=0 "Analog + Digital" (default), 1 "Analog", 2 "Digital"; all share one McASP, so only one is open at a time
- [hw] TPS65217 PMIC, AT24 EEPROM, LEDs `raumfeld:1/2`, buttons Power/Setup/Reset; UART 3.3 V 115200 (`ttyO0` in U-Boot, `ttyS0` in Linux)
- [features] HW clock trim ALSA `Drift compensator` ±500 ppm (positive slows); CPU 300/600 (default)/720 MHz `performance` (`ondemand` caused underruns); power: playing 2.4 W, standby 2.0 W, deep sleep 0.6 W; Wake-on-LAN over Ethernet

## Boot / install
- [boot] Factory U-Boot 2014.07, legacy uImage, CRC only, no signature. Kernel partition 6 MiB limit
- [boot] MTD: 0–3 SPL copies, 4 U-Boot, 5 env, 6 kernel, 7 DTB cramfs, 8 rootfs UBI (`RootFS` 191 MiB + `Updates` 42 MiB)
- [install] Hold Reset BEFORE power, ~10 s; U-Boot loads first 0x840000 bytes of `connect2.img` (FAT32) -> kernel with built-in initramfs (no initrd) -> `install-usb.sh` preflight, writes mtd6–8, verifies mtd0–5 unchanged, reboots (~50 s)
- [install] Image built by `hardware/buildroot/scripts/build-usb-installer.py`; way back = Teufel's official `connect2.img` via same Reset path

## Pitfalls
- [pitfall] Never touch mtd0–5, never `saveenv` (only volatile `setenv`)
- [pitfall] U-Boot decodes 64-byte OOB and scans bad blocks only in first 4 MiB; Linux's 128-byte OOB is correct; keep ROM-compatible BCH8 layout; never write FF-padded ECC-corrected dumps
- [pitfall] Never write to the USB stick from the device: MUSB/CPPI41 DMA stalls and corrupts FAT (reads ok)
- [pitfall] Factory `fixup_fdt` fails on our DTB (vendor Ethernet path) — harmless; don't run it for RAM boots
- [pitfall] U-Boot passes `console=ttyO0`; kernel uses `CONFIG_CMDLINE` extend with `ttyS0`
- [pitfall] Deep sleep within ~30 s of boot fails (hence 60 s min delay); some analog start/stop clicks remain; HW trim not fully measured
- [noise] Harmless: ti-sysc gfx error -110, mwifiex cmd 0x242, regulatory.db, installer `ubidetach: error 22`
- [rule] Status LEDs: `status-leds.cpp`; SSH update script `scripts/upload/connector2.{ps1,sh}`

## USB Bluetooth (investigated 2026-12-17, not implemented)
## USB Bluetooth (implemented + device-tested 2026-12-17: hot-plug, phone play, pairing, scan, phone volume)
- [bt] Phone volume = room volume both ways (user decision 2026-12-17): `BluealsaReceiver` opens phone PCM `SOFTVOL=off`, watches/sets ctl `bluealsa` "... A2DP Capture Volume" while playing; `BluetoothPlayback::syncPhoneVolume` sends room `SetVolume` input (inputId "bluetooth"), pushes server changes back (2 s echo window)
- [pitfall] BlueZ 5.79 rejects Android's EVENT_VOLUME_CHANGED (inverted `avrcp_volume_supported` in `target_init`, plus volume -1 before A2DP transport) -> Android AbsVol false. Fixed by `board/common/patches/bluez5_utils/0001,0002`; check phone with `adb shell dumpsys bluetooth_manager` (AvrcpVolumeManager AbsVol)
- [bt] Kernel `BT=m`, `BT_HCIBTUSB=m` (+RTL) in `linux.config` (installer fragment disables modules -> unaffected); uImage stays ~5.17 of 6 MiB
- [bt] Packages dbus, bluez5 (+client), bluez-alsa, bluez-tools, `LINUX_FIRMWARE_RTL_87XX_BT` (UB500 = RTL8761BU `2357:0604`)
- [bt] Shared helper `board/connector3/ram/galdrun-bluetooth` with `RADIO=usb` from `/etc/galdrun-bluetooth.conf`; `watch` starts/stops the stack on hci0; `S41galdrun-bluetooth` loads btusb + runs watch; deep sleep stops/starts it
- [bt] State dir chain (helper + `BluetoothSettings.cpp`): /settings -> /etc/galdrun -> /run (C3 unchanged: no /etc/galdrun)
- [bt] Board `"bluetoothUsb": true`: client Bluetooth only while hci0 exists; `getBluetooth` returns `{"adapter":false}` -> page shows plug-in hint
- [bt] `alias` now exits non-zero on failure (client retries; before, the `if` made it always succeed)
- [build] `build.sh` dircleans linux-firmware when `BR2_PACKAGE_LINUX_FIRMWARE*` options change; dbus init script is `S30dbus-daemon`; bluez-alsa daemon is `bluealsa`
- [cpu] Default `CPU_MHZ=600` (user decision 2026-12-17); `verify-images.py` checks it
- [pitfall] USB reinstall rewrites rootfs: room settings, SSH on/password reset

## Relations
- part_of [[Buildroot Firmware Platform]]
- template_for [[Raumfeld Connector 3]]
