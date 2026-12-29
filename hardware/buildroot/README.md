# Raumfeld Connector 2 firmware

This external tree also builds **`rpi1`** and **`rpi3`** SD images. Their build,
installation, supported driver catalogue and hardware qualification limits are
in [the Raspberry Pi guide](board/rpi/README.md). The instructions below describe
the Connector 2 NAND/USB firmware.

For the **Connector 3 / Teufel Streamer**, see the
[verified vendor SSH procedure and experimental kexec RAM build](../../docs/hardware/connector3.md).
The source-built 6.12.112 kernel has booted via kexec with working Ethernet,
WLAN, key-only SSH, MCU control, RCA playback and hardware audio-clock trim.
Audible volume/mute qualification, Ethernet wake and persistent cold boot remain pending;
this is not a persistent firmware/install target. A signed RAM-only USB diagnostic
has cold-booted with Ethernet DHCP and SSH. Protected RAM tests also read NAND,
UBI/UBIFS and USB/FAT32 successfully. The user's final 2026-10-30 decision
approves the working Marvell `15.87.19.p14` hardware blob and accepts the
available licence's version mismatch. Read [the next-day handover](../../docs/hardware/connector3-handover-2026-10-31.md)
before resuming; the radio-hash guard still needs its approved exception.
The standalone image omits the
vendor-dependent D-Bus bridge and its verifier runs source/content guards.
See the linked guide's latest resume checkpoint for the active firmware test,
current hashes, recovery steps and remaining installer work.
Earlier USB diagnostic work is in the
[investigation notes](../../docs/hardware/raumfeld/connector3.md).

Buildroot external tree that turns a Teufel Raumfeld **Connector 2** into a Galdrun
client. Board target: **`connector2`**. The build produces a modern Linux firmware
with the Galdrun client preinstalled and a USB stick image that installs it through
the device's own recovery path. It never flashes hardware and never replaces the
bootloader.

Pinned baseline: [Buildroot 2025.02.18 LTS](https://buildroot.org/download.html),
[Linux 6.12.112 LTS](https://www.kernel.org/), Bootlin ARMv7 hard-float glibc
toolchain 2024.05-1 (GCC 13.3). Downloads are checked against SHA256 hashes. The
original NAND partition geometry, SPL and U-Boot are kept.

## Build

At the repository root. This installs the packages and cross toolchains when
missing (on Windows inside WSL Ubuntu), builds the Linux ARMv6 client the firmware
bundles, then the firmware:

```sh
scripts/build-client.sh connector2                                         # Linux
powershell -ExecutionPolicy Bypass -File scripts\build-client.ps1 -Target connector2   # Windows
```

Ubuntu host packages, if you set up Linux yourself:

```sh
sudo apt install build-essential bison flex cpio libssl-dev libncurses-dev patch unzip \
  file wget curl git rsync python3 bc bzip2 xz-utils e2fsprogs
```

Firmware only (needs `releases/client/linux-armv6` built first: `scripts/build-client.sh linux-armv6`):

```powershell
hardware\buildroot\Build.ps1 -Boards connector2     # Windows, runs build.sh in WSL
hardware\buildroot\Build.ps1 -List                  # available boards
```

```sh
bash hardware/buildroot/build.sh connector2          # Linux / WSL
```

On first run the build downloads Buildroot, the kernel and the package sources into
`downloads/`. It builds the firmware, then the USB installer (a second Buildroot
tree, `connector2-installer` in the work directory, see [USB image](#usb-image)).
Results are exported to `output/connector2/`, logs to `logs/`.

- Jobs: 16 by default (`-Jobs 8` / `JOBS=8`).
- Work directory: `${XDG_CACHE_HOME:-$HOME/.cache}/raumfeld-buildroot` on the Linux
  filesystem for speed; override with `RAUMFELD_BUILD_DIR`. Builds are serialized
  with `flock`.
- Linux is rebuilt when its config, driver/DTS/firmware sources, the defconfig or
  `external.mk` change; OpenSSH and BusyBox when their patches/config change.
  Host/target kmod is rebuilt when its compression/package options change.
  Overlays and post-build/image hooks are reapplied on every build. For broader
  package or toolchain changes use a fresh work directory.
- Ubuntu's uutils `install` is incompatible with Buildroot; `PrepareHost.sh` puts a
  GNU `install` symlink into the work directory without changing the system.

### Artifacts

| File | Purpose |
|---|---|
| `usb-install/connect2.img` | USB installer: firmware with the client preinstalled; replaces mtd6–mtd8 |
| `usb-install/installer-manifest.json` | Payload sizes and hashes, host verification results |
| `raumfeld-connector2-firmware.tar.gz` | Kernel, DTB store, NAND rootfs, resolved config and manifest |
| `uImage` | Kernel for the existing U-Boot; load/entry `0x80008000`, at most 6 MiB |
| `am335x-raumfeld-connector2.dtb` | Board device tree on Linux 6.12 SoC definitions |
| `dts.cramfs` | Vendor-compatible DTB store, at most 256 KiB, with all four Connector filenames |
| `rootfs.ubifs` / `rootfs.ubi` | NAND rootfs; UBI with `RootFS`/`Updates`, 128 KiB PEBs, VID offset 2048, data offset 4096 |
| `rootfs.tar.gz` | Filesystem archive including kernel modules and board firmware |
| `uInitrd` | RAM-test root filesystem for U-Boot `bootm` ([RAM test boot](#ram-test-boot)) |
| `linux.config` | Resolved kernel configuration |
| `firmware-manifest.json` | Sizes, SHA256 hashes and validation status |
| `galdrun-kernel-v<version>-raumfeld-connector2.tar.gz` | OTA kernel bundle: kernel, DTB store, modules ([OTA kernel updates](#ota-kernel-updates)) |

`scripts/verify-images.py` runs as part of the build and fails it when required
drivers disappear, uImage headers/CRCs are wrong, UBI offsets differ or kernel/DTB
partitions overflow.

## Install

End-user steps (USB stick, Reset button, going back to the Raumfeld software) are in
[releases/client/raumfeld/connector2/README.md](../../releases/client/raumfeld/connector2/README.md).

The installer checks model, partition/page/OOB geometry, payload MD5s and archive
readability before writing anything. It then writes only mtd6–mtd8, verifies every
rootfs file, reads back kernel and DTB, checks that mtd0–mtd5 are unchanged and
reboots on success. LEDs alternate while it runs, both turn on when done; one on
and the other fast-blinking means it failed and stopped without rebooting.
Installing replaces the device's settings. On first boot each device generates its
own client ID and SSH host keys.

Tested end to end on one Connector 2 (board `connector-0-0`, U-Boot
`2014.07-g8fd4890`, Aug 12 2016) on 2026-10-22: Reset-held USB boot, check mode,
install with readback, and first boot of the installed firmware. Other units and
U-Boot versions have not been tested; on a mismatch the preflight refuses before
writing.

Going back to Raumfeld: Teufel's untouched `connect2.img` reinstalls stock 2.21.0
the same way. Tested on the converted unit above on 2026-10-22: afterwards it boots
Raumfeld (Linux 4.0.9) from NAND. Teufel's installer reformats mtd8 completely, so
the UBI erase counters start again from zero.

### USB image

With Reset held, the vendor U-Boot loads the first `0x840000` bytes of
`connect2.img` from a FAT32 stick to `0x80200000`, points `cramfsaddr` at
`0x80a00000` and runs its `usb_update_boot`:

```text
usb_update_boot=echo Booting from USB image ...; setenv bootargs console=${console}; run read_dtb; run fixup_fdt; bootm ${loadaddr} - ${fdtaddr}
read_dtb=cramfsload ${fdtaddr} ${dtb_name}
```

No initrd and no signature check, only the uImage CRCs. Every byte of our image is
built here; it contains nothing of Teufel's:

| Offset | Content |
|---|---|
| `0x000000` | Installer uImage: the board kernel (XZ) with a BusyBox/mtd-utils initramfs built in, at most `0x800000` bytes |
| `0x800000` | `dts.cramfs`, the same DTB store the installed firmware boots with |
| `0x840000` | Payload, a plain tar: `rootfs.tgz`, `kernel.uImage`, `dts.cramfs`, `rootfs-files.md5`, `payload.md5` |

The installer is built from `board/connector2/installer/` (its defconfig, a kernel
config fragment on top of `linux.config`, and `init.sh`). Its `/init` waits for the
stick, mounts it read-only, unpacks the payload to `/payload` and runs
`install-usb.sh` through `start-usb.sh`. Any failure ends in a shell on the UART.

To check an image without any NAND write, stop autoboot on the UART instead of
holding Reset (Reset entry saves the U-Boot environment to mtd5 first) and boot it
in check mode, which runs only the preflight checks and then stops in a shell:

```text
usb start
fatload usb 0:1 0x80200000 connect2.img 0x840000
iminfo 0x80200000
setenv cramfsaddr 0x80a00000
run read_dtb
run fixup_fdt
setenv bootargs console=ttyO0,115200n8 galdrun.install=check
bootm 0x80200000 - 0x82000000
```

## Connect

- **Default names** carry the device's id, the last three bytes of its Ethernet
  MAC (else Wi-Fi's), kept in `/etc/galdrun-device-id` (`galdrun-device-id`):
  hostname `galdrun-connector2-<id>` (`galdrun-connector3-…`, `galdrun-rpi4-…`),
  setup Wi-Fi `Galdrun-Connector2-<id>` (`Galdrun-Connector3-…`, `Galdrun-RPi4-…`,
  password `galdrun-setup` on all), room `Connector 2 <id>` (`Raspberry Pi 4 <id>`),
  Bluetooth name `Galdrun <room>`. Server images keep `galdrun-server-rpi<N>`.
- **Ethernet** requests DHCP and retries while linked; the hostname is the device
  name (default `galdrun-connector2-<id>`).
- **Setup Wi-Fi:** without Ethernet carrier (or with carrier but no lease after about
  30 s) the device opens the access point **`Galdrun-Connector2-<id>`**, password **`galdrun-setup`**,
  address **`192.168.77.1`**, DHCP `192.168.77.10–100`, country AT, channel 1,
  WPA2/CCMP. Its captive DNS and port-80 redirect open the settings page on phones.
  The AP does not route to Ethernet or the Internet. An Ethernet lease stops it.
- **Settings page:** `http://<device>:4720/` configures device name, Ethernet
  (DHCP/static, 10/100/auto), Wi-Fi station (scan, SSID/password, DHCP/static),
  access point and country. Settings are stored in `/etc/galdrun-network.conf`
  (0600, parsed without shell evaluation) and applied within about seven seconds;
  a wrong static address can make the device unreachable. With a configured station
  that fails to associate or get an address, the setup AP returns after the grace
  period and the station is retried every two minutes. Board defaults are in
  `/etc/raumfeld-network.conf`; restart with `/etc/init.d/S45raumfeld-network restart`.
- **SSH:** off after installing; the firmware ships with no root password and no
  key. Turn it on in the settings page's **Remote login (SSH)** card, which first
  asks for a root password (at least 8 characters). Once a password is set, every
  change there (off, on, new password) needs it; a wrong one locks the card for a
  few seconds. The card calls `/usr/sbin/raumfeld-ssh`, which sets the password with
  `chpasswd` and writes `/etc/galdrun-ssh.conf`; `/etc/init.d/S50sshd` starts sshd
  only while that says `SSH_ENABLED=1`. The first start creates the host keys and
  takes up to a minute. A forgotten password needs a reinstall. The settings page
  is plain HTTP, so the password crosses the local network unencrypted. Add your
  key with `ssh-copy-id` once SSH is on. A developer build can put a public key in
  the image: `GALDRUN_SSH_PUBKEY=~/.ssh/id_ed25519.pub` (SSH still has to be turned
  on). Never set it for a build you publish.

- **UART:** 115200 8N1, Linux `ttyS0`.

## Client on the device

| Path | Content |
|---|---|
| `/opt/galdrun-client/galdrun-client` | Client executable, started by `/etc/init.d/S95galdrun-client {start\|stop\|restart\|status}` |
| `/opt/galdrun-client/lib/` | Bundled runtime libraries |
| `/etc/galdrun/client.json` | Persistent settings and room ID; seeded from `board/connector2/client-default.json` only when absent |
| `/etc/galdrun-board.json` | Board capabilities (`board/connector2/client-board.json`) |
| `/etc/galdrun-cpu.conf` | Saved CPU frequency |
| `/run/log/galdrun-client.log` | Client log in RAM |

Configure the server on the settings page. When restoring a saved `client.json`,
keep both `clientId` and `name`.

Update the client over SSH without reflashing (`--identity` defaults to the key in
`private/connector2/`):

```sh
scripts/upload/connector2.sh --ip <device>                                  # Linux
powershell -ExecutionPolicy Bypass -File scripts\upload\connector2.ps1 -IP <device>   # Windows
```

By hand: copy the new binary as `galdrun-client.next`, then stop the service,
replace the executable and start it:

```sh
scp -i <key> releases/client/linux-armv6/galdrun-client root@<device>:/opt/galdrun-client/galdrun-client.next
ssh -i <key> root@<device> 'chmod 755 /opt/galdrun-client/galdrun-client.next && /etc/init.d/S95galdrun-client stop && cp -p /opt/galdrun-client/galdrun-client /opt/galdrun-client/galdrun-client.previous && mv /opt/galdrun-client/galdrun-client.next /opt/galdrun-client/galdrun-client && /etc/init.d/S95galdrun-client start'
```

## OTA kernel updates

All Buildroot appliances (Connector 1, Connector 2, Connector 3, Raspberry Pi 1/3/4/5) take kernel
updates over the network, offered and started like client updates (server API, web
interface, app). The kernel, its device tree and its modules change; the rest of the
firmware stays. Firmware from before this feature needs one USB/SD install.

- **Versions.** Each kernel's release is `<linux version>-galdrun<revision>`
  (`external.mk`, revision in `kernel-revision`); the device reports
  `<linux version>.<revision>`, e.g. `6.12.112.1`. Raise `kernel-revision` for every
  kernel change that keeps the Linux version. A kernel from before reports `6.12.112`,
  older than any bundle.
- **Bundle.** Each board build writes `galdrun-kernel-v<version>-<board>.tar.gz`
  (`scripts/kernel-bundle.py`): `kernel-manifest`, `SHA256SUMS` and the board's files
  (C1 `uImage` with the device tree inside, C2 `kernel.uImage` + `dts.cramfs`, C3 the signed `galdrun.itb`, Pi `boot/` with
  kernel, DTBs, `cmdline.txt` and overlays) plus `lib/modules/<release>`.
  `scripts/build-client.sh` copies it to `releases/kernel/`; releases publish it as an
  asset. The server also offers bundles dropped into `<dataDirectory>/client-updates/`.
- **On the device.** The server uploads the bundle to the client
  (`POST /api/kernel-update`), which hands over to
  `/usr/sbin/galdrun-kernel-update`: it checks the hash, board and files, installs the
  modules beside the running ones and writes the kernel, then reboots. A refused or
  failed install records why (shown in the UI) and starts the client again. Log:
  `/var/lib/galdrun-kernel/update.log`.
- **Connector 2/3: one kernel slot, no boot fallback.** The kernel is written in place
  (C2 mtd6 + mtd7, C3 MTD4; each read back) and kept at the next boot. A kernel that
  does not start needs the USB installer (the factory bootloader is never written).
  Ship a kernel to a board only after it passed that board's hardware test. Connector 3
  needs the firmware with a writable MTD4 (this release) installed from USB once; the
  factory U-Boot still checks the FIT signature.
- **Connector 1: the file `/boot/uImage`, no boot fallback.** The new kernel is written beside
  it and renamed over it, so a power cut leaves one of the two. A kernel that does not start
  needs the USB installer.
- **Raspberry Pi: two slots with automatic fallback.** The kernel goes into the boot
  partition's inactive `os_prefix` slot (`a/` or `b/`; its `overlays/README` makes the
  firmware load the slot's overlays) with a `tryboot.txt` naming it, and the device
  reboots once into it with the firmware's one-shot tryboot flag (`galdrun-tryboot`).
  When the client reaches the server, `galdrun-kernel-update confirm` writes the slot
  into `config.txt`; a crash, reset or 10 minutes without confirmation boot the
  previous kernel again (`S01galdrun-kernel`). The other slot stays as the previous
  kernel; the image's original kernel files go at the first confirmation.
- **Size budget.** `verify-images.py` (C2 uImage, 6 MiB mtd6) and
  `verify-connector3-persistent.py` (C3 kernel 8 MiB, FIT 12 MiB) fail the build above
  90 % of the limit. Connector 2's kernel is XZ-compressed for that headroom.

Host check: `scripts/test-kernel-update.py` (C1 kernel file, C2 NAND writes, Pi slots, confirm,
fallback and timeout against fakes). Hardware qualification is still open.

## Device features

The board capability file enables these settings in the client page and ServerGui.

- **CPU:** 300, 600 (default) or 720 MHz with the `performance` governor, restored
  before audio starts. `ondemand` caused underruns and is not offered.
- **Bluetooth (USB adapter):** with an adapter in the USB port (tested: TP-Link
  UB500, Realtek RTL8761BU) phones play here and the device plays to Bluetooth
  headphones or a speaker as its own room, as on Connector 3. `S41galdrun-bluetooth`
  loads `btusb` and runs Connector 3's `galdrun-bluetooth watch` (`RADIO=usb` in
  `/etc/galdrun-bluetooth.conf`): BlueZ and bluez-alsa run while the adapter is
  plugged in. Pairings stay in `/var/lib/bluetooth`, headphone mode in
  `/etc/galdrun/headphones`. No BT button or LED: the settings page pairs and picks
  headphones. Unplug the adapter for a USB-stick reinstall.
  While a phone plays, its volume slider is the room's volume, both ways (AVRCP
  absolute volume; the phone then sends full level). BlueZ 5.79 needs the two
  `board/common/patches/bluez5_utils` patches for that, else Android turns
  absolute volume off for the device.
- **Audio formats:** stereo 22.05, 32, 44.1, 48, 88.2, 96, 176.4 and 192 kHz, 16 or 24
  bits in a 32-bit container. Outputs: "Analog + Digital" (default), "Analog" or "Digital".
- **DAC controls:** the CS4271 mixer controls (volume, mute, filters, de-emphasis,
  soft ramp, channel routing, ...) are editable, saved atomically in
  `/etc/galdrun-dac.json`, and can be reset to the driver defaults.
- **Hardware clock drift correction:** ALSA control `Drift compensator` (−500 to
  +500 ppm, positive slows MCLK). Used only when a room's drift correction is set to
  *Hardware clock*; the default is server resampling. Reset to 0 whenever the device
  opens or the stream stops.
- **Status LEDs** (`raumfeld:1` = A, `raumfeld:2` = B), driven by
  `S96raumfeld-status-leds` from the client status API; can be switched off:

  | State | LED A | LED B |
  |---|---|---|
  | Booting | pulse | off |
  | Waiting for server/network | on | slow blink |
  | Connected | on | on |
  | Setup required | on | double blink |
  | Client failure | on | fast blink |
  | Firmware update running | alternating | alternating |

- **Buttons:** `POWER` (`KEY_POWER`) click toggles standby, long press enters deep
  sleep; `SETUP` and `RESET` are unassigned and can be bound in the input editor.
- **Standby and deep sleep:** standby after 600 s idle, deep sleep (system suspend)
  after 7200 s by default; both adjustable. Wake by POWER press or, over Ethernet,
  by Wake-on-LAN (the server sends the magic packet on play or
  `POST /api/v1/rooms/{client}/wake`). The Wi-Fi driver is unloaded during sleep.
  Measured at the plug: playing 2.4 W, standby 2.0 W, deep sleep 0.6 W. POWER is
  not wired to the PMIC, so there is no full power-off.
- **Time:** Chrony steps the clock only during the first three updates and limits
  later slewing to 50 ppm (`board/common/overlay/etc/chrony.conf`). `CLOCK_MONOTONIC`
  follows NTP slewing, and Chrony's default slew rate made the server see false
  drift of thousands of ppm and rejoin rooms repeatedly after boot.
  Sources are LAN only, never an Internet pool: `usr/sbin/galdrun-time-sources`
  writes `/run/chrony-sources` with the router (DHCP's NTP option, else its
  gateway; a static gateway likewise, from a udhcpc hook and `raumfeld-network`)
  and, as fallback, the Galdrun core from `client.json`, which answers SNTP on
  its beacon port 4721. Connector 3 has the same since 2026-11-08. The Pi server
  image replaces that file with `board/rpi/server/chrony.conf` (router, then the
  public pool): its core is the clients' fallback, and it answers only once its
  clock is past 2026.
- **Logs** stay in RAM: `/var/log` points to a 4 MiB tmpfs at `/run/log`; syslog
  rotates at 256 KiB, the client log at 1 MiB, each with one backup. Login history
  is not kept. Nothing logs to NAND.
- **Tools:** curl with CA certificates, rsync (over SSH, no daemon), strace, tcpdump,
  BusyBox `timeout`/`nc`, procps-ng `vmstat`, ALSA utilities. None of them starts at
  boot.

## Hardware and audio

The board DTS covers UART, RMII/AR8030 Ethernet, Marvell SD8787 SDIO Wi-Fi, BCH8/ELM
NAND, CS4271 codec (I2C), AK4104 S/PDIF (SPI), McASP0/EDMA, Si5351A clock generator,
TPS65217 PMIC, EEPROM, USB host, buttons, LEDs, RTC and watchdog. CPU OPPs are capped
at the factory's 720 MHz. The TI wakeup Cortex-M3 firmware is built into the kernel.
Wi-Fi firmware comes from Buildroot's `linux-firmware` package; see
[board/connector2/firmware/README.md](board/connector2/firmware/README.md).

The ASoC machine driver (`board/connector2/raumfeld-connector2.c`) exposes **three
stereo PCMs** for the shared I2S bus: `DEV=0` "Analog + Digital" (with CS4271
capture), `DEV=1` "Analog", `DEV=2` "Digital". Only one plays at a time; the unused
output is muted (CS4271) or switched off (AK4104). It selects the 22.5792 or
24.576 MHz clock family with 32-bit slots and keeps both Si5351 clocks running,
which reduced start/stop clicks.

Kernel patches (`board/connector2/patches/linux/`):

1. Si5351: enable multisynth fanout when CLK2 mirrors MS0.
2. CS4271: read the mute property spelled by the current binding.
3. ALSA: preserve driver timestamps in the 32-bit status conversion.
4. CS4271: expose output mixing controls.
5. CS4271: keep a user mute across streams; start muted.
6. ti-sysc: leave the AM335x system timers to the clocksource (fixes resume).

```sh
raumfeld-hardware-check
aplay -l; arecord -l
amixer -c Connector2 controls
amixer -c Connector2 cget name='Drift compensator'
```

The factory device tree does not identify the CS4271 analog supply or the DRV603
mute wiring, so the port does not assign them.

## NAND notes

Investigated on one Connector 2 (Toshiba NAND, READID `98 da 90 15 76 16 08 00`).

| Property | Linux | Factory U-Boot 2014.07 |
|---|---|---|
| Capacity / eraseblock / page | 256 MiB / 128 KiB / 2048 bytes | same |
| OOB size | **128 bytes** (correct: Toshiba 24 nm raw SLC rule) | 64 bytes (older generic ID decoding) |
| ECC | BCH8, GPMC + ELM, four 14-byte slots at OOB bytes 2–57 | same positions |
| Bad-block scan | whole chip | only the first 4 MiB (blocks 0–31); everything beyond counts as good |

- **128-byte OOB is right.** Do not force Linux to 64 bytes or truncate 128-byte raw/OOB pages.
- **U-Boot's bad-block list is not evidence of healthy flash.** Its vendor `create_bbt` returns after 32 blocks, so `nand bad` stays empty even with bad blocks present. Part of mtd6 and all of mtd7 lie outside its scan: a future bad block there would not be handled by U-Boot.
- Each 14-byte ECC slot is 13 BCH bytes plus a ROM compatibility byte; bytes 0–1 hold bad-block markers. Keep `ti,nand-ecc-opt = "bch8"` and the target driver's ROM-compatible slot layout. An arbitrary BCH8 format is not enough.
- Reset-held USB entry saves the U-Boot environment (mtd5) before Linux starts. The official installer also erases mtd5 and reformats mtd8; ours leaves mtd5 alone.

Rules for NAND writes:

1. Keep the original SPL, firmware data, U-Boot and partition geometry (mtd0–mtd5). Original boot regions are read-only in the new DTS. Write and UBI-format only from Linux with full bad-block detection.
2. Keep RootFS in UBI/UBIFS with VID offset 2048 / data offset 4096 (`ubinize.cfg`). RootFS must fit its 191 MiB volume.
3. Check mtd6/mtd7 for bad blocks with Linux before placing the kernel or DTB there, and verify that U-Boot can still read them.
4. Never write FF-padded, ECC-corrected dumps while skipping bad blocks: that shifts image placement. Restoring a raw backup needs a partition-specific procedure with ECC regeneration and UBI handling.
5. Make a verified backup of the device first. The official `connect2.img` reinstalls Raumfeld 2.21.0; returning to an older version needs your own backup.

## RAM test boot

Boots kernel, DTB and `uInitrd` over TFTP into RAM without installing anything; a
normal power cycle returns to the installed firmware. Serve the three files from
Windows (accepts only the given device IP, read-only, exits after 600 s):

```powershell
python hardware\buildroot\scripts\serve-tftp.py --host <pc-ip> --device <board-ip>
```

Stop autoboot on the UART (power-cycle without holding Reset) and run. All `setenv`
changes are volatile; do not `saveenv`:

```text
setenv ipaddr <board-ip>
setenv serverip <pc-ip>
setenv netmask 255.255.255.0
tftpboot 0x80200000 uImage
tftpboot 0x82000000 am335x-raumfeld-connector2.dtb
tftpboot 0x84000000 uInitrd
iminfo 0x80200000
iminfo 0x84000000
setenv fdt_high 0xffffffff
setenv initrd_high 0xffffffff
setenv bootargs console=ttyS0,115200n8 rdinit=/init panic=0
bootm 0x80200000 0x84000000 0x82000000
```

Do not run the factory `fixup_fdt` (it targets another Ethernet node). Recheck the
load addresses if the kernel or rootfs grows a lot. RAM boots generate fresh SSH
host keys every time; the UART console has no password.

## Tests

Host-only, in Linux/WSL; none of them touches a device:

```sh
python3 hardware/buildroot/scripts/test-network.py        # network supervisor, mocked interfaces
python3 hardware/buildroot/scripts/test-network-init.py
python3 hardware/buildroot/scripts/test-wifi-scan.py      # scan success, failure, timeout, cancel
python3 hardware/buildroot/scripts/test-client-image.py   # client service and installer guards
python3 hardware/buildroot/scripts/test-linux-service.py  # Pi uploader's systemd unit (needs systemd-analyze)
python3 hardware/buildroot/scripts/verify-images.py hardware/buildroot/output/connector2
```

## Known limitations

- Reinstalling stock Raumfeld firmware on a converted unit and restoring raw NAND
  backups are untested.
- Deep sleep entered within about 30 s of boot fails the power-domain transition;
  the automatic delay's 60 s minimum avoids it.
- Hardware clock trim needs measurement (sign, granularity, click-free live
  retunes, S/PDIF lock) before relying on it.
- Some start/stop clicks remain on the analog output; S/PDIF and analog input
  quality are not measured.

## Another board

Add `configs/raumfeld_<board>_defconfig` and `board/<board>/` (DTS, kernel config,
image hooks), reuse `board/common/` where it fits, and build with
`build.sh <board>`. Unknown board names fail before building. Follow the
[checklist for a new model](../../docs/hardware/raumfeld/connector2.md#checklist-for-a-new-model)
(boot path, signing, vendor firmware, OTA kernel updates). Other Raumfeld devices
have not been analyzed.
