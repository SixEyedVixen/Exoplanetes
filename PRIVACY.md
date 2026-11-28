# Privacy Policy for Exoplanetes

Exoplanetes runs entirely locally on your Windows device.

- **No telemetry or analytics:** Exoplanetes does not collect, store, or transmit usage analytics, crash reports, or personal information.
- **No store logins or API keys:** Exoplanetes reads local installation metadata from Steam, Epic Games Launcher, and user-specified local game folders on your device. Game launches are handed off directly to Windows or the installed store client.
- **Local storage only:**
  - Extension settings (selected sources and local folder paths) are saved locally in your PowerToys Command Palette extension settings directory.
  - Optional launch timestamps (used to sort recently launched games first) are saved locally in `%APPDATA%\Exoplanetes\history.json`.
- **Network requests:** Exoplanetes itself makes no network requests unless PowerToys Command Palette fetches an Epic Games CDN cover image URL (`https://*.epicgames.com`) that is already referenced in your local Epic catalog cache when preview details are displayed.
