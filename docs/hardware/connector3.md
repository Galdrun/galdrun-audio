# Connector 3 / Teufel Streamer: SSH access and experimental RAM build

> **Since 2026-11-08 the Connector 3 behaves like Connector 2:** the root file
> system is read-write and the USB write installer installs by itself (no
> backup, install, reboot); see
> [the handover](connector3-handover-2026-11-05.md#self-update-installer-2026-11-08-installed).
> The read-only root and the SSH-driven, host-pinned install described in the
> sections below were not needed -- USB recovery is the factory bootloader in
> MTD0, which nothing writes -- and must not come back. All Raumfeld devices
> should behave the same.

## Deep sleep qualified on NAND; TOSLINK in progress — 2026-11-02

Installed FIT `99cba8fd...` passed on NAND without USB: RCA music (user
confirmed), manual standby, deep sleep with server Ethernet wake (GPCv2 102) and
top-touch wake (MCU UART, GPCv2 28), and settings across a physical power cycle.
Joined record: `hardware/buildroot/output/connector3-persistent/hardware-verification.json`.
Stock firmware never kernel-suspends this S810 board (`Hardware::shouldSuspend()`
is false whenever `hasMcu()`); its standby keeps Linux and WLAN up. Galdrun's
idle deep-sleep timer therefore only fires with a wired wake path; explicit
requests still sleep over WLAN. TOSLINK output (SAI2, ALSA PCM 1) is
implemented and awaiting a hardware test; see the remaining-work table below and the
[handover](connector3-handover-2026-10-31.md#current-state).

## Reinstall, audio and status LEDs qualified — 2026-11-01

The rebuilt USB installer `a9c033fb...` installed normal FIT `e9542fdc...` with
rootfs/volume/FIT readback and factory preservation checks. A physical NAND
cold boot without USB or Reset passed automatic MCU audio initialization,
SDMA firmware 4.6, saved identity/SSH key and LED preference. The user confirmed
**music audible and three front LEDs steady**. The MCU rate is initialized on
startup and follows the actual ALSA stream rate; no manual diagnostic SET is
required. Normal LED status mode is restored and saved; music remains running.

Use the [current handover](connector3-handover-2026-10-31.md#current-state) for
the qualified installer, exact hashes, fresh rollback backups, current SSH pin
and evidence. The joined report is
`hardware/buildroot/output/connector3-persistent/hardware-verification.json`.
The checkpoints below describe earlier images and sessions.

## Persistent installer checkpoint — 2026-10-31

**Latest: the authorized MTD4-only update to Wi-Fi FIT `5eed3ce8...` passed exact
readback.** MTD0 remained protected; MTD1-MTD3 and MTD5 hashes were unchanged.
Physical NAND cold boot without USB/Reset **passed**, including the enabled
32768 Hz Wi-Fi sleep clock, automatic p14 firmware, saved settings/client ID,
persistent SSH host key, client API/MCU and root/factory protection. Wi-Fi-only
DHCP/pinned SSH at `10.0.0.58` passed with Ethernet down and 30/30 WLAN gateway
pings (0% loss, about 29 seconds). Ethernet SSH at `10.0.0.74` was restored.
Final checks confirmed USB absent, zero uncorrectable ECC failures and normal
partition protection. UART capture was archived and stopped; COM5 is released.

**Galdrun is installed in NAND and boots normally.** Install/readback, restoration
of the original MTD4/5 backup with matching readback, and final Galdrun reinstall
passed. The original beta was not booted between rollback and reinstall. The
physical power-off boot without USB also passed, including saved settings, SSH
identity and factory protection. No flash operation is running. Later dated
sections are earlier history. See the [current handover](connector3-handover-2026-10-31.md#current-state)
for the completed Wi-Fi update, exact artifact hashes and remaining limits.

> **Root is read-write since 2026-11-08** (kernel `rw`, `init` checks it), like
> Connector 2 and the Pi images, so the client updates itself in
> `/opt/galdrun-client` ([client guide](../agents/client.md#self-update)).
> The read-only root described below for the October images was not needed
> for recovery -- the USB recovery path is the factory bootloader in MTD0,
> which the running system never writes -- and must not come back.

Normal boot uses kernel `6.12.112-galdrun-connector3`, read-only `ubi0:RootFS`,
writable `ubi0:GaldrunSettings` at `/settings`, and its saved `/etc` bind mount.
MTD0–MTD4 are read-only; only MTD5 is writable. RootFS reserves 768 LEBs and
settings 128, leaving 512 PEBs available after UBI reserves on this board.
Factory MTD1–MTD3 hashes remain unchanged and uncorrectable ECC counters are zero.
Ethernet/key SSH at `10.0.0.74`, client identity/API, native MCU socket and ALSA
Connector3 registration passed. No fresh listening test or deep-sleep result is
claimed. Wi-Fi's PCIe link failed in the older warm/cold normal boots. A new RAM
kernel explicitly enabling CLKO2 at 32768 Hz brings up PCIe and enumerates the
Marvell endpoint. The follow-up kernel embeds approved radio/regulatory firmware
and passes automatic loading and a short association in RAM. Signed candidate
FIT `5eed3ce8...` is now installed with exact readback and passed NAND cold boot
plus the Wi-Fi-only checks above.
Keep the already qualified radio blob.

The MTD4-only updater is `board/connector3/installer/update-fit.sh` under
`hardware/buildroot/`. It requires the qualified USB write profile, the audited
installer preflight and pinned factory backups. `--prepare` saves the current
Galdrun MTD4 image; `--update` requires its independently verified host hash,
checks exact readback and restores that image on failure. It hashes MTD5 before
and after and never programs it. File-based gates/write/readback/rollback checks
passed with `python3 hardware/buildroot/scripts/test-connector3-fit-update.py`.
The existing stick has been physically booted again without copying an image;
its ephemeral SSH key was authenticated over COM5. The installed Galdrun MTD4
is independently saved/verified on the host, SHA256
`c3818bc5d261c5aa7ce378798a555750763a4e48a8c6b3b88b7f63c912adfe53`.
The new candidate's actual signature passed a separate check against the
diagnostic public control tree. After explicit user authorization, the FIT-only
update passed exact readback and factory checks. MTD5 before/after SHA256:
`6d1a3b555084728795b7b132610ba7f851576eca3812237e1b1c08952e7c398f`.
New cold-boot and Wi-Fi-only verification passed. Evidence is
`reference/connector3-ssh-archive/fit-only-update-20261031.json` and matching log.
`persistent-wifi-cold-boot-20261031.json`, `persistent-wifi-only-20261031.json`
and their runtime/UART logs record the distinct physical tests. The joined
`output/connector3-persistent/hardware-verification.json` retains the actual
installed rootfs provenance and marks refreshed containers as unflashed.

Refreshed host exports contain the Wi-Fi candidate FIT and dedicated updater:
check USB SHA256 `5deddcb03e5ffd179bbd69fa17d483dd4af63543595109c8a36aaed352f2044f`,
write USB SHA256 `43835e8b60a5abca7fc28b7fe1a2c4ad7aed016a26fde206c07e2407b394d68f`.
Build/content/signature/tamper/protection checks passed; these exact new USB
containers have not been physically booted. The actual stick and frozen tested
images remain unchanged. See the handover for pinned host helpers/current COM5.

The first boot exposed missing devpts and a read-only `/var/run`. The tested
`board/connector3/persistent/init.sh` now recognizes kernel-mounted devtmpfs,
creates `/dev/pts`, and binds volatile `/run` onto `/var/run`. The fix was applied
only to the new MTD5 root, followed by reboot and completion of UBIFS recovery;
root read-only mode, interactive SSH and the daemon PID file were then verified.
Runtime init SHA256:
`1f080a83b3ad21db37485c26c037710a833c074e3f61a3e86938835221a93ecf`.

Installed normal FIT SHA256:
`5eed3ce8912b83ca9be44d6829a66a60cb67685f9d7eaed6efd683e04336957d`.
Previous FIT `2bfb58b7...` is independently backed up as recorded above.
The initially flashed rootfs container was
`480ae910a5dc0bfae5c434be05afe61e7b95ced826e5332a19278aa483d65ec7`,
then its init was updated as recorded above. The refreshed clean exported
container `f849093dfbce8e21be5ba0b6ec7cf3cb67d3e78df6ae946f182721c67e96f8e5`
contains that startup fix but has not itself been flashed byte-for-byte. Generic
exports remain SSH-off, without developer keys, home credentials or board identity.
The installed private settings separately preserve this board's identity and
owner public SSH key. Keep this distinction in qualification reports.

The qualified limited OP-TEE/PSCI monitor SHA256 is
`2b84ee7ba3ccd26264bed516aa20f0401932f5d584fd9b8175ae096cf76ad3ff`.
It disables both CAAM implementations, TAs, secure storage and software PRNG.
Standard TEE commands and RNG requests fail closed; no zero seed or fake random
bytes are supplied. All CAAM rings were factory-locked, so selecting JR1 did not
solve ownership initialization. Keep the archived traces; do not bypass locks
or reopen the accepted radio licence/version decision. The limited monitor's
cold-boot/static-watchdog scope is recorded in
`output/connector3-monitor-production/hardware-verification.json`.

The tested USB images were check `d904357b...` and write `f3223bea...`; frozen
copies/reports are in `private/connector3/installer-{check,write}-tested-*`.
During installation, the audited script was updated in RAM to SHA256
`0ab27f34b54b34ca0f9554e9a3bd12c147e4dfe5aab3a00dec18251400f238c7`:
raw MTD0 reads can vary by a bit because their ROM ECC layout is unqualified.
MTD0 must stay physically read-only; exact identity checks use corrected MTD1–3.
Raw MTD0 is retained for investigation and is never a restore target. The first
attempt refused before erase under the old raw hash check; the corrected script
then passed installation, rollback/readback and reinstall. The direct packer and
builder both require the qualified monitor and matching normal FIT for write
images. Boot itself only runs preflight; writes require an explicit pinned command.
Refreshed USB artifacts passed build, signature/tamper, embedded-source and
content checks: `private/connector3/installer-check/connect3.img` SHA256
`dc131cd4fc9f04833dfd01ca28bc3f4659111c2f52e04be2093469587e6b43be`,
and `private/connector3/installer-write/connect3.img` SHA256
`45fcca78382d3228e01e49bd2ce5906b0e6f19f6923dcb6548a7fd232f499e1a`.
They contain the corrected installer and exported rootfs. Do not label them as
cold-booted solely from the older images' evidence.

Original rollback files are independently verified on USB `galdrun-backup/` and
in `private/connector3/rollback-usb-20261031/`. Manifest pin:
`3ce972d6b4e8c4d081a91002856e423315a4b7b97312b6d8b9d0275ba4b2693e`.
An inconsistent raw read is retained as `mtd0-first-read.bin`. Do not restore
MTD0–MTD3. Keep USB `galdrun-private/` separate from generic exports. No image
copy over SSH should be attempted: the user chose manual copying. Backup reads
and the small settings/script transfers subsequently succeeded over pinned SSH.

COM5 RX/TX is user-authorized. Capture PID 29900 writes
`private/connector3/persistent-console-continue-20261031.log` and accepts the
JSON TX queue `private/connector3/uart-transmit-20261031.json`; its four-hour
limit may expire, so inspect the owned process before relying on it. Older
`persistent-console-20261031.log` is retained. Normal NAND SSH uses the separate
strict file `private/connector3/known_hosts_persistent_20261031`; reuse its key
for the cold-boot test. Local Galdrun server/core remain stopped.

Evidence under `reference/connector3-ssh-archive/` includes
`install-retry-20261031.*`, `rollback-20261031.*`, `install-final-20261031.*`,
`installed-persistent-inputs-20261031.json`, `persistent-first-boot-20261031.json`
and `root-maintenance-20261031.txt`. Physical cold-boot verification passed in
`persistent-cold-boot-20261031.json`, with matching UART/runtime evidence.
The source collector includes package/toolchain licences/sources and the actual
local code snapshot; refresh and verify it after the final code fixes.

Reproduction commands from the repository root in Linux/WSL:

```bash
bash hardware/buildroot/scripts/build-connector3-persistent.sh hardware/buildroot/private/connector3/fit-signing
# Rebuilding a monitor invalidates its hash qualification; use a separate test.
# bash hardware/buildroot/scripts/build-connector3-monitor.sh --production
bash hardware/buildroot/scripts/build-connector3-installer.sh hardware/buildroot/private/connector3/id_ed25519.pub hardware/buildroot/private/connector3/fit-signing
bash hardware/buildroot/scripts/build-connector3-installer.sh hardware/buildroot/private/connector3/id_ed25519.pub hardware/buildroot/private/connector3/fit-signing --write
python3 hardware/buildroot/scripts/source-bundle-connector3.py ~/.cache/raumfeld-buildroot hardware/buildroot/output/connector3-sources
```

## Approved radio and storage USB check — 2026-10-31

The user resumed work. The `15.87.19.p14` exception is implemented: the exact
approved hardware blob is accepted with its unchanged manufacturer notice and
honest device-extraction source record under `usr/share/licenses/connector3-radio/`.
The known licence version mismatch stays recorded, as accepted by the user.
Local-radio builds now run the same OEM-runtime/source checks as generic builds;
they no longer bypass the audit. OEM apps/libraries and the vendor D-Bus bridge
remain excluded. Regression checks cover missing/modified notices, unexpected
radio paths and the continued rejection of vendor runtime software.

The cleaned standalone image was rebuilt with the explicit local-radio command
below. Content checks passed: 22 source packages, 81 ELF files, no saved home
Wi-Fi credentials. Its exported `licenses/` includes the manufacturer notice and
source record. Generic settings remain separate from the private deployment
overlay restoring this board's existing Galdrun identity/network/audio settings.
The private `ram-local/buildroot-source-license.tar.gz` (with SHA256 sidecar)
collects Buildroot legal-info/source archives, the pinned Buildroot archive and
the current local board/scripts/client/shared build inputs, excluding private
device settings and keys. This is build evidence, not yet a complete release
source bundle; legal-info's README records its external-toolchain collection
limitations.

```text
f9ef8e2f3fdb35372e74869b839fa1da9da1baafa2de9ceaba3bb909de70f044  zImage
0196caddb78a01dd9ed1de9c34c953d9f50b32e868341700c205fc77a153f47f  rootfs.cpio.gz
aae6e6c923ab5ff8a41fe02304eef6dba78c195c4b194c6dad25d0ae335455db  rootfs.tar.gz
```

The original beta was reached at **Ethernet `10.0.0.74`**, using its original
trusted host key; WLAN `.58` was initially unreachable. RAM boot of the cleaned
image then passed Ethernet SSH, radio initialization, association, **Wi-Fi-only
SSH at `10.0.0.58` with eth0 down**, a WLAN default route and 5/5 gateway pings
(0% loss, min/avg/max 1.419/2.145/2.510 ms). The existing recovery helper restores
Ethernet after 150 seconds. No server/core was started and no new listening,
audible volume/mute or deep-sleep result is claimed. Hash-bound evidence:
`private/connector3/ram-local/hardware-verification.json` and
`reference/connector3-ssh-archive/wifi-approved-radio-verified-20261031-console.txt`.
The session's receive-only COM5 log is
`private/connector3/approved-radio-20261031.log`. After the storage qualification,
it was archived to `reference/connector3-ssh-archive/approved-radio-and-storage-uart-20261031.log`
and owned capture PID 33496 was stopped, releasing COM5.

The **read-only storage USB cold-boot check** is qualified:

```text
06cbd4dbf235e8f16b729f6da36767bd619dc1393ff4e3686de5529589613786  output/connector3-storage-check/connect3.img
e010da1de1153a9ac786d3980c2424ff2dd6a87963520bca40d3440212541c15  protected storage zImage
```

Reproduce it in Linux/WSL from the repository root:

```bash
bash hardware/buildroot/scripts/build-connector3-storage-check.sh \
  hardware/buildroot/private/connector3/fit-signing
```

The optional signing argument invokes `pack-connector3-storage-usb.py`; omitting
it retains the existing kexec-component build. The packer reuses the audited
diagnostic userspace, source-built OP-TEE and FIT layout. It checks the NAND
controller program/erase guard, every partition's read-only flag, the actual
signed kernel/DTB/monitor and load addresses, signature enforcement and the
12 MiB total limit. A deliberately corrupted signature was rejected.
The original storage kernel exceeded the host FIT loader's conservative 8 MiB
kernel limit; the USB variant omits unused NFS/ext*/FUSE drivers and passes.
The resulting FIT is 8,553,204 bytes, padded to 12,582,912 bytes for USB.
`usb-storage-verification.json` records its exact inputs. No signing key is
packaged. The previously qualified plain USB diagnostic remains unchanged.

The first storage USB attempt (`19dd15e...`) reached the protected NAND driver,
then failed at PID 1: the new packer's initial bus-name replacement also
renamed `spba-bus@30800000`, breaking the `serial0` alias and console creation.
The packer now matches only the entire parent bus node name and checks that
`serial0` resolves to enabled UART1 before signing. The corrected image above
uses signed DTB SHA256
`af7d36784a06fa6ea66323fee5ec371a9aec5dd83d6c5cc29d86b530240a5d59`.
The first failed UART capture is saved privately as
`reference/connector3-ssh-archive/storage-usb-cold-first-failed-20261031.log`.

**Physical cold boot passed on the corrected image.** It reached `/init`,
Ethernet DHCP and key-only SSH at `10.0.0.74`, MAC `50:1e:2d:3b:77:f4`,
100 Mbps/full duplex. UART confirmed the boot and the new key was enrolled in
the separate strict file `private/connector3/known_hosts_storage_usb_cold_20261031`.
All six MTD flags were `0x0`; NAND geometry and BCH8/512 matched; original
environment/constants/FIT hashes matched before and after the reads; every ECC
failure counter remained zero. Explicit read-only UBI attach and UBIFS mount/
unmount passed. USB/FAT32 mounted read-only and its `connect3.img` hash matched
the corrected image above. No original rootfs file was copied or executed.
The old UBI allocation still warns `reserved 25, need 34`; the persistent layout
must leave additional reserve.

Hash-bound evidence is `output/connector3-storage-check/hardware-verification.json`
and `reference/connector3-ssh-archive/storage-usb-cold-qualification-20261031.json`.
The latter directory also holds `storage-cold-{runtime,data,ubi,usb-read}-20261031.txt`
and `storage-usb-cold-qualified-20261031.log`. The board currently remains in
this protected diagnostic; no server/core/client is running. It has no installer
or flash writers and attaches no UBI automatically. Recovery is power-off,
remove USB, power on without Reset. No NAND erase/program or bootloader/
environment/settings modification has occurred.

Still pending: persistent boot/settings qualification, the complete release source bundle,
installer preflight/write/readback/rollback and production monitor qualification.
The following 2026-10-30 sections are historical checkpoints.

### Offline persistent filesystem candidate

`scripts/build-connector3-persistent-rootfs.sh` under `hardware/buildroot/` now
assembles a **private developer filesystem candidate** from the audited local
RAM archive. It rechecks the selected radio and archive hashes, builds Buildroot's
existing `host-mtd` tools if needed, and uses fakeroot/mkfs.ubifs/ubinize with
4096-byte I/O, 4096-byte VID offset and 253952-byte LEBs. No device is contacted.

```bash
bash hardware/buildroot/scripts/build-connector3-persistent-rootfs.sh
python3 hardware/buildroot/scripts/test-connector3-persistent-init.py
```

Output: `private/connector3/persistent-rootfs/`, including `SHA256SUMS` and
`persistent-rootfs-verification.json`:

```text
1a642aab761321dbf56a93cfc724929bad62caba81f99e553ec04903a2957cf6  rootfs.ubi
7173415122c1022d0bfe8d14b8270dd66d5f402b59361d63b9f8845c7e7d8c90  rootfs.ubifs
664287a80b97a2b6093d0c02b8ead9702ce76fe72802c0fae57afed29dac63e2  settings.ubifs
```

Both volumes belong to **MTD5 only**: `RootFS` reserves 768 LEBs (195035136
bytes), `GaldrunSettings` 128 LEBs (32505856 bytes). With the observed six bad/BBT
blocks and two UBI layout blocks, 548 PEBs remain before UBI's operational/
bad-block reserves; neither volume uses autoresize. Factory settings MTD3 is
not part of this image. The verifier checks every EC header and both volume
table copies, volume names/sizes, image hashes and the actual rootfs content.
The 22-package/81-ELF audit passed with the approved radio/notice, no OEM runtime,
no home Wi-Fi credentials, no saved room identity and no SSH host private key.

The candidate's `/init` requires a read-only `ubi0:RootFS` root on MTD5 and
mounts `ubi0:GaldrunSettings` for writes. It seeds `/etc` and client defaults
atomically on first boot, binds the saved `/etc`, and keeps client identity,
audio cache and generated SSH host keys in settings. Host checks passed for an
interrupted initial copy and preservation of existing settings/room identity.
Persisting all `/etc` is a first-install shortcut; default/config migration for
future firmware updates remains to be implemented. This candidate retains the
RAM build's developer SSH public key and key-only policy, so it is not a generic
release or production SSH setup.

This earlier developer candidate has been superseded by the release-default
rootfs/kernel/FIT and check installer described at the top of this document.
NAND write/readback, persistence and rollback remain physically unqualified.

## End of day — 2026-10-30

**Stopped at the user's request. Read [tomorrow's handover](connector3-handover-2026-10-31.md)
first.** The final user decision is to **use the working Marvell hardware blob
15.87.19.p14**, accepting the available licence's version mismatch. Do not keep
searching for a replacement or treat extraction from the device as proof of
Raumfeld authorship. Raumfeld OS/apps/daemons/libraries remain excluded. The
current radio-hash guard and private-build classification need updating for
this explicit exception tomorrow. That exception has not yet been implemented;
no further hardware experiments were started after the stop request.

Final verified state: original beta `2.12-snapshot-7` / `4.1.45`, trusted SSH at
`10.0.0.58` over WLAN. No custom installation. All RAM experiments ended, UART
capture stopped, and local Galdrun/build processes stopped. The detailed notes
below describe earlier checkpoints, **not an active overnight RAM test**.

## Detailed checkpoint — 2026-10-30, clean Wi-Fi qualification

**User requirements:** produce a persistent USB installer comparable to
Connector 2, with **no Raumfeld/OEM root filesystem, applications, daemons or
libraries**. The user explicitly chose **clean, independently sourced and
verified Wi-Fi before installation**; an Ethernet-only first install is not
accepted. No custom NAND installation has taken place. The installed beta
`2.12-snapshot-7` / kernel `4.1.45`, bootloader, environment and constants remain
unchanged. Never reuse the older private `ram-local` payload as a clean release:
its qualified radio firmware was extracted from the original device. **The
later user decision above approves that specific hardware blob; rebuild the
cleaned packaging rather than copying the whole older bundle.**

**Active experiment at this checkpoint:** NXP public firmware **V15.68.7.p154**
has been RAM-booted with the previously qualified source-built audio kernel.
UART reports the exact 843828-byte download and `WLAN FW is active`, but the
SSH readout then proved **initialization fails on command `0xfa`, action
`0x3000`**, at about 15 seconds. `iw dev` is empty. Ethernet/SSH remains working
at 100 Mbps/full duplex. **Wi-Fi is not qualified.** Scanning, association,
DHCP, traffic and reconnect cannot pass without a working interface. No
listening or hardware-volume result is inferred. The user
deferred audible volume/mute qualification earlier; preserve that pending item.

A second RAM boot used the same kernel/rootfs/firmware with only the PCIe DMA
range changed from identity mapping to bus `0..0x1fffffff` -> CPU
`0x80000000..0x9fffffff`. **It failed with the same `0xfa`/`0x3000` timeout and
no wireless interface.** This did not establish a DMA-aperture fix. Its uploaded
DTB hash is `e3ed34e7abc7517c81939271721a55221baa6b56d17d353882d8c37f59d32381`.
The board is currently on that second RAM boot, Ethernet/SSH still working.
Do not promote the test DMA range into the reusable base DT.

Current p154 test files are under
`hardware/buildroot/output/connector3-clean-wifi-p154/`:

```text
f9ef8e2f3fdb35372e74869b839fa1da9da1baafa2de9ceaba3bb909de70f044  zImage
509edfb11dbcfe0d2d41843e6a7d2252e98f92b4fd28194268b8fcd15ad1e9cd  rootfs.cpio.gz
d0a680e4cb66ea19e9395eb277dcc9ce9c03cc0db1ffd1962ab91b16b6c45d21  connector3.dtb (generic)
f7d236e7dafdc0a9a0f3e40b8f6ac0d234c841a1eceea70db130988442814631  connector3.dtb (uploaded MAC overlay)
c0ac6903dbc27b352887da6b871b6e0d38836bddd83ebc27506168396119a12b  kexec
```

The new SSH host key was generated at boot and is enrolled specifically for
this p154 boot in `private/connector3/known_hosts_clean_radio_p154_20261030`.
`reference/connector3-ssh-archive/clean-radio-command.py` uses that file with
strict checking and the existing local diagnostic client key. Ethernet is
reachable at `10.0.0.74`, MAC
`50:1e:2d:3b:77:f4`. Verify the current UART boot and MAC, then use a separate
strict known-hosts file for this experiment. Do not overwrite the beta's or
previous RAM images' trusted host keys. The kernel has no persistent-storage
drivers. The RAM client has generic settings; previous Galdrun settings/identity
are saved privately and must not be mistaken for default release settings.
Local core/server were already stopped; no playback test was started.

For the **currently active DMA-zero boot**, use
`clean-radio-dma-zero-command.py` and
`private/connector3/known_hosts_clean_radio_p154_dma_zero_20261030`, not the
first p154 host-key file. Its state is saved in
`clean-radio-p154-dma-zero-state-20261030.txt`; its hashes are in
`clean-radio-p154-dma-zero-boot-artifacts-20261030.json`.

Receive-only UART capture is running on **COM5, 115200**, PID **35136**, started
with an eight-hour window. Log:
`hardware/buildroot/private/connector3/clean-wifi-qualification-20261030.log`.
Check capture liveness rather than assuming it survived a long gap. Earlier
capture PID 39016 was intentionally replaced; its log remains saved.

### Clean-image build and firmware provenance

`scripts/connector3_content.py` under `hardware/buildroot/` checks the actual
unpacked image and requires a Buildroot source/license manifest. It rejects
known OEM paths/libraries/daemons, the vendor-dependent
`galdrun-connector3-buttons` bridge, vendor package/source URLs and the known
device-extracted radio hash. These guards supplement source-build/provenance
review; a filename scan alone is not proof of arbitrary binary ownership.
Galdrun-owned legacy `raumfeld-network` helper names are also used on Connector
2 and are not OEM runtime code.

The standalone RAM post-build no longer packages that D-Bus bridge and removes
stale cached copies. `prepare-connector3-vendor-ram.py` compiles/uploads it only
when that explicit historical vendor-kernel test is invoked. The standalone
image uses Galdrun's direct MCU UART service instead. Both diagnostic and
generic RAM verifiers now run the content guards. Explicit private/device-radio
RAM builds are marked ineligible for the clean installer.

The freshly rebuilt **generic** RAM image in `output/connector3-ram/` passed:
22 source packages, 81 ELF files, no OEM runtime bridge and no saved home Wi-Fi
credentials. It uses upstream `linux-firmware` radio bytes, not the device blob:

```text
573f5cb44db54e3f06f0cf5baf0b7146bd1e40ee69785ad4bbc0012129f56dc9  rootfs.cpio.gz
0a893270b75cd328f4055bbe8cd83ffda159aba63a18261980445c7b837094d0  rootfs.tar.gz
cf4f51f41bd7ef4d7fe65fb76b8a2a0897bc70a0742bc4aea13d93b03fffd03a  upstream default radio
```

Its default radio previously timed out on command `0xfa`; do not claim generic
Wi-Fi is qualified. The earlier working **device-extracted** radio is
`b2c5e7f4f88b061b92be8113ddd5ec688da94729c3a5d07bec9e334335499538`
(15.87.19.p14), kept privately for comparison only. A negative check proved that
the clean-image guard rejects those exact bytes.

Three different candidates were downloaded directly from immutable commits in
[NXP's firmware repository](https://github.com/NXP/mwifiex-firmware), with their
`LICENCE.Marvell`, `WHENCE` entry and source manifest retained:

| Candidate | NXP commit | Firmware SHA256 |
| --- | --- | --- |
| p154, 843828 bytes; active RAM test | `5446916b53de395245d89400dea566055ec4502c` | `749524a74f33fb2b0cb96ca53996c3222ceb3ba5268d2ab383df5c90fb14d808` |
| p119, 836540 bytes; not tested | `11db1311bff6fed84d11b03fbfb142209c1239ab` | `e6a1117d1aa6a5ae79fe8c4d8576507a1dcc737181b327767859a01930d668d4` |
| WHENCE says p53, 816772 bytes; not tested | `a96efa0b60ca46acafa03960f45f84b96b12a73c` | `45996004293e0d013c2c95973384bc470c9bd38f4a81d8a728713fce8cedf7e0` |

Sources and manifests are in ignored
`downloads/connector3-upstream-radio/<commit>/`. Older inspected NXP i.MX
firmware release trees contained no 8897 candidate; do not invent an upstream
source for the device-extracted bytes. The p154 RAM image was built from the
audited generic tar, replacing only the radio and adding its license/source
records. Its complete CPIO audit passed, including the source-built client hash
and console node. A first packing attempt lacked `/dev/console` because
Buildroot adds it only to CPIO, not tar; that was caught and fixed **before
booting** with a fakeroot-created character device, major/minor 5/1.

### Storage and USB results already verified

The signed USB diagnostic **cold-booted successfully with Ethernet DHCP and
key-only SSH** at `10.0.0.74`, 100 Mbps/full duplex. Its hash is
`1e117314f90c1692df5c9f274ba34f3e608aac2ca66c54d9c57592bdf188bdb2`.
It contains eight source packages, 27 ELF files and no hardware firmware blobs
inside its root filesystem. The separate OP-TEE loadable is built from source.
Source/license evidence is in `output/connector3-diagnostic/licenses/` and the
bound hardware report is `hardware-verification.json`. A normal software reboot
returned to the original beta; the old SSH transport may time out during reboot
even when UART shows successful recovery.

The source-built read-only storage profile is
`board/connector3/storage-check/`, built with
`bash hardware/buildroot/scripts/build-connector3-storage-check.sh` after the
audited diagnostic build. It reuses the diagnostic userspace and a separate
cached kernel clone, not any vendor root filesystem. **All six NAND partitions
are read-only**, and `readonly-nand.patch` rejects SEQIN/RNDIN/PAGEPROG/
CACHEDPROG/ERASE1/ERASE2 commands at the GPMI controller entry point, including
internal BBT writes. Do not test this guard by issuing destructive commands.
`fsl,use-minimum-ecc` produces the required BCH8/512 layout on this NAND.

The original kernel and the new protected kernel agree:

| Item | Verified value |
| --- | --- |
| NAND | Toshiba TC58NVG2S0H, 512 MiB SLC |
| Page / OOB / eraseblock | 4096 / 256 / 262144 bytes |
| ECC | 8 bits per 512 bytes |
| Partitions | 8 MiB bootloader; 512 KiB env; 512 KiB constants; 128 MiB settings; 12 MiB FIT; 363 MiB rootfs |
| Protected MTD flags | `0x0` for all six partitions |
| UBI | VID offset 4096; data offset 8192; LEB 253952 |
| Bad PEBs | 6: two bad blocks plus four BBT-reserved blocks |
| Readback | Original env/constants/FIT SHA256 match under the new kernel; zero uncorrectable ECC errors |

`attach-readonly.c` is a small source-built reader helper; it refuses attaching
MTD5 unless geometry matches and its writeable flag is clear. UBI attached with
`ro_mode=1`; the original UBIFS root mounted **read-only**, then unmounted.
No original files were copied into an image or executed. An initial diagnostic
script stopped on missing `stat` after the successful mount; the subsequent
cleanup verified the read-only mount, unmounted it and rechecked hashes/ECC.
Modern UBI warns `reserved 25, need 34` for the old volume allocation: leave
adequate bad-block reserve when creating the new UBI layout. Do not copy the
vendor UBI/rootfs image as a workaround.

Original env/constants/FIT reference backups are private under
`private/connector3/storage-reference-20261030/`, with a manifest. They are
rollback/reference data, **never image inputs**. `fw_printenv` reported a bad CRC
using its installed configuration; it was read-only and no environment repair
was attempted. Boot arguments and MTD sysfs supply the verified layout.

The same protected kernel was extended with USB OTG1 host, GPIO1_5 VBUS, SCSI
storage and FAT32. It read the user's 16 GB Verbatim stick, mounted it `ro`,
hashed `connect3.img` to the qualified USB image hash, and unmounted it. NAND
hashes/ECC stayed unchanged. These storage/USB tests were **kexec RAM tests**;
they do not yet qualify storage cold boot, erase/program or a persistent install.

```text
787fab9557bd749853646555627683a8a8decf0370e04a02ce2446df73a79d71  initial protected NAND zImage
03be47997fb47136184bb5542020474df3d350c9fde8c35d6e03641d334acb9b  protected NAND + USB zImage
0dadd010a9ba6c486126c270d4c48bf4ed19bbf27665dafbbe96346f31b4cec8  protected NAND + USB generic DTB
```

The storage profile's frozen diagnostic archive inherited an outdated banner
claiming no storage drivers. Its actual kernel, MTD flags and controller guard
are checked explicitly. The diagnostic source banner has now been corrected to
`no flash installer`; the qualified USB binary itself was not silently rebuilt.

### Evidence, next work and recovery

Ignored evidence/helpers under `reference/connector3-ssh-archive/`:

- `usb-cold-boot-rmii-fixed-qualification-20261030.json` and matching runtime/UART logs;
- `vendor-storage-inventory-20261030.txt`, `storage-ro-qualification-20261030.json`,
  `storage-ro-ubi-finished-20261030.txt`, `storage-usb-ro-read-20261030.txt`;
- `clean-radio-candidate-sources-20261030.json`, `clean-radio-p154-boot-artifacts-20261030.json`,
  `clean-radio-p154-initial-state-20261030.txt` (the actual `0xfa` failure and empty wireless interface list);
- `pack-clean-radio.sh`, `audit-clean-radio-candidate.py`, `boot-clean-radio.py`;
- `usb-diagnostic-command.py`, `storage-command.py`, `storage-usb-command.py`
  use separate strict known-hosts files for their respective boots. Their keys
  do not automatically trust the current p154 boot;
- `storage-ro-first-build-20261030/` preserves the initial qualified protected
  kernel/DT/report; `output/connector3-storage-check/` now holds the USB variant.

Immediate next step: compare the first-command DMA/IRQ/firmware behavior behind
the common `0xfa` failure, keeping Ethernet recovery available. The DMA-zero
experiment already failed and must not be presented as a fix.
The other independently sourced firmware candidates remain untested.
Do not fall back to the extracted radio for the requested clean installer.
Preserve the existing client identity/settings from private backups when
restoring the normal RAM client. Current active p154 RAM boot has not received
an audible playback confirmation.

Status as of 2026-10-30; the installer has since been qualified, see
[Remaining work](#remaining-work-and-retest-updated-2026-11-08).
Still required before a permanent installer: clean Wi-Fi qualification;
standalone persistent rootfs/settings; source/license bundle; signed FIT and
USB payload assembly; cold boot with storage; preflight/check mode;
erase/program/readback and rollback qualification. The source-built OP-TEE
diagnostic printed `No DTB`, an initcall failure and a zero-seed warning on
cold boot. Its handoff works, but service/entropy setup remains unqualified for
production. Upstream RNGB support in this pinned source defines only i.MX6
bases, not i.MX7: do not blindly enable it or invent an RNG address. No secure
monitor configuration change was made during that investigation.

For normal recovery, reboot the RAM image normally, or disconnect power,
remove the USB stick and power on **without Reset**. Beta returns on WLAN
`10.0.0.58` with its original trusted host key; it can take roughly a minute.
Holding Reset with an install image is a different operation. No writable
Connector 3 installer has been created or run. Preserve all existing dirty
workspace changes; no commit/reset was requested.

## USB installer preparation — 2026-10-30

**A persistent Galdrun overwrite installer is not ready.** The current working
image boots through kexec; its compressed root filesystem alone is about 15 MB.
The factory bootloader loads at most 12 MiB from USB and the installed FIT
partition has the same limit. A persistent build needs a separate root filesystem,
NAND geometry/ECC qualification, settings persistence, installation readback and
cold-boot/rollback testing. Connector 2's unsigned image and partition layout
cannot be reused. No NAND or bootloader writes were performed for this step.

The first signed USB check **cold-booted Linux 6.12.112 and reached `/init` and
the UART shell** on this board. Ethernet failed: `MDIO device at address 0 is
missing`, then `Unable to connect to phy`. The diagnostic profile lacked the
working RAM kernel's `0001-imx7d-streamer-rmii-reference-clock.patch`; generic
i.MX7 initialization cleared the ENET2 reference-clock output direction.
The diagnostic now reuses that exact patch through `BR2_LINUX_KERNEL_PATCH`.
The verifier refuses an unpatched kernel; a negative regression check passed.

The rebuilt **RAM-only USB boot check** is available at
`hardware/buildroot/output/connector3-diagnostic/connect3.img`:

```text
1e117314f90c1692df5c9f274ba34f3e608aac2ca66c54d9c57592bdf188bdb2  connect3.img
```

The signed FIT is 8,717,448 bytes, padded to 12,582,912 bytes for the USB file.
It incorporates the Ethernet IPG/reference-clock consumers, MDIO reset sequence,
carrier/PHY GPIO levels and disabled CAAM block verified during the RAM-client
bring-up, plus the working early UART console. Host verification passed:
RSA4096 signature, FIT size, actual signed DTB, Ethernet clocks/reset, disabled
CAAM, the RMII clock-direction patch, key-only SSH, absence of host private keys
and disabled storage drivers. The control DT requires the RSA4096 configuration
signature; a deliberately corrupted signature was rejected by `fit_check_sign`.
The signing files stay in the ignored private directory and are not packaged.
This build contains no Galdrun client, audio test or flash installer.

**USB cold boot, Ethernet DHCP and key-only SSH passed on this rebuilt image.**
The user replaced the earlier `connect3.img` (SHA256
`c4625692f2a6a02b1f560f5fb556838a494c03303c2d7771110567e14981c9b5`)
on the stick with this rebuild. To repeat the check, copy only this `connect3.img` into
the root of a FAT32 stick, insert it with power disconnected, hold Reset while
connecting power and keep holding Reset for 10 seconds. Ethernet DHCP hostname
is `connector3-diag`; the image accepts the existing local diagnostic SSH public
key. Capture COM5 at 115200 during this check. Linux cannot access persistent
storage in this profile. To return to the installed beta, disconnect power,
remove the stick and power up normally without Reset. Earlier failed USB trials
do not qualify this newly built image. A successful Ethernet/SSH cold boot is the
next prerequisite for the persistent installer, not proof that NAND installation works.

First-boot evidence is in ignored
`hardware/buildroot/reference/connector3-ssh-archive/usb-cold-boot-first-20261030.{log,json}`.
The monitor handed off to Linux but printed `No DTB`, an initcall failure and
`Warning: seeding RNG with zeroes`; OP-TEE service/entropy initialization remains
unqualified for a production image. This does not establish a defect in Linux's
separate SSH key generation. Keep the diagnostic separate from a release.

Rebuild with `hardware/buildroot/scripts/build-connector3-diagnostic.sh`; see
[the diagnostic build procedure](raumfeld/connector3.md#build-and-checks).
The later clean-image/storage/Wi-Fi checkpoint above supersedes the runtime
state at this earlier USB preparation stage. The qualified USB diagnostic file
remains unchanged; it is not a writable installer.

## Hardware clock, room volume and suspend port — 2026-10-30

**Final runtime verified:** after the user's normal power cycle, beta returned
over Wi-Fi and the final normal RAM image booted successfully. It is running
at **10.0.0.74 over Ethernet (100 Mbps/full duplex)**, with the normal network
supervisor managing the wired default route; WLAN is down while Ethernet is
preferred. Saved WLAN settings remain intact. CPU speed restored to **792 MHz**.
The failed peripheral-PLL suspend variant was rolled back. The live DT has no
experimental suspend property, `/sys/power/mem_sleep` is `[s2idle]`, and the
client reports **`deepSleep:false`**. Current verified base hashes:

```text
f9ef8e2f3fdb35372e74869b839fa1da9da1baafa2de9ceaba3bb909de70f044  zImage
9b95cf075645fe14d7fb15ec16528e11e4fcbbac1b992e90c9960dea655e5240  rootfs.cpio.gz
d0a680e4cb66ea19e9395eb277dcc9ce9c03cc0db1ffd1962ab91b16b6c45d21  connector3.dtb
```

The stock `imx-s810.c` implements a real **-500..500 ppm** fractional audio
PLL trim; positive values slow the DAC. The RAM machine driver now exposes
the same `Drift compensator` control and the board file opts into Galdrun's
existing hardware-clock path. A board-scoped clock patch permits changing the
PLL while its post-dividers are prepared; the dividers stay fixed during trim.
All eight native rates, repeated 44.1/48 kHz switching, and live +/-500/100/0
ppm writes passed with the PCM RUNNING and exact PLL rate readback.
Repeat with `hardware/buildroot/scripts/test-connector3-audio.sh` over SSH.

The stock kernel exposes no DAC playback-volume mixer. The verified MCU UART
service provides Output Level (0..100), mute and audio power. `AlsaMixer.cpp`
now connects that service to the existing room hardware-volume interface for
`hw:CARD=Connector3,DEV=0`; `Connector3Mcu.cpp` also serves the existing locked
DAC page. Real MATP volume/mute changes and readback passed with streamed
44.1 kHz music, zero underruns and hardware clock correction selected. Raw MCU
level has no dB calibration; the exact attenuation stage and audible level
curve have not been qualified. The CPU still supplies I2S data and clocks;
MCU control ownership does not establish the MCU-to-DAC physical wiring.

**Listening/test status:** the user confirmed that **both RCA channels play**
on the final image. **Audible hardware volume and mute effects still need a
listening test; the user explicitly deferred that qualification.** The longer
67 -> 10 -> 67 comparison completed with matching MCU readback, but no audible
volume result was confirmed. Do not describe attenuation or mute as audibly
verified. Output Level is restored to **67**, unmuted. Final streamed `Bloke`
(existing queue item 730, 44.1 kHz stereo S16_LE) has hardware volume and hardware
clock paths active, with **zero underruns and zero recoveries** at the final
check. All eight native rates and live trim passed again on this final image.

`connector3-pm.c` and `connector3-suspend.S` port the stock CPU-off/DDR
self-refresh path using reserved OCRAM, retaining the peripheral domain.
The private diagnostic DT opts in with `galdrun,experimental-suspend` on `/`;
the reusable base DT does not. RTC wake passed repeatedly, including explicit
`CPU-off resume=1` evidence. Retaining this board's PCIe link across noirq
suspend fixed the observed radio reinitialization failure; WLAN reconnects
after CPU-off resume. **Ethernet magic-packet wake is still under investigation;
Deep Sleep remains hidden in the appliance UI.** The explicit hardware
diagnostic is `hardware/buildroot/scripts/test-connector3-suspend.sh`.

Ethernet is now **100 Mbps/full duplex at 10.0.0.74** after the user's cable/
port change. A matching 102-byte magic packet was received specifically on
`eth0` UDP 9. WOL arm/readback works, but tests so far woke through the RTC
fallback (IRQ 36), not Ethernet. The MAC's magic/sleep flags and wake mask were
correct; its magic interrupt was not recorded during sleep. Qualification
found no working Ethernet wake configuration. Keeping peripheral PLLs outside
the stock suspend override sequence also prevented RTC resume and required a
normal power cycle; that variant was rolled back. No NAND or U-Boot writes.

All six rebuilt Linux client CTest suites passed (53.44 s), including the MCU
room-volume adapter check. ARM client and RAM-image build/verifier passed;
RAM startup and local/generic Wi-Fi firmware selection regressions passed.
Runtime evidence is under ignored `hardware/buildroot/reference/connector3-ssh-archive/`:
`hardware-controls-native-trim-20261030.txt`, `hardware-controls-room-volume-20261030.json`,
`hardware-controls-cpu-off-rtc-wifi-20261030.txt`, `hardware-controls-fec-no-magic-20261030.txt`
and `hardware-controls-magic-packet-delivery.txt`. The RTC/CPU-off evidence is
from diagnostic builds with the explicit private DT property; it does not
qualify deep sleep on a newly rebuilt base image.

Final-image evidence is `hardware-controls-final-verification.json`,
`hardware-controls-final-runtime-20261030.txt`,
`hardware-controls-final-native-trim-20261030.txt`,
`hardware-controls-room-volume-20261030.json` and
`wifi-hardware-controls-final-recovered-20261030-artifacts.json`. The final
report checks the upload's kernel hash, live client/release hash, MCU helper
and board-file hashes against the packaged rootfs, CPU speed, PCM, hardware
actuators and disabled Deep Sleep. UART capture is
`hardware/buildroot/private/connector3/hardware-controls-final-recovered-20261030.log`.
The installed beta, NAND image and U-Boot remain unchanged. Local core/server
are running with the existing configurations; no queue entries were added or
removed and no persistent room-volume preference was changed.

## Earlier checkpoint — 2026-10-30 CPU, RCA playback and hardware controls

**CPU follow-up implemented and verified; Deep Sleep remains open:** the new
CPU-enabled RAM image is running at **10.0.0.58 over WLAN**, with **792 MHz**
saved in `/etc/galdrun-cpu.conf` and a measured **1.0 V** CPU rail. Both the
status clock and CPU selector work. Actual 792/996 MHz save/readback, usage
clock display, manual standby/wake and capability gating passed at **1200/320
px**, on both the diagnostic boot and final base-image reload. The saved
792 MHz setting restored after the RAM-to-RAM reload. All eight native audio
rates and repeated 44.1 → 48 → 44.1 kHz switching passed on the final image.
Real streamed `Bloke` (Republica), native 44.1 kHz stereo S16_LE, passed at
792 MHz with advancing hardware pointers and zero underruns before that reload.
The new image has not received a fresh user listening confirmation.
Final runtime evidence is `reference/connector3-ssh-archive/cpu-power-verification.json`
and `cpu-final-client-status.json`. A later check after the disruptive native/
standby tests found an empty buffer with accumulated underruns. A graceful
client restart and explicit existing queue item 730 / `fromStart:true` restored
44.1 kHz music at 792 MHz with a filled buffer and fresh zero-underrun counters.
Do not treat the earlier counters or this recovery as sustained-playback
qualification; that remains open. No hardware wake test was run.

Root cause: the earlier bring-up kernel explicitly disabled cpufreq/suspend
and its board file omitted `cpuFrequency`. The fix enables mainline i.MX
speed-grade/cpufreq support, connects the stock I2C4 pins and AXP152 DCDC4 CPU
supply, and adds a small regulator patch using standard regmap voltage ops.
Other PMIC rails, enable bits and switching frequency remain untouched. Only
normal 792/996 MHz are exposed; optional 1.2 GHz overdrive is excluded.

**Do not enable or claim Deep Sleep yet.** Even with `CONFIG_SUSPEND=y`,
`/sys/power/mem_sleep` contains only `[s2idle]`, with no `deep` state. An
optional private PSCI probe returned `0xffffffff` for PSCI_VERSION (Linux
misprints this as `65535.65535`). The running final base DT has **no PSCI
node**; the probe was removed by a successful RAM-to-RAM kexec. Deep sleep
requires usable secure firmware or a mainline port of the stock NXP
OCRAM/GPC/DDR suspend implementation. The published stock `pm-imx7.c` and
`imx7-cpufreq.c` were extracted under ignored `reference/connector3/` for
investigation. No Connector 3 suspend helper is installed; the UI/API correctly
report `deepSleep:false`. Existing manual/automatic audio standby stays available.

**Historical Ethernet state:** the earlier cable had no carrier. The user has
since requested wake testing and replaced the cable/port; the current link and
wake qualification status are in the hardware-controls checkpoint above.

Current base artifacts (the private overlay preserves network/client/DAC/CPU
settings; no NAND, U-Boot or beta changes):

```text
eadea62e72a66291691083687b0885f1a9ce5958bccac9e73e46881c6de4e9d7  zImage
83478c42fe54a7572e6826cfb5b8be43aa7257f73317c4ca92af6a4ef32a1029  rootfs.cpio.gz
d316e300077ab20851d800c30601b94b8564652cda62bd864e2377e9abd9209a  connector3.dtb
```

Build/artifact verifier passed. Runtime evidence under ignored
`reference/connector3-ssh-archive/`: `cpu-power-before.txt`,
`cpu-power-check.txt`, `cpu-power-792mhz.txt`, `cpu-music-792mhz.txt`,
`cpu-final-ethernet.txt`, `cpu-final-native-rates-20261030.txt`, and
`wifi-cpu-final-ram-reload-20261030-{artifacts.json,console.txt}`.
UART captures are `private/connector3/cpu-power-20261030.log` and
`cpu-final-ram-reload-20261030.log`. Repeat the browser check explicitly with
`node client/tests/test_connector3_cpu_power_web.cjs http://10.0.0.58:4720/`;
it changes/restores CPU speed and standby. Run it after, not during, the native
rate test, which temporarily stops the client.

Local core/server were restarted hidden using the existing `.run` configs.
They must run outside the restricted process sandbox: otherwise provider token
and AI settings reads fail with access denied and Tidal appears unauthorized.
Restarting with normal host permissions restored the existing login; no new
authentication was needed. Playback uses existing queue item 730 with explicit
`fromStart:true` after a stack restart. No queue entries were added or removed.

**Advanced WLAN follow-up complete:** shared Advanced Wi-Fi controls now
include a 16 px gap below the summary. Managed Linux clients retain country/
password-clear settings; ESP32 gains validated country persistence, SDK startup
application and explicit password clearing. Unsupported OS-managed clients hide
the section. Both ESP32 board builds, Linux/ARM builds, the RAM image verifier
and all five Linux CTest suites (53.48 s) passed. Browser checks covered managed
Linux, unsupported clients, and a mocked ESP32 backend at desktop/mobile widths,
including country/automatic and password-clear save payloads. Live WLAN settings
were not changed; ESP32 hardware application is not yet physically qualified.
The updated client is deployed to the existing Connector 3 RAM runtime.
On restarting the local stack, the saved position for current queue item 730
was 411999 ms, beyond that source's length (`OffsetOutOfRange`). Normal resume
failed; explicitly selecting `item:730` with `fromStart:true` reset its offset
to zero and restored playback. Feature verification is recorded in ignored
`reference/connector3-ssh-archive/advanced-wifi-verification.json`.
No queue entries or network settings were changed.

**DAC action alignment follow-up complete:** the shared `client-settings.html` now uses
the existing right-aligned, wrapping `form-actions` class for Reload/Restore.
This markup is shared by every client WebGui. Client/RAM-image builds and artifact
verification passed. The updated client is applied to the running RAM session;
English/German browser checks at 1200/320 px passed right alignment and wrapping
without overflow. Screenshots: `private/connector3/dac-actions-<width>-<language>.png`.
The rebuilt rootfs has not been booted again; audio behavior is unchanged.

**DAC-lock follow-up complete:** Output Level and Output Switch are now visible
but locked in the live WebGui. Both MCU controls have `readOnly:true`; inputs
and reset are disabled, `setDac` is rejected, and API reset preserves the current
hardware values. Saved firmware settings still restore internally. Desktop/mobile
checks at 1200/320 px passed metadata, disabled controls, exclusion from saves,
direct-write rejection, reset and reload. All five rebuilt Linux CTest suites
passed again (53.05 s). Linux/ARM builds and the updated RAM-image artifact
verifier passed. The updated client was hash-verified and applied to the existing
RAM runtime; **the rebuilt rootfs itself has not been booted again**.

The earlier DAC/Advanced-Wi-Fi-only `rootfs.cpio.gz` hash was
`4c15a88e97b53e6ca22f50436ba407ade1effeb1622c48e1bb985da25f67189f`
(superseded by the CPU-enabled build above).
`hardware-verification.previous.json` preserves the playback-qualified prior
image described below. Current build checks remain in `ram-verification.json`;
do not run the old `record-rca-verification.py` against these new base artifacts
without updating its boot-attempt evidence and actually booting that image.
Client patch evidence: `reference/connector3-ssh-archive/rca-dac-lock-runtime.json`;
screenshots: `private/connector3/rca-locked-controls-{1200,320}.png`.

**Earlier RCA-qualified runtime (superseded by the CPU build above):** the rebuilt **Linux 6.12.112 RAM image** ran
at **10.0.0.58 over WLAN**, with the Galdrun client, automatic MCU audio wake,
and hardware DAC settings enabled. Local core and .NET server are running hidden
with the existing `scripts/.run/config/` configs and playback store. Connector 3
is `c170ac6d4af8eddd`, zone `zone-d57b26ea`. Music was started from the existing
queue (`For Love`, Lush, native 44.1 kHz stereo S16_LE). **The user confirmed
clean music on both RCA/chinch channels on this final artifact.** The user
previously confirmed both RCA channels with a direct 48 kHz tone after MCU wake.
NAND, U-Boot and installed beta remain unchanged; this is still a RAM image.

**Final-image verification passed:** all eight advertised native rates with
RUNNING and advancing hardware pointers, including 44.1 → 48 → 44.1 kHz;
real MATP music playback with a correctly scheduled start in **301 ms**, advancing
hardware pointers and **zero underruns**; WLAN routing and SSH; live client,
MCU helper and board-file hashes matching the built artifacts; no diagnostic
preload. The DAC page passed real desktop/mobile checks at 1200/320 px, hardware
volume/mute write and readback, restore-initial-settings, and rejection of
invalid ranges, stale card identity and unsupported DSP controls. Hardware
settings were restored to **Output Level 67, Output Switch 1 (unmuted)**.
The settings and baseline also survived the private-overlay RAM reload.

Playback-qualified base artifacts before the DAC-lock follow-up (current built
artifacts are listed in `hardware/buildroot/private/connector3/ram-local/SHA256SUMS`):

```text
92f0e4a57dd2e7192a1c8f720ed52bed930a62b3459af16c5750696f391046c1  zImage
a1d1253ac09ce8b53f8a2bc1a012536719838457852974ed04b5e8f1995c2b56  rootfs.cpio.gz
e61f4a07afaf15b7861246a526132d2deb27ff9c83013d7035f6c8e98a2a771c  connector3.dtb
```

`SHA256SUMS` also covers `rootfs.tar.gz` and `kexec`. The separate, hash-bound
`hardware-verification.previous.json` records successful boot, rates, streamed music,
WebGui and hardware controls; **`audible_rca_music_verified:true` records the
user's listening confirmation**. The build-only `ram-verification.json` deliberately keeps
`hardware_boot_verified:false` / `audio_verified:false`; do not change its scope.
Exact private DTB/initramfs upload hashes are in
`reference/connector3-ssh-archive/wifi-rca-final-image-20261030-artifacts.json`.

**Fixed analog silence:** ALSA RUNNING did not power the carrier DAC. The MCU
was in power **2 (Standby)** with mute **1**. Verified vendor enumeration and
actual replies establish Set/Get/Notify types 0/1/2; PowerState `0x0050`
(0 On, 1 Suspend, 2 Standby), Mute `0x0010`, Volume `0x0011`. Native
`board/connector3/ram/mcu-buttons.cpp` now sets On/unmuted and verifies readback
at startup, then owns the root-only `/run/galdrun-connector3-mcu.sock` for audio
requests while retaining touch-button handling. Requests drain UART TX and wait
100 ms between commands: immediate back-to-back GETs caused MCU ACK status 2
(out of memory). Mute ramps asynchronously, so `setAudio` waits up to two seconds
for applied-state GET readback, rather than treating ACK as completion.
Startup on the final image confirmed `MCU audio power On: 1; unmuted: 1`.
Hardware ID is `0x00000600`, MCU firmware `0x000417b8`, input source `0x100`.

**Fixed playback timing:** this ARM ALSA combination returned elapsed audio time
from the driver timestamp getter, while the status timestamp was correctly
monotonic. A diagnostic showed CPU/status ~1818 s but driver/audio ~0.4 s;
this caused repeated `cannot start timeline 0 ns: the start is 98 s away`.
`client/src/audio/linux/AlsaBackend.cpp` now accepts the driver timestamp only
within one hardware buffer of status time, otherwise using status time. The
final client reports `clock.quality:estimated` with the correct monotonic epoch
and schedules playback normally. The ARM client dynamically links the image's
ALSA 1.2.13; its cross-toolchain headers use 1.2.4. Temporary diagnostic
`LD_PRELOAD=/run/alsa-stamp-trace.so` is **absent from the final runtime/image**.

**Hardware WebGui controls:** `AlsaDacSettings.cpp` reuses the existing
`getDac`/`setDac`/`resetDac` page, validation, rollback and card-specific storage
for the MCU's Output Level (0..100) and Output Switch. Board capabilities are
`dacControls`, `selectedCardDacControls`, `mcuAudioControls`; init waits for the
MCU socket. Settings are `/etc/galdrun-dac.json.Connector3`, initial baseline is
that path plus `.defaults`. English/German hints distinguish hardware output
level from the room's software volume. SampleRate, AudioMode, balance and
3BandEq queries were rejected by this MCU; do not expose soundbar DSP commands
or Connector 2's CS4271 controls. The vendor `*-alsa.xml` files configure its
software EQ/routing chain, rather than describing these hardware controls.

**Checks completed:** Linux and ARM client builds; all five freshly rebuilt
Linux CTest suites (53.47 s), including the new elapsed-timestamp regression;
native and ARM-emulated MCU self-tests, including delayed mute readback and
rejected commands; RAM init regression; final image build/artifact verifier;
final-image hardware rates and real WebGui/API checks. COM5 captured **30829
bytes** including beta recovery, final kernel startup and WLAN initialization:
`private/connector3/com5-rca-final-image-20261030.{bin,log}`. Keep RXD/GND wiring.

**Evidence/helpers (ignored, relative to `hardware/buildroot/`):** final rate,
music and client-status evidence are
`reference/connector3-ssh-archive/rca-final-{native-rates,music-runtime,client-status}-20261030.*`.
`record-rca-verification.py` checks live hashes/state and writes the hardware
manifest (it initializes audible confirmation to pending; update that field
only after the user confirms). `test-rca-controls.cjs` exercises the actual page;
screenshots are `private/connector3/rca-controls-{1200,320}.png`.
`ram-command.py` accepts `CONNECTOR3_HOST=10.0.0.58` with strict host-key alias .74.

To load another build, normally return to beta with
`wifi-ram-test.py <attempt> --return-vendor --wifi-only`, then use
`wifi-ram-test.py <attempt> --boot --local-image --wifi-boot`. This private helper
preserves network/client/DAC settings and the initial DAC baseline. `--wifi-boot`
uses `ETH_INTERFACE=wifi-test-no-ethernet` only in the private board overlay,
avoiding mainline's false Ethernet carrier/preference, and waits for SSH at .58.
Capture COM5 before reboot/loading. Rebuild with the existing two-argument local
Wi-Fi firmware command below. WSL/device access needs execution-tool escalation;
some automatic reviews timed out, and the permitted single retries succeeded.
Never print network configs, keys or provider secrets. No commit was requested.

**This playback/WebGui task is complete.** The device is left running the final
RAM image with music playing, hardware level 67 and output enabled. Cold boot,
persistent installation, optical output and long-running/grouped playback remain separate
qualification tasks. This checkpoint supersedes current-runtime/next-action
statements in the older dated history below.

**Resume checkpoint (2026-10-30, after the session limit):** SSH currently
confirms the installed **beta 2.12-snapshot-7 / Linux 4.1.45 at 10.0.0.58**.
Ethernet .74 is unreachable. No power cycle or new RAM load was requested in
this resumed check. The previous tool process IDs have expired. Source changes
are already present in existing commit `b9a3717`; the working tree was clean
before this handoff update. Do not discard that commit or rebuild older code.

The **latest native audio fix completed its build and artifact verifier**.
It releases private clock references before retuning the PLL, addressing the
earlier EBUSY. Its RAM load was uploaded, read back and hashed; COM5 captured
kernel/userspace startup in `private/connector3/com5-native-audio-rate-gate.log`.
There is **no completed native-rate playback test or audible RCA verification
for that revision**. The device is now on beta; do not describe it as currently
running the custom image or infer that playback passed from the UART log.

Latest local build: `hardware/buildroot/private/connector3/ram-local/`:

```text
92f0e4a57dd2e7192a1c8f720ed52bed930a62b3459af16c5750696f391046c1  zImage
4ea49bea4bc7e2c38dd8d62da27fae99031e07fc2e60e47daafa4ef88338bfed  rootfs.cpio.gz
e61f4a07afaf15b7861246a526132d2deb27ff9c83013d7035f6c8e98a2a771c  connector3.dtb
```

The uploaded private overlay hashes are in
`reference/connector3-ssh-archive/wifi-native-audio-rate-gate-artifacts.json`.
Keep the build-time report's `hardware_boot_verified:false` and
`audio_verified:false` separate from the earlier WLAN hardware report.

**Next action:** retry beta Ethernet using the existing `ethernet-retry.py`,
then load this completed local build with `wifi-ram-test.py <new-attempt>
--boot --local-image` (capture COM5 first). Avoid `--wifi-loader`: the earlier
attempt with Ethernet down did not regain access. Once RAM SSH at .74 is
verified, execute `hardware/buildroot/scripts/test-connector3-audio.sh` on the
device using `reference/connector3-ssh-archive/ram-command.py`. It bounds each
silent ALSA test, checks advancing hardware pointers at all advertised rates,
tests 44.1/48/44.1 switching and restores the client. Then resume the user's
existing Connector 3 queue and inspect MATP readiness/ALSA state; the user is
testing **RCA**, not optical. Record a new hash-bound hardware manifest only
after the actual checks pass. The earlier failed native-rate log is not a
result for this latest revision. NAND/U-Boot remain unchanged.

**Latest findings (2026-10-29): WLAN works under our source-built Linux
6.12.112**, using this device's radio firmware and the corrected Wi-Fi power
sequence. SSH over Wi-Fi, DHCP, routing and five gateway pings with zero loss
were verified with Ethernet administratively down. COM5 receives the early
UART1 console. The final clean rebuild has passed artifact verification and
the same WLAN-only hardware retest. A later audio-fix RAM load did not regain
SSH; the user power-cycled it and beta SSH is verified again at .58. The installed
**2.12-snapshot-7 / 4.1.45** beta remains unchanged. See the
[session handoff](#wlan-fix-and-session-handoff-2026-10-29) before another test.
Earlier runtime descriptions below refer to their dated experiments.

## WLAN fix and session handoff (2026-10-29)

**Playback follow-up (21:29 onward):** the final WLAN image rejects the core's
44.1 kHz stereo stream. The user confirmed **RCA analog output** for this test.
The kernel reports
`failed to derive required Tx rate: 2822400`.
The PLL is fixed to 884.736 MHz; requesting 22.5792 MHz MCLK rounds to
22.1184 MHz. ALSA's advertised rate test did not catch the later hw_params
failure. A direct three-second silent 48 kHz hardware playback completed with
ALSA `RUNNING` and advancing hw_ptr; 44.1 kHz failed as a control. Evidence:
`reference/connector3-ssh-archive/audio-rate-test-results.txt` and
`audio-playback-failure.txt`. An initial fixed-48-kHz DTS correction was built,
but the subsequent loader test did not regain SSH. The first Ethernet upload
failed before kexec. A Wi-Fi retry uploaded/readback/hashed all files and
requested kexec but has no successful boot evidence; COM5 captured no retry
boot output. Do not call that image hardware-qualified. A normal power cycle
restored the unchanged beta: SSH at .58 reports 4.1.45; .74 is currently
unreachable. Avoid another loader retry until the native-clock build passes.

**Native dual-family root cause confirmed in vendor source:** extracted
`reference/connector3/vendor-audio/imx-s810.c` from the already CRC-verified
Teufel GPL archive. Its `imx_s810_common_hw_params` retunes **the same audio
PLL** to **812851200 Hz** for the 44.1 kHz family or **884736000 Hz** for the
48 kHz family, then sets MCLK to **22579200 / 24576000 Hz**. Connector 2 uses
Si5351A to select those same MCLK families; this is not evidence of two discrete
crystals on Connector 3. The 48-kHz-only workaround has been replaced in source
by `board/connector3/ram/galdrun-connector3-audio.c`, a small ASoC machine driver
following the existing Connector 2 integration in `external.mk`. It retunes
PLL, carrier MCLK and SAI root before SAI hw_params and preserves stereo/32-bit
slots. The source/build verifier now require that driver. The first compile
found that 6.12 lacks `devm_clk_bulk_get_enabled`; the source now uses
`devm_clk_bulk_get`, `clk_bulk_prepare_enable` and a managed cleanup action,
following Connector 2. **Build/live dual-family tests are pending.** Preserve the earlier hash-bound WLAN success
below as history; do not apply it to rebuilt audio artifacts. Next: rebuild
with the existing two-argument local-firmware command, boot from beta, test
44.1/48/44.1 kHz ALSA with advancing hardware pointers, then actual Galdrun
playback. No new driver playback success is claimed yet. Current loader/evidence
helpers remain ignored under `reference/connector3-ssh-archive/`.

The native-driver kernel then built and booted successfully with Ethernet SSH
and WLAN firmware initialization. Its first real ALSA test exposed a further
DT mapping issue: mainline `clk-imx7d.c` does not register the old
`IMX7D_AUDIO_MCLK_ROOT_CLK` ID (330); the real divider is
`IMX7D_AUDIO_MCLK_ROOT_DIV` (333). Live readback showed the requested carrier
clock still disabled and the machine driver's exact-clock check rejected it.
The DTS now uses ID 333 and the programmable `IMX7D_PLL_AUDIO_MAIN`, rather
than trying to change the prepared/rate-gated PLL post-divider. That DTB rebuild
and artifact verifier passed; `wifi-ram-test.py native-audio-clock-ids --boot
--local-image` is the current retest. The reusable bounded hardware check is
`scripts/test-connector3-audio.sh` under `hardware/buildroot/` (execute on the
Streamer, not the host); it plays silence at all eight advertised rates and
checks RUNNING plus advancing hardware pointers, including 44.1/48/44.1
switching, then restores the client.

The corrected clock-ID image booted and the client successfully prepared
**48 kHz S32_LE stereo**, with ALSA RUNNING and advancing hardware pointers.
Native 44.1 kHz returned **EBUSY (-16)** because prepared post-divider clocks
rate-protect their entire PLL parent tree. The driver now releases its private
clock references before retuning and re-enables them before SAI hw_params;
cleanup tracks whether enabling succeeded. This revision subsequently built;
its dual-family live test is pending (see the 2026-10-30 checkpoint above). The preceding image was normally
rebooted to beta after saving settings (no user power cycle required).
Driver source is copied by a pre-build hook and included in the reconfigure
fingerprint, so further C-only corrections can rebuild incrementally. Kconfig/
Makefile integration and kernel patches still trigger a clean source rebuild.

The first command timeout, `HostCmd_CMD_PCIE_DESC_DETAILS` (`0xfa`), was resolved
with the radio firmware from the working beta, **15.87.19.p14**, 673220 bytes:

```text
b2c5e7f4f88b061b92be8113ddd5ec688da94729c3a5d07bec9e334335499538
```

The generic `linux-firmware-20250211` file is **W15.68.19.p21**, 723540 bytes.
It downloads and reports firmware active but times out on `0xfa`. The older
public Teufel GPL archive's **W15.68.7.p77** also failed. Do not substitute either
for the verified local file or claim the generic image has working WLAN.
The working bytes are saved privately as
`hardware/buildroot/private/connector3/pcie8897-working-reference.bin`.

The DTS also had a real power-sequencing omission: GPIO5_2 was hogged high.
It now supplies a GPIO-controlled fixed regulator, initially off, with 100 ms
startup/off-on delays. This models the vendor's power cycle before releasing
PCIe reset GPIO4_23. `CONFIG_PCIEPORTBUS=y` is enabled, but root/endpoint MSI
were already enabled in the failing test; MSI alone was not the fix.
An experimental mwifiex diagnostic patch was removed before the final rebuild.

Keep `mwifiex.debug_mask=0x7` and omit `ignore_loglevel`: verbose firmware logs
flooded the 115200-baud console and distorted traffic tests. Early UART logging
remains enabled. **COM5, 115200 8N1, adapter RXD plus GND only** receives UART1
(`/dev/ttymxc0`), including all five transmitted test markers. Leave the wiring
as it is. The physical pad number and board UART RX remain unidentified;
UART3 (`/dev/ttymxc2`) is the separate MCU connection.

Verified before the final clean rebuild: our kernel **6.12.112**, `mlan0`
associated on 5 GHz, DHCP address **10.0.0.58/24**, default route via
**10.0.0.254 dev mlan0**, Ethernet down, successful key-authenticated SSH over
Wi-Fi, **5/5 gateway pings, 0% loss**, RTT min/avg/max 1.878/2.374/3.409 ms.
Evidence: ignored
`reference/connector3-ssh-archive/wifi-verified-wireless-traffic-console.txt`
and `wifi-power-sequence-reference-console.txt` under `hardware/buildroot/`.
These are functional checks, not throughput or long-running qualification.

Reproduce the final local build in WSL from the repository root:

```bash
bash hardware/buildroot/scripts/build-connector3-ram.sh \
  hardware/buildroot/private/connector3/id_ed25519.pub \
  hardware/buildroot/private/connector3/pcie8897-working-reference.bin
```

This build completed successfully. Output is
`hardware/buildroot/private/connector3/ram-local/`, including `SHA256SUMS` and
`ram-verification.json`. The verifier checks the selected firmware hash, quiet
UART command line, key-only SSH, built-in network drivers and absence of storage
drivers/home credentials. Its `hardware_boot_verified:false` and
`audio_verified:false` describe the host verifier's scope; live results belong
in the separate `hardware-verification.json` described below.
The one-argument build still uses the generic upstream radio firmware. The
post-build hook explicitly restores the selected radio file on every build so
cached local firmware cannot leak into the generic image.

**Final rebuild hardware retest passed:** key-authenticated SSH over Ethernet,
then Wi-Fi at .58 with eth0 administratively down, a WLAN default route and
5/5 gateway pings, 0% loss, RTT min/avg/max 1.442/2.711/4.086 ms. The live
kernel command line has debug mask 0x7 and no `ignore_loglevel`; the live radio
file matches the pinned working hash. Evidence is saved in
`reference/connector3-ssh-archive/wifi-final-wireless-verified-console.txt`.
`private/connector3/ram-local/hardware-verification.json` binds these results
to the final base artifacts and the exact private DTB/initramfs uploaded:

```text
20478986f6340d1766392e138f47616ccbf170d165c66f506b7343b7469ee060  zImage
23a5a57c5ab95575caca5eaacc9256935dbbb4dcd11229d2754260f624837373  rootfs.cpio.gz
efa831f8cb8da2054cad7dc05ac6bc44761f65d753cad3cd569bcfc1c793e4f5  connector3.dtb
```

The build-time `ram-verification.json` deliberately remains a host-only report;
use the separate hardware manifest for live evidence. Do not reuse either
manifest after rebuilding.

**Final runtime:** automatic restoration completed; SSH at **10.0.0.74**
confirms **6.12.112**, eth0 `UP,LOWER_UP`, carrier 1, the default route over eth0,
and the original `ETH_INTERFACE=eth0` board setting restored. Both known
addresses briefly failed during restoration before Ethernet/DHCP recovered;
no power cycle was needed. This transition still needs robustness testing.
Evidence: `reference/connector3-ssh-archive/wifi-final-restored-runtime.txt`.
The device is left on our own RAM kernel, with normal Ethernet preference.
Rebooting or removing power returns to the installed beta. Next work is the
remaining hardware checklist and a qualified persistent boot/install path;
do not overwrite NAND merely because this RAM test passed.

To repeat the local orchestration:

```bash
python3 hardware/buildroot/reference/connector3-ssh-archive/wifi-ram-test.py final-local --boot --local-image
python3 hardware/buildroot/reference/connector3-ssh-archive/wifi-ram-test.py final-managed --wifi-managed-test
# Allow DHCP to complete, then:
python3 hardware/buildroot/reference/connector3-ssh-archive/wifi-ram-test.py final-wireless --wifi-only
```

The boot helper requires the installed beta at .58 or .74 and Ethernet carrier,
uploads/readbacks/hashes all files in `/run`, injects private network/client
settings and a deterministic host key, and performs RAM-only kexec. No NAND or
U-Boot writes were made. UART capture helper: ignored
`reference/connector3-ssh-archive/capture-com5.ps1 -Seconds 120 -Name com5-final-local`.
The managed WLAN test temporarily changes the RAM board network configuration
to simulate absent Ethernet, with automatic restoration after 150 seconds.
Simply lowering eth0 is insufficient: the DHCP hook can raise it again and the
normal manager then prefers Ethernet. Restore the saved board configuration
and Ethernet after the test; leave a known reachable runtime and document it.

The RAM kernel cannot kexec itself. Use the helper's `--return-vendor` to save
private live settings and reboot normally, then load subsequent tests from the
beta. Vendor SSH uses `private/connector3/known_hosts`, root without a password,
and `HostKeyAlias=10.0.0.58` for either address. RAM SSH uses the private
`id_ed25519`, `known_hosts_wifi_test`, and `HostKeyAlias=10.0.0.74` for Wi-Fi .58.
Copy the client private key into a Linux temporary file with mode 600.
Never publish the keys, network configuration or private overlays.

Host regressions passed:
`python3 hardware/buildroot/scripts/test-connector3-ram-init.py` and
`python3 hardware/buildroot/scripts/test-connector3-wifi-firmware.py`.
The isolated final-rootfs ARM SSH smoke check also passed with
`sudo python3 hardware/buildroot/scripts/test-connector3-ssh.py ~/.cache/raumfeld-buildroot/connector3-ram`;
it generates/checks keys and sshd configuration without opening a listener.
Final clean image build, artifact verifier and rebuilt-image WLAN hardware test
passed. Audible audio, reconnect/setup AP, long-running traffic, cold boot and persistent
installation still require qualification. Preserve concurrent unrelated
`mobile-gui/` work; no commit was requested.

Verified on the test Streamer on **2026-10-28**, without working UART or Ethernet.
USB configuration connected it to home Wi-Fi, and a direct UPnP update request
installed the archived beta without completing phone-app setup.

| Item | Verified result |
| --- | --- |
| Device | Teufel Streamer, hardware ID **19**, `connect3.img` |
| Address during the test | **10.0.0.58**, Wi-Fi MAC **50:1e:2d:3b:77:f6** |
| Before update | **2.13.4**, `WAIT_FOR_SETUP` |
| Installed beta | **2.12-snapshot-7**, kernel **4.1.45** |
| SSH | Successful login as `root` without a password |
| Activation files on device | `/etc/raumfeld/sshd_enabled`, `/etc/raumfeld/console_enabled` |

These vendor installer/update files write persistent firmware. They are separate
from the unsuccessful source-built RAM diagnostic described in
[the investigation notes](raumfeld/connector3.md). Compatibility with a different
Stream810 module revision has not been established; see those notes before
applying this old firmware to another unit. Ethernet repair, serial-console
output and Galdrun playback are not established by the SSH result.

## Files used

The user supplied the public [SSH Streamer archive](https://drive.google.com/drive/folders/1-htQzqporcluONsyXVopgBq1JnFk1148).
Downloads and prepared marker are in ignored
`hardware/buildroot/downloads/connector3-ssh-archive/`. <!-- path-check: ignore -->
Do not commit or bundle the vendor images with a Galdrun release.

| File | Bytes | SHA256 |
| --- | ---: | --- |
| `connect3.img` | 86,412,288 | `a26cf9471f8cdb1cf32fa9a886f444bf7bcad860c4b41427ffd3ac40b547ae86` |
| `raumfeld-updates.img` | 164,304,384 | `44bb4c437c6319220b6e65c5bfcc06f440a19e9d4a8d4908d237f984ae36b07a` |

- `connect3.img` installs **2.13.4**. It does **not** enable SSH by itself.
- `raumfeld-updates.img` contains the old **2.12-snapshot-7** beta. Its
  `19.updates` manifest advertises `version=2.99` and `storageVersion=2.99` so
  it can be offered to the newer installed firmware. This is still a downgrade
  to old beta code, not firmware 2.99.
- An empty file named **`48fab7623bce0c903d5fe53dd681bb163eba85ae`** activates
  SSH and the console through the beta's USB mount hook. There is no extension.

The beta's `etc/usbmount/mount.d/20sshd-enable` checks only marker-file existence,
creates the two enable files, and starts Dropbear. It does not require room
setup or an existing Raumfeld host. The inspected 2.13.4 installer lacks that
hook, so the marker cannot enable SSH until the beta is actually running.

## Keep online updates blocked during the procedure

The tested network uses a MikroTik router/DNS server at `10.0.0.254`. The user
added these entries in the router terminal:

```routeros
/ip dns static add name=updates.raumfeld.com address=127.0.0.1 ttl=1m comment="Temporary Raumfeld update block"
/ip dns static add name=updates.raumfeld.com address=::1 ttl=1m comment="Temporary Raumfeld update block"
/ip dns cache flush
```

This affects devices using that router for DNS; external DNS bypasses it.
Verify from the PC with:

```powershell
nslookup updates.raumfeld.com 10.0.0.254
```

Both `127.0.0.1` and `::1` were returned. Reboot the Streamer before starting the
procedure to discard old DNS state. Blocking the server may prevent normal
app setup from completing its update check; the procedure below bypasses the
app. Do not unblock it merely to get past the setup screen.

## 1. Install the archived 2.13.4 base

The user installed `connect3.img` using the normal USB reinstall procedure:
copy the file into the root of an empty FAT32 stick, power off, insert the
stick, hold Reset while reconnecting power, and keep holding Reset for
10 seconds. Teufel specifies a stick of at most 4 GB. A reinstall deletes
personal settings; see [Teufel's instructions](https://support.teufel.de/hc/en-us/articles/360001499849-Teufel-Raumfeld-devices-reinstalling-the-firmware).

Allow the device to finish and boot normally. In this test its Ethernet link
remained down, and the phone app repeatedly found the Streamer but failed
after Next/Connecting. Full room setup was not needed to proceed.

## 2. Join home Wi-Fi using USB configuration

Use an otherwise empty FAT32 stick containing **only** `raumfeld-setup.json`
in its root. Example with placeholders:

```json
{
  "isHost": false,
  "ssid": "YOUR_HOME_WIFI_SSID",
  "password": "YOUR_HOME_WIFI_PASSWORD",
  "name": "Streamer"
}
```

`isHost: false` selects the client role because this installation already has a
Raumfeld host. Use `true` only when intentionally configuring a standalone host.
Keep actual credentials local; do not put the completed file in Git or chat.
The local template and instructions are under ignored
`hardware/buildroot/private/connector3/`.

With the Streamer booted normally, insert the stick, wait a few seconds for it
to mount, and briefly press **Setup**, not Reset. If the first press cancels an
already-active setup, press Setup again. The firmware's USB mount hook links
the file to `/tmp/raumfeld-setup.json`; its Setup-button handler then loads it
through `PreconfiguredSetupController`.

In this test the open `Raumfeld Setup` WLAN disappeared and the same device MAC
appeared on the home LAN at **10.0.0.58**. Direct status queries confirmed the
home SSID, signal strength 90, firmware 2.13.4 and mode `WAIT_FOR_SETUP`.
This established connectivity, not completed membership in the existing system.
Remove the stick afterward because it contains the Wi-Fi password.

## 3. Insert the beta update and marker

Replace the stick's contents with exactly:

```text
raumfeld-updates.img
48fab7623bce0c903d5fe53dd681bb163eba85ae
```

Insert it while the Streamer is running. No Reset press and no `connect3.img`
are needed at this stage. The current firmware's USB mount hook starts
`raumfeld-updates-server`, making the update available locally. Insertion alone
does not install the beta. Leave the stick inserted through the update and reboot
so the beta can process the marker.

## 4. Discover the target and request its update directly

The working path was the Streamer's UPnP **SetupService**, not the phone app or
the HTTPS setup API (which rejected unauthenticated setup requests). The
existing host at **10.0.0.207** already discovered the unconfigured Streamer.
Its read-only `/listDevices` endpoint supplied the device-description URL.

The following PowerShell uses the test addresses. Confirm the target's IP/MAC
in the router and replace the addresses when repeating this on another network.
Description ports and UUID paths are dynamic; discover them again after reboot.

```powershell
$deviceIp = '10.0.0.58'
$existingHostIp = '10.0.0.207'
[xml]$devices = (Invoke-WebRequest "http://${existingHostIp}:47365/listDevices" -UseBasicParsing).Content
$entry = $devices.devices.device | Where-Object {
    $_.type -eq 'urn:schemas-raumfeld-com:device:RaumfeldDevice:1' -and
    ([uri]$_.location).Host -eq $deviceIp
} | Select-Object -First 1
if (-not $entry) { throw 'Streamer not found in the host device list' }
$descriptionUri = [uri]$entry.location
[xml]$description = (Invoke-WebRequest $descriptionUri -UseBasicParsing).Content
if ($description.SelectSingleNode("//*[local-name()='hardwareType']").InnerText -ne '19') {
    throw 'Target is not Streamer hardware ID 19'
}
$service = $description.root.device.serviceList.service | Where-Object {
    $_.serviceType -eq 'urn:schemas-raumfeld-com:service:SetupService:1'
}
$controlUri = [uri]::new($descriptionUri, [string]$service.controlURL)

function Invoke-StreamerSetup([string]$action, [string]$argumentXml = '') {
    $serviceType = 'urn:schemas-raumfeld-com:service:SetupService:1'
    $body = '<s:Envelope xmlns:s="http://schemas.xmlsoap.org/soap/envelope/"><s:Body>' +
        "<u:$action xmlns:u=`"$serviceType`">$argumentXml</u:$action>" +
        '</s:Body></s:Envelope>'
    [xml](Invoke-WebRequest $controlUri -Method Post -UseBasicParsing -TimeoutSec 10 `
        -ContentType 'text/xml; charset=utf-8' `
        -Headers @{ SOAPACTION = ('"' + $serviceType + '#' + $action + '"') } -Body $body).Content
}

Invoke-StreamerSetup 'GetInfo'
Invoke-StreamerSetup 'CheckForUpdate' '<Throttle>0</Throttle>'
```

The check is asynchronous. After a few seconds, read the result:

```powershell
$update = Invoke-StreamerSetup 'GetUpdateInfo'
$version = $update.SelectSingleNode("//*[local-name()='Version']").InnerText
if ($version.Trim() -ne '2.99') { throw 'Expected USB beta is not available' }
```

Before installing, the device-served manifest was checked as hardware ID 19,
and its actual payload was downloaded from the USB update server and verified:

```text
Payload bytes: 33156728
SHA256: 227ec7fdb49bf85008014f178642c7da67b1c6443e4605fafd3b6ba38b99779e
```

The update server advertised SSDP type `raumfeld:updates`; its test URL was
`http://10.0.0.58:55553`. That port can change. `GET /19.updates` returned the
manifest and `GET /<payload-sha256>` returned the matching payload. A matching
hash is an integrity check, not independent verification of the vendor signature.

Once the target and package are verified, this is the command that starts the
persistent update on **this Streamer only**:

```powershell
$escapedVersion = [System.Security.SecurityElement]::Escape($version)
Invoke-StreamerSetup 'DoUpdate' "<Version>$escapedVersion</Version>"
```

Keep the **original** returned version string when sending `DoUpdate`. This
archive's string includes a trailing tab and space (`"2.99\t "`); trim only for
the comparison. The accepted request returned HTTP 200 and `DoUpdateResponse`.
If a request times out, inspect device state before retrying: a timeout does not
establish that installation failed to start.

Leave power and USB connected. The Streamer went offline, returned on the same
Wi-Fi address, and opened SSH roughly 90 seconds after the request. Allow several
minutes for another attempt rather than interrupting installation.

## 5. Verify SSH and set a password

The successful login and checks were:

```sh
ssh root@10.0.0.58
cat /etc/raumfeld-version
cat /proc/sys/kernel/osrelease
ls -l /etc/raumfeld/sshd_enabled /etc/raumfeld/console_enabled
```

The remote output confirmed `2.12-snapshot-7`, `4.1.45`, and both activation files.
The first-seen ECDSA host key was saved locally in ignored
`hardware/buildroot/private/connector3/known_hosts`. Verify the device identity
before accepting a host key; do not globally disable host-key checking.

The tested beta permits an empty root password. Set one after login:

```sh
passwd
```

Do not remove the update-server block until the intended next firmware step is
decided. Successful SSH does not mean that room setup or playback is configured.

## Ethernet inspection after enabling SSH

`connmanctl enable ethernet` changed the beta's Ethernet technology from
`Powered=False` to `Powered=True` and brought `eth0` administratively up. The
interface still reported `NO-CARRIER`, `/sys/class/net/eth0/carrier` remained `0`,
and there was no physical link light. The cable/port had worked with Connector 2;
this does not establish the cause of the Connector 3 failure. Wi-Fi remained
usable, so Ethernet is not a prerequisite for the custom RAM experiment.

This unit's MDIO PHY ID is `0x0007c0f1` (SMSC LAN8710/LAN8720 family), at
`/sys/bus/mdio_bus/devices/30bf0000.etherne:00`. The beta kernel uses Generic PHY
and lacks `CONFIG_SMSC_PHY`. Trying the SMSC Auto-MDIX setting and restarting
autonegotiation did not produce a link; the original register setting was
restored. The new RAM kernel includes `CONFIG_SMSC_PHY=y`; that is not evidence
that it fixes this unit's link.

## Custom RAM build

The experimental profile is
[`hardware/buildroot/board/connector3/ram/`](../../hardware/buildroot/board/connector3/ram/).
It builds Linux **6.12.112**, an external initramfs with public-key-only OpenSSH,
Marvell **88W8897 PCIe** Wi-Fi support, ALSA utilities, and the current
**linux-armv7** Galdrun client. It builds the kernel from source and bundles
redistributable upstream Wi-Fi/SDMA firmware; it does not copy Teufel's rootfs or
kernel into the custom payload. This unit has board revision **0** and an
**AXP152** PMIC; compatibility with later module revisions is unqualified.

Stop local Galdrun instances before building as described in
[the development guide](../agents/development.md). From the repository root in
Linux/WSL, with an existing **public** SSH key:

```sh
bash hardware/buildroot/scripts/build-connector3-ram.sh \
  hardware/buildroot/private/connector3/id_ed25519.pub
```

On this Windows checkout the equivalent command was:

```powershell
wsl -d Ubuntu -- bash /mnt/c/Projects/Codeing/GaldrunAudio/galdrun-audio/hardware/buildroot/scripts/build-connector3-ram.sh /mnt/c/Projects/Codeing/GaldrunAudio/galdrun-audio/hardware/buildroot/private/connector3/id_ed25519.pub
```

The build passed on **2026-10-28**. Outputs are in ignored
`hardware/buildroot/output/connector3-ram/`: <!-- path-check: ignore -->
`zImage`, `connector3.dtb`, `rootfs.cpio.gz`, `rootfs.tar.gz`, static ARM `kexec`, `SHA256SUMS`, and
`ram-verification.json`. These are RAM boot components, **not** a USB
`connect3.img` installer. The build script first rebuilds the ARMv7 client and
automatically checks the actual initramfs and kernel configuration. The kernel
has no MTD, MMC, ATA, SCSI, USB-storage or loadable module support.
A persistent image will need a separate root filesystem: this full RAM payload
exceeds the vendor's **12 MiB** FIT partition (`mtd4`).

The payload check passed, as did QEMU execution of the packaged ARM client's
`--version`, static `kexec --help`, SSH host-key generation and `sshd -t`/`-T`.
The SSH check can be repeated as root in WSL:

```sh
sudo python3 hardware/buildroot/scripts/test-connector3-ssh.py \
  "$HOME/.cache/raumfeld-buildroot/connector3-ram"
```

The reusable initramfs contains no home Wi-Fi credentials. During the first tests,
`etc/wpa_supplicant.conf` with mode `0600` was supplied in a separate compressed
`newc` archive under ignored `hardware/buildroot/private/connector3/`. Concatenating
that archive after `rootfs.cpio.gz` creates the private boot initrd. Keep both the
overlay and the combined initrd private; never export them with the reusable
image. The current profile uses the shared network supervisor and its private
`etc/galdrun-network.conf` data file instead of that earlier supplicant-only
bootstrap. Supply credentials there for future boots. The init starts the network
supervisor, SSH and the client with `active:false`;
its settings listener is port **4720**. SSH host keys are generated anew in RAM.
If neither interface obtains an IPv4 address within two minutes, this diagnostic
init requests a reboot to recover the installed firmware.

The DTS preserves observed vendor GPIO levels for the first warm boot and leaves
CPU frequency changes disabled. It is not a qualified cold-boot board definition.
SAI1 is exposed as ALSA card `Connector3`, with the client defaulting to
`hw:CARD=Connector3,DEV=0` and 48 kHz. The MCU controls the physical audio hardware;
audible playback, mute handling and input support are not established.

The stock beta has `CONFIG_KEXEC=y`. Files were uploaded only under
`/run/galdrun-ram-test/`, then read back over SSH and SHA256-checked on the PC.
The static loader successfully accepted:

```sh
/run/galdrun-ram-test/kexec -l /run/galdrun-ram-test/zImage \
  --dtb=/run/galdrun-ram-test/connector3.dtb \
  --initrd=/run/galdrun-ram-test/rootfs-private.cpio.gz \
  --append='console=ttymxc0,115200n8 rdinit=/init clk_ignore_unused maxcpus=1 panic=10'
cat /sys/kernel/kexec_loaded
```

`kexec_loaded` returned **1**. Loading does not execute the kernel. For the first
execution, both installed UBIFS mounts (`/update` and `/`) were successfully
remounted read-only after `sync`, then `kexec -e` was requested. No custom payload
was installed in NAND and no bootloader/environment changes were made. A normal
power cycle returns to installed firmware; do not hold Reset for that recovery.
Hardware boot, Wi-Fi/SSH return and audio must be verified separately from the
successful build and load.

The first execution did not return a Galdrun listener. The device automatically
rebooted into the installed beta: SSH again reported kernel `4.1.45`, firmware
`2.12-snapshot-7`, and a fresh uptime. The current prototype also reserves 1 MiB
at `0x9d000000` for `ramoops` console/crash records to diagnose another warm boot
without UART. This is inside the vendor's CMA region; recovery is best effort
because a subsequent vendor boot may reuse that RAM. A cold power cycle loses
these logs. No persistent boot-log writes are used.

The second attempt recovered **15,292 bytes** of console output from that RAM
after the beta restarted. It confirmed Linux **6.12.112** entered successfully,
unpacked the initramfs, then faulted while probing CAAM at physical
`0x30900004` (`caam_probe`, followed by `Attempted to kill init!` and a ten-second
panic reboot). The live vendor DTS already disables `caam@30900000`; the RAM DTS
now also disables its mainline `&crypto` node. This establishes the early kernel
failure, not a Wi-Fi authentication or app-setup failure. Raw recovered memory
and the decoded console are kept only under ignored `private/connector3/`.

With CAAM disabled, the third attempt reached `Run /init as init process`,
registered ALSA card **Connector3**, and loaded SDMA firmware **4.6**. It did not
obtain a network address: Ethernet reported a missing MDIO PHY and the PCIe
controller reported `Phy link never came up`, so no wireless endpoint appeared.
The two-minute recovery reboot ran successfully and the beta returned over
Wi-Fi. The fourth attempt supplied a PCIe reset pulse on GPIO4_23, returning to
the observed low idle level. It still reported `Phy link never came up`, reached
`/init`, then automatically recovered to the beta after the network timeout.
The custom kernel's PCIe endpoint bring-up and Ethernet PHY access remain
unresolved; there is no qualified persistent installer. The final init also
copies recovery logs into the RAM console one line at a time, respecting the
kernel log record size limit.

## Temporary Galdrun client on the vendor kernel

The current ARMv7 client also ran natively on the beta's **4.1.45** kernel, using
the new build's ELF loader and libraries from **`/run/galdrun-stock-runtime/`**.
No client service or custom firmware was installed in NAND. The settings page
returned HTTP **200** at **`http://10.0.0.58:4720/`**, and `POST /api` with
`{"command":"status"}` confirmed version **0.1.0**, ARMv7, live Wi-Fi signal,
and an idle session. This is a separate runtime test, not proof that the new
kernel's wireless driver works.

Both stock playback PCMs were initially `RUNNING`, owned by the vendor renderer;
the first Galdrun scan consequently found no usable formats. Stopping
`/etc/init.d/S99master-process stop` released both outputs while leaving ConnMan,
Wi-Fi, hardwared and SSH running. A subsequent `rescanAudio` succeeded, and status
reported `formatSelected:true` with exclusive access to **`hw:CARD=Audio,DEV=1`**.
The other stock output is **`hw:CARD=Audio,DEV=3`**. The rescan found **96 exclusive
formats** on each output. Audible playback is untested.

The temporary config keeps `active:false`, no server configured, and standby/
deep-sleep timers disabled. It sets `volumeControl:"software"` because the beta
exposes a `Drift compensator` mixer that auto-detection otherwise treats as
hardware volume. Bit-perfect policy can disable software volume; no hardware
volume/clock-control qualification is implied.

This runtime and its config/cache/logs live entirely under `/run` and disappear
on reboot. To stop that test and resume the vendor application without rebooting:

```sh
kill -TERM "$(cat /run/galdrun-stock-runtime/client.pid)"
/etc/init.d/S99master-process start
```

Only use that PID file for the current running test, not after a reboot or for a
different process. A normal reboot also restores the stock startup sequence.

## Touch buttons, audio names and network settings

The top touch controls are delivered through the vendor MCU daemon, not the
single `gpio-keys` evdev device. The MCU UART is `/dev/ttymxc2` (115200 baud).
The running daemon owns it; do not concurrently read it with `mcu-talk`.
Read-only monitoring with `/raumfeld/hardwared/hw-cli monitor` captured all nine
physical controls in the user's sequence:

| Control | Vendor name | D-Bus button ID | Linux key |
| --- | --- | ---: | --- |
| 1 | `num-1` | 0 | `KEY_1` (2) |
| 2 | `num-2` | 1 | `KEY_2` (3) |
| 3 | `num-3` | 2 | `KEY_3` (4) |
| Previous | `left` | 6 | `KEY_PREVIOUSSONG` (165) |
| Play/pause | `play-pause` | 5 | `KEY_PLAYPAUSE` (164) |
| Next | `right` | 7 | `KEY_NEXTSONG` (163) |
| ? | `multipurpose` | 13 | `KEY_PROG1` (148) |
| Volume - | `minus` | 11 | `KEY_VOLUMEDOWN` (114) |
| Volume + | `plus` | 10 | `KEY_VOLUMEUP` (115) |

D-Bus introspection verified service/interface **`com.raumfeld.hardwared`**,
object **`/com/raumfeld/hardwared`**, and signal
**`ButtonStateChanged(uint32 buttonId, uint32 buttonState)`**. Synthetic
`hw-cli simulate-button` calls confirmed the numeric button IDs and states 0
(pressed) and 1 (short release). The bridge also maps the listed release variants
and ignores held/repeat notifications; those variants still need live validation.
The source-built [`buttons.cpp`](../../hardware/buildroot/board/connector3/ram/buttons.cpp)
exposes nine keys through `/dev/uinput`, forwarding edges and leaving gesture
recognition to Galdrun. It creates no device when the vendor service is absent.
Its `--self-test` passed natively on the beta. All nine generated MCU events were
then observed as press/release events through Galdrun's `/api/input-events` stream;
the live `inputs` API and browser list all nine named controls plus the separate
GPIO key. After the successful network handover, the user repeated the physical
sequence. Galdrun's event stream recorded **all nine controls in the requested
order**, each with one matching press and release (**18 edges**, no keys left
pressed). This verifies the physical MCU → D-Bus → uinput → Galdrun path for
short presses. This bridge depends on the installed vendor daemon; a standalone
mainline MCU driver is not implemented.

Both stock playback PCMs return an **empty** ALSA PCM name. Their IDs differ:
`I2S dit-hifi-1` and `I2S dit-hifi-3`. The ALSA backend now falls back to the PCM
ID, then `PCM <device number>`, instead of displaying `Teufel Audio: ` twice.
The focused `alsa_rescan_tests` regression passes for both empty names and a
missing fallback ID. A new scan replaced the old cached names on the test unit:
both the live API and browser now show `Teufel Audio: I2S dit-hifi-1` and
`Teufel Audio: I2S dit-hifi-3`, each retaining 96 exclusive formats.

Network controls were hidden because the earlier native client ran against the
vendor `/etc`, without Galdrun's board capability file or network supervisor.
The RAM profile now packages `networkSettings:true` and the existing shared
network supervisor, Wi-Fi scanner, setup-AP dependencies and captive portal.
Its `/init` starts that supervisor. No separate network settings implementation
or ConnMan configuration adapter was added to the client.

[`prepare-connector3-vendor-ram.py`](../../hardware/buildroot/scripts/prepare-connector3-vendor-ram.py)
prepares `rootfs.tar.gz` in a private `/run/galdrun-connector3` directory on the
inspected beta. It binds `/dev`, `/proc`, `/sys` and the vendor D-Bus socket into
that RAM root, preserves the existing client settings/identity, supplies named
bindings for the nine touch controls, and writes private network configuration
with mode `0600`. The preparatory client `--version` and bridge self-test passed.
No vendor executable is copied into the reusable image.

In Linux/WSL, after building, preparation is:

```sh
python3 hardware/buildroot/scripts/prepare-connector3-vendor-ram.py \
  10.0.0.58 hardware/buildroot/private/connector3/known_hosts \
  hardware/buildroot/private/connector3/raumfeld-setup.json.example
```

The setup JSON path is private and already contains the user-supplied Wi-Fi
credentials; never print or commit it. Preparation does not stop ConnMan.
Starting the printed `nohup .../start.sh` command is a separate disruptive step:
it stops the earlier test client and ConnMan, then starts the shared network
service, MCU bridge and client from the RAM root.

The first network handover did not return on the LAN or expose a setup AP; its
host-side reboot guard also did not restore access. A normal physical power cycle
returned the beta. Read-only preflight then established two concrete problems:
the vendor SSH PATH is only `/usr/bin:/bin`, and the incremental Buildroot cache
had not installed `wpa_passphrase` despite its newly enabled option. The helper
now sets an explicit PATH and checks all required commands before handover. The
image verifier requires the passphrase binary. Reconfiguring the cached WPA
package installed it; its native key derivation was checked against PBKDF2-HMAC-SHA1
without printing the password or key. When changing options on an existing WPA
package, use `wpa_supplicant-reconfigure` in the prepared Buildroot environment
before rebuilding the image.

The corrected handover **succeeded on 2026-10-28**. The RAM network log recorded a
DHCP lease for **10.0.0.58** from **10.0.0.254**. ConnMan was absent and the RAM
network supervisor was alive. `getNetwork` returned `supported:true`, the correct
SSID and current IP. All nine inputs and both distinct output names remained
available. Only after those checks was `/run/galdrun-connector3/run/verified`
created to cancel recovery. A real `scanNetworks`/`getNetworks` cycle returned
nearby access points with BSSIDs, channels and signal levels.

The real page at **http://10.0.0.58:4720/** was checked in headless Edge with no
mocked API responses: all nine names, distinct outputs, and both WLAN/Ethernet
sections were visible. The existing network UI test also passed at **1200 px**
and **320 px**, including DHCP/static forms, password reveal, AP selection and
save payloads; its network writes were intercepted. Refresh an already-open page
after the handover so it reloads the board capabilities.

**Verified vendor-kernel runtime before mainline attempt 7:** the client, MCU bridge and network supervisor ran from
`/run/galdrun-connector3` on the vendor **4.1.45** kernel. Wi-Fi settings/config
and logs live inside that RAM root. The earlier raw-loader runtime is no longer
the active one. Playback remains inactive and audible output is untested.
The earlier Ethernet no-carrier observation was superseded by the live link
verification below. A normal power cycle clears this runtime and
restores the installed beta's services and network configuration.

The revised guard attempts to stop the RAM network service and restore ConnMan
before resorting to reboot, while retaining supervisor stderr and startup stages.
That failure-recovery path and setup-AP fallback have not been hardware-verified;
they were not needed during the successful handover. The separate mainline
kernel's PCIe Wi-Fi issue remains unresolved; this userland result does not
qualify a persistent custom firmware installation.

## Ethernet link and mainline clock bring-up (2026-10-28)

The same unit is now reachable at **10.0.0.74 over Ethernet**: MAC
`50:1e:2d:3b:77:f4`, `carrier=1`, **100 Mbit/s, full duplex**, default route via
`10.0.0.254 dev eth0`. WLAN is down. RX/TX counters increased during SSH traffic
with both error counters zero. The user reports no visible lights at the RJ45
port; its LED wiring has not been established, and darkness is not evidence
against this measured link. This rules out a completely nonfunctional Ethernet
port, but does not establish why the earlier link attempts failed.

The shared network supervisor prefers Ethernet and disables WLAN after Ethernet
has an address. Consequently, the earlier WLAN address `10.0.0.58` disappearing
was an expected handover; the client page is now **http://10.0.0.74:4720/**.
The vendor SSH identity at the new address was checked against the previously
pinned key using `HostKeyAlias=10.0.0.58`.

The source kernel's board port now matches two observed reference-clock details:

- The working vendor `IOMUXC_GPR1` is `0x4f461005`, with ENET2 clock-direction
  bit 18 set. Mainline i.MX7 initialization clears it. A patch scoped to
  `fsl,imx7d-teufel-streamer` preserves that board setting.
- Mainline `IMX7D_ENET2_IPG_ROOT_CLK` belongs to the AXI/IPG branch, not the PHY's
  50 MHz output. The FEC `enet_out` consumer and 50 MHz rate assignment now use
  `IMX7D_ENET2_REF_ROOT_DIV`, parented to `IMX7D_PLL_ENET_MAIN_50M_CLK`.

These changes require a new hardware RAM-boot check; matching vendor registers
and completing a build alone do not qualify networking or a persistent image.
Changing a kernel patch causes a clean Linux source rebuild; ordinary DTS and
kernel-configuration changes retain the incremental reconfiguration path.

Attempt 5 booted the corrected kernel through `/init` and registered the ALSA
card, but still reported `MDIO device at address 0 is missing`,
`Unable to connect to phy`, `PCIe PLL lock timeout` and
`Phy link never came up`. The 120-second guard rebooted successfully. After
the beta returned over WLAN, bringing `eth0` up restored its Ethernet address
`10.0.0.74`, again with carrier.

Attempt 6, with the same kernel and additional userspace diagnostics, instead
hit a pending SAI interrupt during probe: `fsl_sai_readable_reg` dereferenced
NULL through `regmap_read`/`fsl_sai_isr` immediately after IRQ registration.
The panic reboot recovered the beta. The SAI patch now publishes driver data
before regmap creation and IRQ registration. Its hardware verification is
pending. RAM init also records selected clocks, GPIO states and reference
registers in the warm-reboot console, without network credentials.

The next bring-up candidate also restores the vendor's GPR12 PCIe reference
selection (`0x300040a0`, bit 5 set); mainline cleared that bit in both PHY
initialization and clock enabling. The MDIO bus now pulses GPIO4_22 low for
10 ms, then returns it high and waits 30 ms before PHY probing. The earlier
GPIO hog held that output low continuously.

**GPIO readback correction:** debugfs reported `out lo` even when the vendor's
GPIO output-data register drove a bit high. The pad-status register was zero
for those outputs, so the debug display was not a reliable source for their
commanded levels. Direct register reads with vendor WLAN working showed GPIO1
DR bit 8 high, GPIO4 DR bits 20 and 23 high, and GPIO5 DR bit 2 high. With
Ethernet up, GPIO4 DR bit 22 was high as well (`0x00d0000c` versus
`0x0090000c` with Ethernet down). The earlier DTS mistakenly held all these
outputs low. It now preserves the commanded high levels and treats both reset
lines as active low; GPIO5_11 remains low. This supersedes earlier conclusions
drawn from the GPIO debug display.

The CRC-verified manufacturer source archive `linux-d0c3731730.tar.gz` also
confirms ENET clock-direction bits set, PCIe GPR12 bit 5 selecting the internal
PLL, and the old FEC driver deasserting PHY reset by driving it high. Analysis
copies belong only under ignored `reference/connector3/`. The corrected board
candidate was hardware-verified in attempt 7 below.

### Successful own-kernel RAM boot (attempt 7, 2026-10-28)

At 20:07 CET the device accepted key-only SSH at **10.0.0.74** running our
source-built **Linux 6.12.112**, model `Galdrun Connector 3 RAM test`. The FEC
driver attached **SMSC LAN8710/LAN8720** at MDIO address 0 and established
**100 Mbit/s, full duplex**. Packet counters increased from RX/TX `1093/707`
to `1185/791` during SSH/API checks, with zero RX/TX errors. The earlier
conclusion that the board's Ethernet hardware might be dead is superseded by
working Ethernet under both vendor and custom kernels.

The Galdrun client answered `status` and `rescanAudio` on
**http://10.0.0.74:4720/**. ALSA exposed card `Connector3`, playback device 0;
the rescan selected `hw:CARD=Connector3,DEV=0` and reported
`formatSelected:true`. This tests format negotiation, not audible output.
Only SAI1 is currently described; the vendor's second playback path and MCU
mute/volume behavior remain unqualified.

PCIe also established **Gen1 x1** and detected **11ab:2b38**. The upstream
Marvell firmware downloaded, but command `0xfa` timed out during initialization
and the driver removed its WLAN interface. Disabling MSI and rebinding did not
resolve it. Later isolated hardware-reset/rescan diagnostics produced a firmware
download/CRC failure; these are not a qualified WLAN fix. A suspected missing
32 kHz clock was not confirmed: direct CCM register readback was `0x17000000`
at `0x3038be00`, with the gate set. No clock-register change was applied.

**Current runtime is the own-kernel RAM test**, accessed over Ethernet. Its
fresh client config is inactive, without a server, and has no working MCU button
or LED integration. The prior vendor-runtime client and network settings were
saved privately before boot. The installed beta is unchanged; a normal reboot
returns to it and clears this RAM runtime. Vendor SSH has its original pinned
key; RAM OpenSSH uses the test public key and a separate host-key file.

The build outputs remain in `hardware/buildroot/output/connector3-ram/`.
`hardware-verification.json` records the live checks and hashes of the tested
kernel, generic DTB and generic initramfs; `ram-verification.json` remains the
separate build-only check. The device-specific boot DTB additionally injects
this unit's existing Ethernet MAC, and private network settings are loaded in
a separate ignored overlay, never in the generic artifacts. This successful
kexec boot is not a persistent installer or a cold-boot qualification.

## Bluetooth (A2DP receive)

The 88W8897's Bluetooth function is a plain H4 UART on UART5 (`ttymxc4`,
3 Mbit/s, RTS/CTS, vendor pins and 240 MHz parent in the RAM DT), answering
once mwifiex has loaded the approved PCIe firmware; the vendor ran
`hciattach ttymxc4 any 3000000 flow`. The kernel has `BT_HCIUART_H4`; the image
carries BlueZ 5.79, bluez-alsa 4.3.1 (SBC only) and bluez-tools' `bt-agent`.

`board/connector3/ram/galdrun-bluetooth` (in `hardware/buildroot/`, installed
as `/usr/sbin/galdrun-bluetooth`) is started by both inits after networking
and again by `raumfeld-suspend` after deep sleep (the radio reload resets it):

- waits for the wireless interface (`mlan0`), runs `btattach`;
- sets the BD address to Wi-Fi MAC + 1 with Marvell command `0xFC22` (the
  firmware default `11:22:33:…` is a placeholder; the vendor's preferred
  `bt_addr` from the factory const partition is not read yet);
- applies the vendor's -4 dBm output-power command (`0xFC57`);
- starts D-Bus, `bluetoothd` (`/etc/bluetooth/main.conf`: name "Galdrun
  Connector 3", loudspeaker class, 120 s discoverable/pairable windows),
  `bt-agent -c NoInputNoOutput` and `bluealsa -p a2dp-sink -p a2dp-source`;
- on the persistent image binds `/settings/bluetooth` over `/var/lib/bluetooth`
  so pairings survive reboots and updates.

Pairing is closed until `galdrun-bluetooth pair` opens a 120 s
discoverable/pairable window; paired phones reconnect at any time. The rear
**BT** and **Setup** buttons report through the MCU like the touch fields
(button IDs 4 and 8, found on hardware 2026-11-02; a hold also sends `0x0010`
repeats and `0x0005` after about 2 s, which the service ignores).
`mcu-buttons.cpp` maps them to `KEY_BLUETOOTH` (237) and `KEY_SETUP` (141). The
board file's `inputs` binds BT click to `btModeRec` (runs `galdrun-bluetooth
pair`) and long press to `btModePlay` (`galdrun-bluetooth headphones`, not
available until the headphone room exists); Setup is unassigned.

The BT LED is MCU command `0x21` (BluetoothIndication, write-only), tested on
hardware: **0 off, 1 blinking (~1 Hz, "pairing"), 2–4 steady, 5–6 off**; no
slow pulse exists. `galdrun-connector3-mcu --request "bluetooth <0-5>"` sends
one request line to the running service (also usable for `indication`).
`galdrun-bluetooth` runs an LED loop (1 s tick, MCU written only on change):
blinking while a `pair` window is open and no new link has appeared, a
software slow pulse (3 s on, 1 s off, distinct from the ~1 Hz blink) while
`/run/bluetooth-headphones` exists, steady while any ACL link exists
(`/sys/class/bluetooth/hci0:*`), else off. `pair` sets the BlueZ adapter
properties with `dbus-send`: `bluetoothctl --timeout` always waits its whole
timeout, and without it waits forever when `bluetoothd` is down.

The kernel must not have `CONFIG_RFKILL_INPUT`: its input handler toggles the
Bluetooth soft block on every `KEY_BLUETOOTH`, i.e. every BT button press
(found on hardware; `verify-connector3-ram.py` checks it). `galdrun-bluetooth
start` also clears a Bluetooth soft block before powering the controller.

**Headphones/speakers:** BT long press or the client page's Bluetooth card
(search lists nearby audio devices, nearest first, then pick one). The helper
pairs and connects it, saves it in `/settings/headphones/` (resumed after
reboot/deep sleep) and starts the headphone room (second client, port 4730,
raw bluez-alsa PCM). Searches keep a `bluetoothctl --timeout N scan on` with an
open input (`sleep | bluetoothctl`): BlueZ ends a discovery when its D-Bus
client leaves, and bluetoothctl quits at end of input. `TemporaryTimeout = 300`
keeps unpaired search results pairable from the page. The BT button picks the
strongest headphones/headset/A2DP-sink first (a TV is only "audio"). Tested
with a LEXON MINO L: plays; it needed 175 ms output latency on its room to
match the RCA room (the speaker's buffering is not in bluez-alsa's delay).

**Headphone SBC quality** (2026-11-05): bluez-alsa encodes at
`--sbc-quality=high` by default (bitpool 53, about 41 kB/s on air). Measured
with `hcidump`: alone the LEXON link carries 42.6 kB/s, but with a phone
merely connected (idle, already in sniff, both links central) only about
35 kB/s, and the headphones stutter. `/settings/bluetooth-quality`
(`high`|`medium`|`low`, default high) is read when bluealsa starts;
`galdrun-bluetooth quality MODE` saves it and restarts Bluetooth. The client's
`getBluetooth` reports `quality`, `setBluetoothQuality` sets it (client page
Bluetooth card); core `client.getBluetooth`/`client.setBluetoothQuality` and
REST `rooms/{client}/bluetooth` relay it to the ServerGui Device section.

The client (board flag `"bluetooth": true`) plays a streaming phone on the
selected output through its own engine and reports MATP `localSource:
"bluetooth"`; see the [client guide](../agents/client.md). Verified on RAM:
pairing, audible RCA playback at 44.1 kHz, room hand-back after a pause, and
the server/ServerGui state. Headphone output (A2DP source) is not built yet.

## Output routing, LEDs and the custom-kernel image

The live vendor DT labels playback **link@1** as `i2s out` on SAI1
(`308a0000.sai`) and **link@3** as `spdif out` on SAI2 (`308b0000.sai`). These
are two separately addressable PCM paths, consistent with the analogue/DAC and
digital S/PDIF routes. Their labels do **not** establish that the physical
connectors are mutually exclusive, or prove whether hardware/MCU routing mirrors
one path to both connectors. The original renderer was observed holding both
playback PCMs open simultaneously, consistent with software feeding both paths.
Parallel output needs an actual output test. Galdrun currently opens the selected
PCM only; automatic mirroring to both connectors has not been established. In
contrast, the Connector 2 board driver describes both codecs on one shared McASP
audio link. The
[manufacturer manual](https://assets.teufelaudio.com/products/Teufel_Streamer/Teufel_Streamer_UM_DE_V3.1_HC_WEB.pdf)
identifies the analogue RCA and optical TOSLINK outputs on page 5. Physical
audible-output confirmation is still pending; the successful format scan alone
does not verify the DAC's mute/volume state or sound at either connector.

The Streamer has a front LED strip and a separate LED in the rear Bluetooth
pairing button (manual page 9). Its exact strip segment count has not been
established. `/sys/class/leds` is empty on the inspected beta. The vendor MCU API
offers status indication patterns (`set indication`, command `0x0020`),
Bluetooth indication (`0x0021`) and global LED brightness (`0x0022`). Therefore
the Connector 2's two GPIO LED model does not describe this unit. Galdrun's MCU
LED integration has not yet been implemented; do not enable the existing
two-LED capability merely because the physical indicators work under hardwared.
See also the manufacturer's
[LED-strip recovery description](https://support.teufel.de/hc/en-us/articles/360011716460).

The unresolved Wi-Fi issue belongs specifically to the experimental
**6.12.112 kernel**. Attempt 7 established the PCIe link and detected the Marvell
chip, superseding the earlier link failures. Firmware download completes, but
the first initialization command times out before association can begin.
The **4.1.45 vendor kernel** has a working PCIe/Wi-Fi driver and working WLAN.

The requested final image uses our own kernel, like Connector 2. The vendor
kernel remains a working hardware reference and recovery environment. Bring up
Ethernet in the source-built RAM kernel first, then resolve PCIe Wi-Fi, MCU
support and actual audio/mute/volume behavior before preparing and qualifying
the persistent USB installer. The older vendor-kernel button bridge depends on
the vendor MCU daemon; the native UART implementation described below removes
that dependency for the custom kernel. The complete RAM
bundle also does not fit the existing 12 MiB diagnostic FIT slot unchanged.
No persistent custom installation has been performed. A successful kexec RAM
boot does not qualify cold boot, NAND installation, or rollback.

## Active defaults, attach and native touch controls (2026-10-28)

The generic client defaults to `active:true`; the RAM profile had overridden
that with `false`. The Connector 3 RAM defaults and vendor-RAM preparation now
also default to active. Existing explicit settings are retained. The initramfs
verifier checks the actual archived default and the nine physical input bindings.

The reported attach error was reproduced at the core as
`could not connect to 10.0.0.74:4720: no answer`, even though direct HTTP and
TCP-line `status` calls answered immediately. The same compiled connection
helper also succeeded in a separate process. After rebuilding and restarting
the Windows core, `client.attach` succeeded and set this client to
`10.0.0.6:4711`. The room ID `c170ac6d4af8eddd` and server assignment are
preserved in the private overlay between RAM tests. No speculative socket-code
workaround was retained; long-running recurrence has not been excluded.

Attachment also exposed a separate capability error: ALSA advertised eight
channels and then `fsl_sai_hw_params` rejected them. A Streamer-only startup
constraint now advertises the physical stereo channel count. The kexec handover
also inherited SAI TX/RX registers `0x90130c01` and accumulated millions of
interrupts during startup. Another Streamer-only patch stops the inherited
streams, with the bus clock enabled, before requesting the IRQ. Both changes
require verification of the newly built kernel, not just an old client cache.

The mainline DTS now enables UART3, `/dev/ttymxc2`, on the published RX/TX pins
at 115200 baud. [`mcu-buttons.cpp`](../../hardware/buildroot/board/connector3/ram/mcu-buttons.cpp)
implements a native serial-to-uinput path without `hardwared` or D-Bus. The
vendor-kernel `buttons.cpp` bridge remains available separately.

The MCU uses a 12-byte little-endian header: start `0x55`, command type byte,
16-bit command ID, 32-bit value, transaction byte, checksum byte and 16-bit
payload length. The checksum negates the sum of the remaining header bytes
and payload, excluding the start byte. Notify type 2 / command `0x0040`
contains the button in the high 16 bits and state in the low 16 bits. A transport
acknowledgement is Notify command 0, status 0 and the received transaction.
The driver validates framing and checksum, bounds payload length, acknowledges
retries and suppresses duplicate edges. Its self-test covers partial frames,
bad checksums, resynchronization, oversized payloads and acknowledgements.

The corrected physical capture recorded all nine controls in order. Raw MCU
IDs are `0,1,2,6,5,7,3,10,9` for presets 1–3, Previous, Play/Pause, Next,
Multipurpose, Volume − and Volume +. State 0 is pressed, states 1–4 release;
observed `0x10` hold notifications do not create new edges. These raw IDs differ
from the vendor D-Bus IDs for Multipurpose and volume. The native daemon creates
`Connector 3 touch buttons`, and the live client `inputs` API exposes all nine
named bindings. Physical verification through the final evdev/client path is
separate from the earlier raw UART capture.

### Scanning with Ethernet connected

The driver-failure notes in this subsection describe the earlier investigation.
The [latest WLAN handoff](#wlan-fix-and-session-handoff-2026-10-29) records the
subsequent successful firmware/power-sequence fix and final-image retest.

Ethernet preference disables association and routing, not the ability to scan.
The scan helper can use a temporary managed interface. For drivers supporting
only one managed interface, it now temporarily raises a down interface, then
restores it unless the station/AP manager claimed it in the meantime. Tests
cover success, failure, timeout, cancellation, excessive output, already-up and
down single-interface radios, concurrent station ownership and a missing radio.

`Wi-Fi interface is not ready` on this current mainline port is additionally a
real driver-initialization problem: no Wi-Fi interface exists after the firmware
timeout. An explicit PCIe `dma-ranges` now programs the inbound window
`0x80000000..0x9fffffff`; live register readback confirmed it, but it alone did
not fix firmware initialization. A live comparison using the manufacturer's
firmware and an isolated radio reset also failed and is not a qualified fix.
That binary was used only in RAM and is not included in the generic image.
The next diagnostic kernel disables PCIe link power transitions and enables
targeted firmware-start logging. A scan-worker fix cannot replace a working
radio driver.

The earlier bring-up kernel disabled suspend and consequently lacked ARM SMP
`KEXEC`. The CPU follow-up at the top enables suspend support and has verified
RAM-to-RAM kexec. Its base DT still lacks platform deep suspend; only s2idle
is available. Save live RAM settings privately before any reload or reboot.

## Remaining work and retest (updated 2026-11-08)

This checklist distinguishes implemented source from qualified hardware behavior
for the installed persistent NAND image, compared with the stock firmware.

| Area | State / remaining work |
| --- | --- |
| Installation | **Done.** Self-installing USB image (no backup, readback, reboot) since 2026-11-08, with progress on the front lights like Connector 2 (MCU indication: initializing while it works, running just before the reboot, error if it fails; the installer's MCU tool runs one-shot, `galdrun-connector3-mcu --indication /dev/ttymxc2 N`); firmware updates still need the stick. The **client** updates over the network from the server (ServerGui room page), qualified on the device 2026-11-08. A full install reformats MTD5 and is **clean** since 2026-11-08: nothing is kept (`galdrun-private/` on the stick still applies). `KEEP_SETTINGS` at the top of `board/connector3/installer/install-usb.sh` switches to a persistent image by listing names under `/settings` to carry over (e.g. `client.json bluetooth headphones bluetooth-quality`). |
| Power | **Done:** 792–996 MHz CPU speed control, manual/automatic standby, deep sleep with Ethernet magic-packet and touch wake on NAND. WLAN cannot wake deep sleep (radio unbound; stock never deep-sleeps either), so the idle timer needs a wired wake path. Measured at the plug: deep sleep ~1.9 W, standby ~2.7 W, playing ~3.4 W. |
| Audio (RCA) | **Done:** automatic MCU rate setup, MCU volume/mute, audible 44.1 kHz music on NAND. 88.2–192 kHz, long-running and grouped playback remain unqualified. |
| Audio (TOSLINK) | **Implemented, untested on air.** Since 2026-11-08 (image `7992b795...`) like Connector 2: one PCM `hw:CARD=Connector3,DEV=0` "Analog + Digital" feeds SAI1 (RCA) and SAI2 (the vendor's `spdif out` I2S link to the TOSLINK transmitter) from one buffer: `galdrun-connector3-audio.c` runs one cyclic DMA transfer per SAI, started/stopped together, position from SAI1; both SAIs share the PLL, so drift trim covers both. Since 2026-12-29 (kernel revision 4, compiled but not yet run on a device) there are also `DEV=1` "Analog" and `DEV=2` "Digital", one PCM per output at a time (`board/common/galdrun-outputs.h`, shared with Connector 1); `DEV=0` stays the default. The MCU volume controls RCA only; TOSLINK stays at full scale (as Connector 2's S/PDIF). **Stock does the same in software** (checked 2026-11-08 in `reference/connector3/stock-rootfs-full.tgz`): `libraumfeldcpp` `Hardware::getDigitalOutputDeviceName()` returns `hw:0,3` (DT link 3 "spdif out", SAI2, plain I2S like "i2s out") for hardware type 19, which `getCanonicalName()` maps to `teufel-streamer`; `hasSeparateDigitalOutput()` is therefore true, and the renderer's `OutputOnlySoundCard::playback` converts each block once and writes it to the analog and the digital `AlsaOutputDevice`. `teufel-streamer-alsa.xml` has one stereo output. No MCU command enables the optical output (`libmcu`/`hardwared` only know `OpticalIn`/`DigitalIn`). |
| Touch controls | **Done:** nine native bindings and touch wake. Hold/long-press behavior unqualified. |
| Indicators | **Done:** MCU status patterns (boot/connecting/setup/ready/error/off) and saved LED-off. Rear Bluetooth indicator (`0x21`) done 2026-11-02. Global LED brightness (`0x22`, saved `ledBrightness` 1-100 %) implemented 2026-11-16, untested on hardware: value range assumed 0-100. |
| Wi-Fi | Association, DHCP, WLAN-only SSH/traffic and resume from deep sleep verified. 2026-11-08 on NAND: Ethernet-to-Wi-Fi fallback and back at runtime (Wi-Fi up 8 s after the cable is pulled; music again after about 12 s with the 2026-11-08 client, 23 s before), 10 min sustained playback over WLAN (610/610 pings, max 139 ms, no client warnings, −47 dBm at 5.5 GHz). Reconnect after an access-point loss and the setup-AP fallback remain unqualified (`iw dev mlan0 disconnect` is refused by mwifiex; needs the AP switched off). |
| Ethernet | 100 Mbit/s full duplex and wake verified. Repeated boot/link acquisition unqualified. |
| Time | **Done** 2026-11-08: chrony from the router, else the core's SNTP on UDP 4721 (verified against the core; this router serves none). No battery-backed clock: without either, the clock starts at 1970. |
| Bluetooth | **Installed on NAND** (btkeep image, 2026-11-08; Bluetooth as in btquality): phone receive, BT button/LED pairing, headphone room (A2DP source) with resume after boot, SBC quality setting. See [Bluetooth](#bluetooth-a2dp-receive). Phone and headphones together stutter (radio throughput); the lower SBC qualities are untested. Missing: factory `bt_addr`, AVRCP volume. |
| USB | Host mode is enabled only for the installer stick; stock media-from-USB use is not established. |
| Streaming services | Stock Google Cast, Spotify Connect and the Raumfeld UPnP renderer are proprietary and not carried over; Galdrun's server provides sources instead. |
| Recovery | Qualify failed-start recovery, including failures before `/init` or SSH. The software guard cannot recover a hung kernel. |

### Earlier failed tests before the COM5 console was established

The following attempts preceded the successful WLAN test recorded at the top
of this guide; they explain the two user-assisted power cycles.

Read-only checks on 2026-10-29 confirmed the beta's Marvell `11ab:2b38`, driver
`mwifiex_pcie`, firmware `15.87.19.p14`, working WLAN and increasing MSI
interrupt counters. Ethernet initially returned `carrier=0` after interface
enable, but a later retry returned `carrier=1`. A RAM test subsequently replied
to Ethernet pings at `10.0.0.74` with MAC `50:1e:2d:3b:77:f4`; SSH and the client
API were unavailable. Its private diagnostic overlay supplied a host key while
startup unconditionally ran `ssh-keygen`, which could wait for overwrite input.

RAM init now reuses an existing host key without prompting, generates missing
keys with stdin closed, and checks for an SSH process as well as an IPv4 address
before allowing a failed test to remain running. The host check
`python3 hardware/buildroot/scripts/test-connector3-ram-init.py` covers both key
paths and all address/SSH recovery combinations. This is a startup fix, not a
Wi-Fi-driver fix or proof of successful hardware recovery.

A second RAM test using the corrected init did not regain either known network
address or recover automatically within five minutes. No console was available
to identify its failure stage. Both tests were cleared by user power cycles;
the installed beta then returned with working Wi-Fi. The final power cycle left
no valid ramoops console, so no new firmware-response/interrupt diagnosis was
established. A final beta retry brought up Ethernet with `carrier=1`,
`100Mb/s`, full duplex, address `10.0.0.74` and the default route over `eth0`;
Wi-Fi remained available at `10.0.0.58`. The RAM image was rebuilt and passed
its artifact verifier, the startup regression check and the isolated ARM SSH
smoke check. This rebuilt image was not booted on the device.
Do not report either attempt as a successful custom-kernel boot or
reuse an earlier hardware-verification manifest for rebuilt artifacts. Local
test scripts, upload hashes and vendor observations are in ignored
`reference/connector3-ssh-archive/wifi-*`; private overlays and keys remain under
`private/connector3/`.

## Local evidence and references

Ignored analysis files under `hardware/buildroot/reference/connector3-ssh-archive/`:

- `inspection.json`: archive versions, hashes and activation-hook inspection.
- `live-device-description.xml`: target hardware ID and SetupService description.
- `device-beta-payload.bin`: payload read back from the actual USB update server.
- `live-update-request.json`: exact version string, target and accepted response.
- `live-ssh-verification.json`: post-update SSH and activation-marker results.
- `live-stock-2.12.dtb` / `.dts`: live vendor hardware description.
- `phy-restart-result.txt`: unsuccessful Ethernet negotiation retry.
- `ram-load-verification.json`: RAM uploads read back and hashed; kernel loaded.
- `ram-execution-request.json`: temporary boot request and SSH disconnect/timeout.
- `ram-*-attempt{1,2,3,4,5,6,7}.json`: preserved load/execution evidence.
- `ram-mainline-hardware-verification.json`, `ram-mainline-live-console.log`,
  `ram-mainline-live-status.txt`: successful own-kernel boot, Ethernet and PCIe.
- `ram-mainline-live-client.json`, `ram-mainline-audio-rescan.json`: the real
  client API and format scan under our kernel.
- `stock-runtime-status.json`, `stock-runtime-audio-devices.json` and
  `stock-runtime-audio-rescan.json`: native client, control API and audio scan.
- `ram-live-input-events.jsonl`: all nine generated MCU events reaching Galdrun.
- `ram-physical-input-events.jsonl`, `ram-physical-input-verification.json`:
  all nine physical controls delivering matching press/release pairs in order.
- `ram-live-network.json`, `ram-live-inputs.json`, `ram-live-audio-devices.json`:
  verified network ownership, named controls and distinct output labels.
- `ram-live-wifi-scan.json`, `ram-live-browser.json`: real wireless scan and
  browser visibility of all three requested features.

The original lead was [Kargol's archived installer offer](https://www.hifi-forum.de/viewthread-212-2470-2.html#61)
and [Kojak_LE's beta update method](https://www.hifi-forum.de/viewthread-212-2470-2.html#62).
The successful direct update and SSH checks above were performed on this device;
they do not depend on assuming the phone-app procedure works.
