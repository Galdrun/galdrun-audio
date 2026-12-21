---
title: Mobile List Design
type: architecture
permalink: galdrun/architecture/mobile-list-design
tags:
- mobile-gui
- performance
- lists
---

# Mobile List Design

One base for every vertical list of the mobile app (mobile-gui/src/Multiroom.App), except the queue. Decided and built 2026-12-21.

## Parts
- [design] `MediaList` (MediaList.cs, abstract, a Grid): ScrollViewer + `VirtualListPanel` + optional `Header` (scrolls with rows) + "loading more" spinner (`IsLoadingMore`) + scroll bar at the right edge (drag = jump anywhere) + letter bubble. Events: `ItemTapped`, `ItemHeld` (long press, returns handled; suppresses the following tap), `Realized(index)` (read missing parts), `NearEnd` (append paging). Methods `ScrollToTop`, `ScrollToItem`.
- [design] Options: `ShowScrollBar` (default true; off = no bar, no drag strip), `ShowLetters` (default true), `Letters` (server's `BrowseLetter`s), `RowsMargin`.
- [decision] Scroll bar per list (user, 2026-12-21): hidden on Browse album tracks (AlbumPage) and artist page (ArtistPage); shown on open playlist entries (PageScroll VerticalScrollBarVisibility=Auto, as the queue's).
- [design] Back keeps the place: BrowserViewModel's history stores each page's list offset (`ScrollOffset` from the view); Back reloads the page and the view calls `MediaList.ScrollTo(offset)`, applied in the layout pass that gives the list its extent (ScrollChanged), so no frame shows the top first (a Dispatcher post showed a jump); whole lists read the parts shown there. Forward opens stay at top.
- [design] Artist and section pages show their nodes as rows (`Grid = false`), never covers, whatever the section's layout.
- [design] Letter bubble where possible: the server's letters, else own letters for a whole list sorted by `SortKeyOf` (checked at drag start; unsorted -> none).
- [design] Derived lists say what rows are: `CreateRow(kind)`, `KindOf(item)`, `IsCell(item)` (grid cells), `ColumnsFor(width)`, `SortKeyOf(item)`. Lists.cs: `BrowseList` (MediaRow rows/covers/headings + AlbumTrack; also Collections), `SearchList`, `CoverGrid` (Home See all, Home's own "Cover" template), `PlaylistList`.
- [design] `VirtualListPanel` (VirtualListPanel.cs): controls kept in the tree per row kind and only re-bound (DataContext); one height per kind, measured once per width from the first such item; cells laid out Columns per line; lines as prefix sums + binary search; binds viewport ±300 px; a Replace of an item by one of the same kind only rebinds (blank -> row, no relayout); works below a header (origin via TranslatePoint to the scroll content).
- [design] Rows: templates in ListRows.axaml (merged into App resources): `List.Heading`, `List.Row`, `List.Cover`, `List.Track`, `List.Result`. Rows are not Buttons and give no touch feedback; a row of a kind must have one height whatever its item.
- [design] Whole lists (BrowserViewModel): a page with `total` > rows read holds all rows, blanks for unread; `Realized` -> `Show(index)` reads its 60-row part (LIFO, one at a time, generation-guarded). No total -> append via `NearEnd`.
- [design] Artwork (ArtworkView): a row's picture that changes again within 150 ms waits until it stays (no loads while scrolling past); placeholder/plain/image controls kept and only shown/hidden; decode off the UI thread at row size (unchanged).

## Not on the base
- [decision] Queue stays as it is: `RecyclingRowPanel` + `QueueRowView` (playing bars, edit, reorder).
- [decision] Open playlist entries share the queue's machinery: `RecyclingRowPanel` + `RowReorder` (RecyclingRowPanel got a header origin offset; 0 for the queue).
- [decision] Short static menus (Browse providers/root lists, Settings) stay ItemsControls; Home shelves are horizontal and stay.

## Why
- [finding] Phone (120 Hz, Artists 4684 rows): ListBox/VirtualizingStackPanel scroll-bar drag 15-97 frames per 1.5 s drag, 65-100 ms frames (it removes, re-adds and restyles rows). MediaList: 126 frames, median 8.2 ms, 4-8 % late; grid and search 0-1 % late; fling UI-thread CPU ~35 % lower.
- [finding] Remaining cost over loaded rows is text layout of ~15 rebound rows per frame, not artwork.

## Relations
- relates_to [[Mobile Browse page]]
- part_of [[Mobile App]]
- documented_in docs/agents/mobile-gui.md (Performance rules: Long lists keep their rows)
