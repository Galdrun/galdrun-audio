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
