#!/usr/bin/env bash
set -euo pipefail
target=$1
install -m 0755 "$(dirname -- "$0")/init.sh" "$target/init"
install -m 0755 "$(dirname -- "$0")/log.sh" "$target/log.sh"
mkdir -p "$target/media" "$target/rom" "$target/ram" "$target/root"
# The external toolchain copies its C++ and OpenMP runtimes; nothing here uses them.
rm -f "$target"/usr/lib/libstdc++.so* "$target"/usr/lib/libgomp.so* "$target"/usr/lib/libstdc++*-gdb.py
# The modules belong to the root filesystem, not to the size-limited kernel.
rm -rf "$target/lib/modules"
