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
- PowerShell 7 or later
- 7-Zip, only for `release-build.ps1`
- NuGet CLI on PATH for the manual build. The build scripts download a pinned copy.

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
dotnet restore SteamDeckProtonDb.Tests/SteamDeckProtonDb.Tests.csproj --locked-mode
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

Playnite installs whatever the [installer manifest](addon-manifests/SteamDeckProtonDb-installer.yaml) on `main` lists. Merging a change to that file is what ships an update.

### Steps

1. In a pull request, set the new version and merge it to `main`:
   - `Version` in `SteamDeckProtonDb/extension.yaml`, for example `1.2.0`
   - `AssemblyVersion` and `AssemblyFileVersion` in `SteamDeckProtonDb/Properties/AssemblyInfo.cs`, for example `1.2.0.0`
   - The heading in [CHANGELOG.md](../CHANGELOG.md), from `Unreleased` to `1.2.0`. Playnite shows these entries to users.
2. Check that the package builds: `.\SteamDeckProtonDb\release-build.ps1 -Version 1.2.0`
3. Tag the merged commit and push the tag to GitHub: `git tag v1.2.0`, then `git push origin v1.2.0`.
4. Wait for the **Release Build** workflow. It has three jobs:
   - **build** tests and packs the plugin. It checks the version and never changes it.
   - **publish** checks the hashes, attests the package and creates the GitHub Release with `SHA256SUMS.txt`.
   - **manifest** adds the version to the installer manifest, verifies it with Toolbox and pushes a `release/v1.2.0` branch.
5. Open a pull request from `release/v1.2.0`. The manifest job's summary has the link. Check the version, URL and changelog, then merge it. Users are now offered the update.

Open that pull request yourself. One opened by the workflow's own token may not start CI.

### Prereleases

A tag with a suffix, such as `v1.2.0-rc1`, creates a GitHub prerelease and skips the manifest job, so Playnite does not offer it to anyone. The version files must already say `1.2.0`. Testers install the `.pext` by hand. It reports itself as `1.2.0`, so Playnite will not offer them the final `1.2.0` as an update; they need to install that by hand too.

Use a prerelease to test changes to the build and publish jobs.

### Dry run of the manifest job

In **Actions** → **Release Build** → **Run workflow**, enter the tag of a published stable release, such as `v1.1.0`. It does everything except push the branch.

### If a release fails

- **build failed**: Nothing was published. If the cause was temporary, re-run the job. Otherwise fix it on `main` and use a new tag, because `v*` tags should not be moved.
- **publish failed**: Delete the leftover draft release, if there is one, then use **Re-run failed jobs**. If the release did get published, the job checks that it holds the same files and continues with the manifest. Do not re-run all jobs: that builds a new package, which will not match.
- **manifest failed**: The release is public, but users are not offered it. Re-run the job. If the branch already exists from an earlier run, delete it first.
- **The release itself is bad**: Do not merge the manifest pull request. Release a new patch version. If the manifest is already merged, a new patch version is also the fix.

### Updating build tools

`nuget.exe` and Playnite's Toolbox are pinned by version and SHA-256 in [pinned-tools.ps1](../.github/scripts/pinned-tools.ps1), which explains how to update them. Scripts keep their copies in `.tools/` and check the hash on every use. Dependabot updates the GitHub Actions, but not these tools.

Update NuGet packages by hand, on Windows. Keep Polly.Core at the same version in the plugin (`packages.config` and the reference paths in `SteamDeckProtonDb.csproj`) and in the tests (`SteamDeckProtonDb.Tests.csproj`), so the tests run against the version that ships.

After changing a `PackageReference` in the test project, run `dotnet restore SteamDeckProtonDb.Tests` and commit `packages.lock.json`.

## Architecture

### Core Components

- **SteamDeckProtonDb.cs**: Main plugin entry point, implements `MetadataPlugin`
- **ProtonDbClient.cs**: Handles ProtonDB API calls with rate limiting
- **SteamDeckSource.cs**: Handles Steam Deck compatibility API calls
- **RateLimiterService.cs**: Polly-based rate limiter with circuit breaker
- **CacheManager.cs**: In-memory and file-based caching with TTL
- **SteamDeckProtonDbProvider.cs**: Metadata provider implementation
- **DeckBadgeControl.cs**: Steam Deck badge that [themes can place](THEME_BADGE.md) on game cards and in game details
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
