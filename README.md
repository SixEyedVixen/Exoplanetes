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

## Publishing to the Microsoft Store

1. **Reserve your app in Partner Center:**
   - Go to [Microsoft Partner Center](https://partner.microsoft.com/dashboard/home) → **Apps and games** → **New product** → **MSIX or PWA app**.
   - Reserve **Exoplanetes** (or **Exoplanetes for Command Palette**) and open **Product Management → Product Identity**.
2. **Update Identity values:**
   - Update `Identity Name`, `Identity Publisher`, and `PublisherDisplayName` in [`Exoplanetes/Package.appxmanifest`](Exoplanetes/Package.appxmanifest).
   - Update `AppxPackageIdentityName`, `AppxPackagePublisher`, and `AppxPackageVersion` in [`Exoplanetes/Exoplanetes.csproj`](Exoplanetes/Exoplanetes.csproj) to match.
3. **Build the `.msixbundle`:**
   - Push to GitHub and run the **Build MSIX Bundle** workflow in `.github/workflows/build-msix.yml` (or build locally in Visual Studio / Windows SDK with `-p:EnableMsixTooling=true -p:GenerateAppxPackageOnBuild=true` for both `x64` and `ARM64` and bundle with `makeappx.exe`).
4. **Submit in Partner Center:**
   - Upload the `.msixbundle`, set the Privacy Policy URL to your GitHub repo's `PRIVACY.md`, and note in **Notes for certification** that testers need **Microsoft PowerToys** with **Command Palette** enabled.
