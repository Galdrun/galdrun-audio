---
title: Mobile GUI bug review 2026-12-24
type: note
permalink: galdrun/findings/mobile-gui-bug-review-2026-12-24
---

# Mobile GUI bug review 2026-12-24

Reviewed at `a7f49bd`. 14 findings (M01-M14), all reproduced headless and all fixed in the working tree on top of `a7f49bd` (uncommitted on 2026-12-24). Checked by 282 existing and 21 new tests (`mobile-gui/tests/Multiroom.App.Tests/RegressionTests.cs`) and an Android build; not tried on a device or a live server. Details in the local, git-ignored `BugFindingsMobileGui.md`.

- [fix] M01: scans and sign-in polls held the global write lock (`ShellViewModel.WriteAsync`); they are reads now (`ReadAsync`, no lock)
- [fix] M02: a page change cancelled started writes; changes run on the session's token now (`KeepAsync`, `WriteAsync`)
- [fix] M03: an album or book page loads all its tracks (`BrowserViewModel.WholeAlbumAsync`), not only the first 60
- [fix] M04: `PlaybackViewModel` knows a queue item of kind `group` (books: title, chapter, length, seek)
- [fix] M05: `IOException` while reading a body becomes `HttpRequestException` (`MultiroomClient.BodyAsync`); `ControllerSession`'s refresh loop survives any exception
- [fix] M07: `EventStream` reconnects after 45 s of silence
- [fix] M06, M09: a change takes its client, zone and values when pressed, not when its turn in the lock comes
- [fix] M08, M10-M14: empty Browse after a cancelled load, Assistant answer in another chat, failed connect dropping the session, unsaved zone ticks, stuck library note, recent searches keyed by label
- [technique] Tests that need the lock or the page token must go through `ShellViewModel` (constructor `clientFactory` with `FakeHttp`), not a direct execute delegate
