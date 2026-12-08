---
title: Device Testbench
type: note
permalink: galdrun/status/device-testbench
revision: d47b250
tags:
- hardware
- testing
- devices
---
# Device Testbench

Source: `docs/client/Testing.md` (hand-maintained by the user). Where it disagrees with component READMEs/hardware docs, Testing.md is newer (user-confirmed 2026-12-08 for ESP32-A1S and Connector 3 power).

## Client devices marked tested
- [tested] RPi 1 B 1.2 (DietPi): USB DAC KT0210; INNO-MAKER HiFi DAC (PCM5122, I2S) on custom firmware
- [tested] RPi 3 Model A: PWM headphone jack, custom firmware
- [tested] ESP32-A1S Audio Kit (ES8388, IDF-I2S): WLAN is the bottleneck, max ~96 kHz/24 bit in good conditions
- [tested] Raumfeld Connector 2 (CS4271), Raumfeld Streamer = Connector 3 (custom firmware; headphone + BT pairable)
- [tested] Windows 11 PC: WASAPI with Jabra Evolve 75 (BT) and Behringer UMC202HD (USB, CS4272); WSL Ubuntu ALSA with Jabra
- [untested] ESP32-S31 prototype and core board with INNO-MAKER PCM5122
- [note] Bluetooth headphone room adds ~170 ms latency

## Power (measured at plug)
- [power] Connector 2: deep sleep ~0.6 W, standby ~2.0 W, playing ~2.4 W
- [power] Connector 3 / Streamer: deep sleep ~1.9 W, standby ~2.7 W, playing ~3.4 W
- [power] Pis: no power control

## Research list (not ported)
- [research] Raumfeld One S, Raumfeld Connector 1, Sonos Connect ZP90, ZP120

## Relations
- part_of [[Project Overview]]
- related_to [[Buildroot Firmware Platform]]
- related_to [[ESP32 Client Boards]]
- related_to [[Raumfeld Connector 3]]
