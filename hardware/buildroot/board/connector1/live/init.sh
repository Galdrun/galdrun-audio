#!/bin/sh
# PID 1 of the live image: runs Galdrun from connect.img on the USB stick, with
# every change kept in RAM. Never writes flash; log.sh writes a log to the stick.
# LEDs: changing once a second = waiting for the stick, three flashes and a pause
# = failed. Fast alternating is the factory bootloader: it did not load the image.
mount -t devtmpfs devtmpfs /dev
mount -t proc proc /proc
mount -t sysfs sysfs /sys
exec 0</dev/console 1>/dev/console 2>/dev/console

led() {
    echo "$1" > /sys/class/leds/raumfeld:1/brightness
    echo "$2" > /sys/class/leds/raumfeld:2/brightness
} 2>/dev/null

stopped() {
    echo "LIVE IMAGE STOPPED: $*"
    (while :; do
        for flash in 1 2 3; do led 1 1; usleep 300000; led 0 0; usleep 300000; done
        sleep 2
    done) &
    # PID 1 must not exit.
    while :; do /bin/sh; sleep 1; done
}

echo 'GALDRUN CONNECTOR 1 LIVE IMAGE (does not write flash)'
image=
tries=0
while [ -z "$image" ] && [ "$tries" -lt 60 ]; do
    led $((tries % 2)) $(((tries + 1) % 2))
    for device in /dev/sd[a-z][0-9] /dev/sd[a-z]; do
        [ -b "$device" ] || continue
        mount -t vfat -o ro "$device" /media 2>/dev/null || continue
        if [ -f /media/connect.img ]; then image=/media/connect.img; break; fi
        umount /media
    done
    [ -n "$image" ] || { sleep 1; tries=$((tries + 1)); }
done
[ -n "$image" ] || stopped 'no USB stick with connect.img found'

# 0x4e4000: where the root filesystem follows the kernel.
losetup -r -o 5128192 /dev/loop0 "$image" || stopped 'cannot attach the root filesystem'
mount -t squashfs -o ro /dev/loop0 /rom || stopped 'cannot mount the root filesystem'
mount -t tmpfs -o size=48m tmpfs /ram || stopped 'cannot mount tmpfs'
mkdir /ram/upper /ram/work
mount -t overlay -o lowerdir=/rom,upperdir=/ram/upper,workdir=/ram/work overlay /root ||
    stopped 'cannot mount the overlay'
led 0 0
mount --move /dev /root/dev
mkdir -p /root/media
mount --move /media /root/media
cp /log.sh /root/etc/init.d/S97live-log
umount /proc /sys
exec switch_root /root /sbin/init
