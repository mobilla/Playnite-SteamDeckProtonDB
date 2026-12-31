using NUnit.Framework;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System;
using SteamDeckProtonDb;

namespace SteamDeckProtonDb.Tests
{
    public class FakeHandler : HttpMessageHandler
    {
        private readonly HttpResponseMessage response;

        public FakeHandler(HttpResponseMessage response)
        {
            this.response = response;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            return Task.FromResult(response);
        }
    }

    [TestFixture]
    public class ProtonDbClientTests
    {
        [Test]
        public async Task ParsesValidJson_ReturnsTierAndUrl()
        {
            var json = "{ \"tier\": \"Platinum\", \"url\": \"https://www.protondb.com/app/123\" }";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            };

            using (var handler = new FakeHandler(response))
            using (var client = new ProtonDbClient(handler))
            {
                var result = await client.GetGameSummaryAsync(123);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Platinum, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/123", result.Url);
                return;
            }
        }

        [Test]
        public async Task MalformedJson_ReturnsUnknownTierAndFallbackUrl()
        {
            var json = "this is not json";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            };

            using (var handler = new FakeHandler(response))
            using (var client = new ProtonDbClient(handler))
            {
                var appId = 456;
                var result = await client.GetGameSummaryAsync(appId);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual($"https://www.protondb.com/app/{appId}", result.Url);
                return;
            }
        }

        [Test]
        public async Task Dispose_DefaultClient_DoesNotDisposeSharedHttpClient()
        {
            var client1 = new ProtonDbClient();
            Assert.IsFalse(client1.OwnsHttpClient, "Default-constructed client should not own the shared HttpClient");
            var sharedHttp = client1.HttpClient;
            client1.Dispose();

            // Verify a second default-constructed client shares the same still-alive HttpClient.
            var client2 = new ProtonDbClient();
            Assert.AreSame(sharedHttp, client2.HttpClient);

            // SendAsync checks disposed state before cancellation; a cancelled request throws TaskCanceledException, NOT ObjectDisposedException.
            using (var cts = new CancellationTokenSource())
            {
                cts.Cancel();
                Assert.ThrowsAsync<TaskCanceledException>(async () =>
                    await sharedHttp.GetAsync("https://www.protondb.com/api/v1/reports/summaries/1.json", cts.Token));
            }

            // Also verify that a caller-injected HttpClient is NOT disposed when ProtonDbClient is disposed.
            var factoryHandler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{ \"tier\": \"Gold\", \"url\": \"https://protondb.example/app/999\" }")
            });

            using (factoryHandler)
            using (var injectedHttp = new HttpClient(factoryHandler))
            {
                var client3 = new ProtonDbClient(injectedHttp);
                Assert.IsFalse(client3.OwnsHttpClient, "Client wrapping an injected HttpClient should not own it");
                client3.Dispose();

                // Caller-owned HttpClient must remain usable after ProtonDbClient.Dispose().
                using (var response = await injectedHttp.GetAsync("https://protondb.example/app/999"))
                {
                    Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                }
            }
        }

        [Test]
        public async Task Dispose_HandlerClient_DisposesOwnedHttpClientButNotHandler()
        {
            var handler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{ \"tier\": \"Silver\" }")
            });

            using (handler)
            {
                var client = new ProtonDbClient(handler);
                Assert.IsTrue(client.OwnsHttpClient, "Handler-constructed client should own its HttpClient");
                var ownedHttp = client.HttpClient;
                client.Dispose();

                // Owned HttpClient should be disposed.
                Assert.ThrowsAsync<ObjectDisposedException>(async () =>
                    await ownedHttp.GetAsync("https://protondb.example/app/123"));

                // Handler must NOT have been disposed and should still work with a new HttpClient.
                using (var nextHttp = new HttpClient(handler, disposeHandler: false))
                using (var response = await nextHttp.GetAsync("https://protondb.example/app/123"))
                {
                    Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                }
            }
        }

        [Test]
        public async Task ParsesNativeTier_ReturnsNativeAndNotTransient()
        {
            var json = "{ \"tier\": \"native\" }";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json)
            };

            using (var handler = new FakeHandler(response))
            using (var client = new ProtonDbClient(handler, rateLimiterService: new PassthroughRateLimiterService()))
            {
                var result = await client.GetGameSummaryAsync(400);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Native, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/400", result.Url);
                Assert.IsFalse(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task HttpNotFound_ReturnsUnknownAndNotTransient()
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotFound);

            using (var handler = new FakeHandler(response))
            using (var client = new ProtonDbClient(handler, rateLimiterService: new PassthroughRateLimiterService()))
            {
                var result = await client.GetGameSummaryAsync(4040);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/4040", result.Url);
                Assert.IsFalse(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task HttpServerError_ReturnsUnknownAndTransient()
        {
            using (var handler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent("{ \"tier\": \"platinum\" }")
            }))
            using (var client = new ProtonDbClient(handler, rateLimiterService: new PassthroughRateLimiterService()))
            {
                var result = await client.GetGameSummaryAsync(5000);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/5000", result.Url);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task MalformedJson_MarksAsTransientFailure()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("not valid json")
            };

            using (var handler = new FakeHandler(response))
            using (var client = new ProtonDbClient(handler, rateLimiterService: new PassthroughRateLimiterService()))
            {
                var result = await client.GetGameSummaryAsync(457);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/457", result.Url);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task TimeoutRejectedException_ReturnsUnknownAndTransient()
        {
            var throwingLimiter = new ThrowingRateLimiterService(() => new Polly.Timeout.TimeoutRejectedException("Timed out"));

            using (var handler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new ProtonDbClient(handler, rateLimiterService: throwingLimiter))
            {
                var result = await client.GetGameSummaryAsync(6000);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/6000", result.Url);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task HttpRequestException_ReturnsUnknownAndTransient()
        {
            var throwingLimiter = new ThrowingRateLimiterService(() => new HttpRequestException("Network failure"));

            using (var handler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new ProtonDbClient(handler, rateLimiterService: throwingLimiter))
            {
                var result = await client.GetGameSummaryAsync(6001);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/6001", result.Url);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task BrokenCircuitException_ReturnsUnknownAndTransient()
        {
            var throwingLimiter = new ThrowingRateLimiterService(() => new Polly.CircuitBreaker.BrokenCircuitException("Circuit open"));

            using (var handler = new DelegateHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new ProtonDbClient(handler, rateLimiterService: throwingLimiter))
            {
                var result = await client.GetGameSummaryAsync(6002);

                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual("https://www.protondb.com/app/6002", result.Url);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        private class PassthroughRateLimiterService : IRateLimiterService
        {
            public Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                return action(ct);
            }

            public Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                return action(ct);
            }
        }

        private class ThrowingRateLimiterService : IRateLimiterService
        {
            private readonly Func<Exception> exceptionFactory;

            public ThrowingRateLimiterService(Func<Exception> exceptionFactory)
            {
                this.exceptionFactory = exceptionFactory;
            }

            public Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                throw exceptionFactory();
            }

            public Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
            {
                throw exceptionFactory();
            }
        }

        private class DelegateHandler : HttpMessageHandler
        {
            private readonly Func<HttpRequestMessage, HttpResponseMessage> responder;

            public DelegateHandler(Func<HttpRequestMessage, HttpResponseMessage> responder)
            {
                this.responder = responder;
            }

            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            {
                return Task.FromResult(responder(request));
            }
        }
    }
}
