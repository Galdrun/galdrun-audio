---
title: Porting a new Raumfeld device
type: guide
permalink: galdrun/hardware/porting-a-new-raumfeld-device
tags:
- buildroot
- raumfeld
- porting
---

# Porting a new Raumfeld device (Speaker S, One S, Soundbar, …)

Full checklist: `docs/hardware/raumfeld/connector2.md` "Checklist for a new model" (updated 2026-12-18). Done so far: [[Raumfeld Connector 2]] (AM335x, unsigned uImage) and [[Raumfeld Connector 3]] (i.MX7D, signed FIT).

## Observations
- [step] UART dump read-only first (SoC, storage geometry, U-Boot version/env, partitions), then USB/Reset path, then offline image analysis; prove RAM boot -> check mode -> install
- [signing] Decisive is the bootloader: legacy uImage+CRC = nothing to sign; FIT with `sha256,rsa…` = needs Teufel's verified-boot key. Test official image with `fit_check_sign` against `private/connector3/fit-signing/verified-boot.crt`
- [signing] Teufel's GPL archive (`docs.teufel.de/download/raumfeld/legal-info-2021-10.zip`) lost member `legal-info-imx7/sources/uboot-signed-b1065599341/*.tar.gz` (FIT key + i.MX HAB SRK/CSF/IMG keys) on 2026-11-23; not on archive.org. Only holders of an older copy (this workspace: `private/connector3/fit-signing`, `reference/connector3/uboot-signed-*.tar.gz`) can sign. Never commit/ship
- [hint] GPL archive groups platforms as legal-info-geode / -arm / -armada / -imx7 (imx7 = Connector 3); mapping of the others to devices unverified
- [image] Official images: FIT/uImage at 0, then Teufel ext2 recovery fs (first superblock, C3 at 0xc02000) with system `rootfs.tgz`; read with `debugfs`. Stock `updates.raumfeld.com/images/<name>.img` (blocked to 127.0.0.1 on this dev machine), beta `testing.raumfeld.com/beta/images/<name>.img` reachable
- [vendor-files] Vendor blobs never committed: pin SHA-256, fetch from official image via a fetch script (pattern `hardware/buildroot/scripts/fetch-connector3-inputs.py`); device-only files in ignored `hardware/buildroot/private/<board>/`
- [board] `configs/raumfeld_<board>_defconfig` + `board/<board>/`; `client-board.json` board id = `/etc/galdrun-board.json` = OTA bundle target; DTS name must match `external.mk` hook conditions exactly (typo `galdrun-galdrun` once silently skipped C3 kernel sources)
- [ota] Plan OTA kernel from the start: writable kernel partition, release `<ver>-galdrun<rev>`, `kernel-bundle.py` in image hook, `export_kernel` in build-client.sh, board branch in `galdrun-kernel-update`, 90% size check vs bootloader limits, XZ kernel. See [[OTA kernel updates]]
- [rules] Never write factory bootloader/env (Teufel Reset path = recovery); appliance behaviour uniform (writable root, client in /opt); no vendor bytes or credentials in images
- [risk] Own U-Boot only after read-only HAB fuse check (`hab_status`, `fuse read`); bricking loses USB recovery

## Relations
- part_of [[Buildroot Firmware Platform]]
- derived_from [[Raumfeld Connector 2]]
- derived_from [[Raumfeld Connector 3]]
- related_to [[OTA kernel updates]]
