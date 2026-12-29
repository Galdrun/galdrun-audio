"""Build the Connector 1 USB installation image on the host; never flashes hardware.

With Reset held, the factory bootloader starts the uImage at the start of
connect.img on a FAT32 stick. As in Teufel's own connect.img the rest follows at
0x4e4000, which the installer reads from the stick:

    0x000000  installer uImage: pxa-impedance-matcher + device tree + kernel with initramfs
    0x4e4000  the payload, a plain tar

Usage: build-connector1-installer.py <work directory> <jobs>
"""
from pathlib import Path
import hashlib
import importlib.util
import io
import json
import re
import shutil
import struct
import subprocess
import sys
import tarfile
import zlib

project = Path(__file__).resolve().parents[1]
PAYLOAD_OFFSET = 0x4E4000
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
    if len(data) > PAYLOAD_OFFSET:
        raise ValueError(f"uImage is {len(data)} bytes, over the {PAYLOAD_OFFSET} before the payload")


def check_flash_protection(work, output):
    """Both kernels may write the UBI partition only, in a format the bootloader reads."""
    config = (output / "images/linux.config").read_text()
    if not re.search(r"^CONFIG_UBIFS_FS_LZO=y$", config, re.M) or re.search(r"^CONFIG_UBIFS_FS_ZSTD=", config, re.M):
        raise ValueError("UBIFS must use LZO and not zstd")
    dtb = output / "images/pxa300-galdrun-connector1.dtb"
    fdtget = next(tool for tool in (tree / "host/bin/fdtget" for tree in (output, work / "connector2")) if tool.exists())
    path = "/pxabus/nand-controller@43100000/nand@0/partitions"

    def query(option, node):
        return subprocess.run([fdtget, option, dtb, node], check=True, capture_output=True, text=True).stdout.split()
    writable = {name: "read-only" not in query("-p", f"{path}/{name}") for name in query("-l", path)}
    if writable != {"partition@0": False, "partition@a0000": False, "partition@c0000": False, "partition@120000": True}:
        raise ValueError(f"unexpected flash partitions (True: writable): {writable}")


def build_installer_kernel(work, jobs):
    output = work / "connector1-installer"
    make = ["make", "-C", str(work / "buildroot-2025.02.18"), f"O={output}", f"BR2_EXTERNAL={work / 'external'}",
            f"BR2_DL_DIR={project / 'downloads'}"]
    subprocess.run(make + [f"BR2_DEFCONFIG={work / 'external/board/connector1/installer/defconfig'}", "defconfig"],
                   check=True)
    board = project / "board/connector1"
    digest = hashlib.sha256()
    for path in sorted([project / "external.mk", project / "kernel-revision", board / "linux.fragment",
                        board / "installer/linux.fragment",
                        *(board / "dts").rglob("*.dts"), *(board / "patches").rglob("*.patch"),
                        board / "galdrun-connector1-audio.c", project / "board/common/galdrun-outputs.h"]):
        digest.update(path.read_bytes())
    stamp = output / ".raumfeld-kernel-inputs"
    if (output / "build/linux-6.12.112").is_dir() and (
            not stamp.exists() or stamp.read_text() != digest.hexdigest()):
        subprocess.run(make + ["linux-dirclean"], check=True)
    log_path = project / "logs/connector1-installer.log"
    with open(log_path, "wb") as log:
        result = subprocess.run(make + [f"-j{jobs}"], stdout=log, stderr=subprocess.STDOUT)
        if not result.returncode:
            result = subprocess.run(make + ["legal-info"], stdout=log, stderr=subprocess.STDOUT)
    if result.returncode:
        raise RuntimeError(f"Installer build failed; see {log_path}")
    stamp.write_text(digest.hexdigest())
    return output


def export_licenses(work, licenses):
    """What connect.img contains, by license: Buildroot's legal-info of the firmware and the installer."""
    shutil.rmtree(licenses, ignore_errors=True)
    # Collected by the firmware's post-build; both trees use the same toolchain.
    collected = work / "connector1/target/usr/share/licenses"
    for name, tree in (("firmware", "connector1"), ("installer", "connector1-installer")):
        info = work / tree / "legal-info"
        shutil.copytree(info / "licenses", licenses / name)
        shutil.copy2(info / "manifest.csv", licenses / name / "manifest.csv")
        shutil.copytree(collected / "toolchain-external-bootlin", licenses / name / "toolchain-external-bootlin")
    shutil.copytree(collected / "lbtf-sdio-firmware", licenses / "firmware/lbtf-sdio-firmware")
    spec = importlib.util.spec_from_file_location("source_bundle", project / "scripts/source-bundle.py")
    bundle = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(bundle)
    tag = bundle.tag(work, "connector1")
    (licenses / "SOURCE.txt").write_text(
        "connect.img contains GPL and other open-source software. The source of its GPL and\n"
        "LGPL packages, in exactly the versions and with the patches built into it, is\n"
        f"  {bundle.REPOSITORY}/releases/download/{tag}/{tag}.tar\n"
        "Galdrun's own parts (board files, device tree, kernel driver) are the Galdrun\n"
        "repository at the tag of this release; hardware/buildroot/README.md builds the image.\n"
        "manifest.csv in each folder lists every package with its version, license and\n"
        "source archive.\n", newline="\n")
    return tag


def build(work, jobs):
    firmware = work / "connector1"
    installer = build_installer_kernel(work, jobs)
    for output in (firmware, installer):
        check_uimage((output / "images/uImage").read_bytes())
        check_flash_protection(work, output)
    if 'CONFIG_CMDLINE_FORCE=y\n' not in (installer / "images/linux.config").read_text():
        raise ValueError("the installer kernel would attach the flash at boot")

    uimage = (installer / "images/uImage").read_bytes()
    payloads = {"rootfs.tgz": (firmware / "images/rootfs.tar.gz").read_bytes(),
                "uImage": (firmware / "images/uImage").read_bytes()}
    files = [f"{hashlib.md5(payloads['uImage']).hexdigest()}  boot/uImage\n"]
    unpacked = len(payloads["uImage"])
    with tarfile.open(firmware / "images/rootfs.tar.gz") as archive:
        for member in archive:
            name = member.name.removeprefix("./")
            if name.startswith("/") or ".." in Path(name).parts or "\n" in name or "\\" in name:
                raise ValueError(f"Unsafe archive member: {name}")
            if member.isfile():
                content = archive.extractfile(member).read()
                unpacked += (len(content) + 4095) // 4096 * 4096
                files.append(f"{hashlib.md5(content).hexdigest()}  {name}\n")
    if unpacked > 70 * 1024 * 1024:
        raise ValueError(f"Root filesystem needs {unpacked} bytes; the limit is 70 MiB for the 81 MiB volume")
    payloads["files.md5"] = "".join(files).encode()
    payloads["payload.md5"] = "".join(
        f"{hashlib.md5(content).hexdigest()}  {name}\n" for name, content in payloads.items()).encode()

    data = io.BytesIO()
    with tarfile.open(fileobj=data, mode="w", format=tarfile.USTAR_FORMAT) as archive:
        for name, content in payloads.items():
            member = tarfile.TarInfo(name)
            member.size = len(content)
            member.mode = 0o644
            archive.addfile(member, io.BytesIO(content))
    image = uimage.ljust(PAYLOAD_OFFSET, b"\0") + data.getvalue()
    destination = project / "output/connector1/usb-install"
    destination.mkdir(parents=True, exist_ok=True)
    (destination / "connect.img").write_bytes(image)
    (destination / "installer-manifest.json").write_text(json.dumps({
        "purpose": "USB firmware + client installation, NOT a non-flashing probe",
        "board": "raumfeld-connector1", "image_size": len(image),
        "image_sha256": hashlib.sha256(image).hexdigest(),
        "layout": {"installer_uimage": 0, "payload_tar": PAYLOAD_OFFSET},
        "installer_uimage_size": len(uimage),
        "payloads": {name: {"size": len(content), "sha256": hashlib.sha256(content).hexdigest()}
                     for name, content in payloads.items()},
        "rootfs_unpacked_bytes": unpacked,
        "installer_writes_mtd": [3], "installer_preserves_mtd": [0, 1, 2],
        "vendor_code_included": False, "physical_install_tested": False,
    }, indent=2) + "\n", newline="\n")
    export_licenses(work, destination / "licenses")
    print(f"PASS: USB installer built: {destination / 'connect.img'} "
          f"(uImage {len(uimage)} of {PAYLOAD_OFFSET} bytes, root filesystem {unpacked >> 20} MiB)")


if __name__ == "__main__":
    build(Path(sys.argv[1]), int(sys.argv[2]))
