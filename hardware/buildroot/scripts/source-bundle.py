"""The source of the GPL and LGPL software in an image family, as one release asset.

GPLv2 section 3(a): the source is offered from the same place as the image, so the
GitHub release that publishes the images points to a release holding this tar.
The tag is a hash of the bundled sources, so one bundle serves every Galdrun release
until Buildroot, a package or a kernel patch changes. Families: connector1
(connect.img), connector2 (connect2.img, the default) and rpi (the Raspberry Pi client and server images; the
server images add only non-GPL software to the client image of their board).

Usage: source-bundle.py <work directory> --tag [connector1|connector2|rpi]
       source-bundle.py <work directory> --write <file.tar> [connector1|connector2|rpi]
       source-bundle.py <work directory> --note rpi <licenses folder>...
"""
from pathlib import Path
import csv
import hashlib
import io
import sys
import tarfile
import urllib.request

project = Path(__file__).resolve().parents[1]
REPOSITORY = "https://github.com/Galdrun/galdrun-audio"
# gcc: whose runtime libraries (libatomic, libgcc_s, libstdc++) the images ship: 13.3.0 of
# the Bootlin toolchains, 14.3.0 of the ARMv6 to ARMv8 client toolchains.
FAMILIES = {
    "connector1": {"trees": ("connector1", "connector1-installer"), "images": "connect.img", "noun": "image",
                   "toolchain": "the Bootlin armv5-eabi 2024.05-1 toolchain", "gcc": ("13.3.0",)},
    "connector2": {"trees": ("connector2", "connector2-installer"), "images": "connect2.img", "noun": "image",
                   "toolchain": "the Bootlin armv7-eabihf 2024.05-1 and the client's toolchain",
                   "gcc": ("13.3.0", "14.3.0")},
    "rpi": {"trees": ("rpi1", "rpi3", "rpi4", "rpi5"),
            "images": "Raspberry Pi images (galdrun-rpi<N>-sdcard.img.gz, galdrun-server-rpi<N>-sdcard.img.gz)",
            "noun": "images",
            "toolchain": "the Bootlin armv6-eabihf, armv7-eabihf and aarch64 2024.05-1 and the client's toolchains",
            "gcc": ("13.3.0", "14.3.0")},
}
TREES = FAMILIES["connector2"]["trees"]
# Every family's Bootlin toolchain (2024.05-1) has this glibc; it ships in the images
# (LGPL). Buildroot's legal-info only saves the binary toolchain, so its source comes
# from Bootlin's own source mirror.
GLIBC = "glibc-2.39-74-g198632a05f6c7b9ab67d3331d8caace9ceabb685"
GLIBC_URL = f"https://toolchains.bootlin.com/downloads/releases/sources/{GLIBC}/{GLIBC}.tar.gz"
GLIBC_SHA256 = "2858e8e47c4c0df32b526c56d5590ec939e8178201ee9526bb070999ce4aa1f2"
GCC_SHA256 = {"13.3.0": "0845e9621c9543a13f484e94584a49ffc0129970e9914624235fc1d061a0c083",
              "14.3.0": "e0dc77297625631ac8e50fa92fffefe899a4eb702592da5c32ef04e2293aca3a"}
BUILDROOT = "buildroot-2025.02.18.tar.xz"


def toolchain_archive(url, sha256):
    path = project / "downloads/toolchain-sources" / url.rsplit("/", 1)[1]
    if not path.exists():
        path.parent.mkdir(parents=True, exist_ok=True)
        part = path.with_suffix(".part")
        with urllib.request.urlopen(url) as response, open(part, "wb") as out:
            while chunk := response.read(1 << 20):
                out.write(chunk)
        part.rename(path)
    if hashlib.sha256(path.read_bytes()).hexdigest() != sha256:
        raise ValueError(f"{path} does not match its pinned SHA-256")
    return path


def members(work, trees=TREES, gcc=()):
    """(archive name, file) for every bundled file, firmware tree first."""
    found = {}
    for tree in trees:
        info = work / tree / "legal-info"
        hashes = {}
        for line in (info / "legal-info.sha256").read_text().splitlines():
            digest, name = line.split("  ", 1)
            hashes[name] = digest
        with open(info / "manifest.csv", newline="") as manifest:
            for row in csv.DictReader(manifest):
                if "GPL" not in row["LICENSE"]:
                    continue
                folder = f"{row['PACKAGE']}-{row['VERSION']}"
                files = {name: digest for name, digest in hashes.items() if name.startswith(f"sources/{folder}/")}
                if not files:
                    raise ValueError(f"{tree}: no saved source for {folder}")
                if folder in found and found[folder][1] != files:
                    folder = f"{tree}/{folder}"  # same package, other patches: keep both
                found.setdefault(folder, (info, files))
    result = []
    for folder, (info, files) in sorted(found.items()):
        prefix = folder.rsplit("/", 1)[0] + "/" if "/" in folder else ""
        result += [(f"{prefix}{name}", info / name) for name in sorted(files)]
    result.append((f"toolchain/{GLIBC}.tar.gz", toolchain_archive(GLIBC_URL, GLIBC_SHA256)))
    for version in gcc:
        url = f"https://gcc.gnu.org/pub/gcc/releases/gcc-{version}/gcc-{version}.tar.xz"
        result.append((f"toolchain/gcc-{version}.tar.xz", toolchain_archive(url, GCC_SHA256[version])))
    result.append((f"buildroot/{BUILDROOT}", project / "downloads" / BUILDROOT))
    for tree in trees:
        result.append((f"manifest/{tree}.csv", work / tree / "legal-info/manifest.csv"))
    return result


def family_members(work, family):
    return members(work, FAMILIES[family]["trees"], FAMILIES[family]["gcc"])


def tag(work, family="connector2"):
    digest = hashlib.sha256()
    for name, path in family_members(work, family):
        if not name.startswith("manifest/"):
            digest.update(name.encode() + b"\0" + hashlib.sha256(path.read_bytes()).digest())
    return f"{family}-sources-{digest.hexdigest()[:12]}"


def readme(name, family="connector2"):
    images, noun = FAMILIES[family]["images"], FAMILIES[family]["noun"]
    return (
        f"{name}: the source of the GPL and LGPL software in Galdrun's {images}\n\n"
        "sources/     each package as Buildroot saved it: upstream archive plus the patches applied\n"
        f"toolchain/   glibc and GCC (its runtime libraries) of {FAMILIES[family]['toolchain']}\n"
        f"buildroot/   Buildroot itself, which builds the {noun}\n"
        f"manifest/    every package in the {noun} with its version and license\n\n"
        f"Galdrun's own parts (board files, device tree, kernel driver, configs) are in\n{REPOSITORY}\n"
        f"under hardware/buildroot/ at the tag of the firmware release; its README builds the {noun}.\n")


def note(work, family, folders):
    """SOURCE.txt in each image's licenses folder: where the bundle of its sources is."""
    name = tag(work, family)
    for folder in folders:
        (Path(folder) / "SOURCE.txt").write_text(
            "This image contains GPL and other open-source software. The source of its GPL and\n"
            "LGPL packages, in exactly the versions and with the patches built into it, is\n"
            f"  {REPOSITORY}/releases/download/{name}/{name}.tar\n"
            "Galdrun's own parts (board files, device tree, configs) are the Galdrun repository\n"
            "at the tag of this release; hardware/buildroot/board/rpi/README.md builds the image.\n"
            "manifest.csv lists every package with its version, license and source archive.\n", newline="\n")
    return name


def write(work, path, family="connector2"):
    name = tag(work, family)
    with tarfile.open(path, "w", format=tarfile.PAX_FORMAT) as archive:
        text = readme(name, family).encode()
        info = tarfile.TarInfo(f"{name}/README.txt")
        info.size, info.mode = len(text), 0o644
        archive.addfile(info, io.BytesIO(text))
        for member, source in family_members(work, family):
            info = archive.gettarinfo(source, f"{name}/{member}")
            info.mode, info.uid, info.gid, info.uname, info.gname = 0o644, 0, 0, "root", "root"
            with open(source, "rb") as data:
                archive.addfile(info, data)
    return name


if __name__ == "__main__":
    args = sys.argv[1:]
    if len(args) in (2, 3) and args[1] == "--tag" and (not args[2:] or args[2] in FAMILIES):
        print(tag(Path(args[0]), *args[2:]))
    elif len(args) in (3, 4) and args[1] == "--write" and (not args[3:] or args[3] in FAMILIES):
        print(write(Path(args[0]), Path(args[2]), *args[3:]))
    elif len(args) >= 4 and args[1:3] == ["--note", "rpi"]:
        print(note(Path(args[0]), "rpi", args[3:]))
    else:
        sys.exit(__doc__)
