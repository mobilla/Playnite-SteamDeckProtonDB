# Steam Deck ProtonDB Plugin for Playnite

A Playnite plugin that automatically adds Steam Deck compatibility and ProtonDB ratings to your game library. Organize your games with customizable **Tags**, **Features**, and **ProtonDB links** to see what works great on Steam Deck and Linux.

## Features

- **Steam Deck Compatibility**: Fetches official Verified, Playable, and Unsupported ratings from Steam
- **ProtonDB Ratings**: Fetches community Linux compatibility tiers (Native, Platinum, Gold, Silver, Bronze, Plausible, Borked)
- **Tags & Features**: Applies customizable tags (e.g., `steamdeck:verified`, `protondb:platinum`) and optional Playnite features (e.g., `Steamdeck Verified`, `Protondb Platinum`)
- **ProtonDB Links**: Optionally adds a direct link to each game's ProtonDB page
- **Metadata Provider & Bulk Menu Actions**: Fetch via Playnite's standard Metadata Provider dialog or update games in bulk from the main menu
- **Steam Deck Status Icons**: Shows Verified, Playable or Unsupported on game cards and in game details, using a badge in your theme or the LibraryManagement plugin. See [Show Steam Deck status in Playnite](docs/THEME_BADGE.md)
- **Optional Non-Steam Matching**: When enabled, matches non-Steam games via Steam Store URLs in game links or the Steam Store search API, with opt-in fuzzy matching
- **Optional Auto-Fetch**: Automatically fetches compatibility status when new games are added during library updates
- **Optional Automatic Refresh**: Updates old ratings in the background, up to a daily limit, and notifies you when a rating changes
- **Persistent Caching & Rate Limiting**: Caches responses on disk (24-hour default TTL) with **Open Cache Directory** and **Clear Cache** controls and configurable API rate limits

## Installation

1. Download the latest `.pext` file from the [Releases](https://github.com/mobilla/Playnite-SteamDeckProtonDB/releases) page
2. Double-click the file to install it in Playnite (or drag it into Playnite)
3. Restart Playnite if prompted
4. The plugin will appear in your metadata providers and under **Extensions** → **Steam Deck ProtonDB**

## Usage

### Metadata Provider Download

1. Right-click any game in your library
2. Select **Edit** → **Download Metadata**
3. Select **Steam Deck ProtonDB**
4. Review and accept the suggested tags, features, and ProtonDB link

### Refresh Ratings

Right-click one or more games and select **Refresh Steam Deck/ProtonDB rating**. This skips the cache and looks up the ratings again. If a lookup fails, the existing ratings are kept.

### Main Menu Bulk Actions

Open **Playnite Menu** → **Extensions** → **Steam Deck ProtonDB**:
- **Add Steam Deck/ProtonDB tags and link**: Fetches and applies compatibility data for the currently selected games
- **Add Steam Deck/ProtonDB tags and link (missing only)**: Updates only selected games that do not yet have Steam Deck/ProtonDB data
- **Update all games in library**: Runs a bulk update across your entire library (with confirmation prompt)

### Default Tags & Features

All tag prefixes, feature prefixes, and rating labels can be customized in the **Tag & Feature Names** settings tab.

- **Tags** (enabled by default):
  - Steam Deck: `steamdeck:verified`, `steamdeck:playable`, `steamdeck:unsupported`
  - ProtonDB: `protondb:native`, `protondb:platinum`, `protondb:gold`, `protondb:silver`, `protondb:bronze`, `protondb:plausible`, `protondb:borked`
- **Features** (disabled by default; enable in **Tags & Features**):
  - Steam Deck: `Steamdeck Verified`, `Steamdeck Playable`, `Steamdeck Unsupported`
  - ProtonDB: `Protondb Native`, `Protondb Platinum`, `Protondb Gold`, `Protondb Silver`, `Protondb Bronze`, `Protondb Plausible`, `Protondb Borked`
- **Links**: Adds a **ProtonDB** link pointing to `https://www.protondb.com/app/<AppId>`

### Filter Your Library

After fetching metadata, filter your library using Playnite's filter panel or search bar:
- **By Tag**: Filter or search for tags such as `steamdeck:verified`, `steamdeck:playable`, `protondb:native`, or `protondb:platinum`
- **By Feature** (when **Enable Features** is turned on): Filter by features such as `Steamdeck Verified`, `Protondb Native`, or `Protondb Gold`

## Configuration

Access settings from: **Playnite Menu** → **Add-ons** → **Extension Settings** → **Metadata sources** → **Steam Deck ProtonDB**

- **Metadata**:
  - **Enable Steam Deck Sync**: Fetch Steam Deck compatibility status
  - **Enable ProtonDB Sync**: Fetch ProtonDB compatibility tiers
  - **Enable ProtonDB Link**: Add a link to the game's ProtonDB page
  - **Try to match non-Steam games to Steam App IDs**: Match non-Steam games using Steam Store links or the Steam Store search API
  - **Allow fuzzy matching for non-Steam games**: Opt-in normalized name matching when exact name lookup does not find a match
- **Automatic Updates**:
  - **Auto-fetch status when games are added to library**: Automatically fetch metadata for newly added games on library updates
  - **Refresh old ratings automatically**: Refresh ratings in the background once a day while Playnite is open, and also when Playnite starts, after library updates and when you save settings (off by default). All of these share the daily limit. It refreshes games that already have a rating, and games without one that you updated from the plugin's menus or that auto-fetch looked up. The games checked longest ago go first, so no game gets left out.
    - **Refresh ratings older than (days)** (default: `30`)
    - **Most games to refresh per day** (default: `50`). Failed lookups count. Updates you start yourself and newly added games do not. A game that fails again and again waits longer each time: 1, 7, 14, 30, then 60 days.
    - **Notify me when a rating changes** (on by default)
  - **Games to Skip**: Leave out hidden games, or games with certain completion statuses or platforms, such as finished or console games. A game on several platforms is only skipped if all of them are selected. You can still refresh skipped games by right-clicking them.
  - **Calculator**: Shows how many games are included, how long it takes to check them all, and whether your daily limit is high enough
- **Tags & Features**:
  - **Enable Tags**: Apply Steam Deck and ProtonDB tags (enabled by default)
  - **Enable Features**: Apply Steam Deck and ProtonDB features (disabled by default)
  - **Show badge on game cards** / **Show badge in game details**: Turn each Steam Deck badge on or off (both enabled by default). They only appear in themes that [have a place for them](docs/THEME_BADGE.md)
- **Tag & Feature Names**:
  - Customize tag prefixes, feature prefixes, and individual Steam Deck and ProtonDB rating names
- **Cache**:
  - **Use persistent file cache**: Store API responses on disk across restarts (recommended)
  - **Cache TTL (minutes)**: Cache lifetime before fetching fresh data (default: `1440` minutes / 24 hours; set to `0` to bypass cache)
  - **Open Cache Directory** / **Clear Cache**: Inspect or delete cached `.json` files directly from settings
- **Advanced**:
  - **ProtonDB Rate Limit (ms)** (default: `1000` ms) and **Steam Store Rate Limit (ms)** (default: `600` ms). Both have a minimum of `100` ms.
  - **Progress Delay (ms)**: Optional per-game delay for debugging progress notifications (default: `0`)
  - **ProtonDB API URL**: Configurable endpoint template using `{0}` for the Steam App ID. It must use `https://`; `http://` is allowed only for `localhost` and loopback addresses such as `127.0.0.1`. If a saved URL uses `http://` for any other address, the plugin sends nothing to it and shows a notification until you change it. Games added in the meantime need a manual update afterwards.

## Troubleshooting

### Plugin doesn't appear in metadata providers
- Make sure your Playnite installation supports extension API 6.2.0 or later
- Try restarting Playnite
- Check that the plugin is enabled in Add-ons settings

### No data is being fetched
- Steam games are matched automatically using their Steam App ID
- For non-Steam games, open plugin settings (**Metadata** tab) and enable **Try to match non-Steam games to Steam App IDs**. Add a Steam Store URL to the game's links for a direct match, or enable **Allow fuzzy matching for non-Steam games** to broaden title matching.
- Check your internet connection
- View Playnite's log file for error details (**Menu** → **About Playnite** → **Open** → **Log file**)

### Data seems outdated
- The plugin caches responses for 24 hours (`1440` minutes) by default to avoid excessive API calls
- To force a fresh fetch, right-click the games and select **Refresh Steam Deck/ProtonDB rating**
- To keep ratings up to date, turn on **Refresh old ratings automatically** in the **Automatic Updates** settings tab

### Slow metadata downloads
- The plugin enforces configurable API rate limits (`1000` ms for ProtonDB and `600` ms for Steam Store by default)
- Fetching many uncached games at once takes longer due to rate limiting, while cached games return immediately
- You can adjust rate limits in the **Advanced** settings tab (minimum `100` ms)

## What Data Comes From Where

- **Steam Deck Compatibility**: Official data from Steam's Deck compatibility API
- **ProtonDB Ratings**: Community reports from [ProtonDB.com](https://www.protondb.com)

Note: ProtonDB data depends on community reports and may not reflect the very latest game updates.

## Security and privacy

- **Network access**: The plugin contacts `store.steampowered.com` and `www.protondb.com`. Requests contain the game's Steam App ID. If you enable matching for non-Steam games, the game's name is sent to the Steam Store search. If you set a custom **ProtonDB API URL**, ProtonDB lookups go there instead.
- **Admin actions**: None. The plugin never asks for administrator rights.
- **Stored credentials**: None. It needs no account, password or API key. Settings, cached ratings and the refresh history are stored unencrypted in Playnite's extension data folder.
- **Other programs**: The package contains no programs or installers. The plugin does not update itself; updates come through Playnite.

### Verify a download

Releases after 1.1.0 include `SHA256SUMS.txt`. Run this in PowerShell in your download folder and compare the result with that file:

```powershell
Get-FileHash .\SteamDeckProtonDb_*.pext
```

To check that the package was built by this repository's release workflow, use the [GitHub CLI](https://cli.github.com/) with the full file name:

```powershell
gh attestation verify <file>.pext --repo mobilla/Playnite-SteamDeckProtonDB
```

These checks are for packages you download yourself. Playnite does not check them when it installs an update.

To report a security problem, see [SECURITY.md](SECURITY.md).

## Support

- **Report bugs or request features**: [GitHub Issues](https://github.com/mobilla/Playnite-SteamDeckProtonDB/issues)
- **Contribute**: See [CONTRIBUTORS.md](CONTRIBUTORS.md)
- **Developer documentation**: See [docs/DEVELOPERS.md](docs/DEVELOPERS.md)

## License

This plugin is open source under the MIT License. See [LICENSE](LICENSE) for details.

## Credits

- **Playnite**: For the excellent game library manager and extension framework
- **Valve**: For Steam Deck and public API access
- **ProtonDB Community**: For compatibility data and testing reports

---

See the [changelog](CHANGELOG.md) for changes by version.
