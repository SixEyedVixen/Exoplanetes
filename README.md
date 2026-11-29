# Exoplanetes

A fast, lightweight, keyboard-first game launcher extension for **Microsoft PowerToys Command Palette** (`Win + Alt + Space`). Search and launch **Steam**, **Epic Games**, **GOG Galaxy**, **Xbox / PC Game Pass**, **Quiver / RecompLauncher**, **custom local folders**, and **manually added game files** from one unified list—with sub-millisecond typing latency, zero automatic drive scanning, and under 25 MB idle memory.

## Features

- **Manual-Only Scanning & Instant Cache (`library_cache.json`):**
  - Opening Exoplanetes loads straight from `%APPDATA%\Exoplanetes\library_cache.json` in milliseconds with **zero** disk or registry scans.
  - Filesystem and registry discovery runs **only** when you explicitly click **Scan / Refresh Game Library** or press `Ctrl + R`.
- **Multi-Store Local Discovery (Zero Logins / Zero API Keys):**
  - **Steam:** Streams `localconfig.vdf` playtime/activity without full-DOM allocations, parses `libraryfolders.vdf` & `appmanifest_*.acf`, uses fast header-only icon detection, and caches square thumbnails asynchronously.
  - **Epic Games:** Reads `.item` manifests and streams `catcache.bin` catalog art via `Utf8JsonReader`.
  - **GOG Galaxy:** Discovers installed titles directly from the local Windows Registry with zero disk crawling.
  - **Xbox / PC Game Pass:** Discovers installed titles via drive `.GamingRoot` markers, streaming `MicrosoftGame.config` XML, and local `AppModel` registry keys (`shell:AppsFolder`).
  - **Quiver / RecompLauncher:** Auto-detects native PC ports and static recompilations from `%APPDATA%\com.quiverlauncher.app`, legacy RecompLauncher paths, or a custom folder.
  - **Local Game Folders & Manual Files:** Scan custom folders (`1`–`3` levels deep) with cached PE title metadata, or **Multi-Add Game Files** (`Ctrl + Shift + A`) using a single native Windows multi-select file dialog (`.exe`, `.lnk`, `.url`, `.bat`, `.cmd`).
- **Playtime Tracking & Unified Last Played (`0%` Idle CPU):**
  - Combines Steam's `localconfig.vdf` playtime with a launch-triggered session timer (`Process.WaitForExitAsync()` plus a bounded 30-second `InstallDir` attach window for protocol launchers/bootstrappers).
  - Supports optional per-game prior playtime offsets inside **Edit / Configure Game** (`Ctrl + E`).
- **Play History & Completion Tracking (`Ctrl + L`):**
  - Cycle completion status (`Playing → Completed → Backlog → None`) with `Ctrl + D` or choose `On Hold` / `Dropped` in `Edit Game`.
  - Dedicated **Play History & Completed Games** page grouped into *Currently Playing*, *Completed* (with completion date), *Backlog & On Hold*, *Recent Sessions* (capped 250-session log), *Recently Played*, and *Dropped*.
- **On-Demand Hybrid Save Backups (`Ctrl + Shift + B`):**
  - **Built-in ZIP Backup:** Set a game's Save Folder in **Edit Game** (`Ctrl + Shift + S`) to archive saves into timestamped `.zip` files (retaining the latest 5 backups per game) with zero external dependencies.
  - **Optional Ludusavi CLI Integration:** If no custom save folder is set, invokes `ludusavi.exe` out-of-process for automatic save discovery across 20,000+ titles (`0 MB` idle RAM).
- **Store-Grouped Multi-Select Hide & Restore (`Ctrl + Shift + H`):**
  - Searchable multi-select view grouped by store (`Manual`, `Local`, `Quiver`, `Steam`, `Epic Games`, `GOG`, `Xbox`) with `Enter` toggling `[✓]`, **Select All Matching** (`Ctrl + A`), **Select All in Store**, **Select All in Folder**, **Invert Selection** (`Ctrl + I`), one-click **Checkbox Multi-Select** card, permanent bulk removal for manual games, and searchable **Bulk Restore / Reset Overrides**.
- **Pinned Favorites & Fuzzy Acronym Search:**
  - Pin favorites to the top (`Ctrl + P`).
  - Match titles by prefix, words, acronyms (`bg3`, `cp77`, `cs2`, `gtav`), fuzzy subsequences, or quick filter prefixes (`steam:`, `epic:`, `gog:`, `xbox:`, `quiver:`, `recomp:`, `local:`, `manual:`, `pinned:`, `playing:`, `completed:`, `backlog:`, `onhold:`, `dropped:`).
- **Per-Game Launch Arguments & Elevation (`Ctrl + E`):**
  - Customize display name, icon, command-line launch arguments (e.g. `-dx11 -novid`), **Run as Administrator (UAC)**, completion status, save folder, and prior playtime per game.

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Enter` | Launch selected game |
| `Ctrl + R` | Scan / Refresh game library (manual-only disk & registry scan) |
| `Ctrl + L` | Open Play History & Completed Games |
| `Ctrl + D` | Cycle completion status (`Playing` → `Completed` → `Backlog` → `None`) |
| `Ctrl + Shift + B` | Backup save game (built-in ZIP or Ludusavi CLI) |
| `Ctrl + P` | Pin / Unpin favorite |
| `Ctrl + E` | Edit game (title, status, save folder, playtime, icon, launch args, Admin, pin, hide) |
| `Ctrl + H` | Hide single game |
| `Ctrl + Shift + H` | Open store-grouped Bulk Hide / Remove multi-select |
| `Ctrl + Shift + A` | Multi-Add game executables & shortcuts |
| `Ctrl + O` | Open install folder |

## Requirements

- Windows 10/11 (x64 or ARM64)
- [Microsoft PowerToys](https://github.com/microsoft/PowerToys) with **Command Palette** enabled

## Local Build & Sideload (Developer Mode)

1. Enable **Developer Mode** in Windows (**Settings → System → For developers → Developer Mode**).
2. Install the [.NET 10 SDK](https://dotnet.microsoft.com/download).
3. Build and register the extension:

```powershell
dotnet publish Exoplanetes\Exoplanetes.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained false -o publish
Add-AppxPackage -Register "$PWD\publish\AppxManifest.xml" -ForceApplicationShutdown
```

4. Open PowerToys Command Palette (`Win + Alt + Space`) and run **Exoplanetes**, then press `Enter` (or `Ctrl + R`) to run your first library scan.
