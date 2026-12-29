#!/bin/sh
# PID 1 of the USB installer: finds connect.img on the stick, unpacks the payload
# behind the kernel and installs it. This board has no known serial console, so
# the messages also go to galdrun-install.txt on the stick.
# LEDs as on Connector 2: changing once a second = working, one on and the other
# fast = failed, both on = done. Both alternating fast is the factory bootloader:
# it did not load the image.
mount -t devtmpfs devtmpfs /dev
mount -t proc proc /proc
mount -t sysfs sysfs /sys
mount -t tmpfs tmpfs /tmp
exec 0</dev/console 1>/dev/console 2>/dev/console

led() {
    echo "$1" > /sys/class/leds/raumfeld:1/brightness
    echo "$2" > /sys/class/leds/raumfeld:2/brightness
} 2>/dev/null

save_log() {
    [ -n "$image" ] || return 0
    { cat /tmp/install.log; echo; echo '=== kernel messages'; dmesg; } > /tmp/log.txt
    mount -o remount,rw /media && cp /tmp/log.txt /media/galdrun-install.txt
    sync
    mount -o remount,ro /media
}

stopped() {
    echo "INSTALLER STOPPED: $*" | tee -a /tmp/install.log
    [ -z "$blinker" ] || kill "$blinker"
    save_log
    (while :; do led 1 1; usleep 200000; led 1 0; usleep 200000; done) &
    # PID 1 must not exit.
    while :; do /bin/sh; sleep 1; done
}

image=
blinker=
echo 'GALDRUN CONNECTOR 1 USB INSTALLER' | tee /tmp/install.log
(while :; do led 1 0; sleep 1; led 0 1; sleep 1; done) &
blinker=$!

tries=0
while [ -z "$image" ] && [ "$tries" -lt 60 ]; do
    for device in /dev/sd[a-z][0-9] /dev/sd[a-z]; do
        [ -b "$device" ] || continue
        mount -t vfat -o ro "$device" /media 2>/dev/null || continue
        if [ -f /media/connect.img ]; then image=/media/connect.img; break; fi
        umount /media
    done
    [ -n "$image" ] || { sleep 1; tries=$((tries + 1)); }
done
[ -n "$image" ] || stopped 'no USB stick with connect.img found'

# 0x4e4000 / 4096: the payload tar follows the kernel.
dd if="$image" bs=4096 skip=1252 2>/dev/null | tar -xf - -C /payload || stopped 'the payload cannot be unpacked'
[ -f /payload/payload.md5 ] || stopped 'connect.img holds no Galdrun payload'
/usr/sbin/galdrun-install > /tmp/result.log 2>&1
result=$?
tee -a /tmp/install.log < /tmp/result.log
[ "$result" = 0 ] || stopped 'the installation failed'
kill "$blinker"
led 1 1
save_log
echo 'Rebooting into the installed firmware.'
umount /media
sync
sleep 3
reboot -f
