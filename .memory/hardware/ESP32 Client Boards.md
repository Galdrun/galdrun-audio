---
title: ESP32 Client Boards
type: note
permalink: galdrun/hardware/esp32-client-boards
revision: d47b250
tags:
- hardware
- esp32
- esp-idf
---
# ESP32 Client Boards (`client/esp32/`)

Doc: `client/esp32/README.md`. Same client code; ESP-specific: `client/src/audio/esp32/` (`I2sBackend`, `Es8388`), `client/esp32/main/` (`app_main.cpp`, `WebUi`, `CaptiveDns`, `WifiSettings`). Status (confirmed by user 2026-12-08): ESP32-A1S runs on hardware; Wi-Fi is the bottleneck (max ~96 kHz/24 bit in good conditions), accepted limitation. ESP32-S31 + PCM5122 prototypes listed, untested. See [[Device Testbench]]. Not Buildroot.

## OTA update (added 2026-12-17, verified on A1S COM6, 8 MB flash)
- [update] Server-driven like other clients: `getUpdate` gives `target`=board (`esp32-a1s`), `image`=`galdrun-client.bin`; server (`ClientUpdates.cs`) extracts that entry from `galdrun-client-v<ver>-<board>.zip` and uploads it with the entry's SHA-256
- [update] `ControlHttp.cpp` streams `/api/update` body into `self_update::writePackagePart` (all platforms; no 32 MiB in-memory buffer). ESP: `esp_ota_begin(OTA_WITH_SEQUENTIAL_WRITES)`, SHA-256 + image + project-name check at finish; hand-over = `esp_ota_set_boot_partition` + restart. 1.77 MB upload ~11 s
- [update] Trial = bootloader rollback (`CONFIG_BOOTLOADER_APP_ROLLBACK_ENABLE`): restart before confirm boots previous slot (tested by reset during trial); 180 s without session -> `esp_ota_mark_app_invalid_rollback_and_reboot`
- [layout] `partitions.csv`: nvs 0x9000/16K, otadata 0xd000, phy 0xf000, ota_0 0x10000 + ota_1 0x1F0000 (0x1E0000 each, app ~0x1B0DF0 = 10% free), storage 0x3D0000/192K. Pre-OTA boards (factory slot, storage 0x290000) need one USB flash and lose settings unless migrated (littlefs superblock: block 4096, name_max 255, attr_max 1022)
- [pitfall] App growing past ~1.9 MB no longer fits two slots on 4 MB A1S modules
- [release] Per-board `client/esp32/boards/<board>.release.md` is pulled into the release README (`@MULTIROOM_BOARD_NOTES@`); states what's not possible (e.g. no Bluetooth)

## Bluetooth: rejected (2026-12-17, user decision: stability over features)
- [decision] No Bluetooth on any ESP32 board. Tried A2DP sink (Bluedroid, 8 MB variant with 3.56 MB slots): flash OK (app 2.26 MB), but Classic BT reserves ~56 KB DRAM (`BTDM_RESERVE_DRAM`) + Bluedroid bss; controller init ESP_ERR_NO_MEM, then I2S DMA (~24 KB) failed. Even with `BT_BLE_DYNAMIC_ENV_MEMORY`, freed main-task stack, Wi-Fi static TX 16->8 and `SPIRAM_MALLOC_ALWAYSINTERNAL=4096` only ~13 KB internal left before a phone connects -> too thin
- [fact] Plain esp32-a1s while playing 48k/int32: ~17 KB internal free (min ~15.6 KB) — internal RAM is the A1S's real limit
- [fact] ESP32-S3 has no Classic BT (A2DP impossible)

## ESP32-S31 Function CoreBoard (2026-12-28)
- [decision] The "no Bluetooth" decision above holds for A1S/S3 only; `esp32-s31-coreboard` has it (`client/src/bluetooth/esp32/BluedroidReceiver.*`)
- [decision] Receiving from phones and headphone mode exclude each other: Bluedroid runs one A2DP role at a time (deinit, wait for `ESP_A2D_PROF_STATE_EVT`, init the other). Mode kept in NVS `galdrun_bt`. Headphones are the room's own output (`client/src/audio/esp32/A2dpBackend.*`), not a second client: never set `bluetoothOutput`
- [behaviour] BOOT held 2 s toggles pairing (ends headphone mode first); pairing closes after 120 s. LED patterns in `client/src/app/esp32/StatusLed.*`
- [build] Needs ESP-IDF 6.1.1 (others stay on 5.5.1; `scripts/build-client.*` picks per board); littlefs pinned to 1.20.4 in both lock files
- [pitfall] Controller defaults to BLE only: `CONFIG_BTDM_CTRL_MODE_BR_EDR_ONLY=y`
- [memory] Before headphone mode: ~89 KB internal free idle, ~19 KB playing. Since then `SPIRAM_MALLOC_ALWAYSINTERNAL=4096`, not measured again
- [verified] On hardware: Wi-Fi, server playback, phone pairing, mode switch both ways and over a restart, BOOT toggle, 120 s timeout. Not yet: phone audio, real headphones

## Boards (`client/esp32/boards/<board>.defaults` + optional `.inputs.json`)
- [board] `esp32-a1s`: AI-Thinker ESP32 Audio Kit v2.2, ES8388 codec, KEY1 setup, KEY3–6; KEY2 (GPIO13) shares SD DIP line
- [board] `esp32-s3-devkitc`: DevKitC-1 N8R8/N16R8 octal PSRAM, external codec/DAC; BOOT = setup + play/pause
- [build] ESP-IDF 5.5.1; `scripts/build-client.ps1 -Target esp32` (or per board); manual `idf.py -B build-<board> -DMULTIROOM_BOARD=<board> build`; flash `scripts/upload/esp32.*` (keeps storage partition); images of one chip don't boot on another

## Behaviour
- [setup] No `/data/wifi.json` -> open AP `Galdrun-ESP32A1S-<id>` / `Galdrun-ESP32S3-<id>` (lowercase STA-MAC id, see [[Device Naming]]), captive portal 192.168.4.1; also on held setup button or 60 s join failure
- [config] `/data/client.json` created at first boot from board inputs; afterwards the file wins (new firmware doesn't restore buttons). Keys: `audioDeviceId` (`es8388`/`i2s`), `i2sClockMode` master/slave, `i2sExternalFormats`, `bufferMs` 1000–11000 (default 2500)
- [audio] Stereo only; 24-in-32 left-justified bitperfect; packed 24-bit not offered (server repacks). ES8388 88.2/96 kHz only in master (double speed)
- [memory] Offered formats limited by ring buffer fitting PSRAM − 1 MB (~3 MB usable on ESP32, ~7 MB on S3 8 MB); at 2500 ms ESP32 drops 176.4/192 kHz 32-bit
- [clock] Master MCLK from 160 MHz PLL fractional divider, NOT APLL (APLL jitter audible on A1S, ES8388 has no PLL). Exact only at 48 kHz; others off few–65 ppm, corrected by server like any drift. Slave mode for high-end DAC clocks
- [clock] Device position counted in I2S DMA interrupt, `esp_timer` timestamps, quality `driver`

## Pitfalls
- [pitfall] ESP32: MCLK only GPIO 0/1/3; GPIO 34–39 no pulls. ESP32-S3: GPIO 22–25 absent, 26–32 flash/PSRAM, 33–37 octal PSRAM
- [pitfall] Quad PSRAM modules need `CONFIG_SPIRAM_MODE_QUAD`, octal `CONFIG_SPIRAM_MODE_OCT`; wrong one stops at boot
- [pitfall] External DAC slave clock must run before playback, else I2S write timeout -> device reopen loop
- [pitfall] AC101 codec (older A1S) detected, not driven
- [pitfall] Wi-Fi scan from settings page takes radio off channel for seconds (audible dropout); `wifi.json` password stored in clear text
- [constraint] New common client `.cpp` must be in `client/cmake/ClientSources.cmake` (consumed by `esp32/main/CMakeLists.txt`)

## Relations
- part_of [[Architecture and Components]]
- related_to [[Buildroot Firmware Platform]]
