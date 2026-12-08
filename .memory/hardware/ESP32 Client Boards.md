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

Doc: `client/esp32/README.md`. Same client code; ESP-specific: `client/src/audio/esp32/` (`I2sBackend`, `Es8388`), `client/esp32/main/` (`app_main.cpp`, `WebUi`, `CaptiveDns`, `WifiSettings`). Status (confirmed by user 2026-12-08): ESP32-A1S runs on hardware; Wi-Fi is the bottleneck (max ~96 kHz/24 bit in good conditions), accepted limitation. ESP32-S31 + PCM5122 prototypes listed, untested. See [[Device Testbench]]. Not Buildroot; no self-update.

## Boards (`client/esp32/boards/<board>.defaults` + optional `.inputs.json`)
- [board] `esp32-a1s`: AI-Thinker ESP32 Audio Kit v2.2, ES8388 codec, KEY1 setup, KEY3–6; KEY2 (GPIO13) shares SD DIP line
- [board] `esp32-s3-devkitc`: DevKitC-1 N8R8/N16R8 octal PSRAM, external codec/DAC; BOOT = setup + play/pause
- [build] ESP-IDF 5.5.1; `scripts/build-client.ps1 -Target esp32` (or per board); manual `idf.py -B build-<board> -DMULTIROOM_BOARD=<board> build`; flash `scripts/upload/esp32.*` (keeps storage partition); images of one chip don't boot on another

## Behaviour
- [setup] No `/data/wifi.json` -> open AP `Galdrun-Setup-XXXXXX`, captive portal 192.168.4.1; also on held setup button or 60 s join failure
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
