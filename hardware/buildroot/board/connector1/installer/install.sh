#!/bin/sh
# Installs /payload (unpacked by init.sh) into the flash. Only mtd3 is written: the
# device tree marks the bootloader, its settings and its picture read-only. The layout
# is the factory installer's, because the factory bootloader starts /boot/uImage from
# the UBIFS volume RootFS.
set -eu

fail() { echo "INSTALL REFUSED: $*" >&2; exit 1; }
model=$(tr -d '\000' < /proc/device-tree/model)
[ "$model" = 'Raumfeld Connector (PXA3xx)' ] || fail "Unexpected model: $model"
[ "$(grep -c '^mtd[0-9]' /proc/mtd)" = 4 ] || fail 'Unexpected partition count'
for entry in \
    'mtd0: 000a0000 00020000 "Bootloader"' \
    'mtd1: 00020000 00020000 "BootloaderEnvironment"' \
    'mtd2: 00060000 00020000 "BootloaderSplashScreen"' \
    'mtd3: 07ee0000 00020000 "UBI"'; do
    grep -Fqx "$entry" /proc/mtd || fail "Partition mismatch: $entry"
done
for number in 0 1 2; do
    [ $(($(cat /sys/class/mtd/mtd$number/flags) & 0x400)) = 0 ] || fail "mtd$number is writable"
done
[ "$(cat /sys/class/mtd/mtd3/writesize)" = 2048 ] || fail 'Unexpected NAND page size'
[ "$(cat /sys/class/mtd/mtd3/subpagesize)" = 2048 ] || fail 'Unexpected NAND subpage size'
[ -z "$(ls /sys/class/ubi | grep '^ubi[0-9]')" ] || fail 'The flash is already attached'
(cd /payload && md5sum -c payload.md5) || fail 'Payload checksum mismatch'
gunzip -c /payload/rootfs.tgz | tar -tf - >/dev/null || fail 'Invalid root filesystem archive'
echo 'PREFLIGHT PASSED: Connector 1 flash layout and payload verified.'

echo 'INSTALLING: replacing mtd3 (RootFS/Updates). Keep power connected.'
md5sum /dev/mtd0ro /dev/mtd1ro /dev/mtd2ro > /tmp/protected.md5
ubiformat -q -y /dev/mtd3
ubiattach /dev/ubi_ctrl -d 0 -m 3
ubimkvol /dev/ubi0 -N RootFS -s 81MiB
ubimkvol /dev/ubi0 -N Updates -m
# The factory installer's format; the bootloader of 2009 does not know version 5.
echo 4 > /sys/module/ubifs/parameters/default_version
[ "$(cat /sys/module/ubifs/parameters/default_version)" = 4 ] || fail 'Cannot select UBIFS format 4'
mount -t ubifs ubi0:RootFS /mnt
gunzip -c /payload/rootfs.tgz | tar -xf - -C /mnt
mkdir -p /mnt/boot
cp /payload/uImage /mnt/boot/uImage
sync
umount /mnt
# Mounted again and with an empty cache, the files are read from the flash.
echo 3 > /proc/sys/vm/drop_caches
mount -t ubifs -o ro ubi0:RootFS /mnt
(cd /mnt && md5sum -c /payload/files.md5 > /tmp/files.log) || {
    grep -v ': OK$' /tmp/files.log
    fail 'Reading the installed files back failed'
}
df -k /mnt
umount /mnt
ubidetach /dev/ubi_ctrl -d 0
md5sum -c /tmp/protected.md5 || fail 'A protected partition has changed'
echo 'INSTALL COMPLETE: firmware and client installed; mtd0-mtd2 unchanged.'
