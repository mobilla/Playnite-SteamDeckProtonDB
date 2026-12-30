# Progress Bar Implementation

## TL;DR
- **Metadata provider** (`SteamDeckProtonDbProvider.cs`): No custom progress - Playnite controls the UI
- **Menu item** (`AddTagsAndLinksToGames`): Shows custom progress dialog with cancel button

## Implementation

### Metadata Provider (OnDemandMetadataProvider)
- Methods: `GetTags()`, `GetFeatures()`, `GetLinks()`
- The provider returns data synchronously and uses cached metadata when available.
- It links Playnite's cancellation token to separate deadlines of 10 seconds for App ID lookup and 15 seconds for metadata fetching.
- Playnite shows its own progress dialog automatically
- Cannot show custom progress dialogs

### Menu Item (Bulk Update)
- Command: Extensions → Steam Deck ProtonDB → "Add Steam Deck/ProtonDB tags and link"
- Shows progress via `ActivateGlobalProgress()`:
  - Title, progress bar (X/Y games), cancel button
  - Updates per game
  - Passes the dialog's cancellation token to App ID lookup and metadata fetching
  - Uses `BufferedUpdate()` to batch database changes

## Troubleshooting

| Issue | Cause | Solution |
|-------|-------|----------|
| No progress in "Download Metadata" | Playnite-controlled UI | Expected - Playnite manages this |
| No progress in menu item | Selection/UI issue | Verify games selected, check logs |
| Fast completion | Cached data | Working correctly |
