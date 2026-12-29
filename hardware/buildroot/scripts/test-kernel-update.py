"""Run galdrun-kernel-update against a fake Connector 1 kernel file, Connector 2 NAND and Pi boot partition."""
from pathlib import Path
import hashlib
import io
import os
import subprocess
import tarfile
import tempfile
import time

source = (Path(__file__).resolve().parents[1] / 'board/common/overlay/usr/sbin/galdrun-kernel-update').read_text()


def bundle(path, target, release, files):
    sums = ''.join(f'{hashlib.sha256(data).hexdigest()}  {name}\n' for name, data in files.items())
    files = {'kernel-manifest': f'target={target}\nversion=x\nrelease={release}\n'.encode(),
             'SHA256SUMS': sums.encode(), **files}
    with tarfile.open(path, 'w:gz') as tar:
        for name, data in files.items():
            info = tarfile.TarInfo(name)
            info.size = len(data)
            tar.addfile(info, io.BytesIO(data))
    return hashlib.sha256(path.read_bytes()).hexdigest()


class Device:
    def __init__(self, root, board):
        self.root = root
        for name in ('bin', 'state', 'boot', 'dev', 'modules', 'sys'):
            (root / name).mkdir()
        (root / 'board.json').write_text('{\n  "board": "' + board + '"\n}\n')
        (root / 'mounts').write_text(f'/dev/root / ext4 rw 0 0\nboot {root}/boot vfat rw 0 0\n')
        (root / 'bootdev').write_text('')
        mtd = ''
        for number, name, size in ((6, 'Kernel', 0x600000), (7, 'DTB', 0x40000)):
            mtd += f'mtd{number}: {size:08x} 00020000 "{name}"\n'
            (root / f'sys/mtd{number}').mkdir()
            (root / f'sys/mtd{number}/flags').write_text('0x400\n')
            (root / f'dev/mtd{number}').write_bytes(b'old')
        (root / 'mtd').write_text(mtd)
        log = root / 'calls'
        fakes = {
            'uname': 'echo "$FAKE_RELEASE"',
            'reboot': f'echo reboot "$@" >> {log}',
            'galdrun-tryboot': f'echo tryboot >> {log}',
            'flash_erase': ': > "$2"',
            'nandwrite': 'cat "$4" > "$3"',
            'nanddump': 'cat "$8" > "$7"',
            # remount,rw / remount,ro as on the Pi: a read-only boot refuses writes.
            'mount': f'''case "$2" in
    remount,rw) from=ro to=rw mode=755 ;;
    remount,ro) from=rw to=ro mode=555 ;;
    *) echo mount >> {log}; exit 0 ;;
esac
chmod "$mode" "$3" && sed -i "s/vfat $from/vfat $to/" {root}/mounts''',
            'umount': ':',
            'sleep': '[ "$1" = 1 ] && exec /bin/sleep 1; exit 0',
            'client': f'echo client "$@" >> {log}',
        }
        for name, body in fakes.items():
            (root / 'bin' / name).write_text('#!/bin/sh\n' + body + '\n')
            (root / 'bin' / name).chmod(0o755)
        text = source
        for old, new in (('state=/var/lib/galdrun-kernel', f'state={root}/state'),
                         ('boot=/boot', f'boot={root}/boot'),
                         ('bootdev=/dev/mmcblk0p1', f'bootdev={root}/bootdev'),
                         ('modules=/lib/modules', f'modules={root}/modules'),
                         ('board_file=/etc/galdrun-board.json', f'board_file={root}/board.json'),
                         ('trial_seconds=600', 'trial_seconds=1'),
                         ('[ -b "$bootdev" ]', '[ -e "$bootdev" ]'),
                         ('/proc/mounts', f'{root}/mounts'), ('/proc/mtd', f'{root}/mtd'),
                         ('/sys/class/mtd/', f'{root}/sys/'), ('"/dev/$dev"', f'"{root}/dev/$dev"')):
            assert old in text, old
            text = text.replace(old, new)
        self.script = root / 'galdrun-kernel-update'
        self.script.write_text(text)

    def run(self, release, *args):
        env = dict(os.environ, PATH=f'{self.root}/bin:{os.environ["PATH"]}', FAKE_RELEASE=release)
        result = subprocess.run(['sh', str(self.script), *args], env=env, capture_output=True, text=True, timeout=20)
        return result

    def boot_is_read_only(self):
        return 'vfat ro' in (self.root / 'mounts').read_text()

    def calls(self):
        path = self.root / 'calls'
        return path.read_text().split('\n')[:-1] if path.exists() else []

    def status(self, release):
        result = self.run(release, 'status')
        assert result.returncode == 0, result.stderr
        return dict(line.split('=', 1) for line in result.stdout.splitlines())


with tempfile.TemporaryDirectory(prefix='galdrun-kernel-c1-') as temp:
    device = Device(Path(temp), 'raumfeld-connector1')
    boot = device.root / 'boot'
    assert device.status('6.12.112-galdrun4')['reason'] == f'no kernel file {boot}/uImage'
    (boot / 'uImage').write_bytes(b'old')
    (device.root / 'modules/6.12.112-galdrun4').mkdir()
    status = device.status('6.12.112-galdrun4')
    assert status == {'target': 'raumfeld-connector1', 'version': '6.12.112.4', 'supported': '1', 'trial': '0'}, status
    package = device.root / 'package.tar.gz'
    files = {'uImage': b'new kernel', 'lib/modules/6.12.112-galdrun5/a.ko': b'm'}

    # A failed write (cp that stops halfway) keeps the old kernel and drops the new modules.
    (device.root / 'bin/cp').write_text('#!/bin/sh\necho half > "$2"\nexit 1\n')
    (device.root / 'bin/cp').chmod(0o755)
    sha = bundle(package, 'raumfeld-connector1', '6.12.112-galdrun5', files)
    device.run('6.12.112-galdrun4', 'install', str(package), sha, str(device.root / 'bin/client'))
    assert device.calls() == ['client'], device.calls()
    assert [(p.name, p.read_bytes()) for p in boot.iterdir()] == [('uImage', b'old')]
    assert not (device.root / 'modules/6.12.112-galdrun5').exists()
    status = device.status('6.12.112-galdrun4')
    assert status['trial'] == '0' and status['error'] == f'cannot write {boot}/uImage', status
    (device.root / 'bin/cp').unlink()
    (device.root / 'calls').unlink()

    sha = bundle(package, 'raumfeld-connector1', '6.12.112-galdrun5', files)
    result = device.run('6.12.112-galdrun4', 'install', str(package), sha, str(device.root / 'bin/client'))
    assert device.calls() == ['reboot', 'reboot -f', 'client'], (device.calls(), result.stderr)
    assert [(p.name, p.read_bytes()) for p in boot.iterdir()] == [('uImage', b'new kernel')]
    assert device.run('6.12.112-galdrun5', 'boot').returncode == 0
    assert sorted(p.name for p in (device.root / 'modules').iterdir()) == ['6.12.112-galdrun4', '6.12.112-galdrun5']
    status = device.status('6.12.112-galdrun5')
    assert status == {'target': 'raumfeld-connector1', 'version': '6.12.112.5', 'supported': '1', 'trial': '0'}, status

with tempfile.TemporaryDirectory(prefix='galdrun-kernel-c2-') as temp:
    device = Device(Path(temp), 'raumfeld-connector2')
    (device.root / 'modules/6.12.112').mkdir()
    (device.root / 'modules/6.12.100-galdrun1').mkdir()
    status = device.status('6.12.112')
    assert status == {'target': 'raumfeld-connector2', 'version': '6.12.112', 'supported': '1', 'trial': '0'}, status
    assert device.status('6.12.112-galdrun3')['version'] == '6.12.112.3'

    package = device.root / 'package.tar.gz'
    sha = bundle(package, 'raspberrypi-rpi4', '6.12.112-galdrun2', {'kernel.uImage': b'k'})
    result = device.run('6.12.112', 'install', str(package), sha, str(device.root / 'bin/client'), '--config', 'x')
    assert device.calls() == ['client --config x'], (device.calls(), result.stderr)
    assert device.status('6.12.112')['error'] == 'the kernel bundle is for raspberrypi-rpi4, not raumfeld-connector2'
    assert (device.root / 'dev/mtd6').read_bytes() == b'old' and not package.exists()

    sha = bundle(package, 'raumfeld-connector2', '6.12.112-galdrun2',
                 {'kernel.uImage': b'new kernel', 'dts.cramfs': b'new dtb', 'lib/modules/6.12.112-galdrun2/a.ko': b'm'})
    (device.root / 'calls').unlink()
    result = device.run('6.12.112', 'install', str(package), sha, str(device.root / 'bin/client'))
    assert device.calls() == ['reboot', 'reboot -f', 'client'], (device.calls(), result.stderr)
    assert (device.root / 'dev/mtd6').read_bytes() == b'new kernel'
    assert (device.root / 'dev/mtd7').read_bytes() == b'new dtb'
    assert (device.root / 'modules/6.12.112-galdrun2/a.ko').read_bytes() == b'm'
    assert device.status('6.12.112') == {'target': 'raumfeld-connector2', 'version': '6.12.112', 'supported': '1', 'trial': '1'}

    # The new kernel started: it stays, with the modules of it and the one before.
    assert device.run('6.12.112-galdrun2', 'boot').returncode == 0
    assert sorted(p.name for p in (device.root / 'modules').iterdir()) == ['6.12.112', '6.12.112-galdrun2']
    assert device.status('6.12.112-galdrun2')['trial'] == '0'

    (device.root / 'sys/mtd6/flags').write_text('0x800\n')
    assert device.status('6.12.112-galdrun2')['reason'] == 'the kernel partitions are not writable'

with tempfile.TemporaryDirectory(prefix='galdrun-kernel-pi-') as temp:
    device = Device(Path(temp), 'raspberrypi-rpi4')
    boot = device.root / 'boot'
    (boot / 'config.txt').write_text('kernel=Image\narm_64bit=1\ninclude galdrun-audio.txt\n')
    (boot / 'Image').write_bytes(b'old')
    (boot / 'bcm2711-rpi-4-b.dtb').write_bytes(b'old dtb')
    (boot / 'start4.elf').write_bytes(b'firmware')
    (device.root / 'modules/6.12.112-galdrun').mkdir()
    # As the image's fstab mounts it.
    (device.root / 'mounts').write_text(f'/dev/root / ext4 rw 0 0\nboot {boot} vfat ro,nosuid 0 0\n')
    boot.chmod(0o555)
    package = device.root / 'package.tar.gz'
    files = {'boot/Image': b'new', 'boot/bcm2711-rpi-4-b.dtb': b'dtb', 'boot/overlays/README': b'',
             'lib/modules/6.12.112-galdrun1/a.ko': b'm'}
    sha = bundle(package, 'raspberrypi-rpi4', '6.12.112-galdrun1', files)
    result = device.run('6.12.112-galdrun', 'install', str(package), sha, str(device.root / 'bin/client'))
    assert device.calls() == ['tryboot', 'reboot', 'reboot -f', 'client'], (device.calls(), result.stderr)
    assert (boot / 'a/Image').read_bytes() == b'new' and (boot / 'a/overlays/README').exists()
    assert (boot / 'tryboot.txt').read_text().splitlines()[0] == 'os_prefix=a/'
    assert 'os_prefix' not in (boot / 'config.txt').read_text()
    assert device.boot_is_read_only()

    # Trial boot of the new kernel, confirmed before the timer: config.txt takes the slot.
    (device.root / 'calls').unlink()
    assert device.run('6.12.112-galdrun1', 'boot').returncode == 0
    assert device.run('6.12.112-galdrun1', 'confirm').returncode == 0
    time.sleep(1.5)
    assert device.calls() == [], device.calls()
    config = (boot / 'config.txt').read_text().splitlines()
    assert config[0] == 'os_prefix=a/' and config[1] == 'kernel=Image', config
    assert not (boot / 'tryboot.txt').exists() and not (boot / 'Image').exists()
    assert not (boot / 'bcm2711-rpi-4-b.dtb').exists() and (boot / 'start4.elf').exists()
    assert device.status('6.12.112-galdrun1')['trial'] == '0'
    assert device.boot_is_read_only()

    # The next kernel goes to slot b/; it does not start, so the firmware boots a/ again.
    sha = bundle(package, 'raspberrypi-rpi4', '6.12.112-galdrun2', {**files, 'lib/modules/6.12.112-galdrun2/a.ko': b'm'})
    result = device.run('6.12.112-galdrun1', 'install', str(package), sha, str(device.root / 'bin/client'))
    assert (boot / 'b/Image').exists() and (boot / 'tryboot.txt').read_text().startswith('os_prefix=b/\n'), result.stderr
    assert device.run('6.12.112-galdrun1', 'boot').returncode == 0
    assert not (boot / 'b').exists() and not (boot / 'tryboot.txt').exists() and (boot / 'a/Image').exists()
    assert not (device.root / 'modules/6.12.112-galdrun2').exists()
    status = device.status('6.12.112-galdrun1')
    assert status['trial'] == '0' and status['error'] == 'kernel 6.12.112-galdrun2 did not start; 6.12.112-galdrun1 runs again'

    # Unconfirmed: the timer restarts into the previous kernel.
    sha = bundle(package, 'raspberrypi-rpi4', '6.12.112-galdrun2', {**files, 'lib/modules/6.12.112-galdrun2/a.ko': b'm'})
    device.run('6.12.112-galdrun1', 'install', str(package), sha, str(device.root / 'bin/client'))
    (device.root / 'calls').unlink()
    assert device.run('6.12.112-galdrun2', 'boot').returncode == 0
    time.sleep(1.5)
    assert device.calls() == ['reboot'], device.calls()
    assert device.run('6.12.112-galdrun1', 'boot').returncode == 0
    assert device.status('6.12.112-galdrun1')['error'] == \
        'kernel 6.12.112-galdrun2 reached no server session; 6.12.112-galdrun1 runs again'
    assert device.boot_is_read_only()
    boot.chmod(0o755)  # the temporary folder's cleanup

print('PASS: kernel update on Connector 1 kernel file, Connector 2 NAND, Pi tryboot slots with confirm, fallback and timeout')
