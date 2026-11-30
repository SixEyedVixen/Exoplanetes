# Exoplanetes

I built Exoplanetes because I wanted one fast, keyboard-first place to launch every game I own, without a heavy launcher sitting in the background. It's an extension for **Microsoft PowerToys Command Palette** (`Win + Alt + Space`), with an optional standalone launcher if you don't use PowerToys. From one list you can search and launch **Steam**, **Epic Games**, **GOG Galaxy**, **Xbox / PC Game Pass**, **Quiver / RecompLauncher**, **13 console and handheld emulators (direct ROM launch)**, **your own game folders**, and **game files you add by hand**. Typing stays under a millisecond, it never scans your drives unless you ask it to, and it idles under 25 MB.

## Features

- **Manual-Only Scanning & Instant Cache (`library_cache.json`):**
  - Opening Exoplanetes loads straight from `%APPDATA%\Exoplanetes\library_cache.json` in milliseconds with **zero** disk or registry scans.
  - Filesystem and registry discovery runs **only** when you explicitly click **Scan / Refresh Game Library** or press `Ctrl + R`.
- **Multi-Store Local Discovery (Zero Logins / Zero API Keys):**
  - **Steam:** Streams `localconfig.vdf` playtime/activity without full-DOM allocations, parses `libraryfolders.vdf` & `appmanifest_*.acf`, uses fast header-only icon detection, and caches square thumbnails asynchronously.
  - **Epic Games:** Reads both launcher generations and merges them by app name: the classic launcher's `.item` manifests in `ProgramData\Epic\EpicGamesLauncher\Data\Manifests` (catalog art streamed from `catcache.bin` via `Utf8JsonReader`), and the newer launcher's install journal `%LOCALAPPDATA%\com.epicgames.eglv2\installations.jsonl`, with titles and art from its `cache\prod\catalog-cache.json` (then its library cache, then the install folder's name). Unreal Engine and other non-game items are skipped.
  - **GOG Galaxy:** Discovers installed titles directly from the local Windows Registry with zero disk crawling.
  - **Xbox / PC Game Pass:** Discovers installed titles via drive `.GamingRoot` markers, streaming `MicrosoftGame.config` XML, and local `AppModel` registry keys (`shell:AppsFolder`).
  - **Quiver / RecompLauncher:** Auto-detects native PC ports and static recompilations from `%APPDATA%\com.quiverlauncher.app`, legacy RecompLauncher paths, or a custom folder.
  - **Console & Handheld Emulators (Direct ROM Boot):** Auto-discovers games and launches straight into ROMs for **RetroArch** (`.lpl` playlists + Libretro thumbnails), **Dolphin** (`Dolphin.ini`), **PCSX2** (`PCSX2.ini`), **RPCS3** (`games.yml`, `dev_hdd0\game`, `PARAM.SFO`, `ICON0`/`PIC1`), **PPSSPP** (`ppsspp.ini`), **Ryujinx** (`Config.json`), **Azahar / Citra** (`qt-config.ini`), **mGBA** (`qt.ini`), **DuckStation** (`settings.ini` game list, PS1), **Cemu** (`settings.xml` game paths and installed MLC titles, Wii U), **Xenia / Xenia Canary** (`recent.toml` plus custom folders, Xbox 360), **melonDS** (`melonDS.toml` last ROM folder and recent ROMs, DS), and **shadPS4** (`config.json` / `config.toml` install folders, PS4). Ryujinx forks that keep its `Config.json` format (such as Ryubing) are found too. Plus optional custom `Emulator | ExePath | RomFolder | CorePath` mappings.
  - **Local Game Folders & Manual Files:** Scan custom folders (`1`–`3` levels deep) with cached PE title metadata, or **Multi-Add Game Files** (`Ctrl + Shift + A`) using a single native Windows multi-select file dialog (`.exe`, `.lnk`, `.url`, `.bat`, `.cmd`).
- **Unified Achievements (`Ctrl + Shift + T`, 0 MB Idle RAM):**
  - **Local Steam & Steam Emulators:** Offline support for Steam `appcache\stats` Binary VDF files, **Goldberg SteamEmu**, **GSE Fork** (including portable releases that save in the game folder via `local_save.txt` / `local_save_path`), **Nemirtingas**, **RUNE / CODEX / EMPRESS**, **SmartSteamEmu (`stats.bin`)**, **SKIDROW (`achieve.dat`, `achiev.ini`)**, **RLD! / 3DM / Hoodlum / CreamAPI**, **OnlineFix**, **RLE**, **Razor1911**, **ALI213**, `SteamData\user_stats.ini`, and **Achievement Watcher / AW Next** data. Unlocks from every file a game has are combined (earliest unlock time wins), and `steam_settings` (including `coldclient\steam_settings`) is found a few folders deep inside the game folder. Full achievement lists load lazily per game on demand.
  - **Ubisoft games on a Uplay emulator (voices38 and other Goldberg-based builds):** Reads `upc_r2.ini` / `uplay_r2.ini` / `uplay_r1.ini` in the game folder and the `achievements.json` the emulator writes (`%APPDATA%\Goldberg UplayEmu Saves\<Ubisoft id>\` by default, or `SavePath` / `AchSavePath` from the ini), watched live. The emulator only saves achievements with `Achievements = 1` in the ini. Names come from `achievements_schema.json` beside the ini, otherwise from the Steam version's list, matched by the number each achievement key ends in.
  - **Steam app ids and achievement names without a key:** During **Scan Library**, manually added and local-folder games without a Steam app id are looked up once on Steam's public store search (exact title or folder-name match only). Games with no achievement list on disk get it once from Steam (`GetGameAchievements`, else the public global achievements page; `GetSchemaForGame` first when a key is saved), saved in `%APPDATA%\Exoplanetes\steam_schema\`.
  - **Steam Web fallback (only with a Steam Web API key saved):** During **Scan Library**, games with nothing unlocked locally are looked up once on the Steam Web API (`GetPlayerAchievements`; your profile's game details must be public). Results are saved in `%APPDATA%\Exoplanetes\steam_web_achievements\` and merged with local data afterwards; nothing is fetched at any other time.
  - **Toggleable Live Achievement Watcher -> [live-alerts](https://github.com/SixEyedVixen/live-alerts):** Uses kernel `ReadDirectoryChangesW` (`FileSystemWatcher`) with 500 ms per-file debouncing and baseline diffing to emit newly unlocked achievements and progress increments in real time (~1–4 MB when ON; disposes all watchers and timers for `0 MB` overhead when toggled OFF via Command Palette or **Configure Emulators, Achievements & IGDB...**). Delivers alerts via Win32 `WM_COPYDATA` (wakes `live-alerts` even from Deep Sleep) with automatic localhost HTTP Bridge fallback (`http://127.0.0.1:6469/event`, configurable port).
    - **Richer alert cards:** Each alert carries the game's cover (cached IGDB cover, Steam vertical cover, or hero banner) for the live-alerts backdrop and accent tint, and the unlock that takes a game to 100% is sent as **platinum**.
    - **Optional Steam rarity (OFF by default):** Looks up global unlock percentages from Steam's public `GetGlobalAchievementPercentagesForApp` endpoint (no key, cached 7 days per game in `%APPDATA%\Exoplanetes\rarity_cache\`) so live-alerts can show rarity and bronze/silver/gold/platinum styling.
  - **RetroAchievements (Emulators Only):** Strictly turns on **only** for emulated console/handheld games when toggled ON with your RetroAchievements username & Web API key—never activates for PC store games. Uses bounded (`<= 64 MB`) ROM MD5 hashing with title matching and optional per-game RetroAchievements Game ID overrides.
    - **Live RetroAchievements alerts:** While an emulator game launched from Exoplanetes is running (playtime tracking on), checks RetroAchievements about once a minute and sends new unlocks to live-alerts with their badge and rarity. Nothing polls outside a session, and one last check runs when the game closes.
  - **Close to 100% (`More options`):** Unfinished games with achievements, sorted by completion so the quickest 100% runs come first. Search filters `ach:` (unfinished), `near:` (75%+), and `perfect:` / `100%:` (finished) work everywhere.
- **Toggleable Local + IGDB Artwork & Multi-Art Gallery (`Ctrl + Shift + I`):**
  - Discovers local Steam `librarycache` covers/heroes/logos, RPCS3 `ICON0`/`PIC1`, RetroArch thumbnails, local folder covers/banners, and recent local screenshots.
  - **Toggleable IGDB API v4 Enrichment (OFF by default):** When turned ON with a free Twitch Client ID & Secret, downloads covers, hero banners, artworks, and screenshots on demand into `%APPDATA%\Exoplanetes\art_cache\` with zero images held in RAM. Preview and assign any image as Hero Banner or Game Icon inside **Artwork Gallery & IGDB...**.
- **On-Demand Hybrid Save Backups & Safe In-App Restore (`Ctrl + Shift + B` / `Ctrl + Shift + R`):**
  - **Built-in ZIP Backup & Rollback Restore:** Set a game's Save Folder in **Edit Game** (`Ctrl + Shift + S`) to archive saves into timestamped `.zip` files (retaining the latest 5 backups per game). Restoring any snapshot via **Restore Save Backup...** (`Ctrl + Shift + R`) automatically creates a `pre_restore_<timestamp>.zip` safety snapshot before extracting with Zip Slip path-traversal protection.
  - **Optional Ludusavi CLI Integration:** Automatically backs up and restores saves across 20,000+ titles out-of-process (`0 MB` idle RAM).
  - **Auto-Backup When a Game Closes (OFF by default):** Turn on in **More options** to back up a game's saves after each tracked play session of 2+ minutes.
- **Steam only while you play (Steam launch mode):** Choose how Steam games start, in **Configure Emulators, Achievements, IGDB Artwork & Steam**, in Command Palette's settings, or by pressing `Enter` on **Steam Launch Mode** in **More options**:
  - **Silent** (default): `steam -silent -applaunch`, so the Steam window never pops up; Steam stays in the tray for DRM, the overlay and cloud saves. `Ctrl + Enter` on a Steam game launches it the normal way instead.
  - **Silent, and close Steam after playing:** like Silent, but if Steam was not running, Exoplanetes starts it with `-silent -vrdisable` and, once the game has closed and Steam Cloud has gone quiet (about 5 seconds without changes to the game's `remotecache.vdf`, 20 seconds at most), asks it to exit with `steam -shutdown`. Steam is never killed, and a Steam you opened yourself, or one that is running another game, is left alone. If Steam is still open a minute later (for example it is downloading), you get a message and it keeps running. The Command Palette extension and the standalone launcher share this through a named Windows object, so either can close a Steam the other started. Per game, **Edit Game** (`Ctrl + E`) has **Disable controller support in Steam (-nojoy)** for when Exoplanetes starts Steam for that game.
  - **Normal:** the `steam://` link, which can bring the Steam window forward. `Ctrl + Enter` launches silently instead.
  - Trade-offs of closing Steam: every game launch is a cold start (Steam has to start and sign in first, often 10-40 seconds), Steam installs its own updates and pending game updates when it starts, so a launch can wait for a download, and while Steam is closed you show as offline to friends and get no chat messages.
  - Playtime tracking for Steam games waits for Steam's own "running" flag in the registry (`HKCU\Software\Valve\Steam\Apps\<appid>\Running`) for up to 10 minutes (longer while Steam updates the game), so slow third-party launchers such as Paradox's are tracked from when they appear until the game closes.
- **Epic launch mode:** Choose how Epic Games Store games start, in **Configure Emulators, Achievements, IGDB Artwork & Steam**, in Command Palette's settings, or by pressing `Enter` on **Epic Launch Mode** in **More options**. Both modes go through the Epic Games Launcher with `com.epicgames.launcher://apps/<namespace>%3A<catalogItemId>%3A<appName>?action=launch`, so sign-in, updates, cloud saves and anti-cheat (Fortnite and other Easy Anti-Cheat or BattlEye games) work as usual; Exoplanetes never starts an Epic game's exe directly.
  - **Silent** (default): adds `&silent=true`, so the launcher stays in the tray unless it needs to show something (sign-in, an update, a cloud-save conflict). `Ctrl + Enter` on an Epic game launches it the normal way instead.
  - **Normal:** the plain launch link, which can show the Epic window. `Ctrl + Enter` launches silently instead.
  - There is no "close Epic after playing" mode. The Epic Games Launcher has no supported way to be asked to quit from outside: no command-line switch or link action for it, and closing its window (as Windows does) only hides it to the tray when its **Minimize to tray** setting is on. It also uploads cloud saves after a game exits. Exoplanetes never kills it, so quit it from its tray icon when you are done.
  - Playtime tracking for Epic games waits up to 5 minutes for a process from the game's install folder (the launcher may have to start, sign in, sync cloud saves or update the game first), then follows bootstrapper, anti-cheat and game processes until none is left. Processes protected by anti-cheat are found too, because Exoplanetes only asks Windows for their exe path.
- **Owned Steam games that are not installed (OFF by default):** With **Show owned Steam games that are not installed** on and your own [Steam Web API key](https://steamcommunity.com/dev/apikey) saved, **Scan Library** also lists owned games that are not installed, under **Not installed**. `Enter` opens Steam's install dialog. Filter them with `uninstalled:` (or `installed:` for the opposite). Every Steam game's **More** menu (`Ctrl + K`) also has **Open Steam Downloads** and **Verify Game Files**.
- **Steam friends settings shortcut:** **Open Steam Friends Settings** in **More options** opens Steam's Friends window (`steam://open/friends`). To make Steam use less memory, click the gear icon and turn off **Sign in to Friends when Steam starts** and **Enable animated avatars**, and turn on **Disable room effects**. Steam saves these to your Steam account, not to a local file, so Exoplanetes cannot change them for you.
- **Encrypted API keys:** The RetroAchievements Web API key, IGDB client secret and Steam Web API key are stored with Windows DPAPI (current user) in `secrets.json`, not as plain text in `settings.json`. Existing plain-text keys move over automatically on first run.
- **Playtime Tracking, Play History & Random Backlog Picker (`Ctrl + L`):**
  - Combines Steam's `localconfig.vdf` playtime with a launch-triggered session timer (`Process.WaitForExitAsync()`, Steam's per-app `Running` registry flag for Steam games, or a bounded 30-second `InstallDir` attach window for other launchers), including emulator sessions and optional per-game prior playtime offsets.
  - Cycle completion status (`Playing → Completed → Backlog → None`) with `Ctrl + D`, view grouped history in **Play History & Completed Games**, or roll a random pick from your Backlog / unplayed library via **Pick Random Backlog Game**.
- **Lightweight Quality-of-Life Tools:**
  - **Per-Game Notes:** Store mod load orders, controller bindings, cheats, or reminders in **Edit Game** (`Ctrl + E`) and view them right in the Details preview pane.
  - **Open Screenshots Folder (`Ctrl + G`):** Auto-resolves custom overrides, Steam `userdata\...\760\remote\<appId>\screenshots`, emulator screenshot folders, local `screenshots` subfolders, or Windows Captures.
  - **Open on PCGamingWiki:** Jumps straight to the game's PCGamingWiki entry by Steam AppID (or title search).
- **Store-Grouped Multi-Select Hide & Restore (`Ctrl + Shift + H`):**
  - Searchable multi-select view grouped by store/emulator with `Enter` toggling `[✓]`, **Select All Matching** (`Ctrl + A`), **Select All in Store**, **Select All in Folder**, **Invert Selection** (`Ctrl + I`), one-click **Checkbox Multi-Select** card, permanent bulk removal for manual games, and searchable **Bulk Restore / Reset Overrides**.
- **Pinned Favorites & Fuzzy Acronym Search:**
  - Pin favorites to the top (`Ctrl + P`).
  - Match titles by prefix, words, acronyms (`bg3`, `cp77`, `cs2`, `gtav`), fuzzy subsequences, or quick filter prefixes (`steam:`, `epic:`, `gog:`, `xbox:`, `quiver:`, `recomp:`, `emu:`, `rom:`, `retroarch:`, `dolphin:`, `pcsx2:`, `ps2:`, `rpcs3:`, `ps3:`, `ppsspp:`, `psp:`, `ryujinx:`, `switch:`, `azahar:`, `3ds:`, `mgba:`, `gba:`, `duckstation:`, `ps1:`, `cemu:`, `wiiu:`, `xenia:`, `x360:`, `melonds:`, `nds:`, `shadps4:`, `ps4:`, `local:`, `manual:`, `pinned:`, `playing:`, `completed:`, `backlog:`, `onhold:`, `dropped:`, `ach:`, `near:`, `perfect:`, `installed:`, `uninstalled:`).

## Works with live-alerts

Exoplanetes pairs with [**live-alerts**](https://github.com/SixEyedVixen/live-alerts), a Windhawk mod I also made: a desktop overlay with achievement popups, an Achievements tab, game FPS and more. I split them on purpose. Exoplanetes finds your games and notices new unlocks, and live-alerts shows them. You can use either one on its own.

Here's how they work together:

- **Achievement popups:** with the achievement watcher on, Exoplanetes sends every new unlock it sees to live-alerts as a small JSON message. That covers Steam, Steam emulators, Ubisoft emulators, Achievement Watcher data, and RetroAchievements for emulator games. Each message carries the achievement's name, description and icon, the game's cover for the card backdrop and accent colour, the rarity when it's known, and **platinum** for the unlock that completes a game.
- **Game sessions:** when a game you launched from Exoplanetes actually starts, Exoplanetes tells live-alerts, and the Achievements tab appears for that game. When the game closes, the tab goes away.
- **How messages get there:** first as a Windows message straight to the live-alerts window (`WM_COPYDATA`, which wakes it even from Deep Sleep), and if that fails, through its local bridge at `http://127.0.0.1:6469/event` (the port is configurable). Nothing leaves your PC.

To set it up:

1. Install live-alerts in [Windhawk](https://windhawk.net) (its README walks through it) and leave **`AchievementAlertsEnabled`** on in its Mod Settings.
2. In Exoplanetes, turn on the achievement watcher in **Configure Emulators, Achievements & IGDB...** (or straight from Command Palette).
3. Optionally, turn on Steam rarity for rarity and bronze-to-platinum styling, and RetroAchievements live alerts (with playtime tracking on) for emulator games.

## Updates

Exoplanetes never checks for updates in the background. **Check for updates** (Command Palette settings, or the launcher's Settings window) is one of:

- **Manual** (default): only when you choose **Check for Updates** in **More options** or in the launcher's tray menu.
- **Once when opened**: one check when the extension is loaded or the launcher starts, at most once every 24 hours (the time of the last check is kept in `%LOCALAPPDATA%\Exoplanetes\update-check.json`).
- **Off**: never; the commands are hidden.

A check is a single request to `https://api.github.com/repos/SixEyedVixen/Exoplanetes/releases/latest`. When a newer version exists, Exoplanetes shows it with a link to its release page. A launcher installed with the setup program also offers **Update now**: it downloads `ExoplanetesLauncher-Setup-<x64|arm64>.exe` from that release, runs it silently, and the installer closes the launcher, updates it and starts it again. The portable launcher zip and the Command Palette extension only tell you about the update.

## Where Exoplanetes keeps its data

Both the Command Palette extension and the standalone launcher use the same two folders:

- `%APPDATA%\Exoplanetes`: `play_history.json` (last played, playtime, launch counts, status, sessions), `overrides.json` (pins, hidden games, custom titles and art), `manual_games.json`, `library_cache.json`, `achievements_cache.json` and the art, RetroAchievements and rarity caches.
- `%LOCALAPPDATA%\Exoplanetes`: `settings.json`, `secrets.json` (API keys, encrypted with Windows DPAPI for your account, so both apps can read them), the icon cache, `launcher.json` and logs.

Why these folders: the extension is an MSIX package, and Windows normally redirects a packaged app's writes to `%APPDATA%` / `%LOCALAPPDATA%` into the package's private `LocalCache` folder, so older versions of the extension and the launcher each had their own copy of everything. Since 0.9 the extension's manifest turns that redirection off (`desktop6:FileSystemWriteVirtualization` = `disabled`, with the `unvirtualizedResources` capability, Windows 10 2004 or later), so it reads and writes the real folders, the same ones the unpackaged launcher always used. This keeps the usual Windows locations, works whether or not the launcher is installed, and needs no lookup of the extension's package from the launcher. (A Microsoft Store build would need Store approval for that capability.)

Upgrading from 0.8 or earlier: the first start of either app finds the old extension data (in `%LOCALAPPDATA%\Packages\<Exoplanetes package>\LocalCache` and `LocalState`) and merges it into the shared folders once. It first copies the shared folders' current JSON files to `%LOCALAPPDATA%\Exoplanetes\backups\before-shared-data-<date>`. Play history is merged, not overwritten (playtime and launch counts from both apps are added up, the latest last-played date wins, session lists are combined), overrides and settings take the newer value for a game or setting found in both, manual games are combined, and caches only fill in what is missing. The old package folders are renamed to `*.merged-<date>` rather than deleted.

Both apps can run at the same time: every data file is written to a temporary file and then swapped in, so the other app never reads half a file, and changes to the shared JSON files are made under a per-file lock after re-reading the file, so neither app overwrites what the other just saved. A setting changed in one app shows up in the other after that app restarts.

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Enter` | Launch selected game (or boot ROM directly in its emulator) |
| `Ctrl + R` | Scan / Refresh game library (manual-only disk & registry scan) |
| `Ctrl + L` | Open Play History & Completed Games |
| `Ctrl + D` | Cycle completion status (`Playing` → `Completed` → `Backlog` → `None`) |
| `Ctrl + Shift + T` | View Achievements (Steam / SteamEmu / AW, or RetroAchievements for emulators) |
| `Ctrl + Shift + I` | Open Artwork Gallery & IGDB Artwork |
| `Ctrl + Shift + B` | Backup save game (built-in ZIP or Ludusavi CLI) |
| `Ctrl + Shift + R` | Restore save backup (with automatic pre-restore safety snapshot) |
| `Ctrl + G` | Open Screenshots Folder |
| `Ctrl + P` | Pin / Unpin favorite |
| `Ctrl + E` | Edit game (title, notes, status, save/screenshot folders, art, playtime, args, IDs, Admin, pin, hide) |
| `Ctrl + H` | Hide single game |
| `Ctrl + Shift + H` | Open store-grouped Bulk Hide / Remove multi-select |
| `Ctrl + Shift + A` | Multi-Add game executables & shortcuts |
| `Ctrl + O` | Open install / ROM folder |

## Requirements

**To use it:**

- Windows 10 version 2004 (build 19041) or later, or Windows 11, on x64 or ARM64.
- **Command Palette extension:** [Microsoft PowerToys](https://github.com/microsoft/PowerToys) with **Command Palette** turned on, and **Developer Mode** on (Settings > System > For developers), because the extension is sideloaded rather than installed from the Store.
- **Standalone launcher:** nothing else. .NET and the Windows App SDK are bundled into the exe, and you don't need PowerToys or Developer Mode.
- You don't need to install .NET for either one: the sideload zip and the launcher both carry their own runtime.

**Optional, only for the features that use them:**

- [live-alerts](https://github.com/SixEyedVixen/live-alerts) in [Windhawk](https://windhawk.net), for on-screen achievement popups (see [Works with live-alerts](#works-with-live-alerts)).
- A free [Twitch developer Client ID and Secret](https://dev.twitch.tv/console/apps), for IGDB artwork.
- A [RetroAchievements](https://retroachievements.org) username and Web API key, for emulator achievements.
- Your own [Steam Web API key](https://steamcommunity.com/dev/apikey), to list owned Steam games that aren't installed and to fill in Steam achievements that aren't stored locally.
- [Ludusavi](https://github.com/mtkennerly/ludusavi), for save backups across 20,000+ games. The built-in ZIP backup works without it.

**To build it yourself:** the [.NET 10 SDK](https://dotnet.microsoft.com/download) (10.0.100 or newer). Inno Setup 6 is also needed if you want to build the launcher installer.

## Local Build & Sideload (Developer Mode)

1. Enable **Developer Mode** in Windows (**Settings → System → For developers → Developer Mode**).
2. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
3. Build and register the extension:

```powershell
dotnet publish Exoplanetes\Exoplanetes.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -o publish
Add-AppxPackage -Register "$PWD\publish\AppxManifest.xml" -ForceApplicationShutdown
```

4. Open PowerToys Command Palette (`Win + Alt + Space`) and run **Exoplanetes**, then press `Enter` (or `Ctrl + R`) to run your first library scan.

## Tests

`Exoplanetes.Tests` (xUnit v3, on Microsoft.Testing.Platform) covers the Steam text and binary VDF parsers, search (acronyms, prefixes, store / emulator / achievement filters), both Epic parsers, RetroAchievements ROM hashing, the session follow-on logic, shared-data merging and the update check. GitHub Actions runs it before packaging.

```powershell
dotnet test --project Exoplanetes.Tests\Exoplanetes.Tests.csproj -c Release -p:Platform=x64
```

## Building with GitHub Actions

The **Build MSIX Bundle** workflow (`.github/workflows/build-msix.yml`) builds everything for x64 and ARM64 on GitHub's Windows runners. It runs:

- on every push to `main`,
- when you push a version tag, e.g. `git tag v0.8.0` then `git push origin v0.8.0` (this also creates a GitHub release with all the files below attached), or
- by hand: **Actions > Build MSIX Bundle > Run workflow**, then pick a branch.

When the run finishes, open it in the **Actions** tab and download the artifacts at the bottom of the page (or take the files from the release, for a tag):

| Artifact | File | What it is |
| :--- | :--- | :--- |
| `Exoplanetes-msixbundle` | `Exoplanetes-x64-sideload.zip`, `Exoplanetes-arm64-sideload.zip` | The Command Palette extension, ready to register |
| `Exoplanetes-msixbundle` | `Exoplanetes_Bundle.msixbundle` | The extension as one x64 + ARM64 MSIX bundle (unsigned) |
| `ExoplanetesLauncher` | `ExoplanetesLauncher-Setup-x64.exe`, `-arm64.exe` | Standalone launcher installer (Inno Setup) |
| `ExoplanetesLauncher` | `ExoplanetesLauncher-x64.zip`, `-arm64.zip` | Standalone launcher, portable single exe |

Installing each one:

- **Extension (sideload zip):** turn on **Developer Mode**, unzip to a folder you keep (for example `%LOCALAPPDATA%\Programs\Exoplanetes`), then run `Add-AppxPackage -Register "<folder>\AppxManifest.xml" -ForceApplicationShutdown`. To update, unzip the new version over the same folder and run the same command again; settings and the library cache are kept. Then reopen Command Palette (or restart PowerToys) so it loads the new version.
- **Extension (msixbundle):** the bundle is not signed, so Windows installs it only after you sign it with a certificate your PC trusts, whose subject matches `Publisher` in `Package.appxmanifest` (`signtool sign /fd SHA256 /f <your.pfx> Exoplanetes_Bundle.msixbundle`). Then double-click it or run `Add-AppxPackage Exoplanetes_Bundle.msixbundle`. The sideload zip is the simpler route.
- **Launcher setup:** run `ExoplanetesLauncher-Setup-x64.exe` (or `-arm64`). No admin needed.
- **Launcher zip:** unzip anywhere and run `ExoplanetesLauncher.exe`.

## Optional: Standalone Launcher (no PowerToys)

Prefer not to use Command Palette? `Exoplanetes.Launcher` is a small tray app that opens the same Exoplanetes pages in its own window. It is built with WinUI 3, like Command Palette, and copies Command Palette's layout and styles: acrylic backdrop, search bar with back button and page icon, game list with icons and tags, details card, command bar with key hints, and the **More** menu (`Ctrl + K`) with its own search box. The PowerToys extension stays the main way to use Exoplanetes; the launcher is just an alternative.

- Press `Ctrl + Alt + Space` (or click the tray icon) to open it. `Esc` goes back or hides it, `Enter` launches, `Ctrl + Enter` runs the item's second action, and every per-game shortcut (`Ctrl + P`, `Ctrl + E`, `Ctrl + R`, ...) works the same as in Command Palette.
- Tray menu: **Open Exoplanetes**, **Start with Windows**, **Settings...**, **Check for updates** (unless turned off), **Update now** once a newer release is found, and **Exit**.
- **Settings** (applied right away, no restart): the shortcut (click the box and press the new keys; if another app already uses it, Exoplanetes says so and keeps the old one), hide when the window loses focus, start with Windows, and the update check. They are saved in `%LOCALAPPDATA%\Exoplanetes\launcher.json`.
- The launcher follows Windows' light or dark mode, also when you switch it while the launcher is running.
- Unpackaged, with .NET and the Windows App SDK bundled into one `ExoplanetesLauncher.exe` (about 70 MB): no MSIX, no Developer Mode and nothing else to install.
- The launcher and the Command Palette extension share one set of data: play history and playtime, pins and other per-game overrides, manually added games, the library cache, settings and saved API keys. See [Where Exoplanetes keeps its data](#where-exoplanetes-keeps-its-data).

Download it from the [latest release](https://github.com/SixEyedVixen/Exoplanetes/releases/latest):

- **ExoplanetesLauncher-Setup-x64.exe** (or `-arm64`): installs for your account only, with no admin prompt, to `%LOCALAPPDATA%\Programs\Exoplanetes Launcher`. It adds a Start menu shortcut, and optionally a desktop shortcut and **Start with Windows**. Uninstall it from **Settings > Apps**.
- **ExoplanetesLauncher-x64.zip** (or `-arm64`): portable. Unzip anywhere and run `ExoplanetesLauncher.exe`.

The exe is not code-signed, so Windows SmartScreen may warn the first time: choose **More info > Run anyway**.

Build it yourself (one exe in `publish-launcher\win-x64`), and optionally the installer with [Inno Setup 6](https://jrsoftware.org/isinfo.php):

```powershell
dotnet publish Exoplanetes.Launcher\Exoplanetes.Launcher.csproj -c Release -p:Platform=x64 -r win-x64 -o publish-launcher\win-x64
.\publish-launcher\win-x64\ExoplanetesLauncher.exe
iscc /DArch=x64 /DSourceDir=..\publish-launcher\win-x64 installer\ExoplanetesLauncher.iss
```

Parts of the launcher's XAML are adapted from [PowerToys Command Palette](https://github.com/microsoft/PowerToys/tree/main/src/modules/cmdpal) (MIT License, Copyright (c) Microsoft Corporation).
