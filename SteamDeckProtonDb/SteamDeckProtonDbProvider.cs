using Playnite.SDK.Plugins;
using Playnite.SDK.Models;
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace SteamDeckProtonDb
{
    public class SteamDeckProtonDbProvider : OnDemandMetadataProvider
    {
        private readonly MetadataRequestOptions options;
        private readonly SteamDeckProtonDb plugin;
        private readonly SteamDeckProtonDbSettings settings;
        private readonly MetadataFetcher fetcher;
        private readonly MetadataProcessor processor;
        private readonly Func<Game, int> appIdResolver;
        private int? resolvedAppId;
        private FetchResult cachedFetchResult;
        private int? cachedFetchAppId;

        public override List<MetadataField> AvailableFields => new List<MetadataField> 
        { 
            MetadataField.Tags,
            MetadataField.Features,
            MetadataField.Links
        };

        public SteamDeckProtonDbProvider(MetadataRequestOptions options, SteamDeckProtonDb plugin)
        {
            this.options = options;
            this.plugin = plugin;
            settings = plugin?.CurrentSettings
                ?? plugin?.LoadPluginSettings<SteamDeckProtonDbSettings>()
                ?? new SteamDeckProtonDbSettings();
            if (plugin != null)
            {
                fetcher = plugin.GetSharedFetcher();
            }
            else
            {
                var rateLimiter = new RateLimiterService(settings.ProtonDbRateLimitMs, settings.SteamStoreRateLimitMs);
                var protonClient = new ProtonDbClient(apiUrlFormat: settings.ProtonDbApiUrl, rateLimiterService: rateLimiter);
                var deckSource = new LocalSteamDeckSource(rateLimiterService: rateLimiter);
                fetcher = new MetadataFetcher(protonClient, deckSource, new InMemoryCacheManager(), settings.CacheTtlMinutes, settings.EnableProtonDbSync, settings.EnableSteamDeckSync);
            }
            processor = new MetadataProcessor(settings);
        }

        internal SteamDeckProtonDbProvider(
            MetadataRequestOptions options,
            SteamDeckProtonDbSettings settings,
            MetadataFetcher fetcher,
            Func<Game, int> appIdResolver = null)
        {
            this.options = options;
            this.settings = settings ?? new SteamDeckProtonDbSettings();
            this.fetcher = fetcher ?? throw new ArgumentNullException(nameof(fetcher));
            this.processor = new MetadataProcessor(this.settings);
            this.appIdResolver = appIdResolver;
        }

        // Override additional methods based on supported metadata fields.
        public override string GetDescription(GetMetadataFieldArgs args)
        {
            // Return null to preserve existing description; the plugin doesn't modify descriptions
            // Instead, metadata is provided via categories, tags, and links
            return null;
        }

        private int ResolveAppId(CancellationToken ct)
        {
            if (resolvedAppId.HasValue)
            {
                return resolvedAppId.Value;
            }

            ct.ThrowIfCancellationRequested();

            var logger = Playnite.SDK.LogManager.GetLogger();
            try
            {
                if (appIdResolver != null)
                {
                    resolvedAppId = appIdResolver(options?.GameData);
                }
                else if (plugin != null)
                {
                    using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        linkedCts.CancelAfter(TimeSpan.FromSeconds(10));
                        try
                        {
                            resolvedAppId = plugin.TryGetAppIdAsync(options?.GameData, linkedCts.Token).GetAwaiter().GetResult();
                        }
                        catch (OperationCanceledException) when (ct.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (OperationCanceledException)
                        {
                            resolvedAppId = 0;
                            logger.Debug($"ResolveAppId timed out for game '{options?.GameData?.Name}'");
                        }
                    }
                }
                else
                {
                    resolvedAppId = 0;
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                resolvedAppId = 0;
                logger.Debug($"ResolveAppId failed for game '{options?.GameData?.Name}': {ex.Message}");
            }

            return resolvedAppId ?? 0;
        }

        private FetchResult FetchData(int appId, CancellationToken ct)
        {
            if (cachedFetchResult != null && cachedFetchAppId == appId)
            {
                return cachedFetchResult;
            }

            ct.ThrowIfCancellationRequested();

            var logger = Playnite.SDK.LogManager.GetLogger();

            bool needProton = settings?.EnableProtonDbSync == true;
            bool needDeck = settings?.EnableSteamDeckSync == true;

            ProtonDbResult cachedProton = null;
            SteamDeckCompatibility cachedDeck = SteamDeckCompatibility.Unknown;

            bool hasProtonCached = !needProton || fetcher.TryGetCachedProtonDbSummary(appId, out cachedProton);
            bool hasDeckCached = !needDeck || fetcher.TryGetCachedDeckCompatibility(appId, out cachedDeck);

            FetchResult result;
            if (!hasProtonCached || !hasDeckCached)
            {
                logger.Debug($"Fetching fresh data for appId: {appId}");
                try
                {
                    using (var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                    {
                        linkedCts.CancelAfter(TimeSpan.FromSeconds(15));
                        result = fetcher.GetBothAsync(appId, linkedCts.Token).GetAwaiter().GetResult();
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (OperationCanceledException)
                {
                    logger.Debug($"Fetch timed out for appId {appId}");
                    result = new FetchResult
                    {
                        Deck = cachedDeck,
                        Proton = cachedProton,
                        ProtonFromCache = hasProtonCached,
                        DeckFromCache = hasDeckCached
                    };
                }
                catch (Exception ex)
                {
                    logger.Debug($"Fetch failed for appId {appId}: {ex.Message}");
                    result = new FetchResult
                    {
                        Deck = cachedDeck,
                        Proton = cachedProton,
                        ProtonFromCache = hasProtonCached,
                        DeckFromCache = hasDeckCached
                    };
                }
            }
            else
            {
                logger.Debug($"Using cached data for appId: {appId}");
                result = new FetchResult
                {
                    Deck = cachedDeck,
                    Proton = cachedProton,
                    ProtonFromCache = true,
                    DeckFromCache = true
                };
            }

            cachedFetchAppId = appId;
            cachedFetchResult = result;
            return result;
        }

        public override IEnumerable<Link> GetLinks(GetMetadataFieldArgs args)
        {
            if (settings?.EnableProtonDbLink != true)
            {
                return new List<Link>();
            }

            var ct = args?.CancelToken ?? CancellationToken.None;
            ct.ThrowIfCancellationRequested();

            var gameMeta = options?.GameData;
            var appId = ResolveAppId(ct);

            Playnite.SDK.LogManager.GetLogger().Debug($"GetLinks called for appId: {appId}");
            if (appId <= 0) return new List<Link>();

            try
            {
                var fetchResult = FetchData(appId, ct);
                var mapping = processor.Map(appId, fetchResult);
                var links = new List<Link>();

                if (!string.IsNullOrEmpty(mapping.ProtonDbUrl))
                {
                    // Avoid returning a duplicate link if it already exists on the game.
                    var hasExisting = gameMeta?.Links != null && gameMeta.Links.Any(l =>
                        string.Equals(l.Url, mapping.ProtonDbUrl, StringComparison.OrdinalIgnoreCase) ||
                        (string.Equals(l.Name, "ProtonDB", StringComparison.OrdinalIgnoreCase) && string.Equals(l.Url, mapping.ProtonDbUrl, StringComparison.OrdinalIgnoreCase))
                    );

                    if (!hasExisting)
                    {
                        links.Add(new Link("ProtonDB", mapping.ProtonDbUrl));
                    }
                }

                return links;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                Playnite.SDK.LogManager.GetLogger().Debug("GetLinks error: " + ex.Message);
            }

            return new List<Link>();
        }

        public override IEnumerable<MetadataProperty> GetTags(GetMetadataFieldArgs args)
        {
            if (settings?.EnableTags != true)
            {
                return new List<MetadataProperty>();
            }

            var ct = args?.CancelToken ?? CancellationToken.None;
            ct.ThrowIfCancellationRequested();

            var appId = ResolveAppId(ct);

            var logger = Playnite.SDK.LogManager.GetLogger();
            logger.Debug($"GetTags called for appId: {appId}");
            if (appId <= 0) return new List<MetadataProperty>();

            try
            {
                var fetchResult = FetchData(appId, ct);
                logger.Debug($"Fetched data - Deck: {fetchResult.Deck}, Proton: {fetchResult.Proton?.Tier}");
                var mapping = processor.Map(appId, fetchResult);
                logger.Debug($"Mapped tags: {string.Join(", ", mapping.Tags)}");
                
                return mapping.Tags.Select(t => new MetadataNameProperty(t)).ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Debug("GetTags error: " + ex.Message);
            }

            return new List<MetadataProperty>();
        }

        public override IEnumerable<MetadataProperty> GetFeatures(GetMetadataFieldArgs args)
        {
            if (settings?.EnableFeatures != true)
            {
                return new List<MetadataProperty>();
            }

            var ct = args?.CancelToken ?? CancellationToken.None;
            ct.ThrowIfCancellationRequested();

            var appId = ResolveAppId(ct);

            var logger = Playnite.SDK.LogManager.GetLogger();
            logger.Debug($"GetFeatures called for appId: {appId}");
            if (appId <= 0) return new List<MetadataProperty>();

            try
            {
                var fetchResult = FetchData(appId, ct);
                logger.Debug($"Fetched data - Deck: {fetchResult.Deck}, Proton: {fetchResult.Proton?.Tier}");
                var mapping = processor.Map(appId, fetchResult);
                logger.Debug($"Mapped features: {string.Join(", ", mapping.Features)}");
                
                return mapping.Features.Select(f => new MetadataNameProperty(f)).ToList();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Debug("GetFeatures error: " + ex.Message);
            }

            return new List<MetadataProperty>();
        }
    }

    // Lightweight skeletons for implementation planning and compilation.
    public class MetadataFetcher
    {
        private readonly IProtonDbClient protonClient;
        private readonly ISteamDeckSource deckSource;
        private readonly ICacheManager cacheManager;
        private readonly int cacheTtlMinutes;
        private readonly bool enableProtonDbSync;
        private readonly bool enableSteamDeckSync;
        private static readonly Playnite.SDK.ILogger logger = Playnite.SDK.LogManager.GetLogger();

        private struct CachedFetch<T>
        {
            public T Value;
            public bool FromCache;
            public bool Failed;
            public bool Skipped;
        }

        public MetadataFetcher(IProtonDbClient protonClient, ISteamDeckSource deckSource, ICacheManager cacheManager = null, int cacheTtlMinutes = 1440, bool enableProtonDbSync = true, bool enableSteamDeckSync = true)
        {
            this.protonClient = protonClient ?? throw new ArgumentNullException(nameof(protonClient));
            this.deckSource = deckSource ?? throw new ArgumentNullException(nameof(deckSource));
            this.cacheManager = cacheManager ?? new InMemoryCacheManager();
            this.cacheTtlMinutes = cacheTtlMinutes;
            this.enableProtonDbSync = enableProtonDbSync;
            this.enableSteamDeckSync = enableSteamDeckSync;
        }

        // v2: up to version 1.1.0, "proton_1" and "deck_1" could hold errors such as 403 as "no data"
        private static string GetProtonCacheKey(int appId) => $"proton_v2_{appId}";
        private static string GetDeckCacheKey(int appId) => $"deck_v2_{appId}";

        private async Task<CachedFetch<ProtonDbResult>> GetProtonDbSummaryInternalAsync(int appId, CancellationToken ct, bool forceRefresh = false)
        {
            ct.ThrowIfCancellationRequested();

            if (!enableProtonDbSync)
            {
                return new CachedFetch<ProtonDbResult> { Value = null, FromCache = true, Skipped = true };
            }

            var cacheKey = GetProtonCacheKey(appId);
            if (!forceRefresh && cacheManager.TryGetCached<ProtonDbResult>(cacheKey, cacheTtlMinutes, out var cached))
            {
                return new CachedFetch<ProtonDbResult> { Value = cached, FromCache = true };
            }

            try
            {
                var result = await protonClient.GetGameSummaryAsync(appId, ct).ConfigureAwait(false);
                if (result != null && !result.IsTransientFailure)
                {
                    try { cacheManager.SetCached(cacheKey, result); } catch (Exception ex) { logger.Debug("Cache set failed: " + ex.Message); }
                }
                return new CachedFetch<ProtonDbResult> { Value = result, FromCache = false, Failed = result == null || result.IsTransientFailure };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Debug("GetProtonDbSummaryAsync failed: " + ex.Message);
                return new CachedFetch<ProtonDbResult> { Value = null, FromCache = false, Failed = true };
            }
        }

        private async Task<CachedFetch<SteamDeckCompatibility>> GetSteamDeckCompatibilityInternalAsync(int appId, CancellationToken ct, bool forceRefresh = false)
        {
            ct.ThrowIfCancellationRequested();

            if (!enableSteamDeckSync)
            {
                return new CachedFetch<SteamDeckCompatibility> { Value = SteamDeckCompatibility.Unknown, FromCache = true, Skipped = true };
            }

            var cacheKey = GetDeckCacheKey(appId);
            if (!forceRefresh && cacheManager.TryGetCached<SteamDeckCompatibility>(cacheKey, cacheTtlMinutes, out var cached))
            {
                return new CachedFetch<SteamDeckCompatibility> { Value = cached, FromCache = true };
            }

            try
            {
                SteamDeckCompatibility compatibility;
                bool isTransientFailure = false;

                if (deckSource is ISteamDeckSourceWithStatus statusSource)
                {
                    var statusResult = await statusSource.GetCompatibilityWithStatusAsync(appId, ct).ConfigureAwait(false);
                    compatibility = statusResult?.Compatibility ?? SteamDeckCompatibility.Unknown;
                    isTransientFailure = statusResult == null || statusResult.IsTransientFailure;
                }
                else
                {
                    compatibility = await deckSource.GetCompatibilityAsync(appId, ct).ConfigureAwait(false);
                }

                if (!isTransientFailure)
                {
                    try { cacheManager.SetCached(cacheKey, compatibility); } catch (Exception ex) { logger.Debug("Cache set failed: " + ex.Message); }
                }

                return new CachedFetch<SteamDeckCompatibility> { Value = compatibility, FromCache = false, Failed = isTransientFailure };
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Debug("GetSteamDeckCompatibilityAsync failed: " + ex.Message);
                return new CachedFetch<SteamDeckCompatibility> { Value = SteamDeckCompatibility.Unknown, FromCache = false, Failed = true };
            }
        }

        public async Task<ProtonDbResult> GetProtonDbSummaryAsync(int appId, CancellationToken ct = default)
        {
            var fetched = await GetProtonDbSummaryInternalAsync(appId, ct).ConfigureAwait(false);
            return fetched.Value;
        }

        public async Task<SteamDeckCompatibility> GetSteamDeckCompatibilityAsync(int appId, CancellationToken ct = default)
        {
            var fetched = await GetSteamDeckCompatibilityInternalAsync(appId, ct).ConfigureAwait(false);
            return fetched.Value;
        }

        public bool TryGetCachedProtonDbSummary(int appId, out ProtonDbResult cached)
        {
            cached = null;
            if (!enableProtonDbSync)
            {
                return false;
            }
            var cacheKey = GetProtonCacheKey(appId);
            return cacheManager.TryGetCached<ProtonDbResult>(cacheKey, cacheTtlMinutes, out cached);
        }

        public bool TryGetCachedDeckCompatibility(int appId, out SteamDeckCompatibility cached)
        {
            cached = SteamDeckCompatibility.Unknown;
            if (!enableSteamDeckSync)
            {
                return false;
            }

            var cacheKey = GetDeckCacheKey(appId);
            return cacheManager.TryGetCached<SteamDeckCompatibility>(cacheKey, cacheTtlMinutes, out cached);
        }

        public Task<FetchResult> GetBothAsync(int appId, CancellationToken ct = default)
        {
            return GetBothAsync(appId, false, ct);
        }

        /// <param name="forceRefresh">Skips cached answers. New answers are still cached.</param>
        public async Task<FetchResult> GetBothAsync(int appId, bool forceRefresh, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();

            var protonTask = GetProtonDbSummaryInternalAsync(appId, ct, forceRefresh);
            var deckTask = GetSteamDeckCompatibilityInternalAsync(appId, ct, forceRefresh);
            await Task.WhenAll(protonTask, deckTask).ConfigureAwait(false);

            var protonFetched = protonTask.Result;
            var deckFetched = deckTask.Result;
            return new FetchResult
            {
                Deck = deckFetched.Value,
                Proton = protonFetched.Value,
                ProtonFromCache = protonFetched.FromCache,
                DeckFromCache = deckFetched.FromCache,
                ProtonFailed = protonFetched.Failed,
                DeckFailed = deckFetched.Failed,
                ProtonSkipped = protonFetched.Skipped,
                DeckSkipped = deckFetched.Skipped
            };
        }
    }

    public class FetchResult
    {
        public SteamDeckCompatibility Deck { get; set; }
        public ProtonDbResult Proton { get; set; }
        public bool ProtonFromCache { get; set; }
        public bool DeckFromCache { get; set; }
        internal bool ProtonFailed { get; set; }
        internal bool DeckFailed { get; set; }

        /// <summary>The source is turned off, so there was no lookup.</summary>
        internal bool ProtonSkipped { get; set; }
        internal bool DeckSkipped { get; set; }

        /// <summary>Null without an answer. Unknown means the source has no rating for the game.</summary>
        internal ProtonDbTier? ProtonAnswer => ProtonSkipped || ProtonFailed ? (ProtonDbTier?)null : Proton?.Tier ?? ProtonDbTier.Unknown;
        internal SteamDeckCompatibility? DeckAnswer => DeckSkipped || DeckFailed ? (SteamDeckCompatibility?)null : Deck;
        public bool IsFullyCached => ProtonFromCache && DeckFromCache;
    }

    public class MetadataProcessor
    {
        private readonly SteamDeckProtonDbSettings settings;

        public MetadataProcessor(SteamDeckProtonDbSettings settings = null)
        {
            this.settings = settings ?? new SteamDeckProtonDbSettings();
        }

        /// <param name="keepSkipped">Keep a game's existing ratings from sources that are turned off.</param>
        internal MappingResult Map(int appId, FetchResult fetched, bool keepSkipped = false)
        {
            var result = Map(appId, fetched.Deck, fetched.Proton);
            result.ProtonDbUnavailable = fetched.ProtonFailed || (keepSkipped && fetched.ProtonSkipped);
            result.SteamDeckUnavailable = fetched.DeckFailed || (keepSkipped && fetched.DeckSkipped);
            return result;
        }

        public MappingResult Map(int appId, SteamDeckCompatibility deck, ProtonDbResult proton)
        {
            var result = new MappingResult
            {
                ProtonDbPage = ProtonDbUrls.GetAppPage(appId),
                ProtonDbUnavailable = proton?.IsTransientFailure == true
            };

            // Map Steam Deck compatibility to tags/features (categories removed)
            switch (deck)
            {
                case SteamDeckCompatibility.Verified:
                    var verifiedTag = settings.SteamDeckTagPrefix + settings.SteamDeckVerifiedTag;
                    if (!result.Tags.Contains(verifiedTag))
                        result.Tags.Add(verifiedTag);
                    var verifiedFeature = settings.SteamDeckVerifiedFeature;
                    if (!result.Features.Contains(verifiedFeature))
                        result.Features.Add(verifiedFeature);
                    break;

                case SteamDeckCompatibility.Playable:
                    var playableTag = settings.SteamDeckTagPrefix + settings.SteamDeckPlayableTag;
                    if (!result.Tags.Contains(playableTag))
                        result.Tags.Add(playableTag);
                    var playableFeature = settings.SteamDeckPlayableFeature;
                    if (!result.Features.Contains(playableFeature))
                        result.Features.Add(playableFeature);
                    break;

                case SteamDeckCompatibility.Unsupported:
                    var unsupportedTag = settings.SteamDeckTagPrefix + settings.SteamDeckUnsupportedTag;
                    if (!result.Tags.Contains(unsupportedTag))
                        result.Tags.Add(unsupportedTag);
                    var unsupportedFeature = settings.SteamDeckUnsupportedFeature;
                    if (!result.Features.Contains(unsupportedFeature))
                        result.Features.Add(unsupportedFeature);
                    break;

                case SteamDeckCompatibility.Unknown:
                default:
                    break;
            }

            // Map ProtonDB tier to tags/features (categories removed)
            var tier = proton?.Tier ?? ProtonDbTier.Unknown;
            if (tier != ProtonDbTier.Unknown)
            {
                var tierName = GetProtonDbTierName(tier);
                var tierTag = $"{settings.ProtonDbTagPrefix}{tierName.ToLowerInvariant()}";
                if (!result.Tags.Contains(tierTag))
                    result.Tags.Add(tierTag);
                var tierFeature = $"{settings.ProtonDbFeaturePrefix}{tierName}";
                if (!result.Features.Contains(tierFeature))
                    result.Features.Add(tierFeature);
                // Checked here too, because entries cached by older versions can hold any link
                result.ProtonDbUrl = ProtonDbUrls.GetSafeLink(proton?.Url, appId);
            }

            return result;
        }

        private string GetProtonDbTierName(ProtonDbTier tier)
        {
            switch (tier)
            {
                case ProtonDbTier.Platinum:
                    return settings.ProtonDbPlatinumRating;
                case ProtonDbTier.Gold:
                    return settings.ProtonDbGoldRating;
                case ProtonDbTier.Silver:
                    return settings.ProtonDbSilverRating;
                case ProtonDbTier.Bronze:
                    return settings.ProtonDbBronzeRating;
                case ProtonDbTier.Plausible:
                    return settings.ProtonDbPlausibleRating;
                case ProtonDbTier.Borked:
                    return settings.ProtonDbBorkedRating;
                case ProtonDbTier.Native:
                    return settings.ProtonDbNativeRating;
                default:
                    return tier.ToString();
            }
        }
    }

    internal interface IMetadataDatabaseAdapter
    {
        IEnumerable<Tag> GetTags();
        void AddTag(Tag tag);
        IEnumerable<GameFeature> GetFeatures();
        void AddFeature(GameFeature feature);
    }

    public class MetadataUpdater
    {
        private sealed class PlayniteDatabaseAdapter : IMetadataDatabaseAdapter
        {
            private readonly SteamDeckProtonDb plugin;

            public PlayniteDatabaseAdapter(SteamDeckProtonDb plugin)
            {
                this.plugin = plugin;
            }

            public IEnumerable<Tag> GetTags()
            {
                return plugin?.PlayniteApi?.Database?.Tags;
            }

            public void AddTag(Tag tag)
            {
                if (tag == null)
                {
                    return;
                }

                plugin?.PlayniteApi?.Database?.Tags?.Add(tag);
            }

            public IEnumerable<GameFeature> GetFeatures()
            {
                return plugin?.PlayniteApi?.Database?.Features;
            }

            public void AddFeature(GameFeature feature)
            {
                if (feature == null)
                {
                    return;
                }

                plugin?.PlayniteApi?.Database?.Features?.Add(feature);
            }
        }

        private readonly IMetadataDatabaseAdapter database;
        private readonly SteamDeckProtonDbSettings settings;
        private static readonly Playnite.SDK.ILogger logger = Playnite.SDK.LogManager.GetLogger();
        private Dictionary<Guid, Tag> tagsById;
        private Dictionary<string, Tag> tagsByName;
        private bool hasTagDatabase;
        private Dictionary<Guid, GameFeature> featuresById;
        private Dictionary<string, GameFeature> featuresByName;
        private bool hasFeatureDatabase;

        public MetadataUpdater(SteamDeckProtonDb plugin, SteamDeckProtonDbSettings settings = null)
            : this(new PlayniteDatabaseAdapter(plugin), settings)
        {
        }

        internal MetadataUpdater(IMetadataDatabaseAdapter database, SteamDeckProtonDbSettings settings = null)
        {
            this.database = database;
            this.settings = settings;
        }

        private void EnsureTagLookups()
        {
            if (tagsById != null && tagsByName != null)
            {
                return;
            }

            tagsById = new Dictionary<Guid, Tag>();
            tagsByName = new Dictionary<string, Tag>(StringComparer.OrdinalIgnoreCase);

            var dbTags = database?.GetTags();
            if (dbTags == null)
            {
                hasTagDatabase = false;
                return;
            }

            hasTagDatabase = true;

            foreach (var tag in dbTags)
            {
                if (tag == null)
                {
                    continue;
                }

                if (!tagsById.ContainsKey(tag.Id))
                {
                    tagsById[tag.Id] = tag;
                }

                if (!string.IsNullOrEmpty(tag.Name) && !tagsByName.ContainsKey(tag.Name))
                {
                    tagsByName[tag.Name] = tag;
                }
            }
        }

        private void EnsureFeatureLookups()
        {
            if (featuresById != null && featuresByName != null)
            {
                return;
            }

            featuresById = new Dictionary<Guid, GameFeature>();
            featuresByName = new Dictionary<string, GameFeature>(StringComparer.OrdinalIgnoreCase);

            var dbFeatures = database?.GetFeatures();
            if (dbFeatures == null)
            {
                hasFeatureDatabase = false;
                return;
            }

            hasFeatureDatabase = true;

            foreach (var feature in dbFeatures)
            {
                if (feature == null)
                {
                    continue;
                }

                if (!featuresById.ContainsKey(feature.Id))
                {
                    featuresById[feature.Id] = feature;
                }

                if (!string.IsNullOrEmpty(feature.Name) && !featuresByName.ContainsKey(feature.Name))
                {
                    featuresByName[feature.Name] = feature;
                }
            }
        }

        public bool Apply(Game game, MappingResult result, bool dryRun = false)
        {
            // Applies the latest mapping to a Playnite game:
            // 1) Optionally removes stale plugin-owned tags/features that are no longer desired.
            // 2) Adds the mapped Steam Deck/ProtonDB tags, features, and ProtonDB link when enabled.
            //    User-created metadata is left untouched; only this plugin's prefixes are managed.
            if (game == null || result == null)
            {
                return false;
            }

            logger.Debug($"Apply called for game '{game.Name}' - Tags enabled: {settings?.EnableTags}, Features enabled: {settings?.EnableFeatures}");
            logger.Debug($"MappingResult has {result.Tags?.Count ?? 0} tags and {result.Features?.Count ?? 0} features");

            if (dryRun)
            {
                // Log what would be done without modifying the game.
                System.Diagnostics.Debug.WriteLine($"[DRY RUN] Would add tags: {string.Join(", ", result.Tags ?? Enumerable.Empty<string>())}");
                System.Diagnostics.Debug.WriteLine($"[DRY RUN] Would add features: {string.Join(", ", result.Features ?? Enumerable.Empty<string>())}");
                if (!string.IsNullOrEmpty(result.ProtonDbUrl))
                {
                    System.Diagnostics.Debug.WriteLine($"[DRY RUN] Would add link to: {result.ProtonDbUrl}");
                }
                return false;
            }

            bool changed = false;
            var desiredTags = result.Tags ?? new List<string>();
            var desiredFeatures = result.Features ?? new List<string>();

            if (settings?.EnableTags == true)
            {
                // Edited on a copy and assigned once. Theme badges redraw when the property is assigned,
                // so they must not see the old rating removed before the new one is there.
                var tagsChanged = false;
                var edited = new Game { TagIds = game.TagIds?.ToList() };
                EnsureTagLookups();

                // Remove only plugin-owned tags (steamdeck:/protondb:) that are no longer desired; keep user tags intact
                if (MetadataUpdaterHelpers.RemovePluginTags(edited, tagsById, desiredTags, settings, keepProtonDb: result.ProtonDbUnavailable, keepSteamDeck: result.SteamDeckUnavailable))
                {
                    tagsChanged = true;
                }

                if (desiredTags.Count > 0)
                {
                    logger.Debug($"Adding tags - game.Tags is null: {edited.TagIds == null}");
                    if (hasTagDatabase && database != null)
                    {
                        foreach (var tagName in desiredTags)
                        {
                            if (string.IsNullOrWhiteSpace(tagName))
                            {
                                continue;
                            }

                            // Find or create the tag (case-insensitive).
                            if (!tagsByName.TryGetValue(tagName, out var tag))
                            {
                                tag = new Tag { Name = tagName };
                                if (tag.Id == Guid.Empty)
                                {
                                    tag.Id = Guid.NewGuid();
                                }
                                database.AddTag(tag);
                                tagsById[tag.Id] = tag;
                                tagsByName[tag.Name] = tag;
                            }

                            // Add to game if not already present.
                            if (edited.TagIds == null || !edited.TagIds.Contains(tag.Id))
                            {
                                if (edited.TagIds == null) edited.TagIds = new List<Guid>();
                                edited.TagIds.Add(tag.Id);
                                tagsChanged = true;
                                logger.Debug($"Added tag '{tagName}' to game");
                            }
                        }
                    }
                }

                if (tagsChanged)
                {
                    game.TagIds = edited.TagIds;
                    changed = true;
                }
            }
            else if (desiredTags.Count > 0)
            {
                logger.Debug($"Skipping {desiredTags.Count} tags - not enabled in settings");
            }

            if (settings?.EnableFeatures == true)
            {
                var featuresChanged = false;
                var edited = new Game { FeatureIds = game.FeatureIds?.ToList() };
                EnsureFeatureLookups();

                // Remove only plugin-owned features (Steamdeck*/Protondb*) that are no longer desired; keep user features intact
                if (MetadataUpdaterHelpers.RemovePluginFeatures(edited, featuresById, desiredFeatures, settings, keepProtonDb: result.ProtonDbUnavailable, keepSteamDeck: result.SteamDeckUnavailable))
                {
                    featuresChanged = true;
                }

                if (desiredFeatures.Count > 0)
                {
                    logger.Debug($"Adding features - edited.FeatureIds is null: {edited.FeatureIds == null}");
                    if (hasFeatureDatabase && database != null)
                    {
                        foreach (var featureName in desiredFeatures)
                        {
                            if (string.IsNullOrWhiteSpace(featureName))
                            {
                                continue;
                            }

                            // Find or create the feature (case-insensitive).
                            if (!featuresByName.TryGetValue(featureName, out var feature))
                            {
                                feature = new GameFeature { Name = featureName };
                                if (feature.Id == Guid.Empty)
                                {
                                    feature.Id = Guid.NewGuid();
                                }
                                database.AddFeature(feature);
                                featuresById[feature.Id] = feature;
                                featuresByName[feature.Name] = feature;
                            }

                            // Add to game if not already present.
                            if (edited.FeatureIds == null || !edited.FeatureIds.Contains(feature.Id))
                            {
                                if (edited.FeatureIds == null) edited.FeatureIds = new List<Guid>();
                                edited.FeatureIds.Add(feature.Id);
                                featuresChanged = true;
                                logger.Debug($"Added feature '{featureName}' to game");
                            }
                        }
                    }
                }

                if (featuresChanged)
                {
                    game.FeatureIds = edited.FeatureIds;
                    changed = true;
                }
            }
            else if (desiredFeatures.Count > 0)
            {
                logger.Debug($"Skipping {desiredFeatures.Count} features - not enabled in settings");
            }

            if (settings?.EnableProtonDbLink == true && MetadataUpdaterHelpers.ReplaceUnsafeProtonDbLinks(game, result))
            {
                changed = true;
            }

            // Add link to ProtonDB if available.
            if (!string.IsNullOrEmpty(result.ProtonDbUrl))
            {
                // Check if ProtonDB link should be added based on settings
                if (settings?.EnableProtonDbLink != true)
                {
                    logger.Debug("Skipping ProtonDB link - not enabled in settings");
                    return changed;
                }

                // Avoid duplicate ProtonDB links (case-insensitive).
                var hasExistingLink = game.Links != null && game.Links.Any(l =>
                    l != null &&
                    (string.Equals(l.Url, result.ProtonDbUrl, StringComparison.OrdinalIgnoreCase) ||
                     (string.Equals(l.Name, "ProtonDB", StringComparison.OrdinalIgnoreCase) &&
                      string.Equals(l.Url, result.ProtonDbUrl, StringComparison.OrdinalIgnoreCase))));

                if (!hasExistingLink)
                {
                    if (game.Links == null) game.Links = new System.Collections.ObjectModel.ObservableCollection<Link>();
                    game.Links.Add(new Link("ProtonDB", result.ProtonDbUrl));
                    changed = true;
                    logger.Debug($"Added ProtonDB link to game");
                }
            }

            return changed;
        }
    }

    internal static class MetadataUpdaterHelpers
    {
        internal static bool RemovePluginTags(Game game, IEnumerable<Tag> allTags, IEnumerable<string> desiredTags, SteamDeckProtonDbSettings settings)
        {
            if (game?.TagIds == null || !game.TagIds.Any() || allTags == null)
            {
                return false;
            }

            var tagLookup = new Dictionary<Guid, Tag>();
            foreach (var tag in allTags)
            {
                if (tag != null && !tagLookup.ContainsKey(tag.Id))
                {
                    tagLookup[tag.Id] = tag;
                }
            }

            return RemovePluginTags(game, tagLookup, desiredTags, settings);
        }

        internal static bool RemovePluginTags(Game game, IDictionary<Guid, Tag> tagLookup, IEnumerable<string> desiredTags, SteamDeckProtonDbSettings settings, bool keepProtonDb = false, bool keepSteamDeck = false)
        {
            if (game?.TagIds == null || !game.TagIds.Any() || tagLookup == null || tagLookup.Count == 0)
            {
                return false;
            }

            var desired = new HashSet<string>(desiredTags ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var removal = new HashSet<Guid>();

            foreach (var tagId in game.TagIds)
            {
                if (!tagLookup.TryGetValue(tagId, out var tag) || string.IsNullOrEmpty(tag.Name))
                {
                    continue;
                }

                if ((keepProtonDb && HasPrefix(tag.Name, settings?.ProtonDbTagPrefix ?? "protondb:"))
                    || (keepSteamDeck && HasPrefix(tag.Name, settings?.SteamDeckTagPrefix ?? "steamdeck:")))
                {
                    continue;
                }

                // Only strip plugin tags when they don't appear in the freshly computed desired set
                if (IsPluginTag(tag, settings) && !desired.Contains(tag.Name))
                {
                    removal.Add(tagId);
                }
            }

            if (removal.Count > 0)
            {
                game.TagIds = game.TagIds.Where(id => !removal.Contains(id)).ToList();
                return true;
            }

            return false;
        }

        internal static bool IsProtonDbLink(Link link)
        {
            return string.Equals(link?.Name, "ProtonDB", StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Older versions saved whatever link the API returned. Works without a rating too,
        /// because the unsafe link stays clickable either way.
        /// </summary>
        internal static bool ReplaceUnsafeProtonDbLinks(Game game, MappingResult result)
        {
            var unsafeLinks = game.Links?.Where(l => IsProtonDbLink(l) && !ProtonDbUrls.IsSafeLink(l.Url)).ToList();
            var url = result.ProtonDbUrl ?? result.ProtonDbPage;
            if (unsafeLinks == null || unsafeLinks.Count == 0 || string.IsNullOrEmpty(url))
            {
                return false;
            }

            foreach (var link in unsafeLinks)
            {
                game.Links.Remove(link);
            }

            if (!game.Links.Any(l => string.Equals(l?.Url, url, StringComparison.OrdinalIgnoreCase)))
            {
                game.Links.Add(new Link("ProtonDB", url));
            }

            return true;
        }

        private static bool HasPrefix(string name, string prefix)
        {
            return !string.IsNullOrWhiteSpace(prefix) && name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsPluginTag(Tag tag, SteamDeckProtonDbSettings settings)
        {
            if (tag == null || string.IsNullOrEmpty(tag.Name))
            {
                return false;
            }

            var prefixes = new[]
            {
                settings?.SteamDeckTagPrefix ?? "steamdeck:",
                settings?.ProtonDbTagPrefix ?? "protondb:"
            }
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .ToList();

            if (!prefixes.Any())
            {
                return false; // No prefixes configured means we should not treat any tag as plugin-owned
            }

            return prefixes.Any(p => tag.Name.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        internal static bool RemovePluginFeatures(Game game, IEnumerable<GameFeature> allFeatures, IEnumerable<string> desiredFeatures, SteamDeckProtonDbSettings settings)
        {
            if (game?.FeatureIds == null || !game.FeatureIds.Any() || allFeatures == null)
            {
                return false;
            }

            var featureLookup = new Dictionary<Guid, GameFeature>();
            foreach (var feature in allFeatures)
            {
                if (feature != null && !featureLookup.ContainsKey(feature.Id))
                {
                    featureLookup[feature.Id] = feature;
                }
            }

            return RemovePluginFeatures(game, featureLookup, desiredFeatures, settings);
        }

        internal static bool RemovePluginFeatures(Game game, IDictionary<Guid, GameFeature> featureLookup, IEnumerable<string> desiredFeatures, SteamDeckProtonDbSettings settings, bool keepProtonDb = false, bool keepSteamDeck = false)
        {
            if (game?.FeatureIds == null || !game.FeatureIds.Any() || featureLookup == null || featureLookup.Count == 0)
            {
                return false;
            }

            var desired = new HashSet<string>(desiredFeatures ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var removal = new HashSet<Guid>();

            foreach (var featureId in game.FeatureIds)
            {
                if (!featureLookup.TryGetValue(featureId, out var feature) || string.IsNullOrEmpty(feature.Name))
                {
                    continue;
                }

                // Steam Deck first: its features have exact names, which may start with the ProtonDB prefix
                if (IsSteamDeckFeature(feature, settings) ? keepSteamDeck : keepProtonDb)
                {
                    continue;
                }

                // Only strip plugin features when they don't appear in the freshly computed desired set
                if (IsPluginFeature(feature, settings) && !desired.Contains(feature.Name))
                {
                    removal.Add(featureId);
                }
            }

            if (removal.Count > 0)
            {
                game.FeatureIds = game.FeatureIds.Where(id => !removal.Contains(id)).ToList();
                return true;
            }

            return false;
        }

        internal static bool IsPluginFeature(GameFeature feature, SteamDeckProtonDbSettings settings)
        {
            if (feature == null || string.IsNullOrEmpty(feature.Name))
            {
                return false;
            }

            return IsSteamDeckFeature(feature, settings) || HasPrefix(feature.Name, settings?.ProtonDbFeaturePrefix ?? "Protondb ");
        }

        private static bool IsSteamDeckFeature(GameFeature feature, SteamDeckProtonDbSettings settings)
        {
            var deckFeatures = new[]
            {
                settings?.SteamDeckVerifiedFeature ?? "Steamdeck Verified",
                settings?.SteamDeckPlayableFeature ?? "Steamdeck Playable",
                settings?.SteamDeckUnsupportedFeature ?? "Steamdeck Unsupported"
            }
            .Where(df => !string.IsNullOrWhiteSpace(df));

            return deckFeatures.Any(df => feature.Name.Equals(df, StringComparison.OrdinalIgnoreCase));
        }
    }

    public enum SteamDeckCompatibility
    {
        Unknown,
        Verified,
        Playable,
        Unsupported
    }

    public enum ProtonDbTier
    {
        Unknown = 0,
        Platinum = 1,
        Gold = 2,
        Silver = 3,
        Bronze = 4,
        Plausible = 5,
        Borked = 6,
        Native = 7
    }

    public class ProtonDbResult
    {
        public ProtonDbTier Tier { get; set; } = ProtonDbTier.Unknown;
        public string Url { get; set; }
        internal bool IsTransientFailure { get; set; }
    }

    public class MappingResult
    {
        public List<string> Tags { get; set; } = new List<string>();
        public List<string> Features { get; set; } = new List<string>();
        public string ProtonDbUrl { get; set; }

        /// <summary>The ProtonDB lookup failed, so a missing rating does not mean the game has none.</summary>
        internal bool ProtonDbUnavailable { get; set; }

        /// <summary>The same for Steam Deck compatibility.</summary>
        internal bool SteamDeckUnavailable { get; set; }

        /// <summary>The game's standard ProtonDB page, set even when it has no rating.</summary>
        internal string ProtonDbPage { get; set; }
    }
}