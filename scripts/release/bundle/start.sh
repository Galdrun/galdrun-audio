#!/usr/bin/env bash
# Starts the Galdrun core and server from this folder. Configs go to config/, the
# server's data to data/, logs to logs/; missing configs are created with defaults.
# Ctrl+C (or closing the terminal) stops both: the server first, so it saves its
# playback state, then the core.
set -euo pipefail
here="$(cd "$(dirname "$0")" && pwd)"
mkdir -p "$here/config" "$here/data" "$here/logs"
[[ -f "$here/config/core.json" ]] || cp "$here/core/server.example.json" "$here/config/core.json"
[[ -f "$here/config/server.json" ]] || cat > "$here/config/server.json" <<'EOF'
{
  "dataDirectory": "../data",
  "logging": { "file": "../logs/server.log" },
  "api": { "bind": "0.0.0.0" },
  "gui": { "bind": "0.0.0.0", "logs": [ { "name": "core", "path": "../logs/core.log" } ] }
}
EOF

# setsid keeps the terminal's Ctrl+C away from both, so the trap decides the order.
setsid "$here/core/run.sh" --config "$here/config/core.json" --log-file "$here/logs/core.log" &
core=$!
sleep 1  # the server connects to the core's control port right away
setsid "$here/server/galdrun-server" --config "$here/config/server.json" &
server=$!
echo "Web interface: http://127.0.0.1:4723/ - Ctrl+C stops the server and the core."

stop() {
    trap - INT TERM HUP
    kill -TERM "$server" 2>/dev/null || true
    wait "$server" 2>/dev/null || true
    kill -TERM "$core" 2>/dev/null || true
    wait "$core" 2>/dev/null || true
}
trap 'stop; exit 0' INT TERM HUP
# Either one exiting on its own stops the other as well.
wait -n "$core" "$server" || true
stop
