using NUnit.Framework;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Plugin = global::SteamDeckProtonDb.SteamDeckProtonDb;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class AppIdResolutionTests
    {
        private sealed class CapturingHttpHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> responder;

            public List<HttpRequestMessage> Requests { get; } = new List<HttpRequestMessage>();
            public List<string> CapturedUserAgents { get; } = new List<string>();
            public List<Uri> CapturedUris { get; } = new List<Uri>();

            public CapturingHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                this.responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                Requests.Add(request);
                CapturedUris.Add(request.RequestUri);
                CapturedUserAgents.Add(request.Headers.UserAgent?.ToString() ?? string.Empty);
                return Task.FromResult(responder(request));
            }
        }

        private sealed class SpyRateLimiter : IRateLimiterService
        {
            public int ProtonDbCalls { get; private set; }
            public int SteamStoreCalls { get; private set; }

            public Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                ProtonDbCalls++;
                return action(ct);
            }

            public Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                SteamStoreCalls++;
                return action(ct);
            }
        }

        #region SupportedFields

        [Test]
        public void SupportedFields_IncludesTagsFeaturesAndLinks()
        {
            var plugin = new Plugin(null, new SteamDeckProtonDbSettings());

            CollectionAssert.Contains(plugin.SupportedFields, MetadataField.Tags);
            CollectionAssert.Contains(plugin.SupportedFields, MetadataField.Features);
            CollectionAssert.Contains(plugin.SupportedFields, MetadataField.Links);
        }

        #endregion

        #region MatchSteamStoreSearchJson

        [Test]
        public void MatchSteamStoreSearchJson_ExactMatch_IdBeforeName()
        {
            var json = @"{""total"":1,""items"":[{""id"":620,""name"":""Portal 2""}]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, "Portal 2", allowFuzzy: false);

            Assert.AreEqual(620, appId);
        }

        [Test]
        public void MatchSteamStoreSearchJson_ExactMatch_NameBeforeId()
        {
            var json = @"{""total"":1,""items"":[{""type"":""app"",""name"":""Portal 2"",""id"":620}]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, "portal 2", allowFuzzy: false);

            Assert.AreEqual(620, appId);
        }

        [Test]
        public void MatchSteamStoreSearchJson_ExactMatch_HandlesEscapedQuotesAndUnicode()
        {
            var json = @"{""items"":[
                {""id"":13560,""name"":""Tom Clancy's \""Splinter Cell\""""},
                {""id"":782330,""name"":""DOOM\u2122 Eternal""}
            ]}";

            var quoteMatch = Plugin.MatchSteamStoreSearchJson(json, "Tom Clancy's \"Splinter Cell\"", allowFuzzy: false);
            var unicodeMatch = Plugin.MatchSteamStoreSearchJson(json, "DOOM\u2122 Eternal", allowFuzzy: false);

            Assert.AreEqual(13560, quoteMatch);
            Assert.AreEqual(782330, unicodeMatch);
        }

        [Test]
        public void MatchSteamStoreSearchJson_ExactMatch_PreferredOverEarlierFuzzyMatch()
        {
            var json = @"{""items"":[
                {""id"":100,""name"":""Portal 2 Soundtrack""},
                {""id"":620,""name"":""Portal 2""}
            ]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, "Portal 2", allowFuzzy: true);

            Assert.AreEqual(620, appId);
        }

        [Test]
        public void MatchSteamStoreSearchJson_FuzzyMatch_SucceedsWhenAllowed()
        {
            var json = @"{""items"":[{""id"":292030,""name"":""Witcher 3: Wild Hunt""}]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, "The Witcher 3", allowFuzzy: true);

            Assert.AreEqual(292030, appId);
        }

        [Test]
        public void MatchSteamStoreSearchJson_FuzzyMatch_ReturnsZeroWhenDisallowed()
        {
            var json = @"{""items"":[{""id"":292030,""name"":""Witcher 3: Wild Hunt""}]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, "The Witcher 3", allowFuzzy: false);

            Assert.AreEqual(0, appId);
        }

        [Test]
        public void MatchSteamStoreSearchJson_FuzzyMatch_RejectsMismatchedSequels()
        {
            var portalJson = @"{""items"":[{""id"":400,""name"":""Portal""}]}";
            var gtaJson = @"{""items"":[{""id"":12210,""name"":""Grand Theft Auto 4""}]}";

            Assert.AreEqual(0, Plugin.MatchSteamStoreSearchJson(portalJson, "Portal 2", allowFuzzy: true));
            Assert.AreEqual(0, Plugin.MatchSteamStoreSearchJson(gtaJson, "Grand Theft Auto 5", allowFuzzy: true));
        }

        [TestCase("The")]
        [TestCase("!!!")]
        [TestCase("a an")]
        [TestCase("   ")]
        public void MatchSteamStoreSearchJson_EmptyNormalizedTitle_ReturnsZeroEvenWhenFuzzyAllowed(string title)
        {
            var json = @"{""items"":[{""id"":620,""name"":""Portal 2""}]}";

            var appId = Plugin.MatchSteamStoreSearchJson(json, title, allowFuzzy: true);

            Assert.AreEqual(0, appId);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("not json at all")]
        [TestCase("{invalid json")]
        [TestCase("{}")]
        [TestCase(@"{""items"":[]}")]
        [TestCase(@"{""items"":null}")]
        public void MatchSteamStoreSearchJson_MalformedOrEmptyJson_ReturnsZero(string json)
        {
            var appId = Plugin.MatchSteamStoreSearchJson(json, "Portal 2", allowFuzzy: true);

            Assert.AreEqual(0, appId);
        }

        #endregion

        #region HasPluginFeatures

        [TestCase("Steamdeck Verified")]
        [TestCase("Steamdeck Playable")]
        [TestCase("Steamdeck Unsupported")]
        [TestCase("Protondb Platinum")]
        [TestCase("Protondb Gold")]
        [TestCase("steamdeck playable")]
        [TestCase("STEAMDECK UNSUPPORTED")]
        [TestCase("protondb silver")]
        public void HasPluginFeatures_DetectsDefaultPluginFeaturesCaseInsensitively(string featureName)
        {
            var settings = new SteamDeckProtonDbSettings();
            var feature = new GameFeature { Id = Guid.NewGuid(), Name = featureName };
            var game = new Game("Test Game")
            {
                FeatureIds = new List<Guid> { feature.Id }
            };

            var result = Plugin.HasPluginFeatures(game, new[] { feature }, settings);

            Assert.IsTrue(result);
        }

        [TestCase("Deck Ready")]
        [TestCase("Deck Playable")]
        [TestCase("Deck Broken")]
        [TestCase("PDB: Gold")]
        public void HasPluginFeatures_DetectsCustomConfiguredFeatureNames(string featureName)
        {
            var settings = new SteamDeckProtonDbSettings
            {
                SteamDeckVerifiedFeature = "Deck Ready",
                SteamDeckPlayableFeature = "Deck Playable",
                SteamDeckUnsupportedFeature = "Deck Broken",
                ProtonDbFeaturePrefix = "PDB: "
            };
            var feature = new GameFeature { Id = Guid.NewGuid(), Name = featureName };
            var game = new Game("Test Game")
            {
                FeatureIds = new List<Guid> { feature.Id }
            };

            var result = Plugin.HasPluginFeatures(game, new[] { feature }, settings);

            Assert.IsTrue(result);
        }

        [Test]
        public void HasPluginFeatures_ReturnsFalseForUnrelatedUserFeatures()
        {
            var settings = new SteamDeckProtonDbSettings();
            var userFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Singleplayer" };
            var controllerFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Full Controller Support" };
            var unassignedPluginFeature = new GameFeature { Id = Guid.NewGuid(), Name = "Steamdeck Playable" };

            var game = new Game("Test Game")
            {
                FeatureIds = new List<Guid> { userFeature.Id, controllerFeature.Id }
            };

            var result = Plugin.HasPluginFeatures(
                game,
                new[] { userFeature, controllerFeature, unassignedPluginFeature },
                settings);

            Assert.IsFalse(result);
        }

        #endregion

        #region HasPluginTags

        [TestCase("steamdeck:verified")]
        [TestCase("steamdeck:playable")]
        [TestCase("steamdeck:unsupported")]
        [TestCase("protondb:gold")]
        [TestCase("PROTONDB:PLATINUM")]
        [TestCase("STEAMDECK:PLAYABLE")]
        public void HasPluginTags_DetectsSteamDeckAndProtonDbTags(string tagName)
        {
            var settings = new SteamDeckProtonDbSettings();
            var tag = new Tag { Id = Guid.NewGuid(), Name = tagName };
            var game = new Game("Test Game")
            {
                TagIds = new List<Guid> { tag.Id }
            };

            var result = Plugin.HasPluginTags(game, new[] { tag }, settings);

            Assert.IsTrue(result);
        }

        [Test]
        public void HasPluginTags_IgnoresUnrelatedTags()
        {
            var settings = new SteamDeckProtonDbSettings();
            var userTag = new Tag { Id = Guid.NewGuid(), Name = "favorite" };
            var genreTag = new Tag { Id = Guid.NewGuid(), Name = "indie" };
            var unassignedPluginTag = new Tag { Id = Guid.NewGuid(), Name = "steamdeck:verified" };

            var game = new Game("Test Game")
            {
                TagIds = new List<Guid> { userTag.Id, genreTag.Id }
            };

            var result = Plugin.HasPluginTags(
                game,
                new[] { userTag, genreTag, unassignedPluginTag },
                settings);

            Assert.IsFalse(result);
        }

        #endregion

        #region TryGetAppIdFromSteamApiAsync

        [Test]
        public async Task TryGetAppIdFromSteamApiAsync_SendsUserAgent_UsesRateLimiter_AndParsesExactMatch()
        {
            var json = @"{""total"":1,""items"":[{""type"":""app"",""name"":""Portal 2"",""id"":620}]}";
            var settings = new SteamDeckProtonDbSettings
            {
                AllowFuzzyNonSteamMatching = false
            };
            var plugin = new Plugin(null, settings);
            var spyLimiter = new SpyRateLimiter();

            using (var handler = new CapturingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            }))
            using (var client = new HttpClient(handler))
            {
                var appId = await plugin.TryGetAppIdFromSteamApiAsync(new Game("Portal 2"), client, spyLimiter);

                Assert.AreEqual(620, appId);
                Assert.AreEqual(1, spyLimiter.SteamStoreCalls, "Expected call to route through ExecuteSteamStoreAsync");
                Assert.AreEqual(0, spyLimiter.ProtonDbCalls);
                Assert.AreEqual(1, handler.CapturedUserAgents.Count);
                Assert.AreEqual(Constants.UserAgent, handler.CapturedUserAgents.Single());
                StringAssert.Contains("store.steampowered.com/api/storesearch/", handler.CapturedUris.Single().AbsoluteUri);
            }
        }

        [Test]
        public async Task TryGetAppIdFromSteamApiAsync_RespectsAllowFuzzyNonSteamMatchingSetting()
        {
            var json = @"{""items"":[{""id"":292030,""name"":""Witcher 3: Wild Hunt""}]}";
            var rateLimiter = new RateLimiterService(protonDbRateLimitMs: 1, steamStoreRateLimitMs: 1);

            var pluginNoFuzzy = new Plugin(null, new SteamDeckProtonDbSettings { AllowFuzzyNonSteamMatching = false });
            var pluginWithFuzzy = new Plugin(null, new SteamDeckProtonDbSettings { AllowFuzzyNonSteamMatching = true });

            using (var handler = new CapturingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            }))
            using (var client = new HttpClient(handler))
            {
                var idWithoutFuzzy = await pluginNoFuzzy.TryGetAppIdFromSteamApiAsync(new Game("The Witcher 3"), client, rateLimiter);
                var idWithFuzzy = await pluginWithFuzzy.TryGetAppIdFromSteamApiAsync(new Game("The Witcher 3"), client, rateLimiter);

                Assert.AreEqual(0, idWithoutFuzzy, "Fuzzy match should be rejected when AllowFuzzyNonSteamMatching is false");
                Assert.AreEqual(292030, idWithFuzzy, "Fuzzy match should succeed when AllowFuzzyNonSteamMatching is true");
            }
        }

        [Test]
        public async Task TryGetAppIdFromSteamApiAsync_NonSuccessStatus_ReturnsZero()
        {
            var plugin = new Plugin(null, new SteamDeckProtonDbSettings { AllowFuzzyNonSteamMatching = true });
            var spyLimiter = new SpyRateLimiter();

            using (var handler = new CapturingHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.NotFound)))
            using (var client = new HttpClient(handler))
            {
                var appId = await plugin.TryGetAppIdFromSteamApiAsync(new Game("Portal 2"), client, spyLimiter);

                Assert.AreEqual(0, appId);
                Assert.AreEqual(1, spyLimiter.SteamStoreCalls);
            }
        }

        #endregion
    }
}
