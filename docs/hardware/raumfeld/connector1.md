# Raumfeld Connector 1 (PXA303): state of the port

Read [connector2.md](connector2.md) first for the ground rules. The **USB installer** is
built and tested in QEMU, not yet on a device; before it, the same firmware ran from the
USB stick on a device (sound, LAN, Wi-Fi, setup hotspot).

Sources: photos of one board ("Raumfeld Connector 1.1", 2009), Teufel's official
`connect.img` read offline, mainline Linux, and the
[barebox port](https://lore.barebox.org/barebox/20260816-pxa3xx-v1-26-f3c3d7a6c43f@pengutronix.de/)
of the PXA303 speakers (August 2026). "Unverified" marks what only a device can show.

## Hardware

| | |
|---|---|
| SoC | Marvell PXA303 (88AP303), XScale3, **ARMv5TE without FPU** |
| RAM | 128 MiB (Hynix H5MS1G62MFP) |
| NAND | 128 MiB (ST NAND01GR3B2B) |
| Ethernet | SMSC LAN9220, 100 Mbit |
| Wi-Fi | Wi2Wi W2SW0001 = Marvell SD8686, SDIO, 802.11b/g, **no access point mode** |
| Audio | CS4270 codec on SSP1, AK4104 S/PDIF on SSP2, MAX9485 clock |
| Other | MAX8660 PMIC, USB host (OHCI, USB 1.1) |
| LEDs, buttons | `raumfeld:1`, `raumfeld:2`; `KEY_F6` on/off, `KEY_F3` setup, `KEY_F4` reset |

Mainline has the device tree (`arch/arm/boot/dts/intel/pxa/pxa300-raumfeld-connector.dts`);
Teufel's DTB is the same apart from node names and later fixes.

What follows for Galdrun:

- Its own client build, `linux-armv5` (soft-float). The ARMv6 client cannot run here.
- Output is 16 bit, or 24 bit in 32-bit words, up to 96 kHz. Teufel's firmware plays 16 bit
  only; mainline does too. Patch 0006 adds the 32-bit mode (below).
- The card has three PCMs (`board/connector1/galdrun-connector1-audio.c`,
  `board/common/galdrun-outputs.h`, shared with Connector 3): `DEV=0` "Analog + Digital"
  (default), `DEV=1` "Analog", `DEV=2` "Digital". An output plays for one PCM at a time.
  The CS4270 volume affects analog only; with `DEV=0`, S/PDIF stays at full scale.
- Setup hotspot `Galdrun-Connector1-<id>`: a PC joined it 10 of 10 times, address included, in
  under a second, and a phone works too; the setup page (176 kB) loads in 0.6 to 0.9 s. Mainline `libertas`
  has no access point mode, so the hotspot uses `libertas_tf` with mac80211 and
  `libertas/lbtf_sdio.bin` of `linux-firmware`. Patch 0004 adds its SDIO part, after
  [cozybit's patches of 2010](https://lore.kernel.org/linux-wireless/1283988329-44549-1-git-send-email-steve@cozybit.com/).
  `raumfeld-wifi-mode station|ap` (`board/connector1/wifi-mode.sh`) resets the card and binds
  the other driver; `raumfeld-network` calls it. The networks on the setup page are
  scanned before the switch. After three failed switches the hotspot is given up until
  the network settings change or the device restarts.
- The hotspot was slow at first (page 4 to 6 s, late DHCP answers) for two reasons. mac80211
  wakes only the voice queue of a driver with one queue, so data waited until other
  traffic came (patch 0007: 0.5 to 2.4 Mbit/s). `libertas_tf` reported no rate as used, so
  sending stayed at 1 Mbit/s (now in patch 0004).
- CPU 104, 208, 416 or 624 MHz, 624 by default (`/etc/galdrun-cpu.conf`). Teufel's kernel
  also always runs at 624 MHz with the PMIC's voltage untouched (MAX8660 default 1.4 V;
  624 MHz needs 1.375 V). The bootloader leaves the core at 104 MHz although the clock
  registers say 312/624; patch 0003 starts `pxa3xx-cpufreq` from a known speed
  and lists the speeds in sysfs for the CPU page.
- Hardware drift correction: ALSA control `Drift compensator`, -67 to +70 ppm, positive
  slows the clock, as on Connector 2 and 3. A DAC7512 (`spi0.2`) drives the TUN pin of the
  MAX9485. Teufel's `libraumfelddsp.so` does the same, around mid-scale. Measured with the
  client's own drift figure, relative to mid-scale:

  | DAC code | 0 | 1024 | 2048 | 3072 | 4095 |
  |---|---|---|---|---|---|
  | ppm | -70 | -34 | 0 | +44 | +67 |

  Without a driver the DAC stays at 0 V, the slowest clock. The range is small: a server
  whose clock is further away cannot be followed, and the room then rejoins whenever its
  offset reaches 50 ms. Seen with the test PC: trim at -67, about 20 ppm left.
- 24 bit: SSP network mode, two slots of 32 bit (`SSCR0` 8110037f before the enable, `SSPSP`
  02200000, `SSTSA` 3). `pxa-ssp`'s own 32-bit setting gives half the bit clock and 33-bit
  frames here. In network mode the clocks run without data and a word takes the next slot, so
  left and right are swapped at random unless the first words are written right after the
  enable; patch 0006 writes four frames of silence there.
  Verified on the device (2026-12-29) through the ports' loopback: 32 of 32 starts right, both
  ports, 44.1 and 96 kHz; music plays as `S32_LE`.

## Serial console

Not verified on a Connector. On the PXA303 speaker board, header **CON2** is the 3.3 V
console: pin 2 RXD, pin 3 TXD, pin 8 GND. The Connector has an unpopulated 8-pin CON2
next to CON5; pin 1 is the square pad. Before connecting anything, find GND with a
multimeter and check that TXD idles at 3.3 V. Connect GND, RXD and TXD only. Linux uses
`ttyS0`, 115200 8N1.

## Boot

```text
boot ROM -> OBM -> factory bootloader -> uImage: pxa-impedance-matcher -> kernel + DTB
```

- The bootloader knows only ATAGS (machine 2414). The open-source third-stage loader
  [pxa-impedance-matcher](https://github.com/zonque/pxa-impedance-matcher) picks the DTB
  by its `compatible` and copies the command line and hardware revision into it. Teufel's
  image uses revision `9397d5da4b`, and so do we.
- Legacy uImage with CRC only, load and entry `0xa0008000`. No signature check: Teufel's
  own initramfs verifies images only on the i.MX7.
- Flash: bootloader `0x0`+640K, environment `0xa0000`+128K, splash `0xc0000`+384K, UBI
  `0x120000` to the end with the volumes `RootFS` (81 MiB) and `Updates`.
- There is **no kernel partition**. The kernel is `/boot/uImage` in the UBIFS `RootFS`.
- Teufel's installer (`scripts/nand_arm`) writes only mtd3 (UBI).

### USB image

`connect.img` in the root of a FAT32 stick. **Use an old USB 2.0 stick of at most 4 GB.**
Worked: Kingston DataTraveler 101 G2, 2 GB. The first stick tried did not (fast
alternating LEDs). Teufel asks for an empty stick, but other files on it did not matter
in our test. Hold Reset
**and the standby button** while plugging in the power, Reset for another 10 seconds
([Teufel's recovery steps](https://z3n-ds1-fbusch.zendesk.com/hc/en-us/articles/10179846846234-devil-Streaming-Raumfeld-devices-Firmware-recovery-repair)
for the 1st generation). While the bootloader loads, the left LED lights up, then the
right one, for about a minute. **Fast alternating LEDs mean it did not find the image or
loaded it incompletely**; seen on the first try with a device (2026-12-29).

| Offset | Content |
|---|---|
| 0x000000 | uImage, at most 0x4e4000 bytes |
| 0x4e4000 | Teufel: root filesystem (ext2); ours: payload tar |

The bootloader loads a fixed number of bytes; the start of the second part is the safe
upper limit for the uImage.

Teufel's official image, the way back:
`https://testing.raumfeld.com/beta/images/connect.img`, 39,565,312 bytes, SHA256
`ef00ab79bcd0d2bc54d16512e0ac4bdd46ffad321ec6e8d591dde5c517e75f59`. It reinstalls the
device when started this way.

## USB installer

```bash
scripts/build-client.sh connector1     # releases/client/raumfeld/connector1/connect.img
```

- `configs/raumfeld_connector1_defconfig`, `board/connector1/`: the firmware. As on the
  other Connectors the root filesystem is writable and the client lives in `/opt`.
- `board/connector1/installer/`: second Buildroot tree, the same kernel with a BusyBox
  and mtd-utils initramfs. `init.sh` unpacks the payload tar at 0x4e4000, `install.sh`
  checks the partition table and all checksums, formats mtd3 as Teufel's installer does
  (`RootFS` 81 MiB, the rest `Updates`), unpacks the files and reads them all back.
- The device tree marks mtd0 to mtd2 read-only in both kernels; the installer also compares
  their checksums before and after. `scripts/build-connector1-installer.py` refuses to
  build if another partition is writable.
- **UBIFS format 4 with LZO**, as the factory writes it: Linux 6.12 defaults to format 5,
  which the bootloader (U-Boot 2009.06) does not know. `install.sh` sets
  `ubifs.default_version`.
- For a USB start the bootloader passes `ubi.mtd=3`, which would attach the flash at once;
  the installer kernel ignores the bootloader's command line (`CONFIG_CMDLINE_FORCE`).
- The messages also go to `galdrun-install.txt` on the stick. LEDs: changing once a second =
  working; one on, the other fast = failed; both on = done. Both blinking together later =
  the kernel crashed. The third-stage loader also alternates them fast (about 150 ms) when
  it finds no matching board, but only after the loading.
- OTA updates of client (`linux-armv5`) and kernel (`galdrun-kernel-update`): the kernel is the
  file `/boot/uImage` in `RootFS`, replaced by a rename. Tested on the device on 2026-12-29:
  client update confirmed, kernel file replaced (same version) and started by the bootloader.
  Not yet tested: an update to a different kernel version. No boot fallback.

Checked in QEMU with a simulated NAND of the same type (`nandsim`): installs, reads back,
the installed system starts and its web page answers; flash layout and UBIFS format equal the
factory's; a damaged payload is refused before anything is written. Installed
on a device on 2026-12-29: the factory bootloader starts our system from flash, 45 % used, no
ECC errors, setup hotspot, home Wi-Fi, playback with hardware clock trim, settings after a power cut and
USB Bluetooth (RTL8761BU) work.

### Bootloader settings (read from the device, 2026-12-29)

```text
U-Boot 2009.06-rc2 (Jul 22 2011)
bootargs=console=ttyS0,115200 root=ubi0:RootFS rootfstype=ubifs rw ubi.mtd=3
bootcmd=mtdpart default; ubi part ubi; ubifsmount RootFS; ubifsload 0xa0200000 boot/uImage; bootm a0200000
```

With Reset held it instead runs `fatload usb 0:1 a0200000 connect.img`, sets
`bootargs console=ttyS0,115200 ubi.mtd=3 rw` and starts the image. `ethaddr` holds the
device's own MAC address; `ethernet-mac.sh` sets it at every start, because the LAN9220
has none stored.

### Seen on the first device (2026-12-29)

- Work: bootloader start with standby and Reset, USB, NAND (3 bad blocks), Ethernet with
  DHCP, SD8686 probe and firmware (station and IBSS only), CS4270, both PCMs, gpio-keys, LEDs.
- `pxa-ssp` set its DMA data in `startup`, after the component's `open` needs it: no DMA
  channel, and a NULL dereference on close. Now moot: `galdrun-outputs.h` brings its own
  PCM component, and patch 0001 removes the one in `pxa-ssp`.
- Measured with the cycle counter: 104 MHz after the bootloader; 208, 416 and 624 MHz
  work when switched from Linux.
- At 104 MHz the client took 25 to 30 % CPU with 44.1 kHz.
- First image with three PCMs and CPU speeds: healthy for the first 6.5 minutes, then
  unreachable with both LEDs steadily on. **Cause not proven.** Patch 0005 fixes a panic in
  `pxa_dma` that fits (an interrupt arriving after a stop hit `BUG_ON`).
- Next image, with patch 0005: 624 MHz, plays on "Analog + Digital" with pauses and track
  changes, no freeze so far; the hotspot starts and gives way to Ethernet.
- `pxa3xx-cpufreq` did not start in that image (`->get() failed`: the clock framework
  refuses the "core" clock), so it ran at 208 MHz. Patch 0003 now reports the speed set last.

### Checked without a device

- The client, initramfs and root filesystem run in QEMU (`versatilepb`, ARM926, 128 MiB,
  a test kernel with the board's configuration) from a FAT32 USB stick with the real
  `connect.img`; the client's web page answered, the log was written to the
  stick and `connect.img` on it stayed unchanged.
- The real uImage, started in QEMU with machine 2414 and ATAGS, handed over the Connector
  DTB with command line and hardware revision and unpacked the kernel at `0xa0008000`.
- Not covered: every PXA303 driver (NAND, Ethernet, USB host, audio, Wi-Fi, LEDs) and the
  factory bootloader.

## Open

1. "Analog" and "Digital" alone on the device; buttons.
2. Serial console.
3. CPU load of the soft-float client at 96 kHz.
4. An OTA update to a different kernel version.
