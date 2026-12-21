---
title: Mobile Browse page
type: decision
permalink: galdrun/decisions/mobile-browse-page
---
Mobile app Browse (menu page) design, 2026-12-08. Code: `mobile-gui/src/Multiroom.App/BrowserView*`, `BrowserViewModel.cs`; guide `docs/agents/mobile-gui.md`.

- [decision] Browse starts at providers with capability `browse` (not disabled) as settings rows; a provider page lists `ProviderView.Root` (no request), same page for every provider
- [decision] No action bar on list pages: tap opens a node or gives a track/station sheet; long press = sheet; play beside a playable list's title opens the sheet (playlists/mixes as node `HomeItem`) #ux
- [decision] No sort/filter/letter panel and no Load more: next page loads near the list end
- [decision] Whole list: a list page (not album/artist/section) with `total` > rows read holds all `total` rows, blanks for unread ones; `ListBox.ContainerPrepared` → `BrowserViewModel.Show(band)` reads that 60-row part (LIFO, one at a time, generation-guarded). No append there. Replaced the letter-jump window, which could not scroll outside the jumped-to letter #ux
- [decision] One scroll bar: list's own hidden, Browse's thumb draggable as a plain position scroller over the whole list; with server `letters` and `total` > 60 a bubble names `LetterAt(thumb fraction)` #ux
- [decision] Browse rows (`Button.row`) have no pressed/hover feedback: a swipe lit the row it started on #ux
- [decision] List band template is flat (`MediaBand.Row` or cover slots `C0..C4`, max 5 columns): recycled/replaced bands only rebind. Nested ItemsControl + per-card row/cover variants rebuilt every row on jumps and part fills (headless: 15-50 ms → ~10 ms per far jump, <1 ms per scroll step). Artwork already lazy, decoded off UI thread #performance

- relates_to [[Mobile App]]

- [finding] Device measurement 2026-12-21 (Moto, 120 Hz, Artists 4684 rows, SurfaceFlinger latency): fling fine with ListBox and RecyclingRowPanel; fast-scroller drag with ListBox/VirtualizingStackPanel 15-97 frames per 1.5 s drag, frames 65-100 ms; prototype on RecyclingRowPanel 91-125 frames, median 8-16 ms, fling UI-thread CPU ~35% lower. Over loaded rows remaining cost is text of ~15 rebound rows per frame (artwork off changed little); artwork adds p95 spikes #performance
- [proposal] One list base for all media lists: VM `ListSource` (total, blanks, 60-row parts, letters, append when total unknown) + view `MediaList` on RecyclingRowPanel (per-kind fixed heights for headings/rows/cover bands, fast scroller, optional letter bubble, no touch feedback) + one code-built row control; artwork deferred until a row settles, reused Image, decoded-bitmap LRU. Decided 2026-12-21: queue stays on RecyclingRowPanel/QueueRowView; letter bubble wherever letters exist (server's, or own for a whole list sorted by name); all other lists on one base. Done: `MediaList`/`VirtualListPanel`/`ListRows.axaml` (mobile-gui/src/Multiroom.App) with BrowseList (list, album, artist, section pages), SearchList, CoverGrid (Home See all); ArtworkView defers loads while a row's picture keeps changing (150 ms) and reuses its image/placeholder. Phone: scroll-bar drag 126 frames/drag median 8.2 ms (was 15-97). Also done: playlists overview on `PlaylistList`, open playlist entries on RecyclingRowPanel + RowReorder (queue's); Collections (Favourites/Recommendations) on BrowseList, tap = play sheet, long press = more like this; `MediaList.ShowScrollBar` option. Design: [[Mobile List Design]]
