using NUnit.Framework;
using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using System.Net;
using System;
using SteamDeckProtonDb;
using System.Collections.Generic;

namespace SteamDeckProtonDb.Tests
{
    public class SequencedHandler : HttpMessageHandler
    {
        private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> responses;
        public int CallCount { get; private set; }

        public SequencedHandler(IEnumerable<Func<HttpRequestMessage, HttpResponseMessage>> sequence)
        {
            responses = new Queue<Func<HttpRequestMessage, HttpResponseMessage>>(sequence);
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            if (responses.Count == 0)
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}")
                });
            }

            var next = responses.Dequeue();
            return Task.FromResult(next(request));
        }
    }

    [TestFixture]
    public class RateLimitingTests
    {
        [Test]
        public async Task ProtonDbClient_RetriesOn429_ThenSucceeds()
        {
            var json = "{ \"tier\": \"Gold\", \"url\": \"https://protondb.example/app/789\" }";

            var handler = new SequencedHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
            {
                _ => new HttpResponseMessage((HttpStatusCode)429),
                _ => new HttpResponseMessage((HttpStatusCode)429),
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(json)
                }
            });

            using (var client = new ProtonDbClient(handler))
            {
                var result = await client.GetGameSummaryAsync(789);
                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Gold, result.Tier);
                Assert.AreEqual("https://protondb.example/app/789", result.Url);
                Assert.AreEqual(3, handler.CallCount, "Expected 2 retries before success");
            }
        }

        [Test]
        public async Task ProtonDbClient_NoRetryOn404_ReturnsUnknown()
        {
            var handler = new SequencedHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
            {
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });

            using (var client = new ProtonDbClient(handler))
            {
                var result = await client.GetGameSummaryAsync(1010);
                Assert.IsNotNull(result);
                Assert.AreEqual(ProtonDbTier.Unknown, result.Tier);
                Assert.AreEqual(1, handler.CallCount, "Client error should not retry");
            }
        }

        [Test]
        public async Task SteamSource_RetriesOn429_ThenPlayable()
        {
            // New endpoint format with resolved_category = 2 for Playable
            var bodyPlayable = @"{""success"":1,""results"":{""resolved_category"":2}}";

            var handler = new SequencedHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
            {
                _ => new HttpResponseMessage((HttpStatusCode)429),
                _ => new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent(bodyPlayable)
                }
            });

            using (var http = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(http);
                var result = await src.GetCompatibilityAsync(2222);
                Assert.AreEqual(SteamDeckCompatibility.Playable, result);
                Assert.AreEqual(2, handler.CallCount, "Expected 1 retry then success");
            }
        }

        [Test]
        public async Task SteamSource_NoRetryOn404_ReturnsUnknown()
        {
            var handler = new SequencedHandler(new Func<HttpRequestMessage, HttpResponseMessage>[]
            {
                _ => new HttpResponseMessage(HttpStatusCode.NotFound)
            });

            using (var http = new HttpClient(handler))
            {
                var src = new LocalSteamDeckSource(http);
                var result = await src.GetCompatibilityAsync(3333);
                Assert.AreEqual(SteamDeckCompatibility.Unknown, result);
                Assert.AreEqual(1, handler.CallCount, "Client error should not retry");
            }
        }

        [Test]
        public void RateLimiterService_ZeroOrNegativeLimits_ClampsToSafeMinimum()
        {
            var zeroLimiter = new RateLimiterService(0, 0);
            Assert.AreEqual(100, zeroLimiter.ProtonDbRateLimitMs);
            Assert.AreEqual(100, zeroLimiter.SteamStoreRateLimitMs);

            var negativeLimiter = new RateLimiterService(-50, -10);
            Assert.AreEqual(100, negativeLimiter.ProtonDbRateLimitMs);
            Assert.AreEqual(100, negativeLimiter.SteamStoreRateLimitMs);

            var positiveFastLimiter = new RateLimiterService(1, 1);
            Assert.AreEqual(1, positiveFastLimiter.ProtonDbRateLimitMs);
            Assert.AreEqual(1, positiveFastLimiter.SteamStoreRateLimitMs);
        }

        [Test]
        public async Task RateLimiterService_HonorsRetryAfterDeltaHeader()
        {
            var limiter = new RateLimiterService(10, 10);
            var attempts = 0;

            var sw = Stopwatch.StartNew();
            using (var response = await limiter.ExecuteProtonDbAsync(ct =>
            {
                attempts++;
                if (attempts == 1)
                {
                    var retryResponse = new HttpResponseMessage((HttpStatusCode)429);
                    retryResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(1));
                    return Task.FromResult(retryResponse);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }))
            {
                sw.Stop();
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.AreEqual(2, attempts);
                Assert.GreaterOrEqual(sw.ElapsedMilliseconds, 800, "Expected retry delay to honor Retry-After delta header");
            }
        }

        [Test]
        public async Task RateLimiterService_HonorsRetryAfterDateHeader()
        {
            var limiter = new RateLimiterService(10, 10);
            var attempts = 0;

            var sw = Stopwatch.StartNew();
            using (var response = await limiter.ExecuteSteamStoreAsync(ct =>
            {
                attempts++;
                if (attempts == 1)
                {
                    var retryResponse = new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
                    retryResponse.Headers.RetryAfter = new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(1));
                    return Task.FromResult(retryResponse);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }))
            {
                sw.Stop();
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.AreEqual(2, attempts);
                Assert.GreaterOrEqual(sw.ElapsedMilliseconds, 750, "Expected retry delay to honor Retry-After date header");
            }
        }

        [Test]
        public async Task RateLimiterService_RetriesRespectRateGateInterval()
        {
            var limiter = new RateLimiterService(150, 150);
            var attempts = 0;

            var sw = Stopwatch.StartNew();
            using (var response = await limiter.ExecuteProtonDbAsync(ct =>
            {
                attempts++;
                if (attempts <= 2)
                {
                    var retryResponse = new HttpResponseMessage((HttpStatusCode)429);
                    // Zero Retry-After removes Polly's exponential backoff so spacing is enforced solely by RateGate
                    retryResponse.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
                    return Task.FromResult(retryResponse);
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK));
            }))
            {
                sw.Stop();
                Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
                Assert.AreEqual(3, attempts, "Expected 2 retries before success");
                Assert.GreaterOrEqual(sw.ElapsedMilliseconds, 250, "Expected retries to pass through the 150ms RateGate");
            }
        }
    }
}
