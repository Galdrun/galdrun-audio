#!/usr/bin/env bash
# Links the kernel and DTB behind the third-stage loader: what the bootloader starts.
set -euo pipefail
images=$1
export PATH="$HOST_DIR/bin:$PATH"
work="$BUILD_DIR/galdrun-matcher"
rm -rf "$work"
cp -r "$BUILD_DIR/pxa-impedance-matcher-9397d5da4be071bffe7cbaac51ccd28683d192c4" "$work"
printf '#define VERSION "9397d5da4b"\n' > "$work/version.h"
cp "$images/zImage" "$images/pxa300-galdrun-connector1.dtb" "$work/"
make -C "$work" CROSS_COMPILE="$HOST_DIR/bin/arm-linux-" \
    APPEND_KERNEL=zImage APPEND_DTBS=pxa300-galdrun-connector1.dtb uImage
install -m 0644 "$work/uImage" "$images/uImage"
install -m 0644 "$work/matcher" "$images/matcher.elf"
install -m 0644 "$BUILD_DIR/linux-6.12.112/.config" "$images/linux.config"
# The OTA kernel bundle; the installer's tree has no root filesystem archive.
if [[ -f "$images/rootfs.tar.gz" ]]; then
    release=$(cat "$BUILD_DIR/linux-6.12.112/include/config/kernel.release")
    python3 "${RAUMFELD_PROJECT_DIR:?}/scripts/kernel-bundle.py" "$images" raumfeld-connector1 "$release" \
        --modules "$TARGET_DIR/lib/modules/$release" uImage="$images/uImage"
fi
