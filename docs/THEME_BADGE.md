# Show Steam Deck status in Playnite

There are two ways to see a game's Steam Deck status at a glance. You can use either or both.

| | LibraryManagement icons | Theme badge |
| --- | --- | --- |
| Where it appears | The feature icon row in game details | Game cards and game details |
| What you need | The LibraryManagement plugin, and a theme that shows its icons, such as FusionX | One added line in the theme for each place |
| After a theme update | Keeps working | Add the lines again, unless the theme includes them |
| Turn it off in | LibraryManagement settings | This plugin's settings |

Both read the tags or features this plugin adds to your games, so neither makes network requests. A game with no known Steam Deck status shows nothing.

## Method 1: LibraryManagement icons

The small icons beside the rating in FusionX's game details come from the [LibraryManagement](https://github.com/Lacro59/playnite-librarymanagement-plugin) plugin. It draws an icon for each feature it knows.

1. In this plugin's settings, open **Tags & Features** and turn on **Enable Features**. Then update your games from **Extensions** → **Steam Deck ProtonDB** so they have the features.
2. Download these images. LibraryManagement keeps its own copy, so you can delete them after step 6:

   | Feature | Image |
   | --- | --- |
   | `Steamdeck Verified` | [steamdeck-verified.png](icons/steamdeck-verified.png) |
   | `Steamdeck Playable` | [steamdeck-playable.png](icons/steamdeck-playable.png) |
   | `Steamdeck Unsupported` | [steamdeck-unsupported.png](icons/steamdeck-unsupported.png) |

3. Open the LibraryManagement settings and select the **Appearance** tab.
4. Tick **Display the list of feature icons** and expand it.
5. Click **Add new feature** and add each feature in the table, with its image as the custom icon. If you changed the feature names in this plugin's settings, use your names.
6. Save, then select a different game to refresh the row.

The finished list looks like this:

![LibraryManagement Appearance tab with the three Steam Deck features and their custom icons](images/librarymanagement-feature-icons.png)

To remove the icons, delete the three entries from the same list.

## Method 2: Theme badge

This plugin provides a badge that shows Verified (green check), Playable (yellow i) or Unsupported (red cross). Playnite only shows plugin elements where the theme has a place for them, so the theme needs a line for each place.

Game cards:

```xml
<ContentControl x:Name="SteamDeckProtonDb_CardBadge" Height="24" Margin="8,0,0,8" HorizontalAlignment="Left" VerticalAlignment="Bottom" Focusable="False" />
```

Game details:

```xml
<ContentControl x:Name="SteamDeckProtonDb_DetailsBadge" Height="28" Margin="8,8,0,0" HorizontalAlignment="Left" VerticalAlignment="Top" Focusable="False" />
```

The names must match exactly. `Height` sets the size and the width follows. The alignment and margin set the position. A badge takes no space when it is turned off, when the status is unknown, or when this plugin is not installed.

### Turn the badges on or off

In this plugin's settings, open **Tags & Features** and look under **Steam Deck Badge**. Both are on by default:

- **Show badge on game cards** controls `SteamDeckProtonDb_CardBadge`
- **Show badge in game details** controls `SteamDeckProtonDb_DetailsBadge`

Changes apply without a restart. **Enable Tags** or **Enable Features** must also be on. If you use Method 1, you may want to turn off the details badge so the status is not shown twice.

### Add the badges to FusionX

These locations are for FusionX 2.1.1. Close Playnite and back up the theme folder first. In an installed copy of Playnite it is `%AppData%\Playnite\Themes\Desktop\FusionX_54244ec8-29ec-418e-bce7-415250c8d67b`.

| Where the badge appears | File | Line to add | Where to paste it |
| --- | --- | --- | --- |
| Game cards | `DerivedStyles\GridViewItemTemplate.xaml` | Game cards | Directly after the whole `<Image Name="PART_ImageCover" ... />` element |
| Preview panel in grid view | `Views\GridViewGameOverview.xaml` | Game details | Directly before the `</Grid>` above `<!--ImageCover Ends-->` |
| Details view | `Views\DetailsViewGameOverview.xaml` | Game details | Directly before the `</Grid>` above `<!--ImageCover Ends-->` |

FusionX shows its info button at the bottom left of a card when you hover over it. To hide the badge at that moment, also add this line in `GridViewItemTemplate.xaml`, directly after `<Setter Property="Visibility" Value="Visible" TargetName="GameControls" />`:

```xml
<Setter Property="Visibility" Value="Collapsed" TargetName="SteamDeckProtonDb_CardBadge" />
```

Start Playnite again to see the change. Updating FusionX replaces these files, so the lines have to be added again after a theme update.
