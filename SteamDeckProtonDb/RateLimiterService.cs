using System;
using System.Threading;
using System.Threading.Tasks;
using System.Net.Http;
using Polly;
using Polly.CircuitBreaker;
using Polly.Retry;
using Polly.Timeout;

namespace SteamDeckProtonDb
{
    /// <summary>
    /// Provides rate limiting and resilience policies for external API calls using Polly.
    /// Implements a custom rate gate plus Polly for retry, circuit breaker, and timeout strategies.
    /// </summary>
    public interface IRateLimiterService
    {
        Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default);
        Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default);
    }

    /// <summary>
    /// Implements resilience policies for rate limiting and error handling across multiple API services.
    /// Combines a custom rate gate (token bucket style) with Polly's retry, circuit breaker, and timeout.
    /// </summary>
    public class RateLimiterService : IRateLimiterService
    {
        private const int MinSafeRateLimitMs = 100;
        private static readonly TimeSpan MaxRetryAfterDelay = TimeSpan.FromSeconds(60);

        private readonly ResiliencePipeline<HttpResponseMessage> _protonDbPipeline;
        private readonly ResiliencePipeline<HttpResponseMessage> _steamStorePipeline;
        private readonly RateGate _protonDbGate;
        private readonly RateGate _steamStoreGate;
        private static readonly Playnite.SDK.ILogger Logger = Playnite.SDK.LogManager.GetLogger();

        internal int ProtonDbRateLimitMs { get; }
        internal int SteamStoreRateLimitMs { get; }

        public RateLimiterService(int protonDbRateLimitMs = 1000, int steamStoreRateLimitMs = 600)
        {
            ProtonDbRateLimitMs = protonDbRateLimitMs <= 0 ? MinSafeRateLimitMs : protonDbRateLimitMs;
            SteamStoreRateLimitMs = steamStoreRateLimitMs <= 0 ? MinSafeRateLimitMs : steamStoreRateLimitMs;

            _protonDbPipeline = BuildPipeline("ProtonDB");
            _steamStorePipeline = BuildPipeline("Steam Store");
            // Rate gates: ProtonDB and Steam Store with configurable delays
            _protonDbGate = new RateGate(TimeSpan.FromMilliseconds(ProtonDbRateLimitMs));
            _steamStoreGate = new RateGate(TimeSpan.FromMilliseconds(SteamStoreRateLimitMs));
            Logger.Debug($"Rate limits configured - ProtonDB: {ProtonDbRateLimitMs}ms (~{60000 / ProtonDbRateLimitMs}/min), Steam Store: {SteamStoreRateLimitMs}ms (~{60000 / SteamStoreRateLimitMs}/min)");
        }

        public async Task<HttpResponseMessage> ExecuteProtonDbAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
        {
            return await _protonDbPipeline.ExecuteAsync(async token =>
            {
                await _protonDbGate.WaitAsync(token).ConfigureAwait(false);
                return await action(token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        public async Task<HttpResponseMessage> ExecuteSteamStoreAsync(Func<CancellationToken, Task<HttpResponseMessage>> action, CancellationToken ct = default)
        {
            return await _steamStorePipeline.ExecuteAsync(async token =>
            {
                await _steamStoreGate.WaitAsync(token).ConfigureAwait(false);
                return await action(token).ConfigureAwait(false);
            }, ct).ConfigureAwait(false);
        }

        /// <summary>
        /// Builds a resilience pipeline for an API service with Polly retry, circuit breaker, and timeout.
        /// </summary>
        private static ResiliencePipeline<HttpResponseMessage> BuildPipeline(string serviceName)
        {
            var retryOptions = new RetryStrategyOptions<HttpResponseMessage>
            {
                MaxRetryAttempts = 3,
                Delay = TimeSpan.FromMilliseconds(200),
                BackoffType = DelayBackoffType.Exponential,
                UseJitter = true,
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .Handle<TimeoutRejectedException>()
                    .HandleResult(r =>
                        (int)r.StatusCode >= 500 ||            // 5xx errors
                        (int)r.StatusCode == 429),             // 429 rate limit
                DelayGenerator = args =>
                {
                    var retryAfter = args.Outcome.Result?.Headers?.RetryAfter;
                    if (retryAfter != null)
                    {
                        if (retryAfter.Delta.HasValue)
                        {
                            return new ValueTask<TimeSpan?>(ClampRetryAfterDelay(retryAfter.Delta.Value));
                        }

                        if (retryAfter.Date.HasValue)
                        {
                            var delay = retryAfter.Date.Value - DateTimeOffset.UtcNow;
                            return new ValueTask<TimeSpan?>(ClampRetryAfterDelay(delay));
                        }
                    }

                    return new ValueTask<TimeSpan?>((TimeSpan?)null);
                }
            };

            var circuitBreakerOptions = new CircuitBreakerStrategyOptions<HttpResponseMessage>
            {
                FailureRatio = 0.5,
                SamplingDuration = TimeSpan.FromMinutes(1),
                MinimumThroughput = 5,
                BreakDuration = TimeSpan.FromMinutes(2),
                ShouldHandle = new PredicateBuilder<HttpResponseMessage>()
                    .Handle<HttpRequestException>()
                    .HandleResult(r => (int)r.StatusCode >= 500)
            };

            var timeoutOptions = new TimeoutStrategyOptions
            {
                Timeout = TimeSpan.FromSeconds(10)
            };

            var pipeline = new ResiliencePipelineBuilder<HttpResponseMessage>()
                .AddRetry(retryOptions)
                .AddCircuitBreaker(circuitBreakerOptions)
                .AddTimeout(timeoutOptions)
                .Build();

            Logger.Debug($"{serviceName} resilience pipeline built: 3 retries, CB at 50% failure, 10s timeout");
            return pipeline;
        }

        private static TimeSpan ClampRetryAfterDelay(TimeSpan delay)
        {
            if (delay < TimeSpan.Zero)
            {
                return TimeSpan.Zero;
            }

            if (delay > MaxRetryAfterDelay)
            {
                return MaxRetryAfterDelay;
            }

            return delay;
        }

        /// <summary>
        /// Simple token bucket rate limiter - allows one request every minInterval on average.
        /// </summary>
        private sealed class RateGate
        {
            private readonly SemaphoreSlim _mutex = new SemaphoreSlim(1, 1);
            private readonly TimeSpan _minInterval;
            private DateTime _last = DateTime.MinValue;

            public RateGate(TimeSpan minInterval)
            {
                _minInterval = minInterval <= TimeSpan.Zero ? TimeSpan.Zero : minInterval;
            }

            public async Task WaitAsync(CancellationToken ct)
            {
                await _mutex.WaitAsync(ct).ConfigureAwait(false);
                try
                {
                    var now = DateTime.UtcNow;
                    var next = _last + _minInterval;
                    if (next > now)
                    {
                        var delay = next - now;
                        if (delay > TimeSpan.Zero)
                        {
                            await Task.Delay(delay, ct).ConfigureAwait(false);
                        }
                    }
                    _last = DateTime.UtcNow;
                }
                finally
                {
                    _mutex.Release();
                }
            }
        }
    }
}
