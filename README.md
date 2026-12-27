# ChartLink for Clone Hero

An in-game downloader and friend-to-friend chart sharing mod for **Clone Hero v1.1** (`v1.1.0.6161-final`, BepInEx 6 IL2CPP).

Press **F7** in the menus to open ChartLink:

- **Discover** — search 98,000+ community charts on Chorus Encore (`enchor.us`), download `.sng` files directly into your Clone Hero songs folder, and let ChartLink trigger *Scan Songs* automatically.
- **Friends** — while you are in an online Clone Hero lobby, join a shared room with your friends. Pick a friend, see the songs you are missing, and download them straight from their PC. Direct TCP is tried first; an optional tiny relay tunnels transfers when direct connections are not possible.
- **Downloads** — live progress, speed, cancel and error details for every download, friend transfer and shared upload.
- **Settings** — display name, hotkey, room, relay URL, direct port, install folder and sharing toggles. Everything is saved to `BepInEx\config\io.github.lvmino97.chartlink.cfg`.

ChartLink does not patch game binaries. It is a BepInEx plugin and can be removed by deleting `BepInEx\plugins\ChartLink`.

## Screenshots

| Discover | Friend sharing |
|---|---|
| ![Discover tab](docs/screenshots/discover.png) | ![Friends tab showing a friend's missing songs](docs/screenshots/friends.png) |

![Transfers tab](docs/screenshots/downloads.png)

*(Captured from the real game running in the Hyper-V test VM.)*

---

## Install

### Option A — one-click installer (recommended)

Download **`ChartLinkSetup-1.0.0.exe`** from [GitHub Releases](https://github.com/lvmino97/chartlink/releases/latest) (about 33 MB).

1. The wizard auto-detects Clone Hero (portable, Steam libraries, registry installs, and common folders). If it cannot find the game, browse to the folder that contains `Clone Hero.exe`.
2. It checks that the selected folder is the **IL2CPP** Clone Hero v1.1 build. The installer refuses Mono/v1.0 installs and warns if the detected version is not v1.1.x.
3. Click **Install**. It:
   - installs **ChartLink** into `BepInEx\plugins\ChartLink`;
   - if BepInEx is missing, installs **BepInEx 6 IL2CPP x64**. BepInEx downloads/creates its interop assemblies on the first game launch (internet needed once);
   - leaves an existing BepInEx installation and its config untouched (only ChartLink is added/updated);
   - installs the standalone **ChartLink Relay** (`ChartLink\relay\ChartLinkRelay.exe`), README and notices under `ChartLink\`;
   - optionally adds Windows Firewall rules for the relay (TCP 8765), direct transfers (TCP 14244–14253) and LAN discovery (UDP 14245);
   - creates Start Menu shortcuts, including **Host a ChartLink Relay**, and an optional Desktop shortcut;
   - can launch Clone Hero when finished.
4. Start Clone Hero and press **F7** in the main menu. If BepInEx was installed by the wizard, the first launch takes a little longer while BepInEx builds its interop assemblies (one-time, internet required); wait for the main menu before pressing F7.

The installer requests administrator rights (UAC) because it may write to Program Files and add firewall rules. To uninstall, use **Settings → Apps → Installed apps → ChartLink for Clone Hero**, or the Start Menu uninstall shortcut; the uninstaller removes the files it installed (the plugin, bundled BepInEx if it added it, relay, docs and firewall rules) and leaves your Clone Hero game and songs alone.

To host a relay for friends: start **Host a ChartLink Relay** from the Start Menu/Desktop. A console window opens, prints the URLs to share (for example `http://192.168.1.10:8765`), and keeps running while friends are connected. Close the window to stop the relay.

### Option B — manual install

Requirements: Clone Hero v1.1 (IL2CPP), BepInEx 6 bleeding-edge IL2CPP x64, and a one-time online first launch of BepInEx so it can generate interop assemblies.

1. Install BepInEx 6 into the Clone Hero folder (the folder containing `Clone Hero.exe`). Launch Clone Hero once and wait until `BepInEx\interop\CloneHero.dll` exists.
2. Copy the plugin files into `BepInEx\plugins\ChartLink\`:
   - `ChartLink.dll`
   - `ChartLink.Core.dll`
3. Start Clone Hero and press **F7** in the main menu.

The plugin-only release zip (`ChartLink-1.0.0.zip` from [Releases](https://github.com/lvmino97/chartlink/releases/latest)) contains the plugin and relay scripts without the BepInEx runtime:

```
BepInEx/plugins/ChartLink/ChartLink.dll
BepInEx/plugins/ChartLink/ChartLink.Core.dll
relay/relay.py
README.md
THIRD_PARTY_NOTICES.txt
```

Extract it into the Clone Hero folder on every PC that will use ChartLink.

---

## Using Discover (in-game chart downloads)

1. Press **F7** and go to **Discover**.
2. Type a song, artist or charter and press **Enter** or **Search**. An empty search shows the Chorus Encore catalog starting from the first page.
3. Press **Download .sng**. The file goes to `<Clone Hero songs folder>\ChartLink\` (by default; change it in **Settings → Install folder**).
4. When the download finishes, ChartLink calls Clone Hero's own *Scan Songs* routine. The chart appears in Quickplay after the scan finishes. If the automatic scan says it is unavailable on a future game build, use **Settings → General → Scan Songs** once.

Already-downloaded charts are marked **INSTALLED** (tracked by Chorus md5 in `BepInEx\config\ChartLink\installed-charts.json`).

---

## Friend sharing while playing multiplayer

Clone Hero's server only compares libraries — it never sends charts. ChartLink adds a second, separate channel for the friends in your lobby:

1. **Everyone installs ChartLink** and opens it with **F7** (the overlay is available in menus and the multiplayer lobby; it does not open while a song is playing).
2. Go to the **Friends** tab and enter the **same room code** (for example `friday-band-42`). Press **Apply & Join**.
3. If a relay is configured, each mod registers in that room and shows the other friends in the list. On the same LAN, **LAN discovery** can find them without a relay.
4. Select a friend. **Missing only** is on by default; you see only the songs in their library that you do not have. Press **Download**.
5. ChartLink verifies the checksum, puts the `.sng` in your library (or unzips a shared folder pack), and rescans Clone Hero. Wait for the scan to finish; if the lobby's song list has not refreshed yet, leave and re-open the song select screen (or rejoin the lobby) so the server gets your updated library.

How the transfer is routed:

- **Direct:** your mod downloads over TCP from the friend's mod (default port `14244`, tried `14244–14253`). This works on a LAN or when the sharer's port is reachable.
- **Relay fallback:** if direct fails or is disabled, the file is tunneled through the relay. Both sides only make outbound connections to the relay, so no port forwarding is needed for this path.
- **Direct friend (no room/relay):** enter `host:port` under **Add direct friend** in the Friends tab. The friend must have sharing enabled and TCP `14244` reachable.

Notes:

- Sharing is off for a song unless another person requests it. The catalog (title, artist, charter, size, id) is shared with people in your room.
- The relay never connects to the internet on your behalf; it only brokers between mod clients in the same room.
- ChartLink does not change how Clone Hero's own server compares songs. Both players still need the same file for the lobby to unlock it — that is exactly what friend downloads solve.

---

## Running the relay

`relay/relay.py` uses only the Python 3 standard library (Python 3.10+):

```powershell
python relay\relay.py --host 0.0.0.0 --port 8765
```

It prints the LAN URLs it can be reached at. Put one of those into **Settings → Relay URL** on every friend's PC, for example `http://192.168.1.10:8765`. The relay also prints/uses:

- `GET /health` — `{"ok":true,"service":"chartlink-relay",...}`

Firewall ports:

| Port | Protocol | Purpose |
|---|---|---|
| 8765 (or your relay port) | TCP | Relay presence, catalogs and fallback transfers. Only the relay host needs it open. |
| 14244–14253 | TCP | Direct transfers from a sharer's PC (optional when using the relay fallback). |
| 14245 | UDP | LAN discovery broadcast (optional). |

The relay has **no built-in authentication or TLS**. Treat the room code as a shared secret and use it on a private network (LAN, Tailscale/WireGuard, etc.), or put HTTPS and access control in front of it. Do not expose an unauthenticated relay directly to the public internet.

---

## Settings reference

Saved in `BepInEx\config\io.github.lvmino97.chartlink.cfg`:

| Key | Default | Meaning |
|---|---|---|
| `Hotkey` | `F7` | Key that toggles the overlay in menus/lobby. |
| `DisplayName` | Windows user name | Name shown in the friends list. |
| `RoomCode` | empty | Shared room; letters, digits, `-`, `_`. |
| `RelayUrl` | empty | Relay base URL; blank = LAN/direct only. |
| `DirectPort` | `14244` | First TCP port tried for direct sharing. |
| `EnableSharing` | `true` | Serve catalog and songs to friends. |
| `EnableRelay` | `true` | Use relay presence and tunnel. |
| `RelayFallback` | `true` | Tunnel through the relay if direct fails. |
| `LanDiscovery` | `true` | UDP broadcast presence for same-room peers on the LAN. |
| `DirectTransfers` | `true` | Try direct transfers before relay. Turn off for relay-only mode. |
| `InstallFolderOverride` | empty | Where new charts are installed; blank = `<songs folder>\ChartLink`. |
| `ManualPeers` | empty | Comma-separated direct friends (`host:port`). |

Plugin state lives in `BepInEx\config\ChartLink\` (`peer-id.txt`, `library-cache.json`, `installed-charts.json`).

---

## Troubleshooting

- **F7 does nothing:** make sure the overlay isn't paused by the `Gameplay` scene (it only opens in menus/lobby). Check `BepInEx\LogOutput.log` for `[ChartLink]` lines.
- **Friends don't see each other:** both need ChartLink, the same room code, and the same relay URL; if using LAN discovery only, both must be on the same broadcast LAN and allow UDP 14245.
- **Friend library won't load / download times out:** test with the relay. For direct mode allow TCP 14244 (or your port) through the sharer's firewall/router. Relay mode only needs outbound access to the relay port.
- **Charts downloaded but not in Clone Hero:** run **Settings → General → Scan Songs**. Check `ChartLink` install folder in the overlay Settings tab points into a folder Clone Hero scans.
- **Auto scan unavailable:** use the game's own Scan Songs option; downloads are still valid.

---

## Build from source

Requires .NET SDK 8 (builds the plugin against `net6.0` for BepInEx's runtime) and a Clone Hero install with BepInEx already run once.

```powershell
dotnet build src\ChartLink\ChartLink.csproj -c Release -p:GameDir="C:\path\to\Clone Hero"
dotnet build tests\ChartLink.Tests\ChartLink.Tests.csproj -c Release
```

Project layout:

```
src/ChartLink.Core/        net6.0 library: SNG parser, library index, Chorus client, direct server, relay client, peer service, transfer manager
src/ChartLink/             BepInEx plugin: config, game hooks (online flag, Scan Songs), IMGUI overlay
relay/relay.py             zero-dependency relay server
installer/ChartLink.iss    Inno Setup script for ChartLinkSetup-1.0.0.exe (installer/stage is generated by scripts/Build-Installer.ps1)
tests/ChartLink.Tests/     unit + Chorus + direct/relay/manual-peer integration tests
tests/ChartLink.TestPeer/  headless peer for testing the real Friends UI
scripts/                   build, release, installer, and Hyper-V test-VM helpers
```

Run the integration tests with a relay running:

```powershell
python relay\relay.py --port 18765
$env:CHARTLINK_TEST_RELAY = 'http://127.0.0.1:18765'
tests\ChartLink.Tests\bin\Release\net8.0\ChartLink.Tests.exe
```

Test coverage includes SNG metadata parsing, cached library indexing, zip-slip rejection, Chorus search/download, direct `.sng` + folder-pack transfers, relay fallback, manual direct peers, checksum verification and clean failure paths.

---

## How it works (implementation notes)

- **Game hooks:** Clone Hero v1.1 is IL2CPP with obfuscated member names. ChartLink resolves the original names via the interop pointer tables (`NativeMap`) and uses three game entry points:
  - `CHNetManager`'s online-match getter for the "online MP" badge;
  - `SongScan` prepare/start, invoked through `il2cpp_runtime_invoke` on the native `MethodInfo*` pointers (the generated interop stubs for these methods cannot be used), with a non-generic `FindObjectOfType(Type, includeInactive)` lookup;
  - a Harmony prefix on `BaseMenu.DoInput` so the game menu ignores keys while the overlay is focused.
- **UI:** Clone Hero is built entirely with uGUI, so Unity's IMGUI `OnGUI` message is never dispatched to injected components in this build. ChartLink therefore builds a real retained-mode uGUI `Canvas` (CanvasScaler 1600×900, TMP text using the game's `LiberationSans SDF` font, buttons, input fields, its own EventSystem). The overlay stays closed during the `Gameplay` scene. Hotkeys are read by polling `GetAsyncKeyState` (works regardless of Rewired/Input System settings).
- **Install format:** `.sng` files are copied unchanged and verified by their `SNGPKG` header. Folder songs are zipped on demand, sent, extracted into a new folder with zip-slip protection, and validated for `notes.chart`/`notes.mid`, audio and `song.ini`.
- **Identity:** song ids are derived from length + header prefix (SNG) or relative file sizes (folder), so the same chart in two libraries has the same id without hashing entire libraries. Transfers carry a full SHA-256 of the payload and are verified before publishing.
- **Library scale:** tested on a real 18,607-song `.sng` library: first index ~20.5 s (0 unreadable), then cached by path/mtime/size (milliseconds). Friend catalogs upload once per library revision.
- **Core has no Unity dependencies**, which is why the transfer/relay logic is covered by headless tests.

### Verified in the Hyper-V test VM

The mod was tested with the real game in a headless Windows 11 VM with an RTX 5080 GPU-P partition, virtual audio, Clone Hero v1.1.0.6161 and BepInEx 6.0.0-be.755:

- BepInEx loads `ChartLink 1.0.0`; the uGUI overlay builds and renders (screenshots above were rendered from the live canvas).
- F7 opens the overlay using the same OS key polling real keyboards use; F12 triggers the test framebuffer hook the same way.
- Discover search returned Chorus Encore results; a chart downloaded and the library grew; `SongScan` was started via the raw native call; resources scanned and the new chart was indexed.
- Friends: the guest joined room `linktest` on the relay, listed the headless `Test Friend` peer with its 3 songs, showed the 2 songs the guest was missing, downloaded one through the relay tunnel, and both the guest library (+1) and the sharer's log (`serving` / `served`) confirmed the transfer.
- Direct and manual-peer modes, cancellation/unknown-song errors, ZIP-slip protection and checksum verification are covered by the headless integration tests.

---

## Legal / privacy

- ChartLink downloads from the public Chorus Encore API (`api.enchor.us`, `files.enchor.us`). It is not affiliated with Chorus Encore or Clone Hero. Respect chart authors' rights and local copyright law.
- No analytics or telemetry. Network traffic only goes to Chorus Encore (when you download/search) and to the relay/peers you configure.
- Friend sharing sends only your song catalog and the specific files a friend requests in your room.

See `THIRD_PARTY_NOTICES.txt` for attribution (including the Cool Mod For Clone Hero project, whose game-hook constants were used under the MIT license).


