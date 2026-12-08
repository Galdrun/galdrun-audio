---
title: Mobile Browse page
type: decision
permalink: galdrun/decisions/mobile-browse-page
---
Mobile app Browse (menu page) design, 2026-12-08. Code: `mobile-gui/src/Multiroom.App/BrowserView*`, `BrowserViewModel.cs`; guide `docs/agents/mobile-gui.md`.

- [decision] Browse starts at providers with capability `browse` (not disabled) as settings rows; a provider page lists `ProviderView.Root` (no request), same page for every provider
- [decision] No action bar on list pages: tap opens a node or gives a track/station sheet; long press = sheet; play beside a playable list's title opens the sheet (playlists/mixes as node `HomeItem`) #ux
- [decision] No sort/filter/letter panel and no Load more: next page loads near the list end
- [decision] One scroll bar: list's own hidden, Browse's thumb draggable; on lists with server `letters` and `total` > 60, dragging shows a letter bubble and jumps (loads from the letter if not loaded) #ux
- [issue] After a jump to an unloaded letter, scrolling up stops at that letter (no prepend of earlier rows)

- relates_to [[Mobile App]]
