# Galdrun server bundle

The Galdrun server and the Galdrun core for one machine, in one folder. The
server runs the multiroom system (library, streaming services, queues, the web
interface); the core decodes the music and streams it to every Galdrun client.
They are two programs: the server controls the core on `127.0.0.1:4713`.

## Start

```bash
./start.sh            # Linux; chmod +x start.sh core/run.sh core/galdrun-core server/galdrun-server if needed
```

```powershell
.\start.cmd           # Windows, or double-click it
```

Then open the web interface at `http://127.0.0.1:4723/`. Ctrl+C stops both: the
server first, so it saves its playback state, then the core.

The config the first start creates opens the web interface (4723) and the API
(4725, for the mobile app) to your network, without a login: use it on a trusted
home network only, and allow both ports in the firewall. To keep them on this
machine, set `bind` of `api` and `gui` in `config/server.json` to `127.0.0.1`.
A `server.json` from an older version is kept as it is; set both to `0.0.0.0`
there to open them.

The first start creates:

| Folder | Holds |
|---|---|
| `config/` | `server.json` and `core.json`; edit these, rebuilds keep them |
| `data/` | the server's library, playback state and caches |
| `logs/` | `server.log` and `core.log`; the web interface shows both |

`server/README.md` and `core/README.md` describe each program, its options
and ports. All licence notices are in `licenses/`.

## As services

**Linux.** Copy `server/` to `/opt/galdrun/server` and `core/` to
`/opt/galdrun/core`, put the configs in `/etc/galdrun/galdrun-server.json`
and `/etc/galdrun/galdrun-core.json`, then:

```bash
sudo cp /opt/galdrun/core/galdrun-core.service /opt/galdrun/server/galdrun-server.service /etc/systemd/system/
sudo systemctl enable --now galdrun-core galdrun-server
```

The server's unit starts after the core's.

**Windows.** With this folder at `C:\Galdrun`, in an administrator prompt (the
server's paths in `config\server.json` are relative to that file, so they still
hold):

```powershell
sc.exe create GaldrunCore binPath= "\"C:\Galdrun\core\galdrun-core.exe\" --service --config \"C:\Galdrun\config\core.json\" --log-file \"C:\Galdrun\logs\core.log\"" start= auto
sc.exe create GaldrunServer binPath= "\"C:\Galdrun\server\galdrun-server.exe\" --config \"C:\Galdrun\config\server.json\"" start= auto depend= GaldrunCore
sc.exe start GaldrunServer
```

## Updates

The web interface shows a newer release at the top right. The server
downloads it and replaces both `server/` and `core/` (the old files stay in
each folder's `.update/previous`), then restarts both. This works from the
start scripts and from the Linux services when the server may write both
folders. Windows services update by hand.

## Bundle or separate archives

Take this bundle when the server and the core run on the same machine, which
is the usual setup. Take `galdrun-server-*` and `galdrun-server-core-*` when the
core runs on another machine: the server finds it by its beacon on the network.
Server and core should come from the same release; the server logs a warning
when the versions differ.
