#!/usr/bin/env bash
set -euo pipefail
target=$1
# procps-ng supplies vmstat, which BusyBox does not implement. Keep the
# existing BusyBox versions of its other process tools.
for tool in free kill pgrep pidof pkill pmap ps pwdx slabtop sysctl tload top uptime w watch hugetop; do
    rm -f "$target/bin/$tool"
done
while IFS= read -r applet; do
    case ${applet##*/} in
        free|kill|pgrep|pidof|pkill|ps|pwdx|sysctl|top|uptime|watch)
            ln -sfn /bin/busybox "$target$applet" ;;
    esac
done < "$BUILD_DIR/busybox-1.37.0/busybox.links"
# A new kernel release (kernel-revision) leaves the old one's modules in an
# incremental build's target; ship only the built kernel's.
for release in "$BUILD_DIR"/linux-custom/include/config/kernel.release "$BUILD_DIR"/linux-6.12.112/include/config/kernel.release; do
    [[ -f $release ]] || continue
    release=$(<"$release")
    for dir in "$target/lib/modules/"*; do
        if [[ -d $dir && ${dir##*/} != "$release" ]]; then rm -rf "$dir"; fi
    done
done
# Target Python/GDB is not shipped; discard toolchain debugger helpers and host paths.
rm -f "$target"/usr/lib/libstdc++*-gdb.py
project=${RAUMFELD_PROJECT_DIR:?Run build.sh to supply project location}
board=${RAUMFELD_BOARD:?}
cxx=arm-linux-g++
[[ ${GALDRUN_CLIENT_TARGET:-linux-armv6} != linux-armv8 ]] || cxx=aarch64-linux-g++
"${HOST_DIR}/bin/$cxx" -std=c++17 -Os -Wall -Wextra -Werror \
    -static-libstdc++ -static-libgcc "$project/board/common/captive-portal.cpp" \
    -o "$target/usr/sbin/raumfeld-captive-portal"
release="$project/../../releases/client/${GALDRUN_CLIENT_TARGET:-linux-armv6}"
[[ -s "$release/galdrun-client" ]] &&
    { [[ ${GALDRUN_CLIENT_TARGET:-linux-armv6} == linux-armv8 ]] || [[ -s "$release/lib/libatomic.so.1" ]]; } || {
    echo "Build/export ${GALDRUN_CLIENT_TARGET:-linux-armv6} before building firmware." >&2; exit 1;
}
mkdir -p "$target/opt/galdrun-client/lib" "$target/opt/galdrun-client/licenses" "$target/etc/galdrun"
install -m 0755 "$release/galdrun-client" "$target/opt/galdrun-client/galdrun-client"
install -m 0755 "$release/galdrun-update.sh" "$target/opt/galdrun-client/galdrun-update.sh"
chmod 0755 "$target/usr/sbin/galdrun-time-sources" "$target/usr/share/udhcpc/default.script.d/galdrun-time"
for library in "$release/lib/"*; do
    if [[ -f $library ]]; then install -m 0644 "$library" "$target/opt/galdrun-client/lib/"; fi
done
install -m 0644 "$release/licenses/"* "$target/opt/galdrun-client/licenses/"
install -m 0644 "$release/build-info.txt" "$target/opt/galdrun-client/build-info.txt"
install -m 0644 "$project/board/$board/client-default.json" "$target/opt/galdrun-client/client-default.json"
chmod 0700 "$target/etc/galdrun"
mkdir -p "$target/root/.ssh" "$target/lib/firmware"
# No key and no root password ship, and SSH stays off until the settings page
# sets a password and turns it on. A developer build can add its own key with
# GALDRUN_SSH_PUBKEY (it still needs SSH turned on).
rm -f "$target/root/.ssh/authorized_keys"
if [[ -n ${GALDRUN_SSH_PUBKEY:-} ]]; then
    install -m 0600 "$GALDRUN_SSH_PUBKEY" "$target/root/.ssh/authorized_keys"
fi
chmod 0700 "$target/root/.ssh"
chmod 0700 "$target/root"
find "$target/etc/init.d" -type f -name 'S*' -exec chmod 0755 {} +
chmod 0755 "$target/usr/sbin/raumfeld-network" "$target/usr/sbin/raumfeld-hardware-check"
chmod 0755 "$target/usr/sbin/raumfeld-wifi-scan" "$target/usr/sbin/raumfeld-ssh" "$target/etc/init.d/S50sshd"
chmod 0755 "$target/usr/sbin/galdrun-restart" "$target/usr/sbin/galdrun-device-id" "$target/usr/sbin/galdrun-kernel-update" \
    "$target/usr/sbin/galdrun-supervise"
# Bluetooth from a USB adapter (S41galdrun-bluetooth), with Connector 3's helper.
install -m 0755 "$project/board/connector3/ram/galdrun-bluetooth" "$target/usr/sbin/galdrun-bluetooth"
printf 'RADIO=usb\n' > "$target/etc/galdrun-bluetooth.conf"
# The name phones see until the client sets "Galdrun <room>" (galdrun-bluetooth alias).
case $board in connector[12]) device="Connector ${board#connector}" ;; rpi*) device="Raspberry Pi ${board#rpi}" ;; *) device='Raspberry Pi' ;; esac
mkdir -p "$target/etc/bluetooth"
sed "s/Connector 3/$device/" "$project/board/connector3/ram/bluetooth-main.conf" > "$target/etc/bluetooth/main.conf"
# galdrun-bluetooth starts D-Bus, BlueZ and bluez-alsa while an adapter is plugged in.
rm -f "$target/etc/init.d/S"*dbus* "$target/etc/init.d/S"*bluetoothd* "$target/etc/init.d/S"*bluealsa*
# The setting lives on the device; a fresh install starts with SSH off.
rm -f "$target/etc/galdrun-ssh.conf"
chmod 0600 "$target/etc/raumfeld-network.conf"
chmod 0600 "$target/etc/galdrun-network.conf"
ln -sfn ../run/log "$target/var/log"
install -m 0644 "$project/board/$board/client-board.json" "$target/etc/galdrun-board.json"
# rsync is used over SSH on demand, never as a listening daemon.
rm -f "$target/etc/init.d/S50rsync" "$target/etc/init.d/S80rsync"
# The network supervisor exclusively owns hostapd/dnsmasq startup.
rm -f "$target/etc/init.d/S50hostapd" "$target/etc/init.d/S80dnsmasq" "$target/etc/init.d/S50wpa_supplicant"
# Let Buildroot's CPIO hook install its standard /init devtmpfs wrapper.
rm -f "$target/init"
# License texts of everything in the image: build.sh runs legal-info first.
if [[ -d "$BASE_DIR/legal-info/licenses" ]]; then
    rm -rf "$target/usr/share/licenses"
    mkdir -p "$target/usr/share/licenses"
    cp -r "$BASE_DIR/legal-info/licenses/." "$target/usr/share/licenses/"
    install -m 0644 "$BASE_DIR/legal-info/manifest.csv" "$target/usr/share/licenses/manifest.csv"
fi
