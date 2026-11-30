# Privacy Policy for Exoplanetes

Exoplanetes runs entirely locally on your Windows device.

- **No telemetry or analytics:** Exoplanetes does not collect, store, or transmit usage analytics, crash reports, or personal information.
- **No store logins or API keys:** Exoplanetes reads local installation metadata from Steam, Epic Games Launcher, and user-specified local game folders on your device. Game launches are handed off directly to Windows or the installed store client.
- **Local storage only:**
  - Extension settings (selected sources and local folder paths) are saved locally in your PowerToys Command Palette extension settings directory.
  - Optional launch timestamps (used to sort recently launched games first) are saved locally in `%APPDATA%\Exoplanetes\history.json`.
- **Network requests:** Exoplanetes itself makes no network requests unless PowerToys Command Palette fetches an Epic Games CDN cover image URL (`https://*.epicgames.com`) that is already referenced in your local Epic catalog cache when preview details are displayed.
- **Optional online features (each OFF unless you turn it on):**
  - *RetroAchievements* (emulator games only) sends your RetroAchievements username and Web API key to `retroachievements.org`. With live alerts on, this happens about once a minute only while an emulator game launched from Exoplanetes is running, and achievement badge images are downloaded from `media.retroachievements.org` into `%APPDATA%\Exoplanetes\ra_cache\badges`.
  - *Steam rarity in alerts* requests public global unlock percentages from `api.steampowered.com` for the game you are playing (the Steam App ID only, no account details), cached in `%APPDATA%\Exoplanetes\rarity_cache`.
  - *IGDB artwork* uses your Twitch client ID and secret to download artwork into `%APPDATA%\Exoplanetes\art_cache`.
  - *Owned Steam games that are not installed* sends your Steam Web API key and your SteamID64 (read from Steam's local `loginusers.vdf`) to `api.steampowered.com` (`IPlayerService/GetOwnedGames`), only when you run a library scan with this option on. The list of owned games, with playtime, is kept in the local library cache. The key is never logged or shown.
- **Steam client:** In the "close Steam after playing" launch mode, Exoplanetes reads Steam's registry values under `HKCU\Software\Valve\Steam` and the modification time of the game's `remotecache.vdf` to know when to ask Steam to exit. The optional low-memory preset edits your Steam `localconfig.vdf` only when you run it, after backing it up next to the original.
- **API keys:** The RetroAchievements Web API key, IGDB client secret and Steam Web API key are encrypted with Windows DPAPI for your Windows account and stored in `secrets.json` beside the extension settings.
