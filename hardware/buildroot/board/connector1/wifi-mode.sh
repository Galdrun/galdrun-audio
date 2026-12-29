#!/bin/sh
# Usage: raumfeld-wifi-mode station|ap
# The SD8686 has one firmware and driver for normal use (libertas_sdio) and
# another one with access point mode (libertas_tf_sdio, kernel patch 0004). Only
# a reset of the card gets rid of a firmware: detaching the SD host does that.
set -eu
case "${1:-}" in
    station) driver=libertas_sdio ;;
    ap) driver=libertas_tf_sdio ;;
    *) echo "Usage: $0 station|ap" >&2; exit 2 ;;
esac
drivers=/sys/bus/sdio/drivers
host=/sys/bus/platform/drivers/pxa2xx-mci
wait_for() { # seconds, path pattern
    tries=$(($1 * 5))
    while ! ls -d $2 >/dev/null 2>&1; do
        tries=$((tries - 1))
        [ "$tries" -gt 0 ] || { echo "$2 missing" >&2; return 1; }
        sleep 0.2
    done
}
# After the boot the firmware may still be loading.
if ls -d "$drivers/$driver"/mmc*:1 >/dev/null 2>&1 && wait_for 10 '/sys/class/net/wlan*'; then exit 0; fi
# Both drivers know the card: bind the wanted one by hand.
echo 0 > /sys/bus/sdio/drivers_autoprobe
modprobe "$driver"
if [ ! -s /run/wifi-host ]; then
    (cd "$host" && ls -d *.mmc) > /run/wifi-host
fi
name=$(cat /run/wifi-host)
if [ -e "$host/$name" ]; then echo "$name" > "$host/unbind"; fi
sleep 0.5
echo "$name" > "$host/bind"
wait_for 10 '/sys/bus/sdio/devices/mmc*:1'
card=$(cd /sys/bus/sdio/devices && ls -d mmc*:1)
echo "$card" > "$drivers/$driver/bind"
wait_for 10 '/sys/class/net/wlan*'
