#!/bin/sh
export PATH=/usr/sbin:/usr/bin:/sbin:/bin
umask 077
mount -t proc proc /proc
grep -q ' /dev devtmpfs ' /proc/mounts || mount -t devtmpfs devtmpfs /dev
mount -t sysfs sysfs /sys
mount -t tmpfs tmpfs /run
mount --bind /run /var/run
mount -t tmpfs tmpfs /tmp
mkdir -p /dev/pts
mount -t devpts devpts /dev/pts
exec 0</dev/console 1>/dev/console 2>/dev/console
# Front lights "initializing" at once, like Connector 2's early heartbeat: the
# status monitor starts only after network, SSH and MCU audio setup (seconds).
# One-shot and synchronous, so the UART is free before the MCU service claims it.
# Its uptime stamps in /run/early-lights.log tell kernel time from MCU time.
{
    echo "start $(cut -d' ' -f1 /proc/uptime)"
    /usr/sbin/galdrun-connector3-mcu --indication /dev/ttymxc2 4
    echo "exit $? at $(cut -d' ' -f1 /proc/uptime)"
} >/run/early-lights.log 2>&1 || :

failed() {
    echo "Persistent startup stopped: $*"
    while :; do /bin/sh; sleep 1; done
}

# The kernel must attach only mtd5; never format or attach factory settings.
test "$(cat /sys/class/ubi/ubi0/mtd_num)" = 5 || failed 'unexpected UBI device'
# Writable like Connector 2 and the Pi images: the client updates itself in
# /opt/galdrun-client. Recovery never depends on it: the factory bootloader's
# USB path lives in MTD0, which this system never writes.
grep -Eq '^ubi0:RootFS / ubifs rw(,| )' /proc/mounts || failed 'rootfs must be mounted read-write'
mount -t ubifs ubi0:GaldrunSettings /settings || failed 'settings mount failed'
# ponytail: keep all /etc for the first-install candidate; migrate selected
# settings when the persistent firmware update format is implemented.
# Seed atomically so a power loss cannot promote a half-copied /etc tree.
if [ ! -d /settings/etc ]; then
    rm -rf /settings/etc.new
    cp -a /etc /settings/etc.new || failed 'settings seed failed'
    sync
    mv /settings/etc.new /settings/etc || failed 'settings seed commit failed'
    sync
fi
# Settings seeded by earlier images kept an old default name; raumfeld-network
# adds the device's id (galdrun-connector3-a1b2c3).
case "$(cat /settings/etc/hostname 2>/dev/null)" in
    connector3|connector3-ram) echo galdrun-connector3 >/settings/etc/hostname ;;
esac
mount --bind /settings/etc /etc || failed 'settings bind failed'
# After the bind: the device's id is kept in /etc (galdrun-device-id).
if [ ! -s /settings/client.json ]; then
    /usr/sbin/galdrun-device-id seed /opt/galdrun-client/client-default.json /settings/client.json ||
        failed 'client seed failed'
    sync
fi

hostname -F /etc/hostname
ip link set lo up
syslogd -O /run/system.log
# LAN time like Connector 2 (chrony.conf, galdrun-time-sources): before the
# network, whose DHCP hook names the router; the server's host now.
mkdir -p /run/chrony-sources
# No init scripts in this image: chronyd directly (/etc/chrony.conf). As
# root: /etc comes from /settings and may predate the image's chrony user.
/usr/sbin/chronyd -u root
/usr/sbin/galdrun-time-sources
/etc/init.d/S45raumfeld-network start
# Waits for the radio firmware the network start loads.
/usr/sbin/galdrun-bluetooth start >/run/bluetooth-start.log 2>&1 &
mkdir -p /run/sshd
/etc/init.d/S50sshd start || failed 'SSH startup failed'
sync
/usr/sbin/galdrun-connector3-mcu /dev/ttymxc2 >/run/mcu-buttons.log 2>&1 &
echo $! >/run/mcu-buttons.pid
# Up to 20 s, checked every 0.2 s so the client and lights start promptly.
attempt=0
while [ "$attempt" -lt 100 ]; do
    [ -S /run/galdrun-connector3-mcu.sock ] && break
    sleep 0.2
    attempt=$((attempt + 1))
done
[ -S /run/galdrun-connector3-mcu.sock ] || failed 'MCU audio initialization failed; client not started'
export LD_LIBRARY_PATH=/opt/galdrun-client/lib
/usr/sbin/galdrun-status-leds /settings/client.json >/run/status-leds.log 2>&1 &
/usr/sbin/galdrun-supervise /run/galdrun-client.pid \
    /opt/galdrun-client/galdrun-client --config /settings/client.json \
    --audio-cache /settings/audio_devices.json --log-file /run/galdrun-client.log \
    >/run/galdrun-client-console.log 2>&1 &
while :; do /bin/sh; sleep 1; done
