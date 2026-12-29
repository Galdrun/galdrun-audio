#!/usr/bin/env bash
# build-client.sh - Build the Galdrun client for the selected targets on Linux,
# installing whatever they need first. Running it again skips what is already there.
# On Windows, scripts\build-client.ps1 builds windows-x64 itself and runs this script in WSL.
#
# Usage:
#   scripts/build-client.sh                        # all targets below
#   scripts/build-client.sh connector2
#   scripts/build-client.sh linux esp32-a1s
#   scripts/build-client.sh --packages-only ...    # only install missing apt packages
#
# Targets:
#   all (default)  linux, esp32, connector2, rpi1, rpi3, rpi4 and rpi5
#   linux          linux-x86 linux-x64 linux-armv6 linux-armv7 linux-armv8 linux-armv9
#   esp32          esp32-a1s esp32-s3-devkitc esp32-s31-coreboard
#   linux-armv5    soft-float ARMv5 client, only for Raumfeld Connector 1; not in "linux"
#   connector1     Raumfeld Connector 1 self-installing USB image with the linux-armv5 client; not
#                  in "all"
#   connector2     Raumfeld Connector 2 firmware with the linux-armv6 client
#   connector3     Raumfeld Connector 3 / Teufel Streamer firmware with the linux-armv7
#                  client; not in "all": needs hardware/buildroot/private/connector3.
#                  fetch-connector3-inputs.py fills in the radio firmware and an SSH
#                  key; Teufel's FIT signing key cannot be fetched any more
#   rpi1 rpi3 rpi4 rpi5  Raspberry Pi SD images (ARMv6 / ARMv7 / ARM64)
# windows-x64 needs Windows: use scripts\build-client.ps1 there.
#
# Installs when missing (Ubuntu/Debian on x86-64):
#   apt packages (via sudo)            system-wide
#   cross toolchains and target ALSA   ~/.local/share/multiroom-linux
#   ESP-IDF v5.5.1                     ~/esp/esp-idf-v5.5.1, its tools in ~/.espressif
#   ESP-IDF v6.1.1                     the same way, for the esp32-s31 boards only
#   Buildroot and package sources      hardware/buildroot/downloads, build tree in ~/.cache/raumfeld-buildroot
# Results go to releases/client/<target>, the Connector USB images to
# releases/client/raumfeld/connector1, .../connector2 and .../connector3. Stops at the first failure.
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
. "$root/scripts/setup/linux.sh"
linux_targets=(linux-x86 linux-x64 linux-armv6 linux-armv7 linux-armv8 linux-armv9)
esp32_targets=(esp32-a1s esp32-s3-devkitc esp32-s31-coreboard)

packages_only=false
if [[ ${1:-} == --packages-only ]]; then packages_only=true; shift; fi
[[ $# -gt 0 ]] || set -- all
targets=()
for name in "$@"; do
    case $name in
        all) targets+=("${linux_targets[@]}" "${esp32_targets[@]}" connector2 rpi1 rpi3 rpi4 rpi5) ;;
        linux) targets+=("${linux_targets[@]}") ;;
        esp32) targets+=("${esp32_targets[@]}") ;;
        linux-x86|linux-x64|linux-armv[5-9]|esp32-a1s|esp32-s3-devkitc|esp32-s31-coreboard|connector1|connector2|connector3|rpi1|rpi3|rpi4|rpi5) targets+=("$name") ;;
        windows|windows-x64) die "$name needs Windows: run scripts\build-client.ps1 there." ;;
        *) die "Unknown target: $name (see the top of $0)" ;;
    esac
done
mapfile -t targets < <(printf '%s\n' "${targets[@]}" | awk '!seen[$0]++')

# True when a selected target matches the pattern.
has() { local target; for target in "${targets[@]}"; do [[ $target == $1 ]] && return 0; done; return 1; }

# --- apt packages
packages=()
if has 'linux-*' || has 'connector*' || has 'rpi*'; then
    packages+=(build-essential cmake ninja-build curl xz-utils bzip2 libasound2-dev gcc-i686-linux-gnu g++-i686-linux-gnu)
fi
if has 'esp32-*'; then
    packages+=(git wget flex bison gperf python3 python3-pip python3-venv cmake ninja-build ccache libffi-dev
        libssl-dev dfu-util libusb-1.0-0)
fi
if has 'connector*' || has 'rpi*'; then
    packages+=(bison flex cpio libssl-dev libncurses-dev patch unzip file wget git rsync python3 bc e2fsprogs qemu-user)
fi
install_packages "${packages[@]}"
$packages_only && exit 0
require_build_user

# --- tools
if has 'linux-*' || has 'connector*' || has 'rpi*'; then
    bash "$root/client/scripts/install-linux-tools.sh"
fi
# v6.1 is the first ESP-IDF for the ESP32-S31; the other boards stay on the one
# they are tested with.
idf_version() { case $1 in esp32-s31-*) echo v6.1.1 ;; *) echo v5.5.1 ;; esac; }
install_idf() {
    local version=$1 chips=$2 idf="$HOME/esp/esp-idf-$1"
    [[ ! -f $idf/.installed ]] || return 0
    if [[ ! -d $idf ]]; then
        rm -rf "$idf.part"
        git clone --branch "$version" --depth 1 --recursive --shallow-submodules \
            https://github.com/espressif/esp-idf.git "$idf.part"
        mv "$idf.part" "$idf"
    fi
    "$idf/install.sh" "$chips"
    touch "$idf/.installed"
}
if has 'esp32-a1s' || has 'esp32-s3-*'; then install_idf v5.5.1 esp32,esp32s3; fi
if has 'esp32-s31-*'; then install_idf v6.1.1 esp32s31; fi

# --- build
jobs=$(nproc)

build_linux() {
    (cd "$root/client" &&
        cmake --preset "$1" -DCMAKE_BUILD_TYPE=Release &&
        cmake --build --preset "$1" --target export-client --parallel "$jobs")
}

build_esp32() {
    (
        set +eu
        export IDF_PATH="$HOME/esp/esp-idf-$(idf_version "$1")"
        . "$IDF_PATH/export.sh" >/dev/null
        set -eu
        idf.py -C "$root/client/esp32" -B "$root/client/esp32/build-$1" "-DMULTIROOM_BOARD=$1" build
    )
}

# The board's OTA kernel bundle (hardware/buildroot/scripts/kernel-bundle.py),
# published as it is by scripts/release/package.py.
export_kernel() {
    mkdir -p "$root/releases/kernel"
    rm -f "$root/releases/kernel/galdrun-kernel-v"*"-$2.tar.gz"
    cp "$1/galdrun-kernel-v"*"-$2.tar.gz" "$root/releases/kernel/"
}

build_connector1() {
    build_linux linux-armv5
    bash "$root/hardware/buildroot/build.sh" connector1
    local legal="${RAUMFELD_BUILD_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}/raumfeld-buildroot}/connector1/legal-info"
    local release="$root/releases/client/raumfeld/connector1"
    mkdir -p "$release"
    # README.md in the release folder is maintained by hand and left alone.
    cp "$root/hardware/buildroot/output/connector1/usb-install/"{connect.img,installer-manifest.json} "$release/"
    rm -rf "$release/licenses"
    cp -r "$legal/licenses" "$release/"
    cp "$legal/manifest.csv" "$release/licenses/"
    export_kernel "$root/hardware/buildroot/output/connector1" raumfeld-connector1
}

build_connector2() {
    # The firmware bundles releases/client/linux-armv6; an up-to-date build only re-exports.
    build_linux linux-armv6
    bash "$root/hardware/buildroot/build.sh" connector2
    local release="$root/releases/client/raumfeld/connector2"
    mkdir -p "$release"
    # README.md in the release folder is maintained by hand and left alone.
    cp "$root/hardware/buildroot/output/connector2/usb-install/"{connect2.img,installer-manifest.json} "$release/"
    # The image's license texts and source note travel with it.
    rm -rf "$release/licenses"
    cp -r "$root/hardware/buildroot/output/connector2/usb-install/licenses" "$release/"
    export_kernel "$root/hardware/buildroot/output/connector2" raumfeld-connector2
}

build_connector3() {
    # RAM image (with the linux-armv7 client), persistent NAND image, then the
    # self-installing USB installer; see docs/agents/development.md.
    local buildroot="$root/hardware/buildroot"
    local private="$buildroot/private/connector3"
    # Radio firmware from Teufel's official image, this builder's SSH key, and a
    # check of the FIT signing key (scripts/fetch-connector3-inputs.py).
    python3 -I "$buildroot/scripts/fetch-connector3-inputs.py"
    bash "$buildroot/scripts/build-connector3-ram.sh" "$private/id_ed25519.pub" \
        "$private/pcie8897-working-reference.bin"
    bash "$buildroot/scripts/build-connector3-persistent.sh" "$private/fit-signing"
    bash "$buildroot/scripts/build-connector3-installer.sh" "$private/id_ed25519.pub" \
        "$private/fit-signing" --write
    local release="$root/releases/client/raumfeld/connector3"
    mkdir -p "$release"
    # README.md in the release folder is maintained by hand and left alone.
    cp "$private/installer-write/connect3.img" "$release/"
    cp "$private/installer-write/installer-verification.json" "$release/installer-manifest.json"
    export_kernel "$buildroot/output/connector3-persistent" connector3
    # The image's license texts travel with it, and SOURCE.txt names the bundle
    # with the source of its GPL/LGPL parts (published as its own GitHub
    # release, connector3-sources-<hash>, together with the firmware release).
    rm -rf "$release/licenses"
    cp -r "$private/ram-local/licenses" "$release/"
    local sources="$buildroot/output/connector3-sources"
    rm -f "$sources"/connector3-sources-*.tar "$sources"/connector3-sources-*.tar.sha256
    python3 "$buildroot/scripts/source-bundle-connector3.py" \
        "${RAUMFELD_BUILD_DIR:-${XDG_CACHE_HOME:-$HOME/.cache}/raumfeld-buildroot}" "$sources" >/dev/null
    local bundle
    bundle=$(basename "$(ls "$sources"/connector3-sources-*.tar)" .tar)
    cat >"$release/licenses/SOURCE.txt" <<SOURCE
connect3.img contains GPL and other open-source software. The source of its GPL and
LGPL packages, in exactly the versions and with the patches built into it, is
  https://github.com/Galdrun/galdrun-audio/releases/download/$bundle/$bundle.tar
Galdrun's own parts (board files, device tree, kernel drivers) are in that bundle's
project-source/ and in the Galdrun repository at the tag of this release;
docs/agents/development.md builds the image. manifest.csv in each folder lists
every package with its version, license and source archive.
SOURCE
}

build_rpi() {
    local board=$1 arch=linux-armv7
    case $board in rpi1) arch=linux-armv6 ;; rpi4|rpi5) arch=linux-armv8 ;; esac
    build_linux "$arch"
    bash "$root/hardware/buildroot/build.sh" "$board"
    local source="$root/hardware/buildroot/output/$board"
    local release="$root/releases/client/raspberrypi/$board"
    mkdir -p "$release"
    cp "$source/galdrun-$board-sdcard.img.gz" "$source/firmware-manifest.json" "$source/SHA256SUMS" "$release/"
    rm -rf "$release/licenses"
    cp -a "$source/licenses" "$release/"
    cp "$root/hardware/buildroot/board/rpi/README.md" "$release/README.md"
    export_kernel "$source" "raspberrypi-$board"
}

for target in "${targets[@]}"; do
    echo "== $target"
    case $target in
        linux-*) build_linux "$target" ;;
        esp32-*) build_esp32 "$target" ;;
        connector1) build_connector1 ;;
        connector2) build_connector2 ;;
        connector3) build_connector3 ;;
        rpi1|rpi3|rpi4|rpi5) build_rpi "$target" ;;
    esac
done
echo "Built: ${targets[*]}. Results are in $root/releases/client"
