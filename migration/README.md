# Galdrun Migration

A desktop app that copies the playlists and favourites of a Teufel Raumfeld system to a Galdrun server. It runs on
any Windows or Linux desktop PC on the same network, with nothing to install.

On Linux, make the file executable first (`chmod +x galdrun-migration`). It needs X11 or XWayland with `libICE` and
`libSM`, which desktop installations have; on a bare one: `sudo apt install libice6 libsm6 libfontconfig1`.

1. Start it. It finds both systems by itself and looks every song up in Galdrun. If one is not found, enter its
   address under **Addresses**.
2. Tick what to copy. Select a playlist to see its songs, and which of them Galdrun does not have.
3. Press **Copy**.

Raumfeld is only read. A playlist whose name Galdrun already has is left as it is, and a favourite is never added twice,
so it can be run again. **Save to file…** keeps what Raumfeld has; **Open file…** copies from that file later, without
the Raumfeld system.

## How items are matched

- **Local songs:** by the file's path below the share, else by title, artist and length. The same music must be in
  Galdrun's library.
- **TIDAL songs:** by their id. TIDAL gives a song a new id when its album is released again; then the same song of
  the same album is taken.
- **TuneIn stations:** by their id.
- A playlist cannot be a favourite in Galdrun; it is copied as a playlist only.

## Build

With the .NET SDK, one self-contained file per platform:

```
dotnet publish migration -r win-x64 -o releases/migration/windows-x64
dotnet publish migration -r linux-x64 -o releases/migration/linux-x64
```

`win-arm64`, `linux-arm64` and `linux-arm` work the same way.
