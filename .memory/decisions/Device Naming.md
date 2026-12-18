---
title: Device Naming
type: decision
permalink: galdrun/decisions/device-naming
tags:
- naming
- hostname
- images
---

Default names of self-made client images (user decision 2026-12-18). `<id>` = last 3 MAC bytes, lowercase hex.

- [decision] Hostname `galdrun-<model>-<id>`: connector2, connector3, rpi1/3/4/5, esp32a1s, esp32s3. Service images `galdrun-connector3-{ram,installer,diag}`. Server images keep `galdrun-server-rpi<N>` (excluded in `raumfeld-network`)
- [decision] Room default `<Model> <id>` (`Connector 2 a1b2c3`, `Raspberry Pi 4 a1b2c3`, `ESP32-A1S a1b2c3`); "Raumfeld" prefix dropped
- [decision] Setup Wi-Fi by model (user decision 2026-12-18, replaces `Galdrun-Setup-<id>`): `Galdrun-Connector2-<id>`, `Galdrun-Connector3-<id>`, `Galdrun-RPi<N>-<id>`, server images `Galdrun-Server-RPi<N>-<id>`, ESP32 `Galdrun-ESP32A1S-<id>`/`Galdrun-ESP32S3-<id>` (still open, no password). Uniform AP password `galdrun-setup` (user wanted `galdrun`; WPA2 needs >= 8 chars). Impl: `AP_SSID` in `raumfeld-network.conf` per board (Pi set in `board/rpi/post-build.sh`, server in `build-server-image.sh`), ESP `app_main.cpp startSetupAccessPoint` from `CONFIG_MULTIROOM_DEVICE_NAME` without hyphens
- [decision] Bluetooth name `Galdrun <room>` (helper `alias` adds prefix); headphone room `<room> (Bluetooth)`
- [rule] Raumfeld USB image FILES keep factory names `connect2.img` / `connect3.img`: factory U-Boot only loads those
- [impl] Linux: `board/common/overlay/usr/sbin/galdrun-device-id` (eth0 MAC, else wlan, else random; persisted `/etc/galdrun-device-id`; `seed SRC DST` appends id to room name). Hostname suffix added once in `raumfeld-network` `apply_device_name`; seeding in S94 (Pi), S95, C3 `persistent/init.sh`
- [impl] ESP: Kconfig `MULTIROOM_DEVICE_MODEL`/`MULTIROOM_DEVICE_NAME` per board file; `NodeId.cpp hostName()`, `app_main.cpp deviceId()` (SSID now STA MAC, was SOFTAP)
- [note] Only defaults change: existing client.json / DEVICE_NAME / wifi.json deviceName kept. ESPs without deviceName get the new hostname after OTA
