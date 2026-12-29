---
title: Raumfeld Connector 1
type: note
permalink: galdrun/hardware/raumfeld-connector-1
tags:
- hardware
- connector1
- raumfeld
- buildroot
---

# Raumfeld Connector 1 (board `connector1`)

Docs: `docs/hardware/raumfeld/connector1.md`. Status 2026-12-29 (uncommitted, on top of 85b1874): live USB image boots on a device and plays music (USB, NAND, LAN, Wi-Fi probe, codec, buttons, LEDs work); no installer.

## Observations
- [hw] Marvell PXA303 XScale3, ARMv5TE without FPU, 128 MiB RAM, 128 MiB NAND, LAN9220, SD8686 Wi-Fi (station only, no AP), CS4270 + AK4104 + MAX9485
- [client] Needs own target `linux-armv5` (soft-float, Bootlin armv5-eabi toolchain); 32-bit atomics go through kernel helpers, lock-free, hence the exemption in `VolumeControl.cpp`
- [audio] 16 bit and 24-in-32, up to 96 kHz
- [boot] ATAGS bootloader (machine 2414) -> uImage with pxa-impedance-matcher 9397d5da4b + DTB + zImage, load 0xa0008000, CRC only, no signature
- [boot] No kernel partition: `/boot/uImage` in UBIFS RootFS on mtd3 (0x120000); Teufel's installer writes only mtd3
- [image] `connect.img`: uImage up to 0x4e4000, root filesystem from there; official one at testing.raumfeld.com/beta/images/connect.img
- [uart] CON2 on the sister speaker board: pin 2 RXD, 3 TXD, 8 GND, 3.3 V; unverified on the Connector
- [build] `scripts/build-client.sh connector1` -> `hardware/buildroot/output/connector1/live/connect.img`; build refuses UBI or writable flash partitions
- [issue] `hardware/buildroot/scripts/test-build-cache.py` fails on HEAD too: its temp tree lacks `kernel-revision`

- [audio] Three PCMs on one card, as on Connector 3 (`board/common/galdrun-outputs.h` + `board/connector1/galdrun-connector1-audio.c`): DEV=0 "Analog + Digital" (default), 1 "Analog", 2 "Digital"; patch 0001 removes the PCM of `pxa-ssp`, which crashed on close. Not yet run on a device
- [cpu] The bootloader leaves the core at 104 MHz although ACSR reads 312/624. 624 MHz (factory speed, PMIC voltage untouched) works; patch 0003 starts `pxa3xx-cpufreq` from a known speed and adds its sysfs list. `cpuDefaultMhz` in the board file marks the default in the GUI
- [wifi] Setup hotspot, built 2026-12-29 but not yet run on a device: `libertas` has no AP mode, so patch 0004 ports cozybit's never-merged SDIO part of `libertas_tf` (firmware `lbtf_sdio.bin` of linux-firmware). `raumfeld-wifi-mode station|ap` (`board/connector1/wifi-mode.sh`) resets the card and binds the other driver; `raumfeld-network` calls it
- [issue] First image with three PCMs was healthy for 6.5 min, then unreachable with both LEDs on (2026-12-29); cause not proven. Patch 0005 fixes a matching `pxa_dma` panic (interrupt after stop, `BUG_ON`). Patch 0003 now reports the last set CPU speed; before, cpufreq failed with `->get() failed` and stayed at 208 MHz
- [verified] Image with patch 0005 (2026-12-29): 624 MHz, "Analog + Digital" plays through pauses and track changes without a freeze; setup hotspot starts on the device and gives way to Ethernet (joining it untested)
- [audio] Clock trim: DAC7512 (`spi0.2`, `ad5446` driver) drives the MAX9485's TUN pin, as in Teufel's firmware. Measured -70/-34/0/+44/+67 ppm at codes 0/1024/2048/3072/4095. ALSA `Drift compensator` -67..+70 (positive slows). Range is small: the user's PC needs about +83 ppm, so with hardware correction the room rejoins at 50 ms offset; user decision 2026-12-29: keep that, no automatic switch to resampling
- [audio] 24 bit in S32_LE: patch 0006, SSP network mode with two 32-bit slots; mode measured on the device through the ADC. In network mode left/right swap at random unless the FIFO is written right after the enable
- [verified] Image 4fcd5477 on the device (2026-12-29): S32_LE plays, 32/32 starts with left/right right on both ports (44.1 and 96 kHz); trim works, sits at -67 with the user's PC, about 20 ppm left
- [howto] Live image sends kernel messages by netconsole (broadcast, UDP 6666); both LEDs blinking together = kernel panic
- [issue] LAN9220 has no stored MAC: random at every start, so a new room each time with the live image
- [howto] Start from USB: old USB 2.0 stick of at most 4 GB, FAT32 (other files on it do not matter), hold Reset and standby while plugging in power; the live image writes `galdrun-log.txt` to the stick after 1, 3 and 6 minutes

## Relations
- part_of [[Buildroot Firmware Platform]]
- derived_from [[Porting a new Raumfeld device]]
- related_to [[Raumfeld Connector 2]]
