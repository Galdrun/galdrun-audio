#!/usr/bin/env bash
# Build a source-only kernel and RAM filesystem; no installer or hardware writes.
set -euo pipefail
project=$(cd -- "$(dirname -- "$0")/.." && pwd)
[[ $# -ge 1 && $# -le 2 ]] || { echo "Usage: $0 <SSH public key> [local Wi-Fi firmware]" >&2; exit 2; }
export GALDRUN_SSH_PUBKEY GALDRUN_PROJECT_DIR="$project" GALDRUN_CONNECTOR3_WIFI_FIRMWARE=
GALDRUN_SSH_PUBKEY=$(realpath -- "$1")
destination="$project/output/connector3-ram"
if [[ $# == 2 ]]; then
    GALDRUN_CONNECTOR3_WIFI_FIRMWARE=$(realpath -- "$2")
    printf '%s  %s\n' b2c5e7f4f88b061b92be8113ddd5ec688da94729c3a5d07bec9e334335499538 \
        "$GALDRUN_CONNECTOR3_WIFI_FIRMWARE" | sha256sum -c -
    destination="$project/private/connector3/ram-local"
fi
ssh-keygen -l -f "$GALDRUN_SSH_PUBKEY" >/dev/null
if grep -q 'PRIVATE KEY' "$GALDRUN_SSH_PUBKEY"; then
    echo 'Supply only a public SSH key.' >&2; exit 2
fi
bash "$project/../../scripts/build-client.sh" linux-armv7
source "$project/PrepareHost.sh"
jobs=${JOBS:-16}
[[ $jobs =~ ^[0-9]+$ && $jobs -ge 1 && $jobs -le 32 ]] || exit 2
exec 9>"$work/build.lock"
flock -n 9 || { echo 'Another firmware build is running.' >&2; exit 1; }
mkdir -p "$work/external" "$project/logs" "$destination"
rsync -a --delete --exclude downloads --exclude logs --exclude output --exclude reference --exclude private \
    "$project/" "$work/external/"
board="$work/external/board/connector3/ram"
chmod 755 "$board/init.sh" "$board/post-build.sh"
output="$work/connector3-ram"
# Static kexec can run on the old vendor libc. Other packages stay dynamic.
args=(-C "$work/buildroot-2025.02.18" "O=$output" "BR2_EXTERNAL=$work/external"
      "BR2_DL_DIR=$project/downloads" 'KEXEC_CONF_ENV=LDFLAGS=-static')
inputs=$(find "$board" "$work/external/board/common/galdrun-outputs.h" -type f \( -name galdrun-outputs.h -o -name '*.dts' -o -name '*.fragment' -o -name '*.c' -o -name '*.S' -o -name defconfig \) \
    -print0 | sort -z | xargs -0 sha256sum | sha256sum | cut -d ' ' -f 1)
patches=$(find "$board/patches" "$work/external/external.mk" -type f -print0 | sort -z | \
    xargs -0 sha256sum | sha256sum | cut -d ' ' -f 1)
make "${args[@]}" "BR2_DEFCONFIG=$board/defconfig" defconfig
if [[ -d "$output/build/linux-6.12.112" ]]; then
    if [[ $(cat "$output/.kernel-patches" 2>/dev/null || true) != "$patches" ]]; then
        # Patches run when the source is unpacked, not during reconfiguration.
        make "${args[@]}" linux-dirclean
    elif [[ $(cat "$output/.kernel-inputs" 2>/dev/null || true) != "$inputs" ]]; then
        make "${args[@]}" linux-reconfigure
    fi
fi
# The shared BlueZ patches (board/common/patches/bluez5_utils): Buildroot does
# not rebuild a package when only its patches change.
bluez_patches=$(find "$work/external/board/common/patches/bluez5_utils" -type f -print0 2>/dev/null | sort -z | \
    xargs -0 -r sha256sum | sha256sum | cut -d ' ' -f 1)
if compgen -G "$output/build/bluez5_utils-*" >/dev/null &&
    [[ $(cat "$output/.bluez5_utils-patches" 2>/dev/null || true) != "$bluez_patches" ]]; then
    make "${args[@]}" bluez5_utils-dirclean
fi
make "${args[@]}" legal-info >"$project/logs/connector3-ram-licenses.log" 2>&1
make "${args[@]}" -j"$jobs" 2>&1 | tee "$project/logs/connector3-ram.log"
printf '%s\n' "$inputs" >"$output/.kernel-inputs"
printf '%s\n' "$patches" >"$output/.kernel-patches"
printf '%s\n' "$bluez_patches" >"$output/.bluez5_utils-patches"
python3 "$project/scripts/verify-connector3-ram.py" "$output" "$project"
# A previous hardware report cannot qualify newly generated artifacts.
if [[ -f "$destination/hardware-verification.json" ]]; then
    mv -f "$destination/hardware-verification.json" "$destination/hardware-verification.previous.json"
fi
install -m 0644 "$output/images/zImage" "$destination/zImage"
install -m 0644 "$output/images/rootfs.cpio.gz" "$destination/rootfs.cpio.gz"
install -m 0644 "$output/images/rootfs.tar.gz" "$destination/rootfs.tar.gz"
install -m 0644 "$output/images/imx7d-galdrun-connector3-ram.dtb" "$destination/connector3.dtb"
install -m 0755 "$output/target/usr/sbin/kexec" "$destination/kexec"
install -m 0644 "$output/images/ram-verification.json" "$destination/ram-verification.json"
mkdir -p "$destination/licenses"
rsync -a --delete "$output/legal-info/licenses/" "$destination/licenses/"
install -m 0644 "$output/legal-info/manifest.csv" "$destination/licenses/manifest.csv"
if [[ -n $GALDRUN_CONNECTOR3_WIFI_FIRMWARE ]]; then
    mkdir -p "$destination/licenses/connector3-radio"
    install -m 0644 "$project/board/connector3/firmware/"* "$destination/licenses/connector3-radio/"
fi
cd "$destination"
sha256sum zImage rootfs.cpio.gz rootfs.tar.gz connector3.dtb kexec >SHA256SUMS
printf 'Connector 3 RAM test files: %s\n' "$destination"
