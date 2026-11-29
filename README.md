# Exoplanetes

A fast, lightweight, keyboard-first game launcher extension for **Microsoft PowerToys Command Palette** (`Win + Alt + Space`). Search and launch **Steam**, **Epic Games**, **GOG Galaxy**, **Xbox / PC Game Pass**, **custom local folders**, and **manually added game files** from one unified list—with sub-millisecond typing latency and under 25 MB idle memory.

## Features

- **Multi-Store Local Discovery (Zero Logins / Zero API Keys):**
  - **Steam:** Streams `localconfig.vdf` playtime/activity without full-DOM allocations, parses `libraryfolders.vdf` & `appmanifest_*.acf`, uses fast header-only icon detection, and caches square thumbnails asynchronously.
  - **Epic Games:** Reads `.item` manifests and streams `catcache.bin` catalog art via `Utf8JsonReader`.
  - **GOG Galaxy:** Discovers installed titles directly from the local Windows Registry with zero disk crawling.
  - **Xbox / PC Game Pass:** Discovers installed titles via drive `.GamingRoot` markers, streaming `MicrosoftGame.config` XML, and local `AppModel` registry keys (`shell:AppsFolder`).
  - **Local Game Folders & Manual Files:** Scan custom folders (`1`–`3` levels deep) with cached PE title metadata, or **Multi-Add Game Files** (`Ctrl + Shift + A`) using a single native Windows multi-select file dialog (`.exe`, `.lnk`, `.url`, `.bat`, `.cmd`).
- **Store-Grouped Multi-Select Hide & Restore (`Ctrl + Shift + H`):**
  - Searchable multi-select view grouped by store (`Manual`, `Local`, `Steam`, `Epic Games`, `GOG`, `Xbox`) with `Enter` toggling `[✓]`, **Select All Matching** (`Ctrl + A`), **Select All in Store**, **Select All in Folder**, **Invert Selection** (`Ctrl + I`), one-click **Checkbox Multi-Select** card, permanent bulk removal for manual games, and searchable **Bulk Restore / Reset Overrides**.
- **Pinned Favorites & Fuzzy Acronym Search:**
  - Pin favorites to the top (`Ctrl + P`).
  - Match titles by prefix, words, acronyms (`bg3`, `cp77`, `cs2`, `gtav`), fuzzy subsequences, or quick filter prefixes (`steam:`, `epic:`, `gog:`, `xbox:`, `local:`, `manual:`, `pinned:`).
- **Per-Game Launch Arguments & Elevation (`Ctrl + E`):**
  - Customize display name, icon, command-line launch arguments (e.g. `-dx11 -novid`), and **Run as Administrator (UAC)** per game.

## Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Enter` | Launch selected game |
| `Ctrl + P` | Pin / Unpin favorite |
| `Ctrl + E` | Edit game (title, icon, launch arguments, Run as Admin, pin, hide) |
| `Ctrl + H` | Hide single game |
| `Ctrl + Shift + H` | Open store-grouped Bulk Hide / Remove multi-select |
| `Ctrl + Shift + A` | Multi-Add game executables & shortcuts |
| `Ctrl + O` | Open install folder |
| `Ctrl + R` | Rescan game library |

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

4. Open PowerToys Command Palette (`Win + Alt + Space`) and run **Exoplanetes**.
