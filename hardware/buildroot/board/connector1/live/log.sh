#!/bin/sh
# Live image only: writes galdrun-log.txt to the USB stick 1, 3 and 6 minutes
# after the start and then every 5 minutes, as this board has no known serial
# console; the previous start's log stays as galdrun-log-previous.txt. No settings
# files: they can hold passwords. Kernel messages also go to the local network
# (broadcast, UDP port 6666), so that a crash can be read.
[ "${1:-}" = start ] || exit 0

section() {
    echo
    echo "=== $*"
    timeout 20 "$@" 2>&1
    echo "(exit $?)"
}

report() {
    echo "Galdrun Connector 1 live log, $(cut -d' ' -f1 /proc/uptime) s after the start"
    section dmesg
    section cat /proc/cmdline /proc/cpuinfo /proc/meminfo /proc/interrupts
    section mount
    section df
    section ps -ef
    section ip addr
    section ip route
    section ethtool eth0
    section iw dev
    section iw list
    section ls -l /sys/bus/sdio/devices /sys/bus/sdio/drivers/libertas_sdio /sys/bus/sdio/drivers/libertas_tf_sdio
    section netstat -lnt
    section cat /proc/asound/cards /proc/asound/pcm
    section raumfeld-hardware-check
    section env LD_LIBRARY_PATH=/opt/galdrun-client/lib /opt/galdrun-client/galdrun-client --version
    section tail -n 300 /run/log/galdrun-client.log
    section tail -n 300 /var/log/messages
}

(
    tries=0
    while [ "$tries" -lt 60 ]; do
        broadcast=$(ip -4 -o addr show dev eth0 | sed -n 's/.* brd \([0-9.]*\) .*/\1/p')
        [ -n "$broadcast" ] && { modprobe netconsole "netconsole=@/eth0,6666@$broadcast/"; break; }
        sleep 5
        tries=$((tries + 1))
    done
) </dev/null >/dev/null 2>&1 &

(
    first=1
    for delay in 60 120 180 $(yes 300 | head -n 300); do
        sleep "$delay"
        report >/run/galdrun-log.txt
        mount -o remount,rw /media || continue
        [ -z "$first" ] || mv -f /media/galdrun-log.txt /media/galdrun-log-previous.txt
        first=
        cp /run/galdrun-log.txt /media/galdrun-log.txt
        sync
        mount -o remount,ro /media
    done
) </dev/null >/dev/null 2>&1 &
