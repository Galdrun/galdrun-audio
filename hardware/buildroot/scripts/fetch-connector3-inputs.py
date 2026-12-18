#!/usr/bin/env python3
"""Fill hardware/buildroot/private/connector3 with what a Connector 3 build needs.

    python3 -I fetch-connector3-inputs.py [--private DIR] [--downloads DIR]

None of these files may be committed or shipped on their own. Each one is checked
against its pinned SHA-256:

  fit-signing/verified-boot.key, .crt   The FIT signing key the factory U-Boot
      accepts (Teufel's). Only checked, not fetched: it came from Teufel's GPL
      archive (legal-info-2021-10.zip, member
      legal-info-imx7/sources/uboot-signed-b1065599341/...), which Teufel
      replaced on 2026-11-23 without it. Whoever has an older copy of that
      archive can take keys/verified-boot.* from that member.
  pcie8897-working-reference.bin        The approved Marvell radio firmware
      15.87.19.p14 (board/connector3/firmware/source.json). Taken from the
      official connect3.img (stock, else the beta channel), kept in DOWNLOADS.
  id_ed25519, id_ed25519.pub            This builder's own SSH key for the RAM
      and installer development profiles; generated when missing. Release
      root filesystems drop it.

A file already there is kept when its hash is right; a wrong one is an error,
never overwritten.
"""
import argparse
import hashlib
import shutil
import struct
import subprocess
import sys
import tarfile
import tempfile
import urllib.request
import zlib
from pathlib import Path

SIGNING = {
    'verified-boot.key': '2cea4ce82ebbe786779c8b4e54ba849421c5710772485cb5b344bea7274fe088',
    'verified-boot.crt': '8bb9293aa21c8f4cbf7f90867935b52bea11d0aa93b5df4e8a565eb1f65da1c1',
}
IMAGES = (('connect3.img', 'https://updates.raumfeld.com/images/connect3.img'),
          ('connect3-beta.img', 'https://testing.raumfeld.com/beta/images/connect3.img'))
RADIO = 'pcie8897-working-reference.bin'
RADIO_SHA256 = 'b2c5e7f4f88b061b92be8113ddd5ec688da94729c3a5d07bec9e334335499538'
RADIO_PATH = 'lib/firmware/mrvl/pcie8897_uapsta.bin'


def sha256(data):
    return hashlib.sha256(data).hexdigest()


def present(path, digest):
    """True when the file is there and right; an error when it is there and wrong."""
    if not path.exists():
        return False
    if sha256(path.read_bytes()) != digest:
        raise SystemExit(f'{path} exists but is not the expected file; move it away to fetch it again')
    print(f'ok        {path}')
    return True


def store(path, data, digest):
    if sha256(data) != digest:
        raise SystemExit(f'{path.name}: the downloaded file is not the expected one ({sha256(data)})')
    path.parent.mkdir(parents=True, exist_ok=True)
    part = path.with_name(path.name + '.part')
    part.write_bytes(data)
    part.chmod(0o600)
    part.replace(path)
    print(f'fetched   {path}')


def check_signing(directory):
    if not all([present(directory / name, digest) for name, digest in SIGNING.items()]):
        raise SystemExit(f'Missing the FIT signing key in {directory} (verified-boot.key and .crt); '
                         'it cannot be fetched any more, see this script\'s description')


def download(url, path):
    print(f'download  {url}')
    part = path.with_name(path.name + '.part')
    with urllib.request.urlopen(url, timeout=120) as response, open(part, 'wb') as file:
        shutil.copyfileobj(response, file, 1 << 20)
    part.replace(path)


def radio_from(image):
    """The radio firmware from the official image: FIT, then Teufel's ext2 recovery
    file system with the system's rootfs.tgz (read with e2fsprogs' debugfs)."""
    data = image.read_bytes()
    for offset in range(0, len(data) - 2048, 512):
        if data[offset + 1080:offset + 1082] == b'\x53\xef':  # the first ext2 superblock
            break
    else:
        return None
    blocks, log_size = struct.unpack_from('<I', data, offset + 1028)[0], struct.unpack_from('<I', data, offset + 1048)[0]
    with tempfile.TemporaryDirectory(dir=image.parent) as work:
        filesystem, rootfs = Path(work) / 'recovery.ext2', Path(work) / 'rootfs.tgz'
        filesystem.write_bytes(data[offset:offset + (blocks << (10 + log_size))])
        subprocess.run(['debugfs', '-R', f'dump /rootfs.tgz {rootfs}', str(filesystem)],
                       check=True, capture_output=True)
        if not rootfs.exists():
            return None
        try:
            with tarfile.open(rootfs, mode='r|gz') as tar:
                for member in tar:
                    if member.isfile() and member.name.lstrip('./') == RADIO_PATH:
                        return tar.extractfile(member).read()
        except (tarfile.TarError, OSError, EOFError, zlib.error):
            return None
    return None


def fetch_radio(directory, downloads):
    if present(directory / RADIO, RADIO_SHA256):
        return
    downloads.mkdir(parents=True, exist_ok=True)
    for name, url in IMAGES:
        image = downloads / name
        if not image.exists():
            try:
                download(url, image)
            except OSError as error:
                print(f'skipped   {url}: {error}')
                continue
        data = radio_from(image)
        if data is not None and sha256(data) == RADIO_SHA256:
            store(directory / RADIO, data, RADIO_SHA256)
            return
        print(f'skipped   {image}: no approved {RADIO_PATH} in it')
    raise SystemExit(f'No official connect3.img with the approved radio firmware; put one into {downloads}, '
                     'or extract /lib/firmware/mrvl/pcie8897_uapsta.bin from your own Connector 3')


def make_ssh_key(directory):
    key = directory / 'id_ed25519'
    if (directory / 'id_ed25519.pub').exists():
        print(f'ok        {key}.pub')
        return
    if key.exists():
        raise SystemExit(f'{key} has no {key.name}.pub; restore it or move the key away')
    subprocess.run(['ssh-keygen', '-q', '-t', 'ed25519', '-N', '', '-C', 'galdrun-connector3-build', '-f', str(key)],
                   check=True)
    print(f'generated {key}.pub (your own key for the RAM and installer development profiles)')


def main():
    root = Path(__file__).resolve().parents[1]
    parser = argparse.ArgumentParser(description=__doc__.split('\n\n')[0])
    parser.add_argument('--private', type=Path, default=root / 'private/connector3')
    parser.add_argument('--downloads', type=Path, default=root / 'downloads')
    args = parser.parse_args()
    args.private.mkdir(parents=True, exist_ok=True)
    fetch_radio(args.private, args.downloads)
    make_ssh_key(args.private)
    check_signing(args.private / 'fit-signing')


if __name__ == '__main__':
    sys.exit(main())
