using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.Serialization;
using System.Runtime.Serialization.Json;
using System.Threading;
using System.Threading.Tasks;

namespace SteamDeckProtonDb
{
    [DataContract]
    internal class RefreshRecord
    {
        [DataMember] public Guid GameId { get; set; }

        /// <summary>When each source last answered (UTC). Separate, because either one can be off or fail.</summary>
        [DataMember] public DateTime? DeckChecked { get; set; }
        [DataMember] public DateTime? ProtonChecked { get; set; }

        /// <summary>When a lookup was last tried, even if it failed (UTC).</summary>
        [DataMember] public DateTime? LastAttempt { get; set; }

        /// <summary>Failed automatic lookups since the last one that worked.</summary>
        [DataMember] public int Failures { get; set; }

        /// <summary>Null if never looked up. Unknown means the source had no rating.</summary>
        [DataMember] public SteamDeckCompatibility? Deck { get; set; }
        [DataMember] public ProtonDbTier? Proton { get; set; }

        /// <summary>Counts recorded results, to notice one that arrived during a lookup. Not saved.</summary>
        public int Revision { get; set; }

        /// <summary>Failures was set back to 0 since the history was read. Not saved.</summary>
        public bool FailuresReset { get; set; }

        public void ResetFailures()
        {
            Failures = 0;
            FailuresReset = true;
        }
    }

    [DataContract]
    internal class RefreshState
    {
        [DataMember] public string QuotaDay { get; set; }
        [DataMember] public int QuotaUsed { get; set; }
        [DataMember] public List<RefreshRecord> Records { get; set; }
    }

    /// <summary>
    /// Remembers when each game was checked and how many automatic refreshes ran today.
    /// Kept apart from the cache, which deletes expired entries, and from the settings,
    /// which the user can be editing while a refresh runs.
    /// </summary>
    internal class RefreshTracker
    {
        // Days to wait after one failure, two in a row, and so on. Some games never work, so the last one
        // is longer than the usual refresh interval.
        private static readonly int[] RetryDays = { 1, 7, 14, 30, 60 };

        // Taken off each wait, so a game is ready even if that day's refresh starts a bit earlier
        private static readonly TimeSpan RetrySlack = TimeSpan.FromHours(4);
        internal const int MaxIntervalDays = 3650;

        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly object lockObj = new object();
        private readonly string filePath;
        private readonly Func<DateTime> utcNow;
        private readonly Dictionary<Guid, RefreshRecord> records = new Dictionary<Guid, RefreshRecord>();
        private string quotaDay;
        private int quotaUsed;
        private bool isLoaded;

        /// <param name="filePath">Null keeps the state in memory only.</param>
        public RefreshTracker(string filePath, Func<DateTime> utcNow = null)
        {
            this.filePath = filePath;
            this.utcNow = utcNow ?? (() => DateTime.UtcNow);
            Load();
        }

        /// <summary>
        /// Call before trusting the daily count or the due games: until the saved history is read,
        /// nothing looks used up or checked.
        /// </summary>
        /// <returns>False if the file is still in use by another program.</returns>
        public bool EnsureLoaded()
        {
            lock (lockObj)
            {
                if (!isLoaded)
                {
                    Load();
                }

                return isLoaded;
            }
        }

        public int GetRevision(Guid gameId)
        {
            lock (lockObj)
            {
                return Find(gameId)?.Revision ?? 0;
            }
        }

        public bool IsTracked(Guid gameId)
        {
            lock (lockObj)
            {
                return records.ContainsKey(gameId);
            }
        }

        public int GetRemainingToday(int dailyLimit)
        {
            lock (lockObj)
            {
                return Math.Max(0, dailyLimit - (quotaDay == Today() ? quotaUsed : 0));
            }
        }

        /// <summary>Counts one automatic refresh. Saved before the lookup, so closing Playnite does not reset the limit.</summary>
        /// <returns>False if the count could not be saved. Nothing may be looked up then.</returns>
        public bool BeginAutomaticRefresh(Guid gameId)
        {
            lock (lockObj)
            {
                var today = Today();
                if (quotaDay != today)
                {
                    quotaDay = today;
                    quotaUsed = 0;
                }

                quotaUsed++;
                var record = GetOrAdd(gameId);
                var previousAttempt = record.LastAttempt;
                record.LastAttempt = utcNow();
                if (Save())
                {
                    return true;
                }

                quotaUsed--;
                record.LastAttempt = previousAttempt;
                return false;
            }
        }

        /// <summary>Sources that failed or are off keep their previous rating and time.</summary>
        /// <param name="save">False in bulk updates, which call Save once at the end.</param>
        public void RecordResult(Guid gameId, FetchResult fetched, bool save = true)
        {
            lock (lockObj)
            {
                var now = utcNow();
                var record = GetOrAdd(gameId);
                record.Revision++;
                record.Deck = fetched.DeckAnswer ?? record.Deck;
                record.Proton = fetched.ProtonAnswer ?? record.Proton;

                // Cached answers can be older than the refresh interval, so they don't count as a check
                if (!fetched.IsFullyCached)
                {
                    record.LastAttempt = now;
                }

                if (fetched.DeckAnswer != null && !fetched.DeckFromCache)
                {
                    record.DeckChecked = now;
                }

                if (fetched.ProtonAnswer != null && !fetched.ProtonFromCache)
                {
                    record.ProtonChecked = now;
                }

                if (!fetched.IsFullyCached && !fetched.DeckFailed && !fetched.ProtonFailed)
                {
                    record.ResetFailures();
                }

                if (save)
                {
                    Save();
                }
            }
        }

        /// <summary>Only for automatic lookups, so trying a game by hand does not make it wait longer.</summary>
        public void RecordFailure(Guid gameId)
        {
            lock (lockObj)
            {
                GetOrAdd(gameId).Failures++;
                Save();
            }
        }

        /// <summary>True if the game failed at least twice in a row, so the game itself is likely the problem.</summary>
        public bool KeepsFailing(Guid gameId)
        {
            lock (lockObj)
            {
                return Find(gameId)?.Failures >= 2;
            }
        }

        private static TimeSpan GetRetryDelay(int failures)
        {
            return TimeSpan.FromDays(RetryDays[Math.Max(0, Math.Min(failures, RetryDays.Length) - 1)]) - RetrySlack;
        }

        /// <summary>Steam has no match for this game, so trying again every day would waste the limit.</summary>
        /// <param name="expectedRevision">From before the lookup. Does nothing if the game was updated since.</param>
        public void RecordNoMatch(Guid gameId, int expectedRevision)
        {
            lock (lockObj)
            {
                if (GetRevision(gameId) != expectedRevision)
                {
                    return;
                }

                var record = GetOrAdd(gameId);
                record.DeckChecked = record.ProtonChecked = utcNow();
                record.ResetFailures();
                Save();
            }
        }

        /// <summary>The last known ratings, each null if that source never answered.</summary>
        public void GetKnownRatings(Guid gameId, out SteamDeckCompatibility? deck, out ProtonDbTier? proton)
        {
            lock (lockObj)
            {
                records.TryGetValue(gameId, out var record);
                deck = record?.Deck;
                proton = record?.Proton;
            }
        }

        /// <summary>
        /// Games whose ratings are old enough to refresh, checked longest ago first. Failed lookups don't
        /// count as a check, so a game that failed once is not sent to the back of a long line.
        /// </summary>
        public List<Guid> GetDueGames(IEnumerable<Guid> gameIds, SteamDeckProtonDbSettings settings)
        {
            lock (lockObj)
            {
                return gameIds
                    .Where(id => IsDue(id, settings))
                    .OrderBy(id => GetOldestCheck(Find(id), settings))
                    .ThenBy(id => Find(id)?.LastAttempt ?? DateTime.MinValue)
                    .ToList();
            }
        }

        public int CountDueGames(IEnumerable<Guid> gameIds, SteamDeckProtonDbSettings settings)
        {
            lock (lockObj)
            {
                return gameIds.Count(id => IsDue(id, settings));
            }
        }

        private static DateTime GetOldestCheck(RefreshRecord record, SteamDeckProtonDbSettings settings)
        {
            var deck = settings.EnableSteamDeckSync ? record?.DeckChecked ?? DateTime.MinValue : DateTime.MaxValue;
            var proton = settings.EnableProtonDbSync ? record?.ProtonChecked ?? DateTime.MinValue : DateTime.MaxValue;
            return deck < proton ? deck : proton;
        }

        public bool IsDue(Guid gameId, SteamDeckProtonDbSettings settings)
        {
            lock (lockObj)
            {
                var record = Find(gameId);
                return IsOld(gameId, settings) && HasElapsed(record?.LastAttempt, GetRetryDelay(record?.Failures ?? 0), utcNow());
            }
        }

        /// <summary>True if a source that is on has not answered within the refresh interval.</summary>
        public bool IsOld(Guid gameId, SteamDeckProtonDbSettings settings)
        {
            var interval = TimeSpan.FromDays(Math.Max(1, Math.Min(MaxIntervalDays, settings.AutoRefreshIntervalDays)));
            lock (lockObj)
            {
                var now = utcNow();
                var record = Find(gameId);
                return (settings.EnableSteamDeckSync && HasElapsed(record?.DeckChecked, interval, now))
                    || (settings.EnableProtonDbSync && HasElapsed(record?.ProtonChecked, interval, now));
            }
        }

        public void RemoveMissingGames(IEnumerable<Guid> existingGameIds)
        {
            var existing = new HashSet<Guid>(existingGameIds);
            lock (lockObj)
            {
                // Not saved here: the next recorded result writes the file
                foreach (var id in records.Keys.Where(id => !existing.Contains(id)).ToList())
                {
                    records.Remove(id);
                }
            }
        }

        private static bool HasElapsed(DateTime? since, TimeSpan period, DateTime now)
        {
            // A time in the future means the clock was wrong, which must not block the game until then
            return since == null || since > now || now - since >= period;
        }

        private string Today()
        {
            return utcNow().ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        private RefreshRecord Find(Guid gameId)
        {
            return records.TryGetValue(gameId, out var record) ? record : null;
        }

        private RefreshRecord GetOrAdd(Guid gameId)
        {
            if (!records.TryGetValue(gameId, out var record))
            {
                record = new RefreshRecord { GameId = gameId };
                records[gameId] = record;
            }

            return record;
        }

        private void Load()
        {
            try
            {
                if (!string.IsNullOrEmpty(filePath) && File.Exists(filePath))
                {
                    using (var stream = File.OpenRead(filePath))
                    {
                        var state = (RefreshState)new DataContractJsonSerializer(typeof(RefreshState)).ReadObject(stream);
                        // Anything recorded while the file could not be read is newer
                        foreach (var record in state?.Records ?? new List<RefreshRecord>())
                        {
                            if (record == null)
                            {
                                continue;
                            }

                            var newer = GetOrAdd(record.GameId);
                            newer.DeckChecked = newer.DeckChecked ?? record.DeckChecked;
                            newer.ProtonChecked = newer.ProtonChecked ?? record.ProtonChecked;
                            newer.LastAttempt = newer.LastAttempt ?? record.LastAttempt;
                            newer.Failures += newer.FailuresReset ? 0 : record.Failures;
                            newer.Deck = newer.Deck ?? record.Deck;
                            newer.Proton = newer.Proton ?? record.Proton;
                        }

                        if (state?.QuotaDay == Today())
                        {
                            quotaUsed = state.QuotaUsed + (quotaDay == state.QuotaDay ? quotaUsed : 0);
                            quotaDay = state.QuotaDay;
                        }
                    }
                }

                isLoaded = true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                // Another program may have the file open. Save tries again instead of overwriting it.
                logger.Warn($"Could not open refresh history: {ex.Message}");
            }
            catch (Exception ex)
            {
                logger.Warn($"Refresh history is damaged, starting over: {ex.Message}");
                isLoaded = true;
            }
        }

        public bool Save()
        {
            lock (lockObj)
            {
                if (!EnsureLoaded())
                {
                    return false;
                }

                if (string.IsNullOrEmpty(filePath))
                {
                    return true;
                }

                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(filePath));
                    var tempPath = filePath + ".tmp";
                    using (var stream = File.Create(tempPath))
                    {
                        var state = new RefreshState { QuotaDay = quotaDay, QuotaUsed = quotaUsed, Records = records.Values.ToList() };
                        new DataContractJsonSerializer(typeof(RefreshState)).WriteObject(stream, state);
                    }

                    if (File.Exists(filePath))
                    {
                        File.Replace(tempPath, filePath, null);
                    }
                    else
                    {
                        File.Move(tempPath, filePath);
                    }

                    return true;
                }
                catch (Exception ex)
                {
                    logger.Warn($"Could not save refresh history: {ex.Message}");
                    return false;
                }
            }
        }
    }

    internal class RatingChange
    {
        public string GameName { get; set; }
        public List<string> Details { get; } = new List<string>();

        public override string ToString() => $"{GameName}: {string.Join(", ", Details)}";

        /// <summary>Returns null if nothing changed. Ratings that are not known on both sides are not compared.</summary>
        internal static RatingChange Compare(
            string gameName,
            SteamDeckCompatibility? oldDeck,
            SteamDeckCompatibility? newDeck,
            ProtonDbTier? oldProton,
            ProtonDbTier? newProton)
        {
            var change = new RatingChange { GameName = gameName };
            if (oldDeck != null && newDeck != null && oldDeck != newDeck)
            {
                change.Details.Add($"Steam Deck {Label(oldDeck)} → {Label(newDeck)}");
            }

            if (oldProton != null && newProton != null && oldProton != newProton)
            {
                change.Details.Add($"ProtonDB {Label(oldProton)} → {Label(newProton)}");
            }

            return change.Details.Count > 0 ? change : null;
        }

        private static string Label(object rating)
        {
            // Both enums use Unknown for "no rating"
            var name = rating.ToString();
            return name == "Unknown" ? "Unrated" : name;
        }

        internal static string Summarize(IList<RatingChange> changes, int maxGames)
        {
            var lines = changes.Take(maxGames).Select(c => c.ToString()).ToList();
            if (changes.Count > maxGames)
            {
                lines.Add($"and {changes.Count - maxGames} more");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    /// <summary>What a refresh needs from Playnite, so it can be tested without it.</summary>
    internal interface IRatingRefreshHost
    {
        /// <summary>
        /// A copy of the saved settings. Read again after every wait, so changes apply to a refresh
        /// that is already running.
        /// </summary>
        SteamDeckProtonDbSettings Settings { get; }

        /// <summary>Copies with only what decides if a game is refreshed.</summary>
        IList<Game> GetGames();
        ISet<Guid> GetGamesWithRatings();

        /// <summary>A copy of the game as it is now, or null if it was deleted.</summary>
        Game GetGame(Guid gameId);

        /// <summary>Waits while the user or the auto-fetch updates games, since both can change the same ones.</summary>
        Task WaitForOtherUpdatesAsync(CancellationToken ct);

        /// <summary>Returns 0 if Steam has no match. Throws if the lookup failed.</summary>
        Task<int> GetAppIdAsync(Game game, CancellationToken ct);

        Task<FetchResult> FetchAsync(int appId, CancellationToken ct);

        /// <summary>Updates the game and gives the ratings it showed before, each null if it had none.</summary>
        /// <param name="getMapping">
        /// Called with the current game and settings right before the update, when neither can change.
        /// Returns null if the result is outdated.
        /// </param>
        /// <returns>False if nothing was applied.</returns>
        bool Apply(Guid gameId, Func<Game, SteamDeckProtonDbSettings, MappingResult> getMapping, out SteamDeckCompatibility? oldDeck, out ProtonDbTier? oldProton);
    }

    /// <summary>
    /// Decides when the timer should start a refresh: once per calendar day, or again if the last one
    /// did not finish. Compares dates instead of waiting 24 hours, so sleep does not delay it.
    /// </summary>
    internal class DailySchedule
    {
        private readonly object lockObj = new object();
        private DateTime? lastCompleted;

        public bool IsDue(DateTime localNow)
        {
            lock (lockObj)
            {
                return lastCompleted != localNow.Date;
            }
        }

        /// <param name="localStart">When the refresh started. One that runs past midnight counts for the day before.</param>
        public void Complete(DateTime localStart)
        {
            lock (lockObj)
            {
                lastCompleted = localStart.Date;
            }
        }
    }

    /// <summary>Refreshes the oldest ratings in the background, up to the daily limit.</summary>
    internal class RatingRefresher
    {
        internal const int MaxConsecutiveFailures = 3;

        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly IRatingRefreshHost host;
        private readonly RefreshTracker tracker;

        public List<RatingChange> Changes { get; } = new List<RatingChange>();

        /// <summary>A problem ended the refresh, so it is worth trying again today.</summary>
        public bool StoppedEarly { get; private set; }

        public RatingRefresher(IRatingRefreshHost host, RefreshTracker tracker)
        {
            this.host = host;
            this.tracker = tracker;
        }

        internal static bool CanRun(SteamDeckProtonDbSettings settings)
        {
            return settings != null && settings.EnableAutoRefresh && HasUsableSource(settings);
        }

        internal static bool HasUsableSource(SteamDeckProtonDbSettings settings)
        {
            return (settings.EnableSteamDeckSync || settings.EnableProtonDbSync)
                // Every ProtonDB lookup would fail. The user already has a notification about the URL.
                && (!settings.EnableProtonDbSync || ProtonDbUrls.IsValidApiUrlFormat(settings.ProtonDbApiUrl));
        }

        public async Task RunAsync(CancellationToken ct)
        {
            await host.WaitForOtherUpdatesAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            var settings = host.Settings;
            if (!CanRun(settings))
            {
                return;
            }

            if (!tracker.EnsureLoaded())
            {
                StoppedEarly = true;
                return;
            }

            if (tracker.GetRemainingToday(settings.AutoRefreshDailyLimit) == 0)
            {
                return;
            }

            var games = host.GetGames();
            tracker.RemoveMissingGames(games.Select(g => g.Id));

            var candidates = GetCandidates(games, host.GetGamesWithRatings(), tracker, settings)
                .Where(new RefreshFilter(settings).Includes)
                .Select(g => g.Id);

            var refreshed = 0;
            var consecutiveFailures = 0;
            foreach (var id in tracker.GetDueGames(candidates, settings))
            {
                await host.WaitForOtherUpdatesAsync(ct).ConfigureAwait(false);
                ct.ThrowIfCancellationRequested();

                settings = host.Settings;
                if (!CanRun(settings) || tracker.GetRemainingToday(settings.AutoRefreshDailyLimit) == 0)
                {
                    break;
                }

                // The user may have changed the game or the settings since the list was made
                var game = host.GetGame(id);
                if (game == null || !CanMatch(game, settings) || !new RefreshFilter(settings).Includes(game) || !tracker.IsDue(id, settings))
                {
                    continue;
                }

                if (!tracker.BeginAutomaticRefresh(id))
                {
                    logger.Warn("Auto-refresh: Stopping, because the daily count could not be saved");
                    StoppedEarly = true;
                    break;
                }

                refreshed++;
                bool succeeded;
                try
                {
                    succeeded = await RefreshGameAsync(game, settings, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    logger.Warn($"Auto-refresh: Failed to refresh '{game.Name}': {ex.Message}");
                    succeeded = false;
                }

                if (succeeded)
                {
                    consecutiveFailures = 0;
                    continue;
                }

                // A game that keeps failing says nothing about whether Steam and ProtonDB are available
                if (!tracker.KeepsFailing(id))
                {
                    consecutiveFailures++;
                }

                tracker.RecordFailure(id);
                if (consecutiveFailures >= MaxConsecutiveFailures)
                {
                    logger.Info("Auto-refresh: Stopping early, because Steam or ProtonDB seems to be unavailable");
                    StoppedEarly = true;
                    break;
                }
            }

            logger.Info($"Auto-refresh: Checked {refreshed} games, {Changes.Count} changed");
        }

        /// <summary>
        /// Games the refresh could look up, before the user's filters. Only those that were looked up
        /// before: others are left for the user to add.
        /// </summary>
        internal static IEnumerable<Game> GetCandidates(IEnumerable<Game> games, ISet<Guid> rated, RefreshTracker tracker, SteamDeckProtonDbSettings settings)
        {
            return games.Where(g => (rated.Contains(g.Id) || tracker.IsTracked(g.Id)) && CanMatch(g, settings));
        }

        private static bool CanMatch(Game game, SteamDeckProtonDbSettings settings)
        {
            return settings.TryNonSteamMatching || (int.TryParse(game.GameId, out var appId) && appId > 0);
        }

        /// <param name="settings">The settings this lookup starts with.</param>
        /// <returns>False if a source failed.</returns>
        private async Task<bool> RefreshGameAsync(Game game, SteamDeckProtonDbSettings settings, CancellationToken ct)
        {
            var revision = tracker.GetRevision(game.Id);
            bool IsCurrent(Game currentGame, SteamDeckProtonDbSettings currentSettings) =>
                IsSameLookup(settings, currentSettings)
                && IsSameApp(game, currentGame)
                && new RefreshFilter(currentSettings).Includes(currentGame)
                // Otherwise the user updated this game meanwhile, maybe with newer ratings
                && tracker.GetRevision(game.Id) == revision;

            var appId = await host.GetAppIdAsync(game, ct).ConfigureAwait(false);
            if (appId <= 0)
            {
                await host.WaitForOtherUpdatesAsync(ct).ConfigureAwait(false);
                var currentGame = host.GetGame(game.Id);
                if (currentGame != null && IsCurrent(currentGame, host.Settings))
                {
                    logger.Debug($"Auto-refresh: No Steam App ID found for {game.Name}");
                    tracker.RecordNoMatch(game.Id, revision);
                }

                return true;
            }

            var fetched = await host.FetchAsync(appId, ct).ConfigureAwait(false);
            await host.WaitForOtherUpdatesAsync(ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            MappingResult GetMapping(Game currentGame, SteamDeckProtonDbSettings current)
            {
                var isOutdated = !IsCurrent(currentGame, current)
                    || fetched.DeckSkipped == current.EnableSteamDeckSync
                    || fetched.ProtonSkipped == current.EnableProtonDbSync;
                return isOutdated ? null : new MetadataProcessor(current).Map(appId, fetched, keepSkipped: true);
            }

            if (!host.Apply(game.Id, GetMapping, out var oldDeck, out var oldProton))
            {
                logger.Debug($"Auto-refresh: Discarded an outdated result for {game.Name}");
                return true;
            }

            // What the game showed is newer than the history if the user downloaded metadata since
            tracker.GetKnownRatings(game.Id, out var knownDeck, out var knownProton);
            tracker.RecordResult(game.Id, fetched);

            var change = RatingChange.Compare(game.Name, oldDeck ?? knownDeck, fetched.DeckAnswer, oldProton ?? knownProton, fetched.ProtonAnswer);
            if (change != null)
            {
                logger.Info($"Auto-refresh: {change}");
                Changes.Add(change);
            }

            return !fetched.DeckFailed && !fetched.ProtonFailed;
        }

        /// <summary>False if the user edited what the Steam App ID was found with.</summary>
        private static bool IsSameApp(Game before, Game now)
        {
            if (before.GameId != now.GameId)
            {
                return false;
            }

            // Steam games have their App ID there, so the rest is only used for other games
            return (int.TryParse(now.GameId, out var appId) && appId > 0)
                || (before.Name == now.Name && GetLinkUrls(before).SequenceEqual(GetLinkUrls(now)));
        }

        private static IEnumerable<string> GetLinkUrls(Game game)
        {
            return game.Links?.Where(l => l != null).Select(l => l.Url) ?? Enumerable.Empty<string>();
        }

        /// <summary>False if the settings changed in a way that could give a different result, or no longer allow one.</summary>
        private static bool IsSameLookup(SteamDeckProtonDbSettings before, SteamDeckProtonDbSettings now)
        {
            return CanRun(now)
                && before.EnableSteamDeckSync == now.EnableSteamDeckSync
                && before.EnableProtonDbSync == now.EnableProtonDbSync
                && before.ProtonDbApiUrl == now.ProtonDbApiUrl
                && before.TryNonSteamMatching == now.TryNonSteamMatching
                && before.AllowFuzzyNonSteamMatching == now.AllowFuzzyNonSteamMatching;
        }

        /// <summary>Finds which rating the game's tag and feature names stand for.</summary>
        internal static void ReadRatings(
            IEnumerable<string> tagNames,
            IEnumerable<string> featureNames,
            SteamDeckProtonDbSettings settings,
            out SteamDeckCompatibility? deck,
            out ProtonDbTier? proton)
        {
            // Names of turned-off types are not kept up to date
            var tags = new HashSet<string>(settings.EnableTags ? tagNames : Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var features = new HashSet<string>(settings.EnableFeatures ? featureNames : Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var processor = new MetadataProcessor(settings);
            bool IsShown(MappingResult mapping) => mapping.Tags.Any(tags.Contains) || mapping.Features.Any(features.Contains);

            deck = Enum.GetValues(typeof(SteamDeckCompatibility)).Cast<SteamDeckCompatibility?>()
                .FirstOrDefault(d => IsShown(processor.Map(1, d.Value, null)));
            proton = Enum.GetValues(typeof(ProtonDbTier)).Cast<ProtonDbTier?>()
                .FirstOrDefault(t => IsShown(processor.Map(1, SteamDeckCompatibility.Unknown, new ProtonDbResult { Tier = t.Value })));
        }
    }
}
