# Changelog

Playnite shows these entries to users when it offers an update, so write them for players, not developers.

Before tagging a release, rename `Unreleased` to the version number (for example `## 1.1.0`). The release fails if there is no section for the tagged version. See [Releasing](docs/DEVELOPERS.md#releasing) for all the steps.

## Unreleased

- Added a Steam Deck status badge for game cards and game details, each with its own setting. Your theme needs a small addition to show it. The project page has the steps for FusionX, and for showing Steam Deck icons with the LibraryManagement plugin instead.

## 1.2.0

- The ProtonDB API URL in settings must now use `https://`, unless it points to `localhost`. If yours uses `http://` for another address, ProtonDB ratings are paused and a notification tells you how to fix it. Your existing tags are kept. After fixing the URL, update any games you added while ratings were paused.
- ProtonDB links are only added if they point to protondb.com. Updating a game also replaces a link named "ProtonDB" that points anywhere else.
- A failed ProtonDB or Steam Deck lookup no longer removes a game's existing tags and features.
- Very large responses and insecure redirects from Steam or ProtonDB are now rejected.

## 1.1.0

- Features can now be selected as a field when downloading metadata.
- Added a `Native` ProtonDB rating, with its own customizable name.
- Fixed Open Cache Directory and Clear Cache buttons in settings.
- Temporary Steam or ProtonDB errors, including rate limiting, are no longer cached as "Unknown".
- Cancelling a metadata download now stops requests in progress.
- Request rate limits from settings are now applied, and server retry delays are respected.
- Existing tags and features are matched regardless of capitalization, avoiding duplicates.
- The ProtonDB API URL is now validated in settings.
