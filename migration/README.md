# Galdrun Migration

A desktop app that copies the playlists, the favourites and what was last played of a Teufel Raumfeld system to a Galdrun server. It runs on
any Windows or Linux desktop PC on the same network, with nothing to install.

On Linux, make the file executable first (`chmod +x galdrun-migration`). It needs X11 or XWayland with `libICE` and
`libSM`, which desktop installations have; on a bare one: `sudo apt install libice6 libsm6 libfontconfig1`.

1. Start `galdrun-migration.exe` (Linux: `./galdrun-migration`). It finds both systems by itself and looks every song up in Galdrun. If one is not found, enter its
   address under **Addresses**.
2. Tick what to copy. Select a playlist to see its songs, and which of them Galdrun does not have. For **Last played**,
   enter how many of the newest to copy; empty copies all (Raumfeld keeps 200).
3. Press **Copy**.

Raumfeld is only read. A playlist whose name Galdrun already has is left as it is, and a favourite or a last
played item is never added twice, so it can be run again. **Save to file…** keeps what Raumfeld has; **Open file…** copies from that file later, without
the Raumfeld system.

## How items are matched

- **Local songs:** by the file's path below the share, else by title, artist and length. The same music must be in
  Galdrun's library.
- **TIDAL songs:** by their id. TIDAL gives a song a new id when its album is released again; then the same song of
  the same album is taken.
- **TuneIn stations:** by their id.
- A playlist cannot be a favourite in Galdrun; it is copied as a playlist only.
- **Last played:** the household's, below everything Galdrun has played itself, without room or time, which Raumfeld does
  not tell. Songs, albums, stations, playlists and folders; a playlist only when Galdrun has it or it is copied along.
  The Galdrun server must be as new as this app.

## Build

`powershell -ExecutionPolicy Bypass -File scripts\build-migration.ps1` builds every target into `releases/migration/`;
`-Target windows-x64` only one. On Linux, with the .NET SDK:
`dotnet publish migration -r linux-x64 -o releases/migration/linux-x64`.

The licenses of what the app contains are in `licenses/` of the download.
