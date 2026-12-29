#!/usr/bin/env python3
"""Pack an OTA kernel bundle: galdrun-kernel-v<version>-<target>.tar.gz.

    kernel-bundle.py OUTPUT_DIR TARGET RELEASE [--modules DIR] NAME=PATH...

TARGET is the board in /etc/galdrun-board.json (raumfeld-connector1, raumfeld-connector2,
raspberrypi-rpi4, connector3), RELEASE the kernel's `uname -r`,
<linux version>-galdrun<revision> (external.mk), which gives the bundle version
<linux version>.<revision>. NAME=PATH adds a file or a directory under NAME;
--modules adds the kernel's module directory as lib/modules/RELEASE. The
bundle also holds kernel-manifest (target, version, release) and SHA256SUMS
over every file, both read by board/common/overlay/usr/sbin/galdrun-kernel-update.
"""
import argparse
import hashlib
import io
import re
import tarfile
from pathlib import Path


def files_under(name, path):
    if path.is_dir():
        for child in sorted(path.rglob('*')):
            # A module tree's build/source links point into the build host.
            if child.is_file() and not child.is_symlink():
                yield f'{name}/{child.relative_to(path).as_posix()}', child
    elif path.is_file():
        yield name, path
    else:
        raise SystemExit(f'Missing bundle input: {path}')


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument('output', type=Path)
    parser.add_argument('target')
    parser.add_argument('release')
    parser.add_argument('--modules', type=Path)
    parser.add_argument('entries', nargs='+')
    args = parser.parse_args()
    match = re.fullmatch(r'(\d+\.\d+\.\d+)-galdrun(\d+)', args.release)
    if not match or not re.fullmatch(r'[a-z0-9][a-z0-9-]*', args.target):
        raise SystemExit(f'Unexpected kernel release or target: {args.release} {args.target}')
    version = f'{match[1]}.{match[2]}'
    members = []
    for entry in args.entries:
        name, _, path = entry.partition('=')
        members += files_under(name, Path(path))
    if args.modules:
        if args.modules.name != args.release:
            raise SystemExit(f'Module directory {args.modules} is not for {args.release}')
        members += files_under(f'lib/modules/{args.release}', args.modules)
    names = [name for name, _ in members]
    if len(set(names)) != len(names) or any(n.startswith(('/', '../')) or '/../' in n for n in names):
        raise SystemExit('Duplicate or unsafe bundle paths')
    manifest = f'target={args.target}\nversion={version}\nrelease={args.release}\n'.encode()
    sums = ''.join(f'{hashlib.sha256(path.read_bytes()).hexdigest()}  {name}\n'
                   for name, path in members).encode()
    args.output.mkdir(parents=True, exist_ok=True)
    bundle = args.output / f'galdrun-kernel-v{version}-{args.target}.tar.gz'
    for old in args.output.glob(f'galdrun-kernel-v*-{args.target}.tar.gz'):
        old.unlink()

    def add(tar, name, data, mode=0o644):
        info = tarfile.TarInfo(name)
        info.size, info.mode, info.mtime = len(data), mode, 0
        tar.addfile(info, io.BytesIO(data))

    # Reproducible: fixed order, owner and time.
    with open(bundle, 'wb') as raw, tarfile.open(fileobj=raw, mode='w:gz', compresslevel=9) as tar:
        add(tar, 'kernel-manifest', manifest)
        add(tar, 'SHA256SUMS', sums)
        for name, path in members:
            add(tar, name, path.read_bytes(), 0o755 if path.stat().st_mode & 0o111 else 0o644)
    print(f'Kernel bundle: {bundle} ({bundle.stat().st_size} bytes, {version})')


if __name__ == '__main__':
    main()
