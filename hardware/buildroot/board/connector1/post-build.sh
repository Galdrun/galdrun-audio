#!/usr/bin/env bash
set -euo pipefail
export GALDRUN_CLIENT_TARGET=linux-armv5
source "${RAUMFELD_PROJECT_DIR:?}/board/common/post-build.sh"
printf 'CPU_MHZ=624\n' > "$target/etc/galdrun-cpu.conf"
"$HOST_DIR/bin/arm-linux-g++" -std=c++17 -Os -Wall -Wextra -Werror \
    -static-libstdc++ -static-libgcc \
    -I"$project/../../shared/json/include" \
    "$project/board/connector2/status-leds.cpp" "$project/../../shared/json/src/Json.cpp" \
    -o "$target/usr/sbin/raumfeld-status-leds"
# Everything but the Wi-Fi is built into the kernel. No Bluetooth and no OTA
# kernel yet: the live image runs from RAM.
rm -f "$target/etc/init.d/S41galdrun-bluetooth" "$target/usr/sbin/galdrun-bluetooth" \
    "$target/etc/galdrun-bluetooth.conf" "$target/etc/init.d/S01galdrun-kernel" \
    "$target/usr/sbin/galdrun-kernel-update"
rm -rf "$target/etc/bluetooth"
sed -i 's/for module in .*; do/for module in libertas_sdio; do/' "$target/etc/init.d/S40raumfeld-hardware"
grep -q 'for module in libertas_sdio; do' "$target/etc/init.d/S40raumfeld-hardware"
sed -i 's/^AP_SSID=.*/AP_SSID=Galdrun-Connector1/' "$target/etc/raumfeld-network.conf"
# The setup hotspot's own driver and firmware (LICENCE.OLPC); it has one queue, so no WMM.
install -m 0755 "$project/board/connector1/wifi-mode.sh" "$target/usr/sbin/raumfeld-wifi-mode"
firmware=("$BUILD_DIR"/linux-firmware-*/)
install -m 0644 "${firmware[0]}libertas/lbtf_sdio.bin" "$target/lib/firmware/libertas/lbtf_sdio.bin"
install -D -m 0644 "${firmware[0]}LICENCE.OLPC" "$target/usr/share/licenses/lbtf-sdio-firmware/LICENCE.OLPC"
sed -i 's/^wmm_enabled=1$/wmm_enabled=0/' "$target/usr/sbin/raumfeld-network"
grep -q '^wmm_enabled=0$' "$target/usr/sbin/raumfeld-network"
sed -i 's/Connector2/Connector/' "$target/etc/asound.conf"
sed -i -e 's/amixer -c Connector2 controls/amixer -c Connector controls/' \
    -e 's/cs4271|ak4104|mcasp|mwifiex|nand|cpsw/cs4270|ak4104|max9485|ssp|libertas|nand|smsc/' \
    "$target/usr/sbin/raumfeld-hardware-check"
toolchain="$target/usr/share/licenses/toolchain-external-bootlin"
install -D -m 0644 "$BUILD_DIR/linux-6.12.112/LICENSES/preferred/LGPL-2.1" "$toolchain/glibc-LGPL-2.1.txt"
install -m 0644 "$release/licenses/GPL-3.0.txt" "$release/licenses/GCC-RUNTIME-EXCEPTION.txt" "$toolchain/"
install -m 0644 "$HOST_DIR/opt/ext-toolchain/summary.csv" "$toolchain/summary.csv"
