using NUnit.Framework;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class ProviderSettingsTests
    {
        private sealed class CountingProtonClient : IProtonDbClient
        {
            public int Calls { get; private set; }
            private readonly ProtonDbResult result;

            public CountingProtonClient(ProtonDbResult result)
            {
                this.result = result;
            }

            public Task<ProtonDbResult> GetGameSummaryAsync(int appId, CancellationToken ct = default)
            {
                Calls++;
                return Task.FromResult(result);
            }
        }

        private sealed class CountingDeckSource : ISteamDeckSource
        {
            public int Calls { get; private set; }
            private readonly SteamDeckCompatibility result;

            public CountingDeckSource(SteamDeckCompatibility result)
            {
                this.result = result;
            }

            public Task<SteamDeckCompatibility> GetCompatibilityAsync(int appId, CancellationToken ct = default)
            {
                Calls++;
                return Task.FromResult(result);
            }
        }

        private static SteamDeckProtonDbProvider CreateProvider(
            SteamDeckProtonDbSettings settings,
            out CountingProtonClient protonClient,
            out CountingDeckSource deckSource,
            Game game = null,
            Func<Game, int> appIdResolver = null,
            ProtonDbResult protonResult = null,
            SteamDeckCompatibility deckResult = SteamDeckCompatibility.Verified)
        {
            protonClient = new CountingProtonClient(protonResult ?? new ProtonDbResult
            {
                Tier = ProtonDbTier.Gold,
                Url = "https://www.protondb.com/app/220"
            });
            deckSource = new CountingDeckSource(deckResult);
            var fetcher = new MetadataFetcher(
                protonClient,
                deckSource,
                new InMemoryCacheManager(),
                settings.CacheTtlMinutes,
                settings.EnableProtonDbSync,
                settings.EnableSteamDeckSync);

            var options = new MetadataRequestOptions(game ?? new Game("Half-Life 2") { GameId = "220" }, true);
            return new SteamDeckProtonDbProvider(options, settings, fetcher, appIdResolver ?? (_ => 220));
        }

        [Test]
        public void AvailableFields_ContainsTagsFeaturesAndLinks()
        {
            var settings = new SteamDeckProtonDbSettings();
            var provider = CreateProvider(settings, out _, out _);

            CollectionAssert.Contains(provider.AvailableFields, MetadataField.Tags);
            CollectionAssert.Contains(provider.AvailableFields, MetadataField.Features);
            CollectionAssert.Contains(provider.AvailableFields, MetadataField.Links);
        }

        [Test]
        public void GetTags_WhenDisabled_ReturnsEmptyAndDoesNotInvokeFetcher()
        {
            var resolverCalls = 0;
            var settings = new SteamDeckProtonDbSettings { EnableTags = false };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource, appIdResolver: _ =>
            {
                resolverCalls++;
                return 220;
            });

            var tags = provider.GetTags(new GetMetadataFieldArgs()).ToList();

            Assert.IsEmpty(tags);
            Assert.AreEqual(0, resolverCalls, "AppId resolver should not be invoked when tags are disabled");
            Assert.AreEqual(0, protonClient.Calls, "ProtonDB client should not be called when tags are disabled");
            Assert.AreEqual(0, deckSource.Calls, "Steam Deck source should not be called when tags are disabled");
        }

        [Test]
        public void GetTags_WhenEnabled_ReturnsExpectedTags()
        {
            var settings = new SteamDeckProtonDbSettings { EnableTags = true };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource);

            var tags = provider.GetTags(new GetMetadataFieldArgs())
                .OfType<MetadataNameProperty>()
                .Select(p => p.Name)
                .ToList();

            CollectionAssert.Contains(tags, "steamdeck:verified");
            CollectionAssert.Contains(tags, "protondb:gold");
            Assert.AreEqual(1, protonClient.Calls);
            Assert.AreEqual(1, deckSource.Calls);
        }

        [Test]
        public void GetFeatures_WhenDisabled_ReturnsEmptyAndDoesNotInvokeFetcher()
        {
            var resolverCalls = 0;
            var settings = new SteamDeckProtonDbSettings { EnableFeatures = false };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource, appIdResolver: _ =>
            {
                resolverCalls++;
                return 220;
            });

            var features = provider.GetFeatures(new GetMetadataFieldArgs()).ToList();

            Assert.IsEmpty(features);
            Assert.AreEqual(0, resolverCalls, "AppId resolver should not be invoked when features are disabled");
            Assert.AreEqual(0, protonClient.Calls, "ProtonDB client should not be called when features are disabled");
            Assert.AreEqual(0, deckSource.Calls, "Steam Deck source should not be called when features are disabled");
        }

        [Test]
        public void GetFeatures_WhenEnabled_ReturnsExpectedFeatures()
        {
            var settings = new SteamDeckProtonDbSettings { EnableFeatures = true };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource);

            var features = provider.GetFeatures(new GetMetadataFieldArgs())
                .OfType<MetadataNameProperty>()
                .Select(p => p.Name)
                .ToList();

            CollectionAssert.Contains(features, "Steamdeck Verified");
            CollectionAssert.Contains(features, "Protondb Gold");
            Assert.AreEqual(1, protonClient.Calls);
            Assert.AreEqual(1, deckSource.Calls);
        }

        [Test]
        public void GetLinks_WhenDisabled_ReturnsEmptyAndDoesNotInvokeFetcher()
        {
            var resolverCalls = 0;
            var settings = new SteamDeckProtonDbSettings { EnableProtonDbLink = false };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource, appIdResolver: _ =>
            {
                resolverCalls++;
                return 220;
            });

            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.IsEmpty(links);
            Assert.AreEqual(0, resolverCalls, "AppId resolver should not be invoked when ProtonDB link is disabled");
            Assert.AreEqual(0, protonClient.Calls, "ProtonDB client should not be called when ProtonDB link is disabled");
            Assert.AreEqual(0, deckSource.Calls, "Steam Deck source should not be called when ProtonDB link is disabled");
        }

        [Test]
        public void GetLinks_WhenEnabled_ReturnsProtonDbLink()
        {
            var settings = new SteamDeckProtonDbSettings { EnableProtonDbLink = true };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource);

            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.AreEqual(1, links.Count);
            Assert.AreEqual("ProtonDB", links[0].Name);
            Assert.AreEqual("https://www.protondb.com/app/220", links[0].Url);
            Assert.AreEqual(1, protonClient.Calls);
            Assert.AreEqual(1, deckSource.Calls);
        }

        [Test]
        public void GetLinks_WhenEnabledAndDuplicateExists_SkipsDuplicateLink()
        {
            var game = new Game("Half-Life 2")
            {
                GameId = "220",
                Links = new ObservableCollection<Link>
                {
                    new Link("ProtonDB", "https://www.protondb.com/app/220")
                }
            };
            var settings = new SteamDeckProtonDbSettings { EnableProtonDbLink = true };
            var provider = CreateProvider(settings, out _, out _, game: game);

            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.IsEmpty(links);
        }

        [Test]
        public void MultipleFieldCalls_WhenSteamDeckSyncDisabled_FetchesAtMostOnce()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true,
                EnableProtonDbSync = true,
                EnableSteamDeckSync = false
            };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource);

            var tags = provider.GetTags(new GetMetadataFieldArgs()).ToList();
            var features = provider.GetFeatures(new GetMetadataFieldArgs()).ToList();
            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.AreEqual(1, protonClient.Calls, "ProtonDB client should only be called once across GetTags/GetFeatures/GetLinks");
            Assert.AreEqual(0, deckSource.Calls, "Steam Deck source should not be called when EnableSteamDeckSync is false");
            Assert.IsNotEmpty(tags);
            Assert.IsNotEmpty(features);
            Assert.IsNotEmpty(links);
        }

        [Test]
        public void MultipleFieldCalls_WhenProtonDbSyncDisabled_FetchesAtMostOnce()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true,
                EnableProtonDbSync = false,
                EnableSteamDeckSync = true
            };
            var provider = CreateProvider(settings, out var protonClient, out var deckSource);

            var tags = provider.GetTags(new GetMetadataFieldArgs()).ToList();
            var features = provider.GetFeatures(new GetMetadataFieldArgs()).ToList();
            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.AreEqual(0, protonClient.Calls, "ProtonDB client should not be called when EnableProtonDbSync is false");
            Assert.AreEqual(1, deckSource.Calls, "Steam Deck source should only be called once across GetTags/GetFeatures/GetLinks");
            Assert.IsNotEmpty(tags);
            Assert.IsNotEmpty(features);
            Assert.IsEmpty(links);
        }

        [Test]
        public void MultipleFieldCalls_WhenBothSourcesReturnUnknown_FetchesAtMostOnce()
        {
            var settings = new SteamDeckProtonDbSettings
            {
                EnableTags = true,
                EnableFeatures = true,
                EnableProtonDbLink = true,
                EnableProtonDbSync = true,
                EnableSteamDeckSync = true
            };
            var provider = CreateProvider(
                settings,
                out var protonClient,
                out var deckSource,
                protonResult: new ProtonDbResult { Tier = ProtonDbTier.Unknown, IsTransientFailure = false },
                deckResult: SteamDeckCompatibility.Unknown);

            var tags = provider.GetTags(new GetMetadataFieldArgs()).ToList();
            var features = provider.GetFeatures(new GetMetadataFieldArgs()).ToList();
            var links = provider.GetLinks(new GetMetadataFieldArgs()).ToList();

            Assert.AreEqual(1, protonClient.Calls, "ProtonDB client should be called at most once even when returning Unknown");
            Assert.AreEqual(1, deckSource.Calls, "Steam Deck source should be called at most once even when returning Unknown");
            Assert.IsEmpty(tags);
            Assert.IsEmpty(features);
            Assert.IsEmpty(links);
        }
    }
}
