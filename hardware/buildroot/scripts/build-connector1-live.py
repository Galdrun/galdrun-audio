"""Build the Connector 1 live USB image; the image never writes the device's flash.

With Reset held, the bootloader starts the uImage at the start of connect.img on
a FAT32 stick. As in Teufel's own connect.img the root filesystem follows at
0x4e4000, which the kernel's initramfs mounts:

    0x000000  uImage: pxa-impedance-matcher + device tree + kernel with initramfs
    0x4e4000  root filesystem (squashfs) with the client

Usage: build-connector1-live.py <work directory> <jobs>
"""
from pathlib import Path
import hashlib
import json
import re
import struct
import subprocess
import sys
import zlib

project = Path(__file__).resolve().parents[1]
ROOTFS_OFFSET = 0x4E4000
LOAD_ADDRESS = 0xA0008000


def check_uimage(data):
    header = struct.unpack_from(">7I4B32s", data)
    payload = data[64:]
    if header[0] != 0x27051956 or header[3] != len(payload):
        raise ValueError("invalid uImage")
    if zlib.crc32(data[:4] + bytes(4) + data[8:64]) != header[1] or zlib.crc32(payload) != header[6]:
        raise ValueError("uImage CRC mismatch")
    # The same load/entry address, OS, architecture, type and compression as Teufel's.
    if header[4:6] != (LOAD_ADDRESS, LOAD_ADDRESS) or header[7:11] != (5, 2, 2, 0):
        raise ValueError(f"unexpected uImage header: {header}")
    if len(data) > ROOTFS_OFFSET:
        raise ValueError(f"uImage is {len(data)} bytes, over the {ROOTFS_OFFSET} before the root filesystem")


def check_flash_is_read_only(work, output):
    config = (output / "images/linux.config").read_text()
    if re.search(r"^CONFIG_MTD_(UBI|BLOCK)=", config, re.M):
        raise ValueError("the live kernel must not have UBI or MTD block devices")
    dtb = output / "images/pxa300-galdrun-connector1.dtb"
    fdtget = next(tool for tool in (tree / "host/bin/fdtget" for tree in (output, work / "connector2")) if tool.exists())
    path = "/pxabus/nand-controller@43100000/nand@0/partitions"
    partitions = subprocess.run([fdtget, "-l", dtb, path], check=True, capture_output=True, text=True).stdout.split()
    if len(partitions) != 4:
        raise ValueError(f"unexpected flash partitions: {partitions}")
    for partition in partitions:
        properties = subprocess.run([fdtget, "-p", dtb, f"{path}/{partition}"], check=True,
                                    capture_output=True, text=True).stdout.split()
        if "read-only" not in properties:
            raise ValueError(f"{partition} is writable")


def check_same_kernel(work, output):
    """The Wi-Fi modules in the root filesystem come from the other tree's kernel."""
    def config(tree):
        text = (work / tree / "build/linux-6.12.112/.config").read_text()
        return [line for line in text.splitlines() if "INITRAMFS" not in line and "CONFIG_RD_" not in line]
    if config("connector1") != config("connector1-live"):
        raise ValueError("the live kernel's configuration differs from the firmware's")


def build(work, jobs):
    output = work / "connector1-live"
    make = ["make", "-C", str(work / "buildroot-2025.02.18"), f"O={output}", f"BR2_EXTERNAL={work / 'external'}",
            f"BR2_DL_DIR={project / 'downloads'}"]
    subprocess.run(make + [f"BR2_DEFCONFIG={work / 'external/board/connector1/live/defconfig'}", "defconfig"],
                   check=True)
    board = project / "board/connector1"
    digest = hashlib.sha256()
    for path in sorted([project / "external.mk", project / "kernel-revision", board / "linux.fragment",
                        *(board / "dts").rglob("*.dts"), *(board / "patches").rglob("*.patch"),
                        board / "galdrun-connector1-audio.c", project / "board/common/galdrun-outputs.h"]):
        digest.update(path.read_bytes())
    stamp = output / ".raumfeld-kernel-inputs"
    if (output / "build/linux-6.12.112").is_dir() and (
            not stamp.exists() or stamp.read_text() != digest.hexdigest()):
        subprocess.run(make + ["linux-dirclean"], check=True)
    log_path = project / "logs/connector1-live.log"
    with open(log_path, "wb") as log:
        result = subprocess.run(make + [f"-j{jobs}"], stdout=log, stderr=subprocess.STDOUT)
    if result.returncode:
        raise RuntimeError(f"Live kernel build failed; see {log_path}")
    stamp.write_text(digest.hexdigest())

    uimage = (output / "images/uImage").read_bytes()
    check_uimage(uimage)
    check_flash_is_read_only(work, output)
    check_same_kernel(work, output)
    rootfs = (project / "output/connector1/rootfs.squashfs").read_bytes()
    if rootfs[:4] != b"hsqs":
        raise ValueError("root filesystem is not a squashfs")
    image = uimage.ljust(ROOTFS_OFFSET, b"\0") + rootfs
    destination = project / "output/connector1/live"
    destination.mkdir(parents=True, exist_ok=True)
    (destination / "connect.img").write_bytes(image)
    (destination / "manifest.json").write_text(json.dumps({
        "purpose": "live test from the USB stick; writes no flash",
        "board": "raumfeld-connector1", "image_size": len(image),
        "image_sha256": hashlib.sha256(image).hexdigest(),
        "uimage_size": len(uimage), "uimage_limit": ROOTFS_OFFSET, "rootfs_size": len(rootfs),
        "vendor_code_included": False, "tested_on_device": False,
    }, indent=2) + "\n", newline="\n")
    print(f"Live image: {destination / 'connect.img'} (uImage {len(uimage)} of {ROOTFS_OFFSET} bytes)")


if __name__ == "__main__":
    build(Path(sys.argv[1]), int(sys.argv[2]))
