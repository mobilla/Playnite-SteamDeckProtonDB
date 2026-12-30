using NUnit.Framework;
using System.Threading;
using System.Threading.Tasks;
using System;

namespace SteamDeckProtonDb.Tests
{
    public class FakeProtonClient : IProtonDbClient
    {
        public int Calls = 0;
        private readonly ProtonDbResult result;
        private readonly Func<int, CancellationToken, Task<ProtonDbResult>> handler;

        public FakeProtonClient(ProtonDbResult result)
        {
            this.result = result;
        }

        public FakeProtonClient(Func<int, CancellationToken, Task<ProtonDbResult>> handler)
        {
            this.handler = handler;
        }

        public Task<ProtonDbResult> GetGameSummaryAsync(int appId, System.Threading.CancellationToken ct = default)
        {
            Calls++;
            if (handler != null)
            {
                return handler(appId, ct);
            }
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    public class FakeDeckSource : ISteamDeckSource
    {
        public int Calls = 0;
        private readonly SteamDeckCompatibility result;
        private readonly Func<int, CancellationToken, Task<SteamDeckCompatibility>> handler;

        public FakeDeckSource(SteamDeckCompatibility result)
        {
            this.result = result;
        }

        public FakeDeckSource(Func<int, CancellationToken, Task<SteamDeckCompatibility>> handler)
        {
            this.handler = handler;
        }

        public Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, System.Threading.CancellationToken ct = default)
        {
            Calls++;
            if (handler != null)
            {
                return handler(appId, ct);
            }
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    public class FakeStatusDeckSource : ISteamDeckSourceWithStatus
    {
        public int Calls = 0;
        private readonly SteamDeckFetchResult result;
        private readonly Func<int, CancellationToken, Task<SteamDeckFetchResult>> handler;

        public FakeStatusDeckSource(SteamDeckFetchResult result)
        {
            this.result = result;
        }

        public FakeStatusDeckSource(Func<int, CancellationToken, Task<SteamDeckFetchResult>> handler)
        {
            this.handler = handler;
        }

        public async Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, CancellationToken ct = default)
        {
            var r = await GetCompatibilityWithStatusAsync(appId, ct).ConfigureAwait(false);
            return r?.Compatibility ?? SteamDeckCompatibility.Unknown;
        }

        public Task<SteamDeckFetchResult> GetCompatibilityWithStatusAsync(int appId, CancellationToken ct = default)
        {
            Calls++;
            if (handler != null)
            {
                return handler(appId, ct);
            }
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(result);
        }
    }

    [TestFixture]
    public class MetadataFetcherTests
    {
        [Test]
        public async Task CachesProtonAndDeckResults()
        {
            var proton = new ProtonDbResult { Tier = ProtonDbTier.Gold, Url = "http://x" };
            var fakeProton = new FakeProtonClient(proton);
            var fakeDeck = new FakeDeckSource(SteamDeckCompatibility.Playable);
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var r1 = await fetcher.GetBothAsync(100);
            var r2 = await fetcher.GetBothAsync(100);

            Assert.IsNotNull(r1);
            Assert.IsNotNull(r2);
            Assert.AreEqual(1, fakeProton.Calls, "Proton client should be called only once due to cache");
            Assert.AreEqual(1, fakeDeck.Calls, "Deck source should be called only once due to cache");
        }

        [Test]
        public async Task TransientProtonDbFailure_IsNotCached()
        {
            var transientResult = new ProtonDbResult
            {
                Tier = ProtonDbTier.Unknown,
                Url = "https://www.protondb.com/app/200",
                IsTransientFailure = true
            };
            var fakeProton = new FakeProtonClient(transientResult);
            var fakeDeck = new FakeDeckSource(SteamDeckCompatibility.Verified);
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var r1 = await fetcher.GetBothAsync(200);
            var r2 = await fetcher.GetBothAsync(200);

            Assert.AreEqual(2, fakeProton.Calls, "Transient ProtonDB failures should not be cached and should re-fetch");
            Assert.IsFalse(r1.ProtonFromCache);
            Assert.IsFalse(r2.ProtonFromCache);
            Assert.IsFalse(fetcher.TryGetCachedProtonDbSummary(200, out _));
        }

        [Test]
        public async Task ConfirmedProtonDbUnknown_IsCached()
        {
            var confirmedUnknown = new ProtonDbResult
            {
                Tier = ProtonDbTier.Unknown,
                Url = "https://www.protondb.com/app/201",
                IsTransientFailure = false
            };
            var fakeProton = new FakeProtonClient(confirmedUnknown);
            var fakeDeck = new FakeDeckSource(SteamDeckCompatibility.Verified);
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var r1 = await fetcher.GetBothAsync(201);
            var r2 = await fetcher.GetBothAsync(201);

            Assert.AreEqual(1, fakeProton.Calls, "Confirmed ProtonDB Unknown should be cached");
            Assert.IsFalse(r1.ProtonFromCache);
            Assert.IsTrue(r2.ProtonFromCache);
            Assert.IsTrue(fetcher.TryGetCachedProtonDbSummary(201, out var cached));
            Assert.AreEqual(ProtonDbTier.Unknown, cached.Tier);
        }

        [Test]
        public async Task TransientSteamDeckFailure_IsNotCached()
        {
            var fakeProton = new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Gold });
            var fakeDeck = new FakeStatusDeckSource(new SteamDeckFetchResult
            {
                Compatibility = SteamDeckCompatibility.Unknown,
                IsTransientFailure = true
            });
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var r1 = await fetcher.GetBothAsync(300);
            var r2 = await fetcher.GetBothAsync(300);

            Assert.AreEqual(2, fakeDeck.Calls, "Transient Steam Deck failures should not be cached and should re-fetch");
            Assert.IsFalse(r1.DeckFromCache);
            Assert.IsFalse(r2.DeckFromCache);
            Assert.IsFalse(fetcher.TryGetCachedDeckCompatibility(300, out _));
        }

        [Test]
        public async Task ConfirmedSteamDeckUnknown_IsCached()
        {
            var fakeProton = new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Gold });
            var fakeDeck = new FakeStatusDeckSource(new SteamDeckFetchResult
            {
                Compatibility = SteamDeckCompatibility.Unknown,
                IsTransientFailure = false
            });
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var r1 = await fetcher.GetBothAsync(301);
            var r2 = await fetcher.GetBothAsync(301);

            Assert.AreEqual(1, fakeDeck.Calls, "Confirmed Steam Deck Unknown should be cached");
            Assert.IsFalse(r1.DeckFromCache);
            Assert.IsTrue(r2.DeckFromCache);
            Assert.IsTrue(fetcher.TryGetCachedDeckCompatibility(301, out var cached));
            Assert.AreEqual(SteamDeckCompatibility.Unknown, cached);
        }

        [Test]
        public async Task GetBothAsync_TracksCacheFlagsAccurately()
        {
            var fakeProton = new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Platinum, Url = "https://www.protondb.com/app/400" });
            var fakeDeck = new FakeDeckSource(SteamDeckCompatibility.Verified);
            var cache = new InMemoryCacheManager();
            var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

            var first = await fetcher.GetBothAsync(400);
            Assert.IsFalse(first.ProtonFromCache);
            Assert.IsFalse(first.DeckFromCache);
            Assert.IsFalse(first.IsFullyCached);

            var second = await fetcher.GetBothAsync(400);
            Assert.IsTrue(second.ProtonFromCache);
            Assert.IsTrue(second.DeckFromCache);
            Assert.IsTrue(second.IsFullyCached);
        }

        [Test]
        public async Task GetBothAsync_DisabledSyncSources_AreTreatedAsFromCache()
        {
            var fakeProton = new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Gold });
            var fakeDeck = new FakeDeckSource(SteamDeckCompatibility.Playable);

            var protonDisabledFetcher = new global::SteamDeckProtonDb.MetadataFetcher(
                fakeProton, fakeDeck, new InMemoryCacheManager(), 1440, enableProtonDbSync: false, enableSteamDeckSync: true);

            var r1 = await protonDisabledFetcher.GetBothAsync(500);
            Assert.IsTrue(r1.ProtonFromCache, "Disabled ProtonDB sync should report ProtonFromCache = true");
            Assert.IsFalse(r1.DeckFromCache);
            Assert.IsFalse(r1.IsFullyCached);
            Assert.AreEqual(0, fakeProton.Calls);

            var r2 = await protonDisabledFetcher.GetBothAsync(500);
            Assert.IsTrue(r2.ProtonFromCache);
            Assert.IsTrue(r2.DeckFromCache);
            Assert.IsTrue(r2.IsFullyCached);

            var deckDisabledFetcher = new global::SteamDeckProtonDb.MetadataFetcher(
                fakeProton, fakeDeck, new InMemoryCacheManager(), 1440, enableProtonDbSync: true, enableSteamDeckSync: false);

            var r3 = await deckDisabledFetcher.GetBothAsync(501);
            Assert.IsFalse(r3.ProtonFromCache);
            Assert.IsTrue(r3.DeckFromCache, "Disabled Steam Deck sync should report DeckFromCache = true");
            Assert.IsFalse(r3.IsFullyCached);

            var r4 = await deckDisabledFetcher.GetBothAsync(501);
            Assert.IsTrue(r4.IsFullyCached);
        }

        [Test]
        public void GetBothAsync_WhenCancelled_ThrowsOperationCanceledExceptionAndDoesNotCache()
        {
            var cache = new InMemoryCacheManager();
            using (var cts = new CancellationTokenSource())
            {
                var fakeProton = new FakeProtonClient((appId, ct) =>
                {
                    cts.Cancel();
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(new ProtonDbResult { Tier = ProtonDbTier.Gold });
                });
                var fakeDeck = new FakeDeckSource((appId, ct) =>
                {
                    ct.ThrowIfCancellationRequested();
                    return Task.FromResult(SteamDeckCompatibility.Verified);
                });
                var fetcher = new global::SteamDeckProtonDb.MetadataFetcher(fakeProton, fakeDeck, cache, 1440);

                Assert.ThrowsAsync<OperationCanceledException>(async () => await fetcher.GetBothAsync(600, cts.Token));
                Assert.IsFalse(fetcher.TryGetCachedProtonDbSummary(600, out _), "Cancelled ProtonDB fetch should not cache");
                Assert.IsFalse(fetcher.TryGetCachedDeckCompatibility(600, out _), "Cancelled Steam Deck fetch should not cache");
            }
        }
    }
}
