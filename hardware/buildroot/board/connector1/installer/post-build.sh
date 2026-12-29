#!/usr/bin/env bash
set -euo pipefail
target=$1
here=$(cd -- "$(dirname -- "$0")" && pwd)
install -m 0755 "$here/init.sh" "$target/init"
install -m 0755 "$here/install.sh" "$target/usr/sbin/galdrun-install"
mkdir -p "$target/media" "$target/payload"
# The external toolchain copies its C++ and OpenMP runtimes; nothing here uses them.
rm -f "$target"/usr/lib/libstdc++.so* "$target"/usr/lib/libgomp.so* "$target"/usr/lib/libstdc++*-gdb.py
# The installer uses built-in drivers only.
rm -rf "$target/lib/modules"
