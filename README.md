# Exoplanetes

A fast, keyboard-first game launcher extension for **Microsoft PowerToys Command Palette** (`Win + Alt + Space`). Search and launch **Steam**, **Epic Games**, and **custom local game folders** (`.exe`, `.lnk`, `.url`) from one unified list.

## Features

- **Steam & Epic Games Discovery:** Automatically reads local Steam (`libraryfolders.vdf`, `appmanifest_*.acf`, `localconfig.vdf`, cached library art) and Epic Games Launcher (`.item` manifests and `catcache.bin`) metadata with no logins or API keys.
- **Configurable Local Game Folders:** Scan any custom folders (e.g. `C:\Games`, `D:\Games`) for standalone `.exe` games, portable titles, and `.lnk` / `.url` shortcuts while filtering out common redistributables, crash handlers, and uninstallers.
- **In-Palette Folder Management:** Open **Configure Game Scan Folders** right from Command Palette (or press **Browse & Add Folder...**) to add folders, adjust scan depth (`1`–`3` levels), or toggle Steam/Epic/Local sources.
- **Quick Actions:** Launch games (`Enter`), open install folder (`Ctrl + O`), rescan (`Ctrl + R`), and view playtime / last-played previews.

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

4. Open PowerToys Command Palette (`Win + Alt + Space`) and run **Games** or **Configure Game Scan Folders**.
