---
title: Public documentation site
type: note
permalink: galdrun/decisions/public-documentation-site
tags:
- docs
- api
- webpage
---

# Public documentation site

- [decision] End-user docs live in the separate repo `galdrun-webpage` under `docs/` (Markdown rendered in the browser by vendored docsify 5.1.0, no build step, no CDN); homepage only has a DOCS menu link #docs
- [decision] API reference is handwritten Markdown in `docs/api/*.md`, checked against `server/src/Multiroom.Server.Web/Api/ApiEndpoint*.cs` on 2026-12-30 (178 routes, 54 events)
- [rule] A new or changed API route or event needs the matching `docs/api` page updated in `galdrun-webpage`
- [plan] Later sections: migration from Raumfeld, installation per client; add the page and one line in `docs/_sidebar.md`
- [pitfall] `.nojekyll` must stay at the repo root, or GitHub Pages does not serve `_sidebar.md`

- [decision] What a client device can do is shown in a popup from an info button on its homepage card; data is `info` per group and item in `galdrun-webpage/downloads.json`. A separate comparison page was tried and rejected by the owner (2026-12-31)
- [rule] A new client board, or a change to its DAC, formats, Bluetooth, or drift trim, needs its `info` updated; bench facts come from `docs/client/Testing.md`
- [fact] Connector 3 DAC is a CS4271 (confirmed by the owner 2026-12-31); its driver does not name the chip, the MCU does volume and mute
