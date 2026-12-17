---
title: Core audio settings applied after restart
type: decision
permalink: galdrun/decisions/core-audio-settings-applied-after-restart
tags:
- server-core
- config
- control-api
---

- [decision] `audio.configure` also accepts the startup-only audio keys: maxSampleRate, maxChannels, packetDurationMs, targetBufferMs, driftWindowMs, correctionLimitPpm, convergenceLimitPpm, audioControl, dither. They are validated, saved to the config file, and used after `core.restart` #config
- [design] `ControlApi` keeps `audio_` (what the file holds) and `started_` (what this run uses). `audio.settings` returns `restart` (the keys) and `restartPending` (saved but not in use yet) #control-api
- [design] The memory-limit floor is checked against both the running ceiling and the saved ceiling #memory
- [decision] The network, control, media and log-file settings stay file-only: a wrong port, bind address or baseUrl could cut the GUI off from the core #safety
- [api] HTTP: `PATCH /api/v1/core/audio` takes the new keys; new route `POST /api/v1/core/restart`. The core refuses a restart when it runs as a Windows service #http
- [ui] server-gui (app.js loadCoreAudio) and mobile-gui (SettingsViewModel RestartValues/SampleRates/Dithers) edit these settings and offer a Restart core button #gui
- [source] server-core/src/control/ControlApi.cpp audioConfigure/audioSettings; server-core/src/main.cpp persist lambda
