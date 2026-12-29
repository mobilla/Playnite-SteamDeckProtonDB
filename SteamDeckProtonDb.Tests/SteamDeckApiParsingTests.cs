using NUnit.Framework;
using System;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Net;

namespace SteamDeckProtonDb.Tests
{
    [TestFixture]
    public class SteamDeckApiParsingTests
    {
        [Test]
        public async Task VerifiedCategory_ReturnsVerified()
        {
            // New endpoint format: resolved_category = 3 means Verified
            var body = @"{""success"":1,""results"":{""resolved_category"":3}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(12345);
                Assert.AreEqual(SteamDeckCompatibility.Verified, result);
            }
        }

        [Test]
        public async Task PlayableCategory_ReturnsPlayable()
        {
            // New endpoint format: resolved_category = 2 means Playable
            var body = @"{""success"":1,""results"":{""resolved_category"":2}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(54321);
                Assert.AreEqual(SteamDeckCompatibility.Playable, result);
            }
        }

        [Test]
        public async Task UnsupportedCategory_ReturnsUnsupported()
        {
            // New endpoint format: resolved_category = 1 means Unsupported
            var body = @"{""success"":1,""results"":{""resolved_category"":1}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(99999);
                Assert.AreEqual(SteamDeckCompatibility.Unsupported, result);
            }
        }

        [Test]
        public async Task UnknownCategory_ReturnsUnknown()
        {
            // New endpoint format: resolved_category = 0 means Unknown
            var body = @"{""success"":1,""results"":{""resolved_category"":0}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(11111);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task NoResultsInResponse_ReturnsUnknown()
        {
            // When success=1 but no results, means the game hasn't been tested
            var body = @"{""success"":1}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(22222);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task HttpErrorResponse_ReturnsUnknown()
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotFound);

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(99999);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task InvalidAppId_ReturnsUnknown()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(0);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task NegativeAppId_ReturnsUnknown()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(-123);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task EmptyResponse_ReturnsUnknown()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(12345);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task MalformedJson_ReturnsUnknown()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{invalid json")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(12345);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task InvalidCategoryValue_ReturnsUnknown()
        {
            // If the resolved_category has an unexpected value, should return Unknown
            var body = @"{""success"":1,""results"":{""resolved_category"":999}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client);
                var result = await src.GetCompatibilityAsync(12345);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http500WithResolvedCategoryInBody_ReturnsUnknownAndTransient()
        {
            var body = @"<html><body>Internal Server Error ""resolved_category"": 3</body></html>";
            var response = new HttpResponseMessage(HttpStatusCode.InternalServerError)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http404_ReturnsUnknownAndNotTransient()
        {
            var response = new HttpResponseMessage(HttpStatusCode.NotFound);

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(99999);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsFalse(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http200Verified_ReturnsVerifiedAndNotTransient()
        {
            var body = @"{""success"":1,""results"":{""resolved_category"":3}}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Verified, result.Compatibility);
                Assert.IsFalse(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http200SuccessWithoutResults_ReturnsUnknownAndNotTransient()
        {
            var body = @"{""success"":1}";
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(body)
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(22222);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsFalse(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http200MalformedJson_ReturnsUnknownAndTransient()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{invalid json")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_Http200EmptyBody_ReturnsUnknownAndTransient()
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("")
            };

            using (var handler = new SimpleFakeHandler(response))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, new NoOpRateLimiterService());
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_TimeoutRejectedException_ReturnsUnknownAndTransient()
        {
            var limiter = new FaultingRateLimiterService(() => new Polly.Timeout.TimeoutRejectedException("Timeout"));

            using (var handler = new SimpleFakeHandler(new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, limiter);
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_HttpRequestException_ReturnsUnknownAndTransient()
        {
            var limiter = new FaultingRateLimiterService(() => new HttpRequestException("Network error"));

            using (var handler = new SimpleFakeHandler(new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, limiter);
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        [Test]
        public async Task GetCompatibilityWithStatus_BrokenCircuitException_ReturnsUnknownAndTransient()
        {
            var limiter = new FaultingRateLimiterService(() => new Polly.CircuitBreaker.BrokenCircuitException("Circuit open"));

            using (var handler = new SimpleFakeHandler(new HttpResponseMessage(HttpStatusCode.OK)))
            using (var client = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(client, limiter);
                var result = await src.GetCompatibilityWithStatusAsync(12345);

                Assert.IsNotNull(result);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result.Compatibility);
                Assert.IsTrue(result.IsTransientFailure);
            }
        }

        private class NoOpRateLimiterService : IRateLimiterService
        {
            public Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
                => action(ct);

            public Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
                => action(ct);
        }

        private class FaultingRateLimiterService : IRateLimiterService
        {
            private readonly Func<Exception> exceptionFactory;

            public FaultingRateLimiterService(Func<Exception> exceptionFactory)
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
    }
}
