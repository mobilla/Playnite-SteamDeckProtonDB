using NUnit.Framework;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class RatingRefreshTests
    {
        private DateTime now;
        private string directory;

        private string HistoryPath => Path.Combine(directory, "refresh-history.json");

        [SetUp]
        public void SetUp()
        {
            // Noon local time, so adding an hour stays on the same day in every time zone
            now = new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Local).ToUniversalTime();
            directory = Path.Combine(Path.GetTempPath(), "RatingRefreshTests-" + Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, true);
            }
        }

        private RefreshTracker CreateTracker(string path = null) => new RefreshTracker(path, () => now);

        private sealed class FakeHost : IRatingRefreshHost
        {
            private readonly InMemoryMetadataDatabaseAdapter database = new InMemoryMetadataDatabaseAdapter();

            public SteamDeckProtonDbSettings Settings { get; set; } = new SteamDeckProtonDbSettings { EnableAutoRefresh = true };
            public List<Game> Games { get; } = new List<Game>();
            public HashSet<Guid> Rated { get; } = new HashSet<Guid>();
            public List<int> Fetched { get; } = new List<int>();
            public Func<int, FetchResult> Fetch { get; set; } = _ => Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);

            public Game AddGame(int appId, params string[] tags)
            {
                var game = new Game("Game " + appId) { Id = Guid.NewGuid(), GameId = appId.ToString(), TagIds = new List<Guid>() };
                foreach (var name in tags)
                {
                    var tag = database.GetTags().FirstOrDefault(t => t.Name == name);
                    if (tag == null)
                    {
                        tag = new Tag(name) { Id = Guid.NewGuid() };
                        database.AddTag(tag);
                    }

                    game.TagIds.Add(tag.Id);
                }

                Games.Add(game);
                Rated.Add(game.Id);
                return game;
            }

            public List<string> TagsOf(Game game) => database.GetTags().Where(t => game.TagIds.Contains(t.Id)).Select(t => t.Name).ToList();

            public Action OnWait { get; set; }
            public Func<Game, int> FindAppId { get; set; } = g => int.TryParse(g.GameId, out var id) ? id : 0;

            // Copies, like the plugin gives
            SteamDeckProtonDbSettings IRatingRefreshHost.Settings => Settings.CopySaved();
            public Game GetGame(Guid gameId)
            {
                var game = Games.FirstOrDefault(g => g.Id == gameId);
                return game == null ? null : new Game(game.Name) { Id = game.Id, GameId = game.GameId, Hidden = game.Hidden, CompletionStatusId = game.CompletionStatusId, PlatformIds = game.PlatformIds };
            }

            public IList<Game> GetGames() => Games.ToList();
            public ISet<Guid> GetGamesWithRatings() => Rated;
            public Task<int> GetAppIdAsync(Game game, CancellationToken ct) => Task.FromResult(FindAppId(game));

            public Task<FetchResult> FetchAsync(int appId, CancellationToken ct)
            {
                Fetched.Add(appId);
                return Task.FromResult(Fetch(appId));
            }

            public Task WaitForOtherUpdatesAsync(CancellationToken ct)
            {
                OnWait?.Invoke();
                return Task.CompletedTask;
            }

            public bool Apply(Guid gameId, Func<Game, SteamDeckProtonDbSettings, MappingResult> getMapping, out SteamDeckCompatibility? oldDeck, out ProtonDbTier? oldProton)
            {
                oldDeck = null;
                oldProton = null;
                var game = Games.FirstOrDefault(g => g.Id == gameId);
                var settings = Settings.CopySaved();
                var mapping = game == null ? null : getMapping(game, settings);
                if (mapping == null)
                {
                    return false;
                }

                RatingRefresher.ReadRatings(TagsOf(game), new string[0], settings, out oldDeck, out oldProton);
                new MetadataUpdater(database, settings).Apply(game, mapping);
                return true;
            }
        }

        private static FetchResult Result(SteamDeckCompatibility deck, ProtonDbTier tier)
        {
            return new FetchResult { Deck = deck, Proton = new ProtonDbResult { Tier = tier } };
        }

        private static FetchResult Failure() => new FetchResult { DeckFailed = true, ProtonFailed = true };

        private static async Task<List<string>> Run(FakeHost host, RefreshTracker tracker)
        {
            var refresher = new RatingRefresher(host, tracker);
            await refresher.RunAsync(CancellationToken.None);
            return refresher.Changes.Select(c => c.ToString()).ToList();
        }

        [Test]
        public void Defaults_AreOffWith50GamesPerDay()
        {
            var settings = new SteamDeckProtonDbSettings();
            Assert.IsFalse(settings.EnableAutoRefresh);
            Assert.AreEqual(50, settings.AutoRefreshDailyLimit);
            Assert.AreEqual(30, settings.AutoRefreshIntervalDays);
        }

        [TestCase(0, 50)]
        [TestCase(3651, 50)]
        [TestCase(30, 0)]
        public void VerifySettings_RejectsBadRefreshValues(int days, int limit)
        {
            var settings = new SteamDeckProtonDbSettings { AutoRefreshIntervalDays = days, AutoRefreshDailyLimit = limit };
            Assert.IsFalse(settings.VerifySettings(out var errors));
            Assert.AreEqual(1, errors.Count);
        }

        [Test]
        public void Saved_IgnoresUnsavedEdits()
        {
            var settings = new SteamDeckProtonDbSettings();
            settings.BeginEdit();
            settings.AutoRefreshDailyLimit = 5;
            Assert.AreEqual(50, settings.Saved.AutoRefreshDailyLimit);
            settings.EndEdit();
            Assert.AreEqual(5, settings.Saved.AutoRefreshDailyLimit);

            settings.BeginEdit();
            settings.AutoRefreshDailyLimit = 7;
            settings.CancelEdit();
            Assert.AreEqual(5, settings.AutoRefreshDailyLimit);
            Assert.AreSame(settings, settings.Saved);
        }

        [Test]
        public async Task DailyLimit_HoldsAcrossRunsAndRestarts()
        {
            var host = new FakeHost();
            host.Settings.AutoRefreshDailyLimit = 3;
            for (var i = 1; i <= 10; i++)
            {
                host.AddGame(i);
            }

            await Run(host, CreateTracker(HistoryPath));
            CollectionAssert.AreEqual(new[] { 1, 2, 3 }, host.Fetched);

            await Run(host, CreateTracker(HistoryPath));
            Assert.AreEqual(3, host.Fetched.Count);

            now = now.AddDays(1);
            await Run(host, CreateTracker(HistoryPath));
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 4, 5, 6 }, host.Fetched);
        }

        [Test]
        public async Task FailedLookups_CountTowardTheLimit()
        {
            var host = new FakeHost { Fetch = _ => Failure() };
            host.Settings.AutoRefreshDailyLimit = 2;
            host.AddGame(1);
            host.AddGame(2);
            host.AddGame(3);

            await Run(host, CreateTracker());
            Assert.AreEqual(2, host.Fetched.Count);
        }

        [Test]
        public async Task Game_IsNotDueUntilTheIntervalHasPassed()
        {
            var host = new FakeHost();
            var tracker = CreateTracker();
            host.AddGame(1);

            await Run(host, tracker);
            now = now.AddDays(29);
            await Run(host, tracker);
            Assert.AreEqual(1, host.Fetched.Count);

            now = now.AddDays(1);
            await Run(host, tracker);
            Assert.AreEqual(2, host.Fetched.Count);
        }

        [Test]
        public async Task FailedGame_IsRetriedTheNextDayAfterWaitingGames()
        {
            var host = new FakeHost { Fetch = id => id == 1 ? Failure() : Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold) };
            host.Settings.AutoRefreshDailyLimit = 2;
            var tracker = CreateTracker();
            host.AddGame(1);
            host.AddGame(2);
            host.AddGame(3);

            await Run(host, tracker);
            now = now.AddDays(1);
            await Run(host, tracker);
            CollectionAssert.AreEqual(new[] { 1, 2, 3, 1 }, host.Fetched);
        }

        [Test]
        public async Task Outage_StopsEarlyAndKeepsTags()
        {
            var host = new FakeHost { Fetch = _ => Failure() };
            var game = host.AddGame(1, "steamdeck:playable", "protondb:gold");
            for (var i = 2; i <= 10; i++)
            {
                host.AddGame(i);
            }

            var changes = await Run(host, CreateTracker());
            Assert.AreEqual(RatingRefresher.MaxConsecutiveFailures, host.Fetched.Count);
            CollectionAssert.AreEquivalent(new[] { "steamdeck:playable", "protondb:gold" }, host.TagsOf(game));
            Assert.IsEmpty(changes);
        }

        [Test]
        public async Task OneFailedSource_KeepsItsTagAndReportsTheOther()
        {
            var host = new FakeHost { Fetch = _ => new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonFailed = true } };
            var game = host.AddGame(1, "steamdeck:playable", "protondb:gold");

            var changes = await Run(host, CreateTracker());
            CollectionAssert.AreEqual(new[] { "Game 1: Steam Deck Playable → Verified" }, changes);
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, host.TagsOf(game));
        }

        [Test]
        public async Task TurnedOffSource_KeepsItsTag()
        {
            var host = new FakeHost { Fetch = _ => new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonSkipped = true } };
            host.Settings.EnableProtonDbSync = false;
            var game = host.AddGame(1, "steamdeck:verified", "protondb:gold");

            Assert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:gold" }, host.TagsOf(game));
        }

        [Test]
        public async Task FirstRating_IsReportedOnlyIfTheGameWasKnownToHaveNone()
        {
            var host = new FakeHost();
            var tracker = CreateTracker();
            var known = host.AddGame(1);
            host.AddGame(2);
            tracker.RecordResult(known.Id, Result(SteamDeckCompatibility.Unknown, ProtonDbTier.Unknown));
            now = now.AddDays(30);

            var changes = await Run(host, tracker);
            CollectionAssert.AreEqual(new[] { "Game 1: Steam Deck Unrated → Verified, ProtonDB Unrated → Gold" }, changes);
        }

        [Test]
        public async Task GamesThatWereNeverLookedUp_AreLeftAlone()
        {
            var host = new FakeHost();
            host.Rated.Remove(host.AddGame(1).Id);

            await Run(host, CreateTracker());
            Assert.IsEmpty(host.Fetched);
        }

        [Test]
        public async Task TurningItOff_StopsARunningRefresh()
        {
            var host = new FakeHost();
            host.Fetch = _ =>
            {
                host.Settings.EnableAutoRefresh = false;
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };
            host.AddGame(1);
            host.AddGame(2);

            await Run(host, CreateTracker());
            Assert.AreEqual(1, host.Fetched.Count);
        }

        [Test]
        public async Task SourceTurnedOffDuringLookup_DiscardsTheResult()
        {
            var host = new FakeHost();
            var game = host.AddGame(1, "steamdeck:playable", "protondb:gold");
            host.Fetch = _ =>
            {
                host.Settings.EnableSteamDeckSync = false;
                return new FetchResult { DeckSkipped = true, Proton = new ProtonDbResult { Tier = ProtonDbTier.Gold } };
            };
            Assert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEquivalent(new[] { "steamdeck:playable", "protondb:gold" }, host.TagsOf(game));

            host.Settings.EnableSteamDeckSync = true;
            host.Fetch = _ => new FetchResult { DeckSkipped = true, Proton = new ProtonDbResult { Tier = ProtonDbTier.Gold } };
            Assert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEquivalent(new[] { "steamdeck:playable", "protondb:gold" }, host.TagsOf(game));
        }

        [Test]
        public void CopySaved_IsNotAffectedByLaterEdits()
        {
            var settings = new SteamDeckProtonDbSettings();
            var copy = settings.CopySaved();
            settings.BeginEdit();
            settings.SteamDeckTagPrefix = "de";
            Assert.AreEqual("steamdeck:", copy.SteamDeckTagPrefix);
            Assert.AreEqual("steamdeck:", settings.CopySaved().SteamDeckTagPrefix);
        }

        [Test]
        public async Task GameTheUserUpdatedMeanwhile_IsSkippedWithoutUsingTheLimit()
        {
            var host = new FakeHost();
            var tracker = CreateTracker();
            host.AddGame(1);
            var second = host.AddGame(2);
            host.Fetch = _ =>
            {
                tracker.RecordResult(second.Id, Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold));
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            await Run(host, tracker);
            CollectionAssert.AreEqual(new[] { 1 }, host.Fetched);
            Assert.AreEqual(49, tracker.GetRemainingToday(50));
        }

        [Test]
        public async Task GameDeletedDuringLookup_IsNotReported()
        {
            var host = new FakeHost();
            host.AddGame(1, "steamdeck:playable");
            host.Fetch = _ =>
            {
                host.Games.Clear();
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };
            Assert.IsEmpty(await Run(host, CreateTracker()));
        }

        [Test]
        public async Task LostRating_RemovesTheTagAndIsReported()
        {
            var host = new FakeHost { Fetch = _ => Result(SteamDeckCompatibility.Unknown, ProtonDbTier.Gold) };
            var game = host.AddGame(1, "steamdeck:verified", "protondb:gold");
            CollectionAssert.AreEqual(new[] { "Game 1: Steam Deck Verified → Unrated" }, await Run(host, CreateTracker()));
            CollectionAssert.AreEqual(new[] { "protondb:gold" }, host.TagsOf(game));
        }

        [Test]
        public async Task FailedAppIdSearches_StopTheRun_ButNoMatchWaitsForTheInterval()
        {
            var host = new FakeHost { FindAppId = _ => throw new System.Net.Http.HttpRequestException("down") };
            host.Settings.TryNonSteamMatching = true;
            for (var i = 1; i <= 5; i++)
            {
                host.AddGame(i);
            }

            var tracker = CreateTracker();
            await Run(host, tracker);
            Assert.AreEqual(47, tracker.GetRemainingToday(50));

            host.FindAppId = _ => 0;
            tracker = CreateTracker();
            await Run(host, tracker);
            now = now.AddDays(2);
            await Run(host, tracker);
            Assert.AreEqual(50, tracker.GetRemainingToday(50));
        }

        [Test]
        public async Task ReenabledSource_IsDueEvenIfTheOtherIsFresh()
        {
            var host = new FakeHost { Fetch = _ => new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonSkipped = true } };
            host.Settings.EnableProtonDbSync = false;
            var tracker = CreateTracker();
            host.AddGame(1);
            await Run(host, tracker);

            now = now.AddDays(1);
            await Run(host, tracker);
            Assert.AreEqual(1, host.Fetched.Count);

            host.Settings.EnableProtonDbSync = true;
            await Run(host, tracker);
            Assert.AreEqual(2, host.Fetched.Count);
        }

        [Test]
        public async Task LockedHistory_StopsTheRunAndIsNotOverwritten()
        {
            var host = new FakeHost();
            var id = host.AddGame(1).Id;
            var other = Guid.NewGuid();
            CreateTracker(HistoryPath).RecordNoMatch(id, 0);

            RefreshTracker tracker;
            using (File.Open(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                tracker = CreateTracker(HistoryPath);
                await Run(host, tracker);
                Assert.IsEmpty(host.Fetched);
                tracker.RecordResult(other, Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold));
            }

            Assert.IsTrue(tracker.Save());
            Assert.AreEqual(50, tracker.GetRemainingToday(50));
            var reloaded = CreateTracker(HistoryPath);
            Assert.IsFalse(reloaded.IsDue(id, host.Settings), "The saved check date should be kept");
            Assert.IsFalse(reloaded.IsDue(other, host.Settings));
        }

        [Test]
        public async Task Cancellation_StopsBeforeApplying()
        {
            var host = new FakeHost();
            var game = host.AddGame(1, "steamdeck:playable");
            using (var cts = new CancellationTokenSource())
            {
                host.Fetch = _ =>
                {
                    cts.Cancel();
                    return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
                };
                var refresher = new RatingRefresher(host, CreateTracker());
                try
                {
                    await refresher.RunAsync(cts.Token);
                    Assert.Fail("Expected cancellation");
                }
                catch (OperationCanceledException)
                {
                }
            }

            CollectionAssert.AreEqual(new[] { "steamdeck:playable" }, host.TagsOf(game));
        }

        [Test]
        public void CachedAnswers_TrackTheGameWithoutCountingAsACheck()
        {
            var id = Guid.NewGuid();
            var tracker = CreateTracker();
            tracker.RecordResult(id, new FetchResult { DeckFromCache = true, ProtonFromCache = true });
            Assert.IsTrue(tracker.IsTracked(id));
            Assert.IsTrue(tracker.IsDue(id, new SteamDeckProtonDbSettings()));
        }

        [Test]
        public async Task Map_KeepsSkippedSourcesOnlyWhenAsked()
        {
            var fetcher = new MetadataFetcher(new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Gold }), new FakeDeckSource(SteamDeckCompatibility.Verified), enableSteamDeckSync: false);
            var fetched = await fetcher.GetBothAsync(1, true);
            var processor = new MetadataProcessor();
            Assert.IsNull(fetched.DeckAnswer);
            Assert.IsTrue(processor.Map(1, fetched, keepSkipped: true).SteamDeckUnavailable);
            Assert.IsFalse(processor.Map(1, fetched, keepSkipped: true).ProtonDbUnavailable);
            Assert.IsFalse(processor.Map(1, fetched).SteamDeckUnavailable);
        }

        [Test]
        public void GameMenu_OffersRefreshOnlyForSelectedGames()
        {
            var plugin = new SteamDeckProtonDb(null, new SteamDeckProtonDbSettings());
            var args = new Playnite.SDK.Plugins.GetGameMenuItemsArgs { Games = new List<Game>() };
            Assert.IsEmpty(plugin.GetGameMenuItems(args));
            args.Games.Add(new Game("Portal 2"));
            Assert.AreEqual("Refresh Steam Deck/ProtonDB rating", plugin.GetGameMenuItems(args).Single().Description);
        }

        private sealed class UnavailableHandler : System.Net.Http.HttpMessageHandler
        {
            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
            {
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.Forbidden));
            }
        }

        [Test]
        public async Task SteamSearchFailure_ThrowsOnlyWhenAsked()
        {
            var plugin = new SteamDeckProtonDb(null, new SteamDeckProtonDbSettings());
            using (var client = new System.Net.Http.HttpClient(new UnavailableHandler()))
            {
                var limiter = new RateLimiterService(100, 100);
                Assert.AreEqual(0, await plugin.TryGetAppIdFromSteamApiAsync(new Game("Portal 2"), client, limiter));
                Assert.ThrowsAsync<System.Net.Http.HttpRequestException>(() => plugin.TryGetAppIdFromSteamApiAsync(new Game("Portal 2"), client, limiter, throwOnFailure: true));
            }
        }

        [Test]
        public async Task SkippedGames_AreNotLookedUpEvenIfSkippedDuringTheRun()
        {
            var host = new FakeHost();
            var completed = Guid.NewGuid();
            host.Settings.AutoRefreshSkippedStatuses = new List<Guid> { completed };
            host.AddGame(10).CompletionStatusId = completed;
            host.AddGame(20);
            var finishedLater = host.AddGame(30);
            host.Fetch = _ =>
            {
                finishedLater.CompletionStatusId = completed;
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            var tracker = CreateTracker();
            await Run(host, tracker);

            CollectionAssert.AreEqual(new[] { 20 }, host.Fetched);
            Assert.AreEqual(49, tracker.GetRemainingToday(50), "Skipped games must not use the limit");
        }

        [Test]
        public async Task GameSkippedDuringItsLookup_IsLeftAlone()
        {
            var host = new FakeHost();
            var completed = Guid.NewGuid();
            host.Settings.AutoRefreshSkippedStatuses = new List<Guid> { completed };
            var game = host.AddGame(10, "protondb:borked");
            host.Fetch = _ =>
            {
                game.CompletionStatusId = completed;
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            CollectionAssert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEqual(new[] { "protondb:borked" }, host.TagsOf(game));
        }

        [Test]
        public void DueGames_AreOrderedByCheckNotByFailedTry()
        {
            var tracker = CreateTracker();
            var settings = new SteamDeckProtonDbSettings();
            Guid older = Guid.NewGuid(), newer = Guid.NewGuid(), never = Guid.NewGuid();
            tracker.RecordResult(older, Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold));
            now = now.AddDays(5);
            tracker.RecordResult(newer, Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold));
            now = now.AddDays(40);
            tracker.BeginAutomaticRefresh(older);
            tracker.RecordFailure(older);
            now = now.AddDays(1);

            CollectionAssert.AreEqual(new[] { never, older, newer }, tracker.GetDueGames(new[] { newer, older, never }, settings));
            Assert.AreEqual(3, tracker.CountDueGames(new[] { newer, older, never }, settings));
        }

        [Test]
        public void NoMatch_DoesNotReplaceANewerUpdate()
        {
            var tracker = CreateTracker();
            var settings = new SteamDeckProtonDbSettings();
            var id = Guid.NewGuid();
            var revision = tracker.GetRevision(id);
            tracker.RecordResult(id, new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonFailed = true });
            tracker.RecordNoMatch(id, revision);
            Assert.IsTrue(tracker.IsOld(id, settings), "ProtonDB has not answered yet");

            tracker.RecordNoMatch(id, tracker.GetRevision(id));
            Assert.IsFalse(tracker.IsOld(id, settings));
        }

        [Test]
        public void DailySchedule_RunsOncePerDateAndRetriesUnfinishedDays()
        {
            var schedule = new DailySchedule();
            var evening = new DateTime(2026, 6, 15, 23, 50, 0);
            Assert.IsTrue(schedule.IsDue(evening));
            Assert.IsTrue(schedule.IsDue(evening.AddMinutes(5)), "Not completed yet");

            schedule.Complete(evening);
            Assert.IsFalse(schedule.IsDue(evening.AddMinutes(5)));
            Assert.IsTrue(schedule.IsDue(evening.AddMinutes(20)), "A new date, even though a day has not passed");
        }

        [Test]
        public async Task StoppedEarly_IsSetOnlyByProblems()
        {
            var host = new FakeHost();
            host.Settings.AutoRefreshDailyLimit = 3;
            for (var i = 1; i <= 5; i++)
            {
                host.AddGame(i);
            }

            var refresher = new RatingRefresher(host, CreateTracker());
            await refresher.RunAsync(CancellationToken.None);
            Assert.IsFalse(refresher.StoppedEarly, "Reaching the limit finishes the day");

            host.Fetch = _ => Failure();
            refresher = new RatingRefresher(host, CreateTracker());
            await refresher.RunAsync(CancellationToken.None);
            Assert.IsTrue(refresher.StoppedEarly);
        }

        [Test]
        public async Task HistoryUnlockedLater_StillHoldsTheLimit()
        {
            var host = new FakeHost();
            host.Settings.AutoRefreshDailyLimit = 2;
            for (var i = 1; i <= 4; i++)
            {
                host.AddGame(i);
            }

            await Run(host, CreateTracker(HistoryPath));
            Assert.AreEqual(2, host.Fetched.Count);

            RefreshTracker tracker;
            using (File.Open(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                tracker = CreateTracker(HistoryPath);
                var refresher = new RatingRefresher(host, tracker);
                await refresher.RunAsync(CancellationToken.None);
                Assert.IsTrue(refresher.StoppedEarly);
            }

            await Run(host, tracker);
            Assert.AreEqual(2, host.Fetched.Count);
        }

        [Test]
        public async Task PartialUserUpdateDuringLookup_IsNotOverwritten()
        {
            var host = new FakeHost();
            var tracker = CreateTracker();
            var game = host.AddGame(1, "steamdeck:verified", "protondb:platinum");
            host.Fetch = _ =>
            {
                tracker.RecordResult(game.Id, new FetchResult { DeckFailed = true, Proton = new ProtonDbResult { Tier = ProtonDbTier.Platinum } });
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            Assert.IsEmpty(await Run(host, tracker));
            CollectionAssert.AreEquivalent(new[] { "steamdeck:verified", "protondb:platinum" }, host.TagsOf(game));
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task SettingsChangedDuringLookup_DiscardTheResult(bool turnOff)
        {
            var host = new FakeHost();
            var game = host.AddGame(1, "protondb:silver");
            host.Fetch = _ =>
            {
                if (turnOff)
                {
                    host.Settings.EnableAutoRefresh = false;
                }
                else
                {
                    host.Settings.ProtonDbApiUrl = "https://example.com/{0}.json";
                }

                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            Assert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEqual(new[] { "protondb:silver" }, host.TagsOf(game));
        }

        [Test]
        public async Task NonSteamMatchingTurnedOff_SkipsThoseGamesWithoutUsingTheLimit()
        {
            var host = new FakeHost();
            host.Settings.TryNonSteamMatching = true;
            var tracker = CreateTracker();
            var first = host.AddGame(1);
            var second = host.AddGame(2);
            first.GameId = second.GameId = "not-steam";
            host.FindAppId = _ =>
            {
                host.Settings.TryNonSteamMatching = false;
                return 0;
            };

            await Run(host, tracker);
            Assert.AreEqual(49, tracker.GetRemainingToday(50));
            now = now.AddDays(1);
            Assert.IsTrue(tracker.IsDue(first.Id, host.Settings), "Not a real missing match, so it should not wait 30 days");
        }

        [TestCase("")]
        [TestCase("<html>Busy</html>")]
        [TestCase("{}")]
        public void UnexpectedSteamSearchResponse_ThrowsOnlyWhenAsked(string json)
        {
            Assert.AreEqual(0, SteamDeckProtonDb.MatchSteamStoreSearchJson(json, "Portal 2", false));
            Assert.Catch(() => SteamDeckProtonDb.MatchSteamStoreSearchJson(json, "Portal 2", false, throwOnFailure: true));
            Assert.AreEqual(0, SteamDeckProtonDb.MatchSteamStoreSearchJson("{\"total\":0,\"items\":[]}", "Portal 2", false, throwOnFailure: true));
        }

        [Test]
        public async Task FailingGame_WaitsLongerEachTimeUntilItWorks()
        {
            var host = new FakeHost { Fetch = _ => Failure() };
            host.AddGame(1);
            await Run(host, CreateTracker(HistoryPath));
            var tries = 1;

            foreach (var days in new[] { 1, 7, 14, 30, 60, 60 })
            {
                now = now.AddDays(days - 1);
                await Run(host, CreateTracker(HistoryPath));
                Assert.AreEqual(tries, host.Fetched.Count, $"Too early for the {days}-day wait");

                now = now.AddDays(1);
                await Run(host, CreateTracker(HistoryPath));
                Assert.AreEqual(++tries, host.Fetched.Count, $"Due after {days} days");
            }

            host.Fetch = _ => Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            now = now.AddDays(60);
            await Run(host, CreateTracker(HistoryPath));
            host.Fetch = _ => Failure();
            now = now.AddDays(30);
            await Run(host, CreateTracker(HistoryPath));
            now = now.AddDays(1);
            await Run(host, CreateTracker(HistoryPath));
            Assert.AreEqual(tries + 3, host.Fetched.Count, "A success starts the waits over at one day");
        }

        [Test]
        public async Task GamesThatKeepFailing_DoNotStopTheRun()
        {
            var host = new FakeHost { Fetch = id => id <= 5 ? Failure() : Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold) };
            var tracker = CreateTracker();
            for (var i = 1; i <= 6; i++)
            {
                var id = host.AddGame(i).Id;
                if (i <= 5)
                {
                    tracker.RecordFailure(id);
                    tracker.RecordFailure(id);
                }
            }

            var refresher = new RatingRefresher(host, tracker);
            await refresher.RunAsync(CancellationToken.None);
            Assert.AreEqual(6, host.Fetched.Count);
            Assert.IsFalse(refresher.StoppedEarly);
        }

        [Test]
        public void ManualFailure_DoesNotLengthenTheWait()
        {
            var id = Guid.NewGuid();
            var tracker = CreateTracker();
            for (var i = 0; i < 5; i++)
            {
                tracker.RecordResult(id, Failure());
            }

            now = now.AddDays(1);
            Assert.IsTrue(tracker.IsDue(id, new SteamDeckProtonDbSettings()));
        }

        private sealed class SteamReplyHandler : System.Net.Http.HttpMessageHandler
        {
            private readonly string body;

            public SteamReplyHandler(string body)
            {
                this.body = body;
            }

            protected override Task<System.Net.Http.HttpResponseMessage> SendAsync(System.Net.Http.HttpRequestMessage request, CancellationToken ct)
            {
                return Task.FromResult(new System.Net.Http.HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new System.Net.Http.StringContent(body) });
            }
        }

        // The first is what Steam sends for tools such as Steam Linux Runtime
        [TestCase("{\"success\":1,\"results\":[]}", false)]
        [TestCase("{\"success\":2,\"results\":[]}", true)]
        [TestCase("{\"success\":10,\"results\":[]}", true)]
        [TestCase("{\"success\":16}", true)]
        [TestCase("{\"success\":2,\"results\":{\"resolved_category\":3}}", true)]
        [TestCase("{\"success\":1.5,\"results\":[]}", true)]
        [TestCase("{\"results\":{\"success\":1,\"resolved_category\":3}}", true)]
        [TestCase("<html>busy</html>", true)]
        [TestCase("{\"success\":1,\"results\":{\"other\":1}}", true)]
        public async Task SteamDeckReplyWithoutAReport_IsAnAnswerNotAFailure(string body, bool isFailure)
        {
            var source = new LocalSteamDeckSource(new System.Net.Http.HttpClient(new SteamReplyHandler(body)), new RateLimiterService(100, 100));
            var result = await source.GetCompatibilityWithStatusAsync(1070560);
            Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
            Assert.AreEqual(isFailure, result.IsTransientFailure);
        }

        [TestCase("1", "2", null)]
        [TestCase("not-steam", "not-steam", "Corrected name")]
        public async Task GameCorrectedDuringLookup_DiscardsTheOldAppsResult(string oldId, string newId, string newName)
        {
            var host = new FakeHost { FindAppId = _ => 1 };
            host.Settings.TryNonSteamMatching = true;
            var game = host.AddGame(1, "steamdeck:playable");
            game.GameId = oldId;
            host.Fetch = _ =>
            {
                game.GameId = newId;
                game.Name = newName ?? game.Name;
                return Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold);
            };

            Assert.IsEmpty(await Run(host, CreateTracker()));
            CollectionAssert.AreEqual(new[] { "steamdeck:playable" }, host.TagsOf(game));
        }

        [Test]
        public async Task LateNoMatch_DoesNotReplaceAUserUpdate()
        {
            var host = new FakeHost();
            var tracker = CreateTracker();
            var game = host.AddGame(1);
            host.FindAppId = _ =>
            {
                tracker.RecordResult(game.Id, new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonFailed = true });
                return 0;
            };

            await Run(host, tracker);
            now = now.AddDays(1);
            Assert.IsTrue(tracker.IsDue(game.Id, host.Settings), "ProtonDB still has no answer");
        }

        [TestCase(true, 7)]
        [TestCase(false, 1)]
        public void FailuresRecordedBeforeALock_AreKeptUnlessALookupWorked(bool partial, int waitDays)
        {
            var id = Guid.NewGuid();
            var saved = CreateTracker(HistoryPath);
            saved.RecordFailure(id);
            saved.RecordFailure(id);

            RefreshTracker tracker;
            using (File.Open(HistoryPath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                tracker = CreateTracker(HistoryPath);
                tracker.RecordResult(id, new FetchResult { Deck = SteamDeckCompatibility.Verified, ProtonFailed = partial });
            }

            Assert.IsTrue(tracker.Save());
            Assert.AreEqual(waitDays == 7, CreateTracker(HistoryPath).KeepsFailing(id));
        }

        [TestCase(true)]
        [TestCase(false)]
        public void Apply_NeverShowsAHalfFinishedChange(bool hadRating)
        {
            var database = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings { EnableFeatures = true };
            var game = new Game("Portal 2");
            var updater = new MetadataUpdater(database, settings);
            var processor = new MetadataProcessor(settings);
            updater.Apply(game, processor.Map(620, hadRating ? SteamDeckCompatibility.Playable : SteamDeckCompatibility.Unknown, new ProtonDbResult { Tier = ProtonDbTier.Gold }));

            var seen = new List<string>();
            game.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(Game.TagIds))
                {
                    seen.Add(string.Join(",", database.GetTags().Where(t => game.TagIds.Contains(t.Id)).Select(t => t.Name).Where(n => n.StartsWith("steamdeck:"))));
                }
                else if (e.PropertyName == nameof(Game.FeatureIds))
                {
                    seen.Add(string.Join(",", database.GetFeatures().Where(f => game.FeatureIds.Contains(f.Id)).Select(f => f.Name).Where(n => n.StartsWith("Steamdeck"))));
                }
            };

            Assert.IsTrue(updater.Apply(game, processor.Map(620, SteamDeckCompatibility.Verified, new ProtonDbResult { Tier = ProtonDbTier.Gold })));
            CollectionAssert.AreEqual(new[] { "steamdeck:verified", "Steamdeck Verified" }, seen);
        }

        [Test]
        public void UnusableApiUrl_PreventsRefresh()
        {
            var settings = new SteamDeckProtonDbSettings { EnableAutoRefresh = true };
            Assert.IsTrue(RatingRefresher.CanRun(settings));
            settings.ProtonDbApiUrl = "http://example.com/{0}";
            Assert.IsFalse(RatingRefresher.CanRun(settings));
            settings.EnableProtonDbSync = false;
            Assert.IsTrue(RatingRefresher.CanRun(settings));
        }

        [Test]
        public void Tracker_SavesRatingsAndSurvivesADamagedFile()
        {
            var id = Guid.NewGuid();
            CreateTracker(HistoryPath).RecordResult(id, new FetchResult { Deck = SteamDeckCompatibility.Playable, ProtonSkipped = true });

            var reloaded = CreateTracker(HistoryPath);
            reloaded.GetKnownRatings(id, out var deck, out var proton);
            Assert.AreEqual(SteamDeckCompatibility.Playable, deck);
            Assert.IsNull(proton);
            Assert.IsFalse(reloaded.IsDue(id, new SteamDeckProtonDbSettings { EnableProtonDbSync = false }));

            File.WriteAllText(HistoryPath, "not json");
            Assert.IsFalse(CreateTracker(HistoryPath).IsTracked(id));
        }

        [Test]
        public void Tracker_IgnoresTimesInTheFuture()
        {
            var id = Guid.NewGuid();
            var tracker = CreateTracker();
            tracker.RecordResult(id, Result(SteamDeckCompatibility.Verified, ProtonDbTier.Gold));
            now = now.AddYears(-1);
            CollectionAssert.AreEqual(new[] { id }, tracker.GetDueGames(new[] { id }, new SteamDeckProtonDbSettings()));
        }

        [Test]
        public void ReadRatings_UsesCustomNamesAndFeatures()
        {
            var settings = new SteamDeckProtonDbSettings { EnableTags = false, EnableFeatures = true, ProtonDbFeaturePrefix = "Linux ", ProtonDbGoldRating = "Good" };
            RatingRefresher.ReadRatings(new[] { "steamdeck:verified" }, new[] { "linux good" }, settings, out var deck, out var proton);
            Assert.IsNull(deck);
            Assert.AreEqual(ProtonDbTier.Gold, proton);
        }

        [Test]
        public void Summarize_LimitsTheList()
        {
            var changes = Enumerable.Range(1, 7)
                .Select(i => RatingChange.Compare("G" + i, SteamDeckCompatibility.Playable, SteamDeckCompatibility.Verified, null, null))
                .ToList();
            var lines = RatingChange.Summarize(changes, 5).Split(new[] { Environment.NewLine }, StringSplitOptions.None);
            Assert.AreEqual(6, lines.Length);
            Assert.AreEqual("and 2 more", lines[5]);
        }

        [Test]
        public async Task ForceRefresh_SkipsTheCacheAndUpdatesIt()
        {
            var tier = ProtonDbTier.Gold;
            var proton = new FakeProtonClient((id, ct) => Task.FromResult(new ProtonDbResult { Tier = tier }));
            var deck = new FakeDeckSource(SteamDeckCompatibility.Verified);
            var fetcher = new MetadataFetcher(proton, deck);

            await fetcher.GetBothAsync(1);
            tier = ProtonDbTier.Platinum;
            Assert.AreEqual(ProtonDbTier.Gold, (await fetcher.GetBothAsync(1)).Proton.Tier);

            var refreshed = await fetcher.GetBothAsync(1, true);
            Assert.AreEqual(ProtonDbTier.Platinum, refreshed.Proton.Tier);
            Assert.IsFalse(refreshed.IsFullyCached);
            Assert.AreEqual(2, deck.Calls);
            Assert.AreEqual(ProtonDbTier.Platinum, (await fetcher.GetBothAsync(1)).Proton.Tier);
            Assert.AreEqual(2, proton.Calls);
        }
    }
}
