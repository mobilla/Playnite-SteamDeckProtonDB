# Rate Limiting Guide

Change the minimum time between requests in the plugin's **Advanced** settings tab. Both settings accept a minimum of 100 ms.

| Setting | Default spacing | Approximate maximum at the default |
|---------|-----------------|------------------------------------|
| ProtonDB Rate Limit (ms) | 1000 ms | 60 requests per minute |
| Steam Store Rate Limit (ms) | 600 ms | 100 requests per minute |

Steam Deck compatibility and Steam Store search share the Steam request limit. Metadata downloads and bulk updates share the same limiters. A fresh cache entry avoids a request, so an update across many uncached games can take longer.

## Retry and timeout behavior

- Each request attempt has a 10-second timeout. The pipeline can retry up to three times on HTTP 429, HTTP 5xx, network errors, and Polly timeouts, subject to cancellation and the circuit breaker.
- Retries use exponential backoff with jitter, starting from a base delay of 200 ms. A server's `Retry-After` header can set the delay, capped at 60 seconds.
- Each service has its own circuit breaker. It opens for two minutes when at least half of the sampled requests fail with network errors or HTTP 5xx, with a minimum of five requests in a one-minute sampling window.

If requests time out or a circuit opens, check the Playnite log for the affected service.

## Integration

[RateLimiterService.cs](../SteamDeckProtonDb/RateLimiterService.cs) provides `ExecuteProtonDbAsync` and `ExecuteSteamStoreAsync`. Pass the operation's cancellation token to the limiter and use the token it supplies for the HTTP request. Callers should handle unsuccessful response statuses and dispose the returned HTTP response.
