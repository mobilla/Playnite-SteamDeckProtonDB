using NUnit.Framework;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Runtime.Remoting.Messaging;
using System.Runtime.Remoting.Proxies;
using System.Threading;
using System.Threading.Tasks;
using Plugin = SteamDeckProtonDb.SteamDeckProtonDb;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class RequestSafetyTests
    {
        private sealed class RecordingHandler : HttpMessageHandler
        {
            private readonly Func<Uri, HttpResponseMessage> responder;

            public List<Uri> Uris { get; } = new List<Uri>();

            public RecordingHandler(Func<Uri, HttpResponseMessage> responder)
            {
                this.responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
            {
                Uris.Add(request.RequestUri);
                return Task.FromResult(responder(request.RequestUri));
            }
        }

        // No Content-Length, like a chunked response
        private sealed class EndlessStream : Stream
        {
            public long TotalRead { get; private set; }
            public override int Read(byte[] buffer, int offset, int count)
            {
                TotalRead += count;
                return count;
            }

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // Never returns data until it is disposed
        private sealed class StalledStream : Stream
        {
            private readonly TaskCompletionSource<int> read = new TaskCompletionSource<int>();

            public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => read.Task;
            protected override void Dispose(bool disposing) => read.TrySetException(new ObjectDisposedException("stream"));

            public override bool CanRead => true;
            public override bool CanSeek => false;
            public override bool CanWrite => false;
            public override long Length => throw new NotSupportedException();
            public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
            public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
            public override void Flush() { }
            public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
            public override void SetLength(long value) => throw new NotSupportedException();
            public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        }

        // Cancels when the finished body is closed, which is after the last check inside the read
        private sealed class CancelOnCloseStream : MemoryStream
        {
            private readonly CancellationTokenSource cts;

            public CancelOnCloseStream(CancellationTokenSource cts) : base(new byte[10])
            {
                this.cts = cts;
            }

            protected override void Dispose(bool disposing)
            {
                base.Dispose(disposing);
                cts.Cancel();
            }
        }

        // An IPlayniteAPI that only has notifications
        private sealed class PlayniteApiProxy : RealProxy
        {
            private readonly INotificationsAPI notifications;

            public PlayniteApiProxy(INotificationsAPI notifications) : base(typeof(IPlayniteAPI))
            {
                this.notifications = notifications;
            }

            public override IMessage Invoke(IMessage msg)
            {
                var call = (IMethodCallMessage)msg;
                return new ReturnMessage(call.MethodName == "get_Notifications" ? notifications : null, null, 0, call.LogicalCallContext, call);
            }
        }

        private sealed class FakeNotifications : INotificationsAPI
        {
            public ObservableCollection<NotificationMessage> Messages { get; } = new ObservableCollection<NotificationMessage>();
            public int Count => Messages.Count;
            public void Add(NotificationMessage message) => Messages.Add(message);
            public void Add(string id, string text, NotificationType type) => Messages.Add(new NotificationMessage(id, text, type));
            public void Remove(string id)
            {
                foreach (var message in Messages.Where(m => m.Id == id).ToList())
                {
                    Messages.Remove(message);
                }
            }

            public void RemoveAll() => Messages.Clear();
        }

        private static HttpResponseMessage Json(string json)
        {
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
        }

        private static HttpResponseMessage Redirect(string location)
        {
            var response = new HttpResponseMessage(HttpStatusCode.Redirect);
            response.Headers.Location = new Uri(location, UriKind.RelativeOrAbsolute);
            return response;
        }

        private static ProtonDbClient CreateClient(HttpMessageHandler handler, string apiUrl = null)
        {
            return new ProtonDbClient(handler, apiUrl, new RateLimiterService(100, 100));
        }

        [TestCase("http://example.com/{0}.json")]
        [TestCase("http://localhost.example.com/{0}.json")]
        [TestCase("https://example.com/no-placeholder.json")]
        [TestCase("https://example.com/{0}/{1}")]
        [TestCase("")]
        public async Task UnusableApiUrl_SendsNothing(string apiUrl)
        {
            using (var handler = new RecordingHandler(_ => Json("{ \"tier\": \"gold\" }")))
            using (var client = CreateClient(handler, apiUrl))
            {
                var result = await client.GetGameSummaryAsync(220);

                Assert.IsEmpty(handler.Uris);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.IsTrue(result.IsTransientFailure, "Must not be cached as a real result");
            }
        }

        [Test]
        public async Task LocalHttpUrl_IsUsedIncludingItsOwnRedirects()
        {
            using (var handler = new RecordingHandler(uri => uri.AbsolutePath == "/moved.json" ? Json("{ \"tier\": \"gold\" }") : Redirect("/moved.json")))
            using (var client = CreateClient(handler, "http://localhost:8080/{0}.json"))
            {
                Assert.AreEqual(ProtonDbTier.Gold, (await client.GetGameSummaryAsync(220)).Tier);
                Assert.AreEqual("http://localhost:8080/moved.json", handler.Uris.Last().AbsoluteUri);
            }
        }

        [Test]
        public async Task LocalHttpUrl_CannotRedirectToHttpElsewhere()
        {
            using (var handler = new RecordingHandler(_ => Redirect("http://example.com/220.json")))
            using (var client = CreateClient(handler, "http://localhost:8080/{0}.json"))
            {
                Assert.IsTrue((await client.GetGameSummaryAsync(220)).IsTransientFailure);
                Assert.AreEqual(1, handler.Uris.Count);
            }
        }

        [TestCase("http://www.protondb.com/220.json")]
        [TestCase("http://localhost:8080/220.json")]
        public async Task RedirectToHttp_IsNotFollowedOrRetried(string location)
        {
            using (var handler = new RecordingHandler(_ => Redirect(location)))
            using (var client = CreateClient(handler))
            {
                var result = await client.GetGameSummaryAsync(220);

                Assert.AreEqual(1, handler.Uris.Count);
                Assert.AreEqual(Uri.UriSchemeHttps, handler.Uris[0].Scheme);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task RedirectToHttps_IsFollowed()
        {
            using (var handler = new RecordingHandler(uri => uri.AbsolutePath == "/moved.json" ? Json("{ \"tier\": \"gold\" }") : Redirect("/moved.json")))
            using (var client = CreateClient(handler))
            {
                var result = await client.GetGameSummaryAsync(220);

                Assert.AreEqual(ProtonDbTier.Gold, result.Tier);
                Assert.AreEqual("https://www.protondb.com/moved.json", handler.Uris.Last().AbsoluteUri);
            }
        }

        [Test]
        public async Task RedirectLoop_Stops()
        {
            using (var handler = new RecordingHandler(uri => Redirect(uri.AbsoluteUri)))
            using (var client = CreateClient(handler))
            {
                var result = await client.GetGameSummaryAsync(220);

                Assert.AreEqual(SafeHttp.MaxRedirects + 1, handler.Uris.Count);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public void DefaultClient_DoesNotFollowRedirectsItself()
        {
            // The only place production clients are made. A handler that follows redirects would bypass SafeHttp.
            using (var client = SafeHttp.CreateClient())
            {
                var field = typeof(HttpMessageInvoker).GetField("handler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    ?? typeof(HttpMessageInvoker).GetField("_handler", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.IsNotNull(field);
                Assert.IsFalse(((HttpClientHandler)field.GetValue(client)).AllowAutoRedirect);
            }
        }

        [Test]
        public async Task OversizedResponses_AreRejectedByEveryClient()
        {
            var streams = new List<EndlessStream>();
            using (var handler = new RecordingHandler(_ =>
            {
                var stream = new EndlessStream();
                streams.Add(stream);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(stream) };
            }))
            using (var http = new HttpClient(handler))
            using (var client = CreateClient(handler))
            {
                var limiter = new RateLimiterService(100, 100);

                var proton = await client.GetGameSummaryAsync(220);
                var deck = await new LocalSteamDeckSource(http, limiter).GetCompatibilityWithStatusAsync(220);
                var appId = await new Plugin(null, new SteamDeckProtonDbSettings()).TryGetAppIdFromSteamApiAsync(new Game("Portal 2"), http, limiter);

                Assert.IsTrue(proton.IsTransientFailure);
                Assert.IsTrue(deck.IsTransientFailure);
                Assert.AreEqual(0, appId);
                Assert.AreEqual(3, streams.Count, "Oversized responses must not be retried");
                Assert.IsTrue(streams.All(s => s.TotalRead <= SafeHttp.MaxResponseBytes + 8192));
            }
        }

        [Test]
        public async Task ResponseAtTheLimit_IsAccepted()
        {
            var json = "{ \"tier\": \"gold\" }".PadRight(SafeHttp.MaxResponseBytes);
            using (var handler = new RecordingHandler(_ => Json(json)))
            using (var client = CreateClient(handler))
            {
                Assert.AreEqual(ProtonDbTier.Gold, (await client.GetGameSummaryAsync(220)).Tier);
            }
        }

        [Test]
        public async Task CancellingWhileReadingTheBody_Stops()
        {
            using (var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new StalledStream()) }))
            using (var client = CreateClient(handler))
            using (var cts = new CancellationTokenSource(200))
            {
                var request = client.GetGameSummaryAsync(220, cts.Token);

                Assert.AreSame(request, await Task.WhenAny(request, Task.Delay(5000)), "The request did not stop");
                Assert.CatchAsync<OperationCanceledException>(async () => await request);
            }
        }

        [Test]
        public void CancellingJustAfterTheBodyIsRead_IsReportedAsCancelled()
        {
            using (var cts = new CancellationTokenSource())
            using (var handler = new RecordingHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new CancelOnCloseStream(cts)) }))
            using (var http = new HttpClient(handler))
            {
                Assert.CatchAsync<OperationCanceledException>(() => SafeHttp.GetAsync(http, new Uri("https://example.com/"), cts.Token));
            }
        }

        [TestCase(true)]
        [TestCase(false)]
        public async Task ClientThatThrowsOrReturnsNothing_CountsAsAFailedLookup(bool throws)
        {
            var client = new FakeProtonClient((id, ct) => throws ? throw new InvalidOperationException() : Task.FromResult<ProtonDbResult>(null));
            var fetcher = new MetadataFetcher(client, new FakeDeckSource(SteamDeckCompatibility.Verified));

            Assert.IsTrue(new MetadataProcessor().Map(220, await fetcher.GetBothAsync(220)).ProtonDbUnavailable);
        }

        [Test]
        public void InvalidApiUrlNotification_AppearsAtStartupAndGoesAwayAfterSaving()
        {
            var notifications = new FakeNotifications();
            var settings = new SteamDeckProtonDbSettings { ProtonDbApiUrl = "http://example.com/{0}.json" };
            var plugin = new Plugin((IPlayniteAPI)new PlayniteApiProxy(notifications).GetTransparentProxy(), settings);

            plugin.OnApplicationStarted(null);
            Assert.AreEqual(1, notifications.Count);

            settings.BeginEdit();
            settings.ProtonDbApiUrl = "https://example.com/{0}.json";
            settings.EndEdit();
            Assert.AreEqual(0, notifications.Count);
        }

        [TestCase("https://www.protondb.com/app/220", "https://www.protondb.com/app/220")]
        [TestCase("https://protondb.com/app/220?x=1", "https://protondb.com/app/220?x=1")]
        [TestCase("http://www.protondb.com/app/220", null)]
        [TestCase("https://protondb.com.example.com/app/220", null)]
        [TestCase("https://evilprotondb.com/app/220", null)]
        [TestCase("https://www.protondb.com@example.com/", null)]
        [TestCase("https://user@www.protondb.com/app/220", null)]
        [TestCase("https://@www.protondb.com/app/220", null)]
        [TestCase("https://www.protondb.com:8443/app/220", null)]
        [TestCase("javascript:alert(1)", null)]
        [TestCase("file:///C:/Windows/System32/calc.exe", null)]
        [TestCase("/app/220", null)]
        [TestCase("", null)]
        public async Task LinksOutsideProtonDb_AreReplacedByTheStandardPage(string link, string expected)
        {
            expected = expected ?? "https://www.protondb.com/app/220";
            using (var handler = new RecordingHandler(_ => Json("{ \"tier\": \"gold\", \"url\": \"" + link + "\" }")))
            using (var client = CreateClient(handler))
            {
                Assert.AreEqual(expected, (await client.GetGameSummaryAsync(220)).Url);
            }

            // Entries cached by older versions go straight to the mapping
            var cached = new ProtonDbResult { Tier = ProtonDbTier.Gold, Url = link };
            Assert.AreEqual(expected, new MetadataProcessor().Map(220, SteamDeckCompatibility.Unknown, cached).ProtonDbUrl);
        }

        [Test]
        public void SavedHttpUrl_StaysVisibleAndIsReported()
        {
            const string saved = "http://example.com/{0}.json";
            var settings = new SteamDeckProtonDbSettings { ProtonDbApiUrl = saved };
            var notifications = new FakeNotifications();

            Plugin.UpdateApiUrlNotification(notifications, settings, () => { });
            Plugin.UpdateApiUrlNotification(notifications, settings, () => { });
            settings.BeginEdit();

            Assert.AreEqual(saved, settings.ProtonDbApiUrl);
            Assert.AreEqual(1, notifications.Count);
            StringAssert.Contains("https://", notifications.Messages[0].Text);
            StringAssert.Contains("update any games you added", notifications.Messages[0].Text);
            Assert.IsFalse(settings.VerifySettings(out var errors));
            StringAssert.Contains("https://", errors.Single());

            settings.ProtonDbApiUrl = "https://example.com/{0}.json";
            Plugin.UpdateApiUrlNotification(notifications, settings, () => { });
            Assert.AreEqual(0, notifications.Count);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void ExistingProtonDbData_IsRemovedOnlyWhenTheLookupWorked(bool lookupFailed)
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings { EnableTags = true, EnableFeatures = true };
            var updater = new MetadataUpdater(db, settings);
            var processor = new MetadataProcessor(settings);
            var game = new Game("Test");
            updater.Apply(game, processor.Map(220, SteamDeckCompatibility.Verified, new ProtonDbResult { Tier = ProtonDbTier.Gold }));

            updater.Apply(game, processor.Map(220, SteamDeckCompatibility.Playable, new ProtonDbResult { IsTransientFailure = lookupFailed }));

            CollectionAssert.AreEquivalent(
                lookupFailed ? new[] { "steamdeck:playable", "protondb:gold" } : new[] { "steamdeck:playable" }, db.GetTagNames(game));
            CollectionAssert.AreEquivalent(
                lookupFailed ? new[] { "Steamdeck Playable", "Protondb Gold" } : new[] { "Steamdeck Playable" }, db.GetFeatureNames(game));
        }

        // The whole path from the server's answer to the game, for both services
        [TestCase(HttpStatusCode.NotFound, "", false)]
        [TestCase(HttpStatusCode.Gone, "", false)]
        [TestCase(HttpStatusCode.BadRequest, "", true)]
        [TestCase(HttpStatusCode.Unauthorized, "", true)]
        [TestCase(HttpStatusCode.Forbidden, "", true)]
        [TestCase(HttpStatusCode.OK, "{ \"error\": \"no access\" }", true)]
        public async Task ErrorResponses_KeepExistingMetadataUnlessTheGameIsNotFound(HttpStatusCode status, string body, bool kept)
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings { EnableTags = true, EnableFeatures = true };
            var updater = new MetadataUpdater(db, settings);
            var processor = new MetadataProcessor(settings);
            var game = new Game("Test");
            updater.Apply(game, processor.Map(220, SteamDeckCompatibility.Verified, new ProtonDbResult { Tier = ProtonDbTier.Gold }));

            using (var handler = new RecordingHandler(_ => new HttpResponseMessage(status) { Content = new StringContent(body) }))
            using (var http = new HttpClient(handler))
            {
                var limiter = new RateLimiterService(1, 1);
                var fetcher = new MetadataFetcher(new ProtonDbClient(http, null, limiter), new LocalSteamDeckSource(http, limiter));
                for (var run = 0; run < 2; run++)
                {
                    updater.Apply(game, processor.Map(220, await fetcher.GetBothAsync(220)));
                }

                Assert.AreEqual(kept ? 4 : 2, handler.Uris.Count, "Only a confirmed answer may be cached");
            }

            CollectionAssert.AreEquivalent(kept ? new[] { "steamdeck:verified", "protondb:gold" } : new string[0], db.GetTagNames(game));
            CollectionAssert.AreEquivalent(kept ? new[] { "Steamdeck Verified", "Protondb Gold" } : new string[0], db.GetFeatureNames(game));
        }

        [Test]
        public async Task CacheEntriesFromOlderVersions_AreNotUsed()
        {
            // 1.1.0 cached errors as "no data"
            var cache = new InMemoryCacheManager();
            cache.SetCached("proton_220", new ProtonDbResult());
            cache.SetCached("deck_220", SteamDeckCompatibility.Unknown);
            var fetcher = new MetadataFetcher(
                new FakeProtonClient(new ProtonDbResult { Tier = ProtonDbTier.Gold }), new FakeDeckSource(SteamDeckCompatibility.Verified), cache);

            Assert.IsFalse(fetcher.TryGetCachedProtonDbSummary(220, out _));
            Assert.IsFalse(fetcher.TryGetCachedDeckCompatibility(220, out _));
            var fetched = await fetcher.GetBothAsync(220);
            Assert.AreEqual(ProtonDbTier.Gold, fetched.Proton.Tier);
            Assert.AreEqual(SteamDeckCompatibility.Verified, fetched.Deck);
        }

        [TestCase(true, false, new[] { "Status Deck Playable", "Status Gold" })]
        [TestCase(false, true, new[] { "Status Deck Verified", "Status Silver" })]
        public void FeatureNamesSharingAPrefix_FollowTheirOwnLookup(bool protonFailed, bool deckFailed, string[] expected)
        {
            var db = new InMemoryMetadataDatabaseAdapter();
            var settings = new SteamDeckProtonDbSettings
            {
                EnableFeatures = true,
                ProtonDbFeaturePrefix = "Status ",
                SteamDeckVerifiedFeature = "Status Deck Verified",
                SteamDeckPlayableFeature = "Status Deck Playable"
            };
            var updater = new MetadataUpdater(db, settings);
            var processor = new MetadataProcessor(settings);
            var game = new Game("Test");
            updater.Apply(game, processor.Map(220, SteamDeckCompatibility.Verified, new ProtonDbResult { Tier = ProtonDbTier.Gold }));

            updater.Apply(game, processor.Map(220, new FetchResult
            {
                Deck = deckFailed ? SteamDeckCompatibility.Unknown : SteamDeckCompatibility.Playable,
                DeckFailed = deckFailed,
                Proton = new ProtonDbResult { Tier = protonFailed ? ProtonDbTier.Unknown : ProtonDbTier.Silver },
                ProtonFailed = protonFailed
            }));

            CollectionAssert.AreEquivalent(expected, db.GetFeatureNames(game));
        }

        [TestCase(ProtonDbTier.Gold)]
        [TestCase(ProtonDbTier.Unknown)]
        public void SavedUnsafeProtonDbLink_IsReplacedOnUpdate(ProtonDbTier tier)
        {
            var settings = new SteamDeckProtonDbSettings { EnableProtonDbLink = true };
            var game = new Game("Test")
            {
                Links = new ObservableCollection<Link> { new Link("Wiki", "http://example.com/wiki"), new Link("ProtonDB", "http://example.com/evil") }
            };
            var mapping = new MetadataProcessor(settings).Map(220, SteamDeckCompatibility.Unknown, new ProtonDbResult { Tier = tier });
            var updater = new MetadataUpdater(new InMemoryMetadataDatabaseAdapter(), settings);

            Assert.IsFalse(Plugin.HasProtonDbLink(game), "The missing-data update must not skip this game");
            Assert.IsTrue(updater.Apply(game, mapping));

            CollectionAssert.AreEqual(new[] { "http://example.com/wiki", "https://www.protondb.com/app/220" }, game.Links.Select(l => l.Url));
            Assert.IsTrue(Plugin.HasProtonDbLink(game));
            Assert.IsFalse(updater.Apply(game, mapping), "Nothing left to change");
        }

        [Test]
        public void SavedUnsafeProtonDbLink_IsLeftAloneWhenLinksAreOff()
        {
            var settings = new SteamDeckProtonDbSettings { EnableProtonDbLink = false };
            var game = new Game("Test") { Links = new ObservableCollection<Link> { new Link("ProtonDB", "http://example.com/") } };

            new MetadataUpdater(new InMemoryMetadataDatabaseAdapter(), settings)
                .Apply(game, new MetadataProcessor(settings).Map(220, SteamDeckCompatibility.Unknown, new ProtonDbResult { Tier = ProtonDbTier.Gold }));

            Assert.AreEqual("http://example.com/", game.Links.Single().Url);
        }
    }
}
