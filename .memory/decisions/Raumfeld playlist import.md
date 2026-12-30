---
title: Raumfeld playlist import
type: note
permalink: galdrun/decisions/raumfeld-playlist-import
tags:
- raumfeld
- import
- api
---

# Raumfeld playlist import

- [decision] 2026-12-27 `migration/` (uncommitted, base 0644992): Avalonia desktop app `galdrun-migration`, user's choice over a script; reuses `mobile-gui/src/Multiroom.App.Api` and imports `mobile-gui/Directory.Build.props` (one Avalonia version). No server change #tool
- [build] `dotnet publish migration -r win-x64|linux-x64 -o releases/migration/<target>`: one self-contained file #build
- [source] `Raumfeld.cs` (UPnP read), `Importer.cs` (matching, REST writes), `MainViewModel.cs`; user text in `migration/README.md`
- [finding] Raumfeld's MediaServer is plain UPnP ContentDirectory: `0/Playlists/MyPlaylists`, `0/Playlists/Imported` (m3u files), `0/Favorites/MyFavorites`. SSDP must go out on every interface (Hyper-V's virtual one answers nothing) #upnp
- [finding] Local tracks carry the file path below the share in `res`; matched by Galdrun `folder:` node, then title/duration, else by search #matching
- [finding] refID ends in the Tidal track id / TuneIn `s-s<id>`, equal to Galdrun `track:<id>` / `station:s<id>`. Tidal renumbers re-released albums, so ids are checked and replaced by the same song of the same album #tidal
- [finding] Raumfeld counts dead items in childCount and NumberReturned but omits them from the page #upnp
- [limit] A playlist cannot be a Galdrun favourite; an existing playlist name is skipped on import #import
- [decision] 2026-12-30 Last played too, amount selectable. The user wants the history itself to hold every kind, so no album-as-first-song: `play_history.kind` (migration 0035), items track, station, album, `PlaylistRef` ("playlist"), `MediaNode` ("node": folder, provider playlist); `GET history` answers `item`, no longer `track` #history
- [decision] `POST /api/v1/history` `{items}` -> `PlayHistoryStore.Import`: below the oldest row (ids 0 and less), zone "", time 1970 = unknown, known items skipped. Galdrun itself records tracks and now stations, once per queue item; AutoFill and proposals read tracks only #history
- [finding] `0/Favorites/RecentlyPlayed`: newest first, 200 at most, no time or room; mostly albums. A folder's refID is `0/My Music/ByFolder/<uuid>/<path>`, its share's name only in the list of ByFolder #upnp
