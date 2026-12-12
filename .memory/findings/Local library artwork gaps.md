---
title: Local library artwork gaps
type: finding
permalink: galdrun/findings/local-library-artwork-gaps
---
Checked at ca1a67c (2026-12-12) on the local dev server (SMB library, 50,617 tracks, 3,445 album folders).

- [result] Artwork add-in result per track: cover present/kept 24,458, notFound 22,198, none 3,956. 1,250 folders have no cover for any track.
- [issue] `FolderFiles.ReadPicture` (server/src/Multiroom.Server.Library/FolderFiles.cs) finds a picture next to the files only under the names cover/folder/front(.jpg/.png). 34 of 80 sampled cover-less folders have an image with another name, e.g. "Black Sabbath - Paranoid.jpg"; 4 more have one only in the parent folder (CD1/CD2 subfolders).
- [issue] `MusicBrainzSource.ResolveAlbumAsync` narrows several matches only to primary type Album, so "Paranoid" (Album + Album/Remix) matches nothing. It should prefer release groups with no secondary type.
- [issue] `ResolveArtistAsync` needs exactly one exact-name match, so it finds nothing for artists who share their name: Foreigner (4), ABBA (2), The Eagles (3).
- [issue] `ArtStore.KeepFile` writes to a fixed `<path>.tmp`. Two requests storing the same id at once log "cannot be kept: being used by another process".
- [note] Tag problems, not code problems: "ACDC" vs AC/DC, "UseYour Illusion II".
- [note] Stored notFound results are tried again only when the artwork settings change (EnrichmentStore.Forget) or when the track's file changes.

## Fixed (2026-12-12, uncommitted on top of ca1a67c)
- [fix] `FolderFiles.ReadPicture` now looks at any image beside the files (new abstract `FilesIn`). Order: cover/folder/front, then names containing one of those words, then any other image. An image whose last word is back/inlay/cd/disc/proof... is skipped. A disc subfolder (CD2, Disc 1) uses the image of the album folder above it.
- [fix] `ResolveAlbumAsync`: when several Album matches remain, keep only those with no secondary type.
- [fix] `ArtStore.KeepFile`: each write gets its own temp file name; if the move is refused because the file already exists, the other writer's copy is kept. Reads share delete access.
- [decision] Artist name ambiguity (issue 3) is now handled the way an Emby feature request proposed (no app documents it as shipped): `ResolveArtistAsync(..., song)` searches the recording (title + artist) first and takes the one artist of that name credited on matching recordings, then falls back to searching the name alone. Callers pass the track or song title (ArtworkAddIn, ArtworkService). Checked live: Foreigner / "Cold as Ice" → the rock band. Each artist still gets one attempt per run (ArtworkLookup remembers it as missing).
- [note] Tracks already stored as notFound are retried only when the artwork settings change.
