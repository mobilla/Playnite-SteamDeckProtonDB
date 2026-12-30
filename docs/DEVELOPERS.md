# Developer Guide

This guide is for developers who want to build, test, or contribute to the Steam Deck ProtonDB Plugin.

## Table of Contents

- [Building from Source](#building-from-source)
- [Testing](#testing)
- [Releasing](#releasing)
- [Architecture](#architecture)
- [API Endpoints](#api-endpoints)
- [Known Limitations](#known-limitations)
- [Contributing](#contributing)

## Building from Source

### Prerequisites

- Windows with the .NET 8 SDK and the .NET Framework 4.6.2 targeting pack
- PowerShell 5.1 or later
- NuGet CLI on PATH for the manual build. The build script downloads it when needed.

### Quick Build

The easiest way to build and test the plugin:

```powershell
cd SteamDeckProtonDb
.\restore-and-build.ps1
```

This script automatically:
- Restores NuGet packages
- Builds the main plugin project
- Verifies XAML settings view is copied correctly
- Builds the test project
- Runs all unit tests
- Reports test results

### Manual Build Steps

If you prefer to build manually:

```powershell
# Run from the repository root
nuget restore SteamDeckProtonDb/SteamDeckProtonDb.sln -PackagesDirectory SteamDeckProtonDb/packages
dotnet restore SteamDeckProtonDb.Tests/SteamDeckProtonDb.Tests.csproj
dotnet build SteamDeckProtonDb/SteamDeckProtonDb.csproj --no-restore
dotnet build SteamDeckProtonDb.Tests/SteamDeckProtonDb.Tests.csproj --no-restore
dotnet run --no-build --project SteamDeckProtonDb.Tests/SteamDeckProtonDb.Tests.csproj
```

## Testing

The plugin includes comprehensive unit tests covering:
- **ProtonDB JSON parsing**: Valid and malformed API responses
- **Cache manager functionality**: Set, get, expiration, and clear operations
- **Steam Deck API parsing**: Response handling and edge cases
- **Rate limiting**: Pacing and resilience patterns (with test doubles)
- **Settings application**: Configuration validation
- **Metadata mapping**: Category and tag generation

### Run All Tests

```powershell
cd SteamDeckProtonDb.Tests
dotnet run
```

Or use the combined build-and-test script:

```powershell
cd SteamDeckProtonDb
.\restore-and-build.ps1
```

Test results are saved to `TestResult.xml` in the test project directory.

## Releasing

1. Make sure [CHANGELOG.md](../CHANGELOG.md) has entries under the version you plan to tag, for example `## 1.1.0`. If the entries are under `Unreleased`, rename that heading. Playnite shows these entries to users.
2. Merge to `main`.
3. Tag that commit and push the tag to GitHub: `git tag v1.1.0` then `git push origin v1.1.0`.

The release workflow builds and tests the plugin, creates a GitHub Release, adds the version to the installer manifest, verifies the manifests and pushes them to `main`. If verification fails, nothing is pushed and users are not offered the update; the GitHub Release already exists.

### Prereleases

A tag with a suffix, such as `v1.1.0-rc1`, creates a GitHub prerelease and leaves the manifests alone, so Playnite does not offer it to anyone. Testers install the `.pext` by hand. It reports itself as `1.1.0`, so Playnite will not offer them the final `1.1.0` as an update; they need to install that by hand too.

## Architecture

### Core Components

- **SteamDeckProtonDb.cs**: Main plugin entry point, implements `MetadataPlugin`
- **ProtonDbClient.cs**: Handles ProtonDB API calls with rate limiting
- **SteamDeckSource.cs**: Handles Steam Deck compatibility API calls
- **RateLimiterService.cs**: Polly-based rate limiter with circuit breaker
- **CacheManager.cs**: In-memory and file-based caching with TTL
- **SteamDeckProtonDbProvider.cs**: Metadata provider implementation
- **SteamDeckProtonDbSettings.cs**: Plugin settings with validation

### Caching Strategy

The plugin implements dual caching modes:
- **In-Memory Cache**: Fast access for frequently requested games
- **File-Based Cache**: Optional persistent cache across Playnite restarts
- **Default TTL**: 24 hours (1440 minutes)
- **Automatic Invalidation**: Cache entries expire after configured TTL

Cache entries help minimize API calls while keeping data reasonably fresh.

### Rate Limiting

The plugin uses Polly-based rate limiting to respect API limits:

- **ProtonDB**: 1 request per second (1000ms pacing) with 3 retries, 10s timeout, circuit breaker
- **Steam Deck API**: ~100 requests per minute (600ms pacing) with same resilience patterns
- **Retry Strategy**: Exponential backoff with jitter for transient failures. The limiter honors `Retry-After` delays up to 60 seconds.
- **Circuit Breaker**: Opens after 50% failure rate, 2-minute recovery period
- **Timeout**: Each attempt has a 10-second timeout

See [RATE_LIMITING.md](RATE_LIMITING.md) for detailed configuration.

### Error Handling

The plugin gracefully handles errors with comprehensive resilience patterns:
- Fresh cache entries avoid network requests. Transient network failures return an unavailable result and are skipped by the cache.
- Automatic retry with exponential backoff for transient failures
- Circuit breaker protection when services are degraded
- Invalid AppIds are skipped gracefully
- Malformed API responses use fallback parsing strategies

## API Endpoints

The plugin calls the following public APIs:

### 1. Steam Deck Compatibility API (no API key required)

- **Endpoint**: `https://store.steampowered.com/saleaction/ajaxgetdeckappcompatibilityreport`
- **Rate limit**: ~100 requests per minute (600ms pacing)
- **Resilience**: 3 retries with exponential backoff, circuit breaker, 10s timeout
- **Response format**: JSON with `resolved_category` field
  - `3` = Verified
  - `2` = Playable
  - `1` = Unsupported
  - `0` = Unknown

### 2. ProtonDB API (no API key required)

- **Endpoint**: `https://www.protondb.com/api/v1/reports/summaries/{appid}.json`
- **Rate limit**: 1 request per second (1000ms pacing)
- **Resilience**: 3 retries with exponential backoff, circuit breaker, 10s timeout
- **Response format**: JSON with `tier` field. The plugin supports Native, Platinum, Gold, Silver, Bronze, Plausible, and Borked.

### 3. Steam Store Search API (optional, for non-Steam game matching)

- **Endpoint**: `https://store.steampowered.com/api/storesearch/`
- **Usage**: Attempts to match non-Steam games to Steam AppIDs by title
- **Rate limit**: Same as Steam Deck API (~100 req/min)

Steam Deck compatibility and Steam Store search share the same Steam request limiter.

## Known Limitations

### Technical Limitations

- The plugin requires a valid Steam AppId to fetch data (not all games have Steam AppIds)
- Metadata can be fetched on demand, through bulk menu actions, or automatically for newly added games when auto-fetch is enabled
- Steam Deck compatibility data may lag behind official Steam Store updates
- ProtonDB data depends on community reports and may not reflect the latest game versions or Proton releases

### Performance Considerations

- First fetch for a game takes 1-2 seconds due to API calls
- Cached data returns instantly
- Rate limiting may slow bulk metadata updates (by design)
- Circuit breaker will temporarily block API calls if services are degraded

## Contributing

### Code Style

- Follow standard C# conventions
- Use meaningful variable and method names
- Add XML comments for public APIs
- Keep methods focused and single-purpose

### Testing Guidelines

- Add unit tests for new features
- Test both success and failure paths
- Use test doubles (mocks) for external dependencies
- Ensure all tests pass before submitting PR

### Pull Request Process

1. Fork the repository
2. Create a feature branch (`feature/your-feature-name`)
3. Make your changes with tests
4. Run `.\restore-and-build.ps1` to verify build and tests
5. Submit a pull request with clear description

### Reporting Issues

When reporting bugs, please include:
- Playnite version
- Plugin version
- Steps to reproduce
- Expected vs actual behavior
- Relevant log entries (from Playnite log file)

## Additional Resources

- [RATE_LIMITING.md](RATE_LIMITING.md) - Detailed rate limiting configuration
- [PROGRESS_BAR_INFO.md](PROGRESS_BAR_INFO.md) - Progress UI implementation
- [Playnite SDK Documentation](https://api.playnite.link/)
- [Polly Documentation](https://www.pollydocs.org/)

## License

This plugin is licensed under the MIT License. See the [LICENSE](../LICENSE) file for details.
