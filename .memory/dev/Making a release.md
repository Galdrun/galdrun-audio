---
title: Making a release
type: note
permalink: galdrun/dev/making-a-release
---

# Making a release

Done for v0.2.0 on 2026-12-31 (commit a17e830). `release.ps1` is local only (gitignored).

- [pitfall] `release.ps1` without `-SkipBuild` builds the server before the client (so the server packs the previous UPnP client) and builds neither Connector 1, Connector 3, the Pi server images nor the Android app; it packs whatever old build is in `releases/`
- [howto] Set the version first (`shared/branding/server-version.txt`, `client/CMakeLists.txt`, Android/iOS csproj), then build: client `all`, `connector1`, `connector3` -> server-core -> server -> server `raspberrypi`; check that the binaries carry the version; commit, push; `release.ps1 -Version <v> -SkipBuild -Changes ...`
- [howto] Android: publish the APK (`docs/agents/mobile-gui.md`) and upload it as `galdrun-app-v<version>-android.apk`; the script does not
- [rule] The website's `version` in `galdrun-webpage/downloads.json` changes only after the draft is published: draft files give 404
- [howto] `dotnet publish` signs the APK with the debug key. Before uploading, re-sign it with the release key: `apksigner sign --ks %USERPROFILE%\.galdrun-signing\galdrun-release.p12 --ks-key-alias galdrun --ks-pass file:%USERPROFILE%\.galdrun-signing\password.txt --out <new> <old>`, then `apksigner verify --print-certs`
- [rule] Every release needs this same key (CN=Galdrun, SHA-256 `d6430f7a…27c2c8`), used since v0.2.0; another key means users must uninstall before updating. Key and password stay outside the repo

## Relations
- related_to [[Build and Test]]
- related_to [[Public documentation site]]
