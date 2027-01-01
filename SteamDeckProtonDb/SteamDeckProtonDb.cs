using Playnite.SDK;
using Playnite.SDK.Plugins;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Controls;
using System.Threading.Tasks;
using Playnite.SDK.Events;

namespace SteamDeckProtonDb
{
    public class SteamDeckProtonDb : MetadataPlugin
    {
        private sealed class ServiceConfigSnapshot : IEquatable<ServiceConfigSnapshot>
        {
            public int ProtonDbRateLimitMs { get; }
            public int SteamStoreRateLimitMs { get; }
            public string ProtonDbApiUrl { get; }
            public bool UseFileCache { get; }
            public int CacheTtlMinutes { get; }
            public bool EnableProtonDbSync { get; }
            public bool EnableSteamDeckSync { get; }
            public string CacheDirectory { get; }

            public ServiceConfigSnapshot(
                int protonDbRateLimitMs,
                int steamStoreRateLimitMs,
                string protonDbApiUrl,
                bool useFileCache,
                int cacheTtlMinutes,
                bool enableProtonDbSync,
                bool enableSteamDeckSync,
                string cacheDirectory)
            {
                ProtonDbRateLimitMs = protonDbRateLimitMs;
                SteamStoreRateLimitMs = steamStoreRateLimitMs;
                ProtonDbApiUrl = protonDbApiUrl ?? string.Empty;
                UseFileCache = useFileCache;
                CacheTtlMinutes = cacheTtlMinutes;
                EnableProtonDbSync = enableProtonDbSync;
                EnableSteamDeckSync = enableSteamDeckSync;
                CacheDirectory = cacheDirectory ?? string.Empty;
            }

            public bool Equals(ServiceConfigSnapshot other)
            {
                if (other == null) return false;
                return ProtonDbRateLimitMs == other.ProtonDbRateLimitMs
                    && SteamStoreRateLimitMs == other.SteamStoreRateLimitMs
                    && string.Equals(ProtonDbApiUrl, other.ProtonDbApiUrl, StringComparison.Ordinal)
                    && UseFileCache == other.UseFileCache
                    && CacheTtlMinutes == other.CacheTtlMinutes
                    && EnableProtonDbSync == other.EnableProtonDbSync
                    && EnableSteamDeckSync == other.EnableSteamDeckSync
                    && string.Equals(CacheDirectory, other.CacheDirectory, StringComparison.OrdinalIgnoreCase);
            }

            public override bool Equals(object obj) => Equals(obj as ServiceConfigSnapshot);

            public override int GetHashCode()
            {
                unchecked
                {
                    int hash = 17;
                    hash = hash * 31 + ProtonDbRateLimitMs;
                    hash = hash * 31 + SteamStoreRateLimitMs;
                    hash = hash * 31 + StringComparer.Ordinal.GetHashCode(ProtonDbApiUrl);
                    hash = hash * 31 + UseFileCache.GetHashCode();
                    hash = hash * 31 + CacheTtlMinutes;
                    hash = hash * 31 + EnableProtonDbSync.GetHashCode();
                    hash = hash * 31 + EnableSteamDeckSync.GetHashCode();
                    hash = hash * 31 + StringComparer.OrdinalIgnoreCase.GetHashCode(CacheDirectory);
                    return hash;
                }
            }
        }

        // Themes refer to these names, so changing them breaks theme support
        internal const string ThemeSourceName = "SteamDeckProtonDb";
        internal const string CardBadgeElementName = "CardBadge";
        internal const string DetailsBadgeElementName = "DetailsBadge";
        internal const string ApiUrlNotificationId = "SteamDeckProtonDb_InvalidApiUrl";
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Lazy<HttpClient> steamStoreHttpClient = new Lazy<HttpClient>(SafeHttp.CreateClient);
        private static readonly DataContractJsonSerializer steamStoreSearchSerializer =
            new DataContractJsonSerializer(typeof(SteamStoreSearchResponse));

        private SteamDeckProtonDbSettings settings { get; set; }
        private readonly object servicesLock = new object();
        private ServiceConfigSnapshot servicesConfig;
        private IRateLimiterService sharedRateLimiter;
        private ICacheManager sharedCacheManager;
        private IProtonDbClient sharedProtonClient;
        private ISteamDeckSource sharedDeckSource;
        private MetadataFetcher sharedFetcher;
        private int isAutoFetchRunning = 0;

        internal SteamDeckProtonDbSettings CurrentSettings => settings;

        public override Guid Id { get; } = Guid.Parse("78f86cf5-abfd-47e9-b753-6b81c29132ed");

        public override List<MetadataField> SupportedFields { get; } = new List<MetadataField>
        {
            MetadataField.Tags,
            MetadataField.Features,
            MetadataField.Links
        };

        public override string Name => "Steam Deck & ProtonDB";

        public SteamDeckProtonDb(IPlayniteAPI api) : base(api)
        {
            settings = new SteamDeckProtonDbSettings(this);
            settings.SettingsSaved += InvalidateSharedServices;
            settings.SettingsSaved += UpdateApiUrlNotification;
            Properties = new MetadataPluginProperties
            {
                HasSettings = true
            };

            // Themes show a badge with a ContentControl named SteamDeckProtonDb_<element name>
            AddCustomElementSupport(new AddCustomElementSupportArgs
            {
                SourceName = ThemeSourceName,
                ElementList = new List<string> { CardBadgeElementName, DetailsBadgeElementName }
            });
        }

        internal SteamDeckProtonDb(IPlayniteAPI api, SteamDeckProtonDbSettings customSettings) : base(api)
        {
            settings = customSettings ?? new SteamDeckProtonDbSettings();
            settings.SettingsSaved += InvalidateSharedServices;
            settings.SettingsSaved += UpdateApiUrlNotification;
            Properties = new MetadataPluginProperties
            {
                HasSettings = true
            };
        }

        public override OnDemandMetadataProvider GetMetadataProvider(MetadataRequestOptions options)
        {
            return new SteamDeckProtonDbProvider(options, this);
        }

        public override ISettings GetSettings(bool firstRunSettings)
        {
            return settings;
        }

        public override UserControl GetSettingsView(bool firstRunSettings)
        {
            return new SteamDeckProtonDbSettingsView(this);
        }

        public override Control GetGameViewControl(GetGameViewControlArgs args)
        {
            switch (args?.Name)
            {
                case CardBadgeElementName:
                    return CreateBadge(s => s.ShowCardBadge);
                case DetailsBadgeElementName:
                    return CreateBadge(s => s.ShowDetailsBadge);
                default:
                    return null;
            }
        }

        private DeckBadgeControl CreateBadge(Func<SteamDeckProtonDbSettings, bool> isShown)
        {
            return new DeckBadgeControl(GetDeckBadgeStatus, settings, isShown, key => PlayniteApi?.Resources?.GetString(key));
        }

        private SteamDeckCompatibility GetDeckBadgeStatus(Game game)
        {
            // Looks up only this game's entries: this runs for every card while scrolling
            var database = PlayniteApi?.Database;
            return DeckBadgeStatus.Detect(
                game.TagIds?.Select(id => database?.Tags?.Get(id)?.Name),
                game.FeatureIds?.Select(id => database?.Features?.Get(id)?.Name),
                settings);
        }

        public override IEnumerable<MainMenuItem> GetMainMenuItems(GetMainMenuItemsArgs args)
        {
            var localization = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_Description") 
                            ?? "Add Steam Deck/ProtonDB tags and link";
            var missingOnlyLocalization = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_MissingOnly") 
                                      ?? "Add Steam Deck/ProtonDB tags and link (missing only)";
            var updateAllLocalization = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_UpdateAll")
                                      ?? "Update all games in library";
            var section = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_Section") 
                       ?? "@Steam Deck ProtonDB";
            
            return new List<MainMenuItem>
            {
                new MainMenuItem
                {
                    Description = localization,
                    MenuSection = section,
                    Action = _ => AddTagsAndLinksToGames(PlayniteApi?.MainView?.SelectedGames)
                },
                new MainMenuItem
                {
                    Description = missingOnlyLocalization,
                    MenuSection = section,
                    Action = _ => AddTagsAndLinksToGamesMissingData(PlayniteApi?.MainView?.SelectedGames)
                },
                new MainMenuItem
                {
                    Description = updateAllLocalization,
                    MenuSection = section,
                    Action = _ => UpdateAllGamesInLibrary()
                }
            };
        }

        private void InvalidateSharedServices()
        {
            lock (servicesLock)
            {
                if (sharedProtonClient is IDisposable disposableProton)
                {
                    disposableProton.Dispose();
                }

                servicesConfig = null;
                sharedRateLimiter = null;
                sharedCacheManager = null;
                sharedProtonClient = null;
                sharedDeckSource = null;
                sharedFetcher = null;
            }
        }

        private ServiceConfigSnapshot CreateServiceConfigSnapshot(SteamDeckProtonDbSettings currentSettings)
        {
            var protonMs = Math.Max(1, currentSettings.ProtonDbRateLimitMs);
            var steamMs = Math.Max(1, currentSettings.SteamStoreRateLimitMs);
            var cacheDir = string.Empty;
            if (currentSettings.UseFileCache && PlayniteApi != null)
            {
                try
                {
                    var userDataPath = GetPluginUserDataPath();
                    if (!string.IsNullOrWhiteSpace(userDataPath))
                    {
                        cacheDir = Path.Combine(userDataPath, "cache");
                    }
                }
                catch (Exception ex)
                {
                    logger.Debug($"Could not resolve plugin user data path for cache: {ex.Message}");
                }
            }

            return new ServiceConfigSnapshot(
                protonMs,
                steamMs,
                currentSettings.ProtonDbApiUrl,
                currentSettings.UseFileCache && !string.IsNullOrEmpty(cacheDir),
                currentSettings.CacheTtlMinutes,
                currentSettings.EnableProtonDbSync,
                currentSettings.EnableSteamDeckSync,
                cacheDir);
        }

        private void EnsureSharedServicesLocked()
        {
            var currentSettings = settings ?? new SteamDeckProtonDbSettings(this);
            var snapshot = CreateServiceConfigSnapshot(currentSettings);
            if (sharedFetcher != null && snapshot.Equals(servicesConfig))
            {
                return;
            }

            if (sharedProtonClient is IDisposable disposableProton)
            {
                disposableProton.Dispose();
            }

            sharedRateLimiter = new RateLimiterService(snapshot.ProtonDbRateLimitMs, snapshot.SteamStoreRateLimitMs);
            sharedProtonClient = new ProtonDbClient(apiUrlFormat: currentSettings.ProtonDbApiUrl, rateLimiterService: sharedRateLimiter);
            sharedDeckSource = new LocalSteamDeckSource(rateLimiterService: sharedRateLimiter);
            sharedCacheManager = snapshot.UseFileCache
                ? (ICacheManager)new FileCacheManager(snapshot.CacheDirectory)
                : new InMemoryCacheManager();
            sharedFetcher = new MetadataFetcher(
                sharedProtonClient,
                sharedDeckSource,
                sharedCacheManager,
                snapshot.CacheTtlMinutes,
                snapshot.EnableProtonDbSync,
                snapshot.EnableSteamDeckSync);
            servicesConfig = snapshot;
        }

        internal MetadataFetcher GetSharedFetcher()
        {
            lock (servicesLock)
            {
                EnsureSharedServicesLocked();
                return sharedFetcher;
            }
        }

        private MetadataFetcher BuildFetcher()
        {
            return GetSharedFetcher();
        }

        private bool NeedsPluginUpdate(Game game)
        {
            if (game == null)
            {
                return false;
            }

            bool needsTags = settings?.EnableTags == true && !HasPluginTags(game);
            bool needsFeatures = settings?.EnableFeatures == true && !HasPluginFeatures(game);
            bool needsLink = settings?.EnableProtonDbLink == true && !HasProtonDbLink(game);

            return needsTags || needsFeatures || needsLink;
        }

        private bool HasPluginTags(Game game)
        {
            return HasPluginTags(game, PlayniteApi?.Database?.Tags, settings);
        }

        internal static bool HasPluginTags(Game game, IEnumerable<Tag> dbTags, SteamDeckProtonDbSettings settings)
        {
            if (game?.TagIds == null || !game.TagIds.Any() || dbTags == null)
            {
                return false;
            }

            var tagIds = new HashSet<Guid>(game.TagIds);
            return dbTags
                .Where(t => t != null && tagIds.Contains(t.Id) && !string.IsNullOrEmpty(t.Name))
                .Any(t => MetadataUpdaterHelpers.IsPluginTag(t, settings));
        }

        private bool HasPluginFeatures(Game game)
        {
            return HasPluginFeatures(game, PlayniteApi?.Database?.Features, settings);
        }

        internal static bool HasPluginFeatures(Game game, IEnumerable<GameFeature> dbFeatures, SteamDeckProtonDbSettings settings)
        {
            if (game?.FeatureIds == null || !game.FeatureIds.Any() || dbFeatures == null)
            {
                return false;
            }

            var featureIds = new HashSet<Guid>(game.FeatureIds);
            return dbFeatures
                .Where(f => f != null && featureIds.Contains(f.Id) && !string.IsNullOrEmpty(f.Name))
                .Any(f => MetadataUpdaterHelpers.IsPluginFeature(f, settings));
        }

        internal static bool HasProtonDbLink(Game game)
        {
            var links = game?.Links;
            if (links == null)
            {
                return false;
            }

            // A game with an unsafe link still needs an update, which replaces that link
            var protonDbLinks = links.Where(MetadataUpdaterHelpers.IsProtonDbLink).ToList();
            return protonDbLinks.Count > 0 && protonDbLinks.All(l => ProtonDbUrls.IsSafeLink(l.Url));
        }

        /// <summary>
        /// Try to extract Steam App ID from game links (e.g., Steam store URLs)
        /// </summary>
        internal bool TryGetAppIdFromLinks(Game game, out int appId)
        {
            appId = 0;
            var links = game?.Links;
            if (links == null)
            {
                return false;
            }

            foreach (var link in links.Where(l => l != null && !string.IsNullOrEmpty(l.Url)))
            {
                // Match Steam store URLs like https://store.steampowered.com/app/123456
                var match = System.Text.RegularExpressions.Regex.Match(link.Url, @"store\.steampowered\.com/app/(\d+)");
                if (match.Success && int.TryParse(match.Groups[1].Value, out var parsedId) && parsedId > 0)
                {
                    appId = parsedId;
                    logger.Debug($"Found App ID {appId} in link: {link.Url}");
                    return true;
                }
            }

            return false;
        }

        private IRateLimiterService GetSteamStoreRateLimiter()
        {
            lock (servicesLock)
            {
                EnsureSharedServicesLocked();
                return sharedRateLimiter;
            }
        }

        private static string NormalizeTitle(string title)
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return string.Empty;
            }

            var t = title.ToLowerInvariant();
            // Replace non-alphanumeric with space
            t = Regex.Replace(t, "[^a-z0-9]+", " ");
            // Remove common articles as standalone words
            t = Regex.Replace(t, "\\b(the|a|an)\\b", " ", RegexOptions.IgnoreCase);
            // Collapse spaces
            t = Regex.Replace(t, "\\s+", " ").Trim();
            return t;
        }

        private static List<string> ExtractNumbers(string title)
        {
            var nums = new List<string>();
            if (string.IsNullOrEmpty(title))
            {
                return nums;
            }

            var matches = Regex.Matches(title, "\\d+");
            foreach (Match m in matches)
            {
                if (m.Success)
                {
                    nums.Add(m.Value);
                }
            }
            return nums;
        }

        /// <summary>
        /// Parses Steam Store search JSON and matches a candidate App ID against the game name.
        /// Performs an exact case-insensitive match first, followed by an optional normalized fuzzy pass
        /// when <paramref name="allowFuzzy"/> is true.
        /// </summary>
        internal static int MatchSteamStoreSearchJson(string json, string gameName, bool allowFuzzy)
        {
            if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(gameName))
            {
                return 0;
            }

            SteamStoreSearchResponse searchResponse;
            try
            {
                using (var ms = new MemoryStream(Encoding.UTF8.GetBytes(json)))
                {
                    searchResponse = steamStoreSearchSerializer.ReadObject(ms) as SteamStoreSearchResponse;
                }
            }
            catch (Exception ex)
            {
                logger.Debug($"Failed to parse Steam Store search JSON for '{gameName}': {ex.Message}");
                return 0;
            }

            var items = searchResponse?.Items;
            if (items == null || items.Count == 0)
            {
                return 0;
            }

            // First pass: exact case-insensitive match
            foreach (var item in items)
            {
                if (item != null &&
                    item.Id > 0 &&
                    !string.IsNullOrEmpty(item.Name) &&
                    string.Equals(item.Name, gameName, StringComparison.OrdinalIgnoreCase))
                {
                    logger.Info($"Found App ID {item.Id} via exact name match for: {gameName}");
                    return item.Id;
                }
            }

            if (!allowFuzzy)
            {
                return 0;
            }

            // Second pass: normalized fuzzy prefix + numeric constraints
            var normalizedTitle = NormalizeTitle(gameName);
            if (string.IsNullOrWhiteSpace(normalizedTitle))
            {
                return 0;
            }

            var prefixLen = Math.Min(12, normalizedTitle.Length);
            var normalizedPrefix = normalizedTitle.Substring(0, prefixLen);
            var numbersInTitle = ExtractNumbers(gameName);

            foreach (var item in items)
            {
                if (item == null || item.Id <= 0 || string.IsNullOrEmpty(item.Name))
                {
                    continue;
                }

                var candNorm = NormalizeTitle(item.Name);
                if (string.IsNullOrWhiteSpace(candNorm))
                {
                    continue;
                }

                // Require prefix containment
                if (!candNorm.Contains(normalizedPrefix))
                {
                    continue;
                }

                // Require all numeric tokens from title to appear in candidate name
                bool numbersOk = true;
                if (numbersInTitle.Count > 0)
                {
                    foreach (var num in numbersInTitle)
                    {
                        if (!item.Name.Contains(num))
                        {
                            numbersOk = false;
                            break;
                        }
                    }
                }

                if (!numbersOk)
                {
                    continue;
                }

                logger.Info($"Found App ID {item.Id} via fuzzy match for: {gameName} (candidate: {item.Name})");
                return item.Id;
            }

            return 0;
        }

        /// <summary>
        /// Query Steam Store search API to find an App ID by game name (fallback for non-Steam games)
        /// Implements exact matching and optional fuzzy matching:
        /// - Strips common articles ("the", "a", "an")
        /// - Uses a longer normalized prefix (up to 12 chars)
        /// - Requires numeric tokens in title to also appear in matched name
        /// - Evaluates all search results from Steam Store search
        /// </summary>
        internal Task<int> TryGetAppIdFromSteamApiAsync(Game game, CancellationToken ct = default)
        {
            return TryGetAppIdFromSteamApiAsync(game, steamStoreHttpClient.Value, GetSteamStoreRateLimiter(), ct);
        }

        internal async Task<int> TryGetAppIdFromSteamApiAsync(Game game, HttpClient httpClient, IRateLimiterService rateLimiter, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            if (game == null || string.IsNullOrWhiteSpace(game.Name))
            {
                return 0;
            }

            var client = httpClient ?? steamStoreHttpClient.Value;
            var limiter = rateLimiter ?? GetSteamStoreRateLimiter();

            try
            {
                var searchTerm = Uri.EscapeDataString(game.Name);
                var url = $"https://store.steampowered.com/api/storesearch/?term={searchTerm}&l=en&cc=US";

                using (var response = await limiter.ExecuteSteamStoreAsync(
                    async token => await SafeHttp.GetAsync(client, new Uri(url), token).ConfigureAwait(false),
                    ct).ConfigureAwait(false))
                {
                    if (response == null || !response.IsSuccessStatusCode || response.Content == null)
                    {
                        logger.Debug($"Steam API request failed: {response?.StatusCode}");
                        return 0;
                    }

                    var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    var allowFuzzy = settings?.AllowFuzzyNonSteamMatching == true;
                    return MatchSteamStoreSearchJson(json, game.Name, allowFuzzy);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (UnsafeResponseException ex)
            {
                logger.Warn($"Steam search response for {game.Name} was not used: {ex.Message}");
            }
            catch (Exception ex)
            {
                logger.Debug($"Error querying Steam API for {game?.Name}: {ex.Message}");
            }

            return 0;
        }

        /// <summary>
        /// Get App ID using fallback chain: direct ID → links → Steam API
        /// </summary>
        internal async Task<int> TryGetAppIdAsync(Game game, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            // Primary: direct GameId (Steam games)
            if (game != null && int.TryParse(game.GameId, out var directId) && directId > 0)
            {
                return directId;
            }

            // Respect setting: only attempt non-Steam matching if enabled
            if (settings?.TryNonSteamMatching != true)
            {
                return 0;
            }

            // Secondary: extract from links
            if (TryGetAppIdFromLinks(game, out var linkId))
            {
                return linkId;
            }

            // Tertiary: query Steam API by name
            var apiId = await TryGetAppIdFromSteamApiAsync(game, ct).ConfigureAwait(false);
            if (apiId > 0)
            {
                return apiId;
            }

            return 0;
        }

        private void AddTagsAndLinksToGamesMissingData(IEnumerable<Game> games)
        {
            var missingGames = games?.Where(NeedsPluginUpdate).ToList() ?? new List<Game>();
            if (!missingGames.Any())
            {
                var noMissingMessage = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_MissingOnly_Empty")
                                     ?? "Selected games already have Steam Deck/ProtonDB data.";
                PlayniteApi.Dialogs?.ShowMessage(noMissingMessage);
                return;
            }

            logger.Info($"Missing-only update - {missingGames.Count} of {games?.Count() ?? 0} selected games need data");
            AddTagsAndLinksToGames(missingGames);
        }

        private void UpdateAllGamesInLibrary()
        {
            var allGames = PlayniteApi?.Database?.Games?.ToList() ?? new List<Game>();
            if (!allGames.Any())
            {
                PlayniteApi.Dialogs?.ShowMessage("No games in library.");
                return;
            }

            var confirmMessage = PlayniteApi?.Resources?.GetString("LOC_SteamDeckProtonDb_MenuItem_UpdateAll_Confirm")
                              ?? $"This will update all {allGames.Count} games in your library. This may take a while. Continue?";
            
            var result = PlayniteApi.Dialogs?.ShowMessage(
                confirmMessage,
                "Confirm Update All",
                System.Windows.MessageBoxButton.YesNo
            );

            if (result != System.Windows.MessageBoxResult.Yes)
            {
                return;
            }

            logger.Info($"Update all games - processing {allGames.Count} games");
            AddTagsAndLinksToGames(allGames);
        }

        private void AddTagsAndLinksToGames(IEnumerable<Game> games)
        {
            var targetGames = games?.ToList() ?? new List<Game>();
            if (!targetGames.Any())
            {
                PlayniteApi.Dialogs?.ShowMessage("Select one or more games first.");
                return;
            }

            logger.Info($"Starting bulk update for {targetGames.Count} games");

            var fetcher = BuildFetcher();
            var processor = new MetadataProcessor(settings);
            var updater = new MetadataUpdater(this, settings);

            var progressOptions = new GlobalProgressOptions("Adding Steam Deck/ProtonDB tags and link")
            {
                IsIndeterminate = false,
                Cancelable = true
            };

            logger.Info("Activating global progress dialog");
            
            PlayniteApi.Dialogs.ActivateGlobalProgress(progress =>
            {
                try
                {
                    logger.Info($"Progress dialog activated - processing {targetGames.Count} games");
                    progress.ProgressMaxValue = targetGames.Count;
                    progress.CurrentProgressValue = 0;
                    
                    int processed = 0;
                    var debugDelayMs = Math.Max(0, settings?.DebugProgressDelayMs ?? 0);

                    // Use BufferedUpdate to avoid flooding other plugins with events
                    using (PlayniteApi.Database.BufferedUpdate())
                    {
                        foreach (var game in targetGames)
                        {
                            if (progress.CancelToken.IsCancellationRequested)
                            {
                                logger.Info("Bulk update cancelled by user");
                                break;
                            }

                            try
                            {
                                // Try to get App ID from multiple sources
                                var appId = TryGetAppIdAsync(game, progress.CancelToken).GetAwaiter().GetResult();
                                if (appId <= 0)
                                {
                                    progress.Text = $"[{processed + 1}/{targetGames.Count}] Skipping {game.Name} (no Steam App ID found)";
                                    progress.CurrentProgressValue = ++processed;
                                    continue;
                                }

                                progress.Text = $"[{processed + 1}/{targetGames.Count}] Fetching {game.Name}...";
                                logger.Debug($"Progress: {processed}/{targetGames.Count} - {game.Name}");

                                // Optional artificial delay to help debug progress pacing
                                if (debugDelayMs > 0)
                                {
                                    if (progress.CancelToken.WaitHandle.WaitOne(debugDelayMs))
                                    {
                                        logger.Info("Bulk update cancelled by user");
                                        break;
                                    }
                                }

                                var fetchResult = fetcher.GetBothAsync(appId, progress.CancelToken).GetAwaiter().GetResult();
                                var sourceLabel = fetchResult.IsFullyCached ? "cached" : "from API";
                                logger.Debug($"Fetched metadata for '{game.Name}' (App ID: {appId}, {sourceLabel})");

                                var mapping = processor.Map(appId, fetchResult);

                                progress.Text = $"[{processed + 1}/{targetGames.Count}] Updating {game.Name}... ({sourceLabel})";
                                if (updater.Apply(game, mapping))
                                {
                                    PlayniteApi.Database.Games.Update(game);
                                }

                                progress.CurrentProgressValue = ++processed;
                            }
                            catch (OperationCanceledException) when (progress.CancelToken.IsCancellationRequested)
                            {
                                logger.Info("Bulk update cancelled by user");
                                break;
                            }
                            catch (Exception ex)
                            {
                                logger.Debug($"Failed to update game '{game.Name}': {ex.Message}");
                                progress.Text = $"[{processed + 1}/{targetGames.Count}] Failed: {game.Name}";
                                progress.CurrentProgressValue = ++processed;
                            }
                        }
                    }
                    // BufferedUpdate ends here - single event sent to all plugins
                    logger.Info($"Bulk update completed - processed {processed} games");
                }
                catch (Exception ex)
                {
                    logger.Error($"Error during bulk update: {ex}");
                    throw;
                }
            }, progressOptions);
            
            logger.Info("Progress dialog closed - operation complete");
        }

        private System.Windows.MessageBoxResult ShowMessageOnUiThread(
            string message,
            string caption,
            System.Windows.MessageBoxButton button)
        {
            var dialogs = PlayniteApi?.Dialogs;
            if (dialogs == null)
            {
                return System.Windows.MessageBoxResult.None;
            }

            var dispatcher = System.Windows.Application.Current?.Dispatcher;
            if (dispatcher != null && !dispatcher.CheckAccess())
            {
                return dispatcher.Invoke(() => dialogs.ShowMessage(message, caption, button));
            }

            return dialogs.ShowMessage(message, caption, button);
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            UpdateApiUrlNotification();
        }

        private void UpdateApiUrlNotification()
        {
            UpdateApiUrlNotification(PlayniteApi?.Notifications, settings, () => OpenSettingsView());
        }

        /// <summary>
        /// Tells the user when a saved API URL is not usable, since they would otherwise only see missing ratings.
        /// </summary>
        internal static void UpdateApiUrlNotification(INotificationsAPI notifications, SteamDeckProtonDbSettings settings, Action openSettings)
        {
            if (notifications == null || settings == null)
            {
                return;
            }

            notifications.Remove(ApiUrlNotificationId);
            if (settings.EnableProtonDbSync && !ProtonDbUrls.IsValidApiUrlFormat(settings.ProtonDbApiUrl))
            {
                notifications.Add(new NotificationMessage(
                    ApiUrlNotificationId,
                    "Steam Deck & ProtonDB: ProtonDB ratings are paused. " + SteamDeckProtonDbSettings.InvalidApiUrlMessage + " Click to open settings; the URL is on the Advanced tab. After fixing it, update any games you added while ratings were paused.",
                    NotificationType.Error,
                    openSettings));
            }
        }

        public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args)
        {
            if (settings?.AutoFetchOnLibraryUpdate != true)
            {
                return;
            }

            if (Interlocked.CompareExchange(ref isAutoFetchRunning, 1, 0) != 0)
            {
                logger.Info("Auto-fetch: Already running, skipping overlapping trigger");
                return;
            }

            logger.Info("Auto-fetch: Library updated event triggered");

            // Fetch metadata for newly added games in background without blocking UI
            bool started = false;
            try
            {
                Task.Run(() =>
                {
                    try
                    {
                        // Guard against first-run bulk update: if we've never tracked a previous run,
                        // set the timestamp and skip processing to avoid touching the whole library.
                        if (settings.LastAutoLibUpdateTime == null)
                        {
                            logger.Info("Auto-fetch: First run detected; skipping to avoid bulk update");
                            settings.LastAutoLibUpdateTime = DateTime.Now;
                            SavePluginSettings(settings);
                            return;
                        }

                        // Get games added since last auto-update
                        var newlyAddedGames = PlayniteApi?.Database?.Games
                            .Where(g => g != null && g.Added.HasValue && 
                                      g.Added > settings.LastAutoLibUpdateTime)
                            .ToList() ?? new List<Game>();

                        if (!newlyAddedGames.Any())
                        {
                            logger.Debug("Auto-fetch: No newly added games");
                            settings.LastAutoLibUpdateTime = DateTime.Now;
                            SavePluginSettings(settings);
                            return;
                        }

                        // Filter to games that need updating and have retrievable App IDs
                        // Note: We'll filter for App IDs during processing since Steam API lookup is async
                        var gamesToUpdate = newlyAddedGames.Where(g =>
                            NeedsPluginUpdate(g) &&
                            (!string.IsNullOrEmpty(g.GameId) ||
                             (g.Links != null && g.Links.Any()) ||
                             (settings.TryNonSteamMatching && !string.IsNullOrWhiteSpace(g.Name)))
                        ).ToList();

                        if (!gamesToUpdate.Any())
                        {
                            logger.Debug($"Auto-fetch: {newlyAddedGames.Count} games added but none need metadata or have Steam IDs");
                            settings.LastAutoLibUpdateTime = DateTime.Now;
                            SavePluginSettings(settings);
                            return;
                        }

                        logger.Info($"Auto-fetch: Processing {gamesToUpdate.Count} newly added games (out of {newlyAddedGames.Count} total new games)");

                        // If this would update a large number of games, ask for confirmation on the UI thread.
                        const int bulkConfirmThreshold = 25;
                        if (gamesToUpdate.Count >= bulkConfirmThreshold)
                        {
                            var message = $"This will update {gamesToUpdate.Count} games automatically. Proceed?";
                            var result = ShowMessageOnUiThread(message, "Steam Deck & ProtonDB", System.Windows.MessageBoxButton.YesNo);
                            if (result != System.Windows.MessageBoxResult.Yes)
                            {
                                logger.Info("Auto-fetch: User declined bulk update; skipping");
                                settings.LastAutoLibUpdateTime = DateTime.Now;
                                SavePluginSettings(settings);
                                return;
                            }
                        }

                        var fetcher = BuildFetcher();
                        var processor = new MetadataProcessor(settings);
                        var updater = new MetadataUpdater(this, settings);

                        using (PlayniteApi.Database.BufferedUpdate())
                        {
                            foreach (var game in gamesToUpdate)
                            {
                                try
                                {
                                    // Try to get App ID from multiple sources
                                    var appId = TryGetAppIdAsync(game).GetAwaiter().GetResult();
                                    if (appId <= 0)
                                    {
                                        logger.Debug($"Auto-fetch: Could not determine Steam App ID for {game.Name}");
                                        continue;
                                    }

                                    logger.Debug($"Auto-fetch: Fetching metadata for {game.Name} (App ID: {appId})");
                                    var fetchResult = fetcher.GetBothAsync(appId).GetAwaiter().GetResult();
                                    var mapping = processor.Map(appId, fetchResult);
                                    if (updater.Apply(game, mapping))
                                    {
                                        PlayniteApi.Database.Games.Update(game);
                                    }
                                }
                                catch (Exception ex)
                                {
                                    logger.Debug($"Auto-fetch: Failed to update game '{game.Name}': {ex.Message}");
                                }
                            }
                        }

                        // Update the timestamp after successful processing
                        settings.LastAutoLibUpdateTime = DateTime.Now;
                        SavePluginSettings(settings);
                        
                        logger.Info($"Auto-fetch: Completed processing {gamesToUpdate.Count} games");
                    }
                    catch (Exception ex)
                    {
                        logger.Error($"Auto-fetch: Error during background update: {ex}");
                    }
                    finally
                    {
                        Interlocked.Exchange(ref isAutoFetchRunning, 0);
                    }
                });
                started = true;
            }
            finally
            {
                if (!started)
                {
                    Interlocked.Exchange(ref isAutoFetchRunning, 0);
                }
            }
        }
    }

    [DataContract]
    internal class SteamStoreSearchResponse
    {
        [DataMember(Name = "items")]
        public List<SteamStoreSearchItem> Items { get; set; }
    }

    [DataContract]
    internal class SteamStoreSearchItem
    {
        [DataMember(Name = "id")]
        public int Id { get; set; }

        [DataMember(Name = "name")]
        public string Name { get; set; }
    }
}