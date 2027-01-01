using System;
using System.Net.Http;
using System.Runtime.Serialization.Json;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml;
using System.Xml.Linq;

namespace SteamDeckProtonDb
{
    public class SteamDeckFetchResult
    {
        public SteamDeckCompatibility Compatibility { get; set; } = SteamDeckCompatibility.Unknown;
        public bool IsTransientFailure { get; set; }
    }

    public interface ISteamDeckSource
    {
        Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, CancellationToken ct = default);
    }

    public interface ISteamDeckSourceWithStatus : ISteamDeckSource
    {
        Task<SteamDeckFetchResult> GetCompatibilityWithStatusAsync(int appId, CancellationToken ct = default);
    }

    // Attempts to query the Steam store REST API for Steam Deck compatibility information.
    // This is best-effort: Steam does not always expose Deck compatibility; the adapter searches
    // for common Deck-related tokens in the JSON payload and returns a conservative result.
    public class LocalSteamDeckSource : ISteamDeckSourceWithStatus
    {
        private static readonly Lazy<HttpClient> sharedClient = new Lazy<HttpClient>(SafeHttp.CreateClient);
        private readonly HttpClient http;
        private readonly IRateLimiterService rateLimiterService;
        private static readonly Playnite.SDK.ILogger logger = Playnite.SDK.LogManager.GetLogger();

        public LocalSteamDeckSource(HttpClient client = null, IRateLimiterService rateLimiterService = null)
        {
            http = client ?? sharedClient.Value;
            this.rateLimiterService = rateLimiterService ?? new RateLimiterService();
        }

        public async Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, CancellationToken ct = default)
        {
            var result = await GetCompatibilityWithStatusAsync(appId, ct).ConfigureAwait(false);
            return result.Compatibility;
        }

        public async Task<SteamDeckFetchResult> GetCompatibilityWithStatusAsync(int appId, CancellationToken ct = default)
        {
            if (appId <= 0)
            {
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = false };
            }

            // Use the more reliable ajaxgetdeckappcompatibilityreport endpoint
            var url = $"https://store.steampowered.com/saleaction/ajaxgetdeckappcompatibilityreport?nAppID={appId}&l=en&cc=US";
            logger.Debug($"Steam Deck API call for appId {appId}: {url}");
            try
            {
                using (var resp = await rateLimiterService.ExecuteSteamStoreAsync(
                    async token => await SafeHttp.GetAsync(http, new Uri(url), token).ConfigureAwait(false),
                    ct).ConfigureAwait(false))
                {
                    logger.Debug($"Steam Deck API response for appId {appId}: {resp.StatusCode}");
                    if (!resp.IsSuccessStatusCode)
                    {
                        if (SafeHttp.IsNotFound(resp))
                        {
                            logger.Debug($"Steam has no data for appId {appId} ({resp.StatusCode})");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = false };
                        }

                        logger.Debug($"Steam API returned error {resp.StatusCode} for appId {appId}");
                        return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
                    }

                    var body = await resp.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (string.IsNullOrWhiteSpace(body))
                    {
                        logger.Debug($"Steam API returned empty body for appId {appId}");
                        return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
                    }

                    return ParseSteamDeckCompatibility(body, appId);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                logger.Debug($"Steam API call cancelled for appId {appId}");
                throw;
            }
            catch (Polly.CircuitBreaker.BrokenCircuitException)
            {
                logger.Debug($"Steam API circuit breaker open - service temporarily unavailable for appId {appId}");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
            catch (Polly.Timeout.TimeoutRejectedException)
            {
                logger.Debug($"Steam API request timeout for appId {appId}");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
            catch (UnsafeResponseException ex)
            {
                logger.Warn($"Steam Deck response for appId {appId} was not used: {ex.Message}");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
            catch (Exception ex)
            {
                logger.Debug($"GetCompatibilityWithStatusAsync unexpected error: {ex.Message}");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
        }

        private static SteamDeckFetchResult ParseSteamDeckCompatibility(string body, int appId)
        {
            if (string.IsNullOrWhiteSpace(body))
            {
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }

            try
            {
                // Parse the JSON response from ajaxgetdeckappcompatibilityreport
                // Expected structure: { "success": 1, "results": { "resolved_category": 3 } }
                // resolved_category values: 3 = Verified, 2 = Playable, 1 = Unsupported, 0 = Unknown
                // Other success codes are errors, such as 2 for failed or 10 for busy
                XElement root;
                using (var reader = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(body), XmlDictionaryReaderQuotas.Max))
                {
                    root = XElement.Load(reader);
                }

                var succeeded = root.Element("success")?.Value == "1";
                var results = root.Element("results");
                if (succeeded && int.TryParse(results?.Element("resolved_category")?.Value, out int category))
                {
                    switch (category)
                    {
                        case 3:
                            logger.Debug($"Steam Deck compatibility for appId {appId}: Verified (category=3)");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Verified, IsTransientFailure = false };
                        case 2:
                            logger.Debug($"Steam Deck compatibility for appId {appId}: Playable (category=2)");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Playable, IsTransientFailure = false };
                        case 1:
                            logger.Debug($"Steam Deck compatibility for appId {appId}: Unsupported (category=1)");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unsupported, IsTransientFailure = false };
                        case 0:
                            logger.Debug($"Steam Deck compatibility for appId {appId}: Unknown (category=0)");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = false };
                        default:
                            logger.Debug($"Steam Deck compatibility for appId {appId}: Unknown category value {category}");
                            return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = false };
                    }
                }

                // success=1 without results, or with an empty list: Steam has no report for this app.
                // Common for tools, and for apps that are not in the store.
                var isEmptyList = results?.Attribute("type")?.Value == "array" && !results.HasElements;
                if (succeeded && (results == null || isEmptyList))
                {
                    logger.Debug($"Steam Deck compatibility for appId {appId}: Unknown (no results in response)");
                    return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = false };
                }

                logger.Debug($"Steam Deck compatibility for appId {appId}: Unknown (unable to parse response)");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
            catch (Exception ex)
            {
                logger.Debug($"ParseSteamDeckCompatibility error for appId {appId}: {ex.Message}");
                return new SteamDeckFetchResult { Compatibility = SteamDeckCompatibility.Unknown, IsTransientFailure = true };
            }
        }
    }

    // Placeholder web-based adapter — returns Unknown by default.
    public class WebSteamDeckSource : ISteamDeckSource
    {
        public Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, CancellationToken ct = default)
        {
            return Task.FromResult(SteamDeckCompatibility.Unknown);
        }
    }
}
