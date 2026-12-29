#!/bin/sh
# The Ethernet chip has no stored MAC address, and Linux would make one up at every
# start. The device's own is in the bootloader's settings, which are only read here.
[ "${1:-}" = start ] || exit 0
mac=$(tr '\000' '\n' < /dev/mtd1ro | sed -n 's/^ethaddr=\([0-9A-Fa-f:]\{17\}\)$/\1/p' | head -n 1)
[ -n "$mac" ] || { echo 'No MAC address in the bootloader settings' >&2; exit 1; }
ip link set dev eth0 address "$mac"
