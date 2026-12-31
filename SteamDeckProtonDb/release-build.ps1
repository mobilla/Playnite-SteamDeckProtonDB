#Requires -Version 7
# Tests, builds and packs the plugin into releases/, and writes SHA256SUMS.txt next to it.
# The version comes from the source files. This script checks it and never changes it.
param(
    # Fail unless the source files have this version, for example 1.2.0
    [string]$Version,
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'

$scriptRoot = $PSScriptRoot
$repoRoot = Split-Path -Parent $scriptRoot
$proj = Join-Path $scriptRoot 'SteamDeckProtonDb.csproj'
$testProj = Join-Path $repoRoot 'SteamDeckProtonDb.Tests' 'SteamDeckProtonDb.Tests.csproj'
$outputDir = Join-Path $scriptRoot 'bin' 'Release'
$stagingDir = Join-Path $scriptRoot 'package' 'SteamDeckProtonDb'
$releasesDir = Join-Path $repoRoot 'releases'

. (Join-Path $repoRoot '.github/scripts/pinned-tools.ps1')
. (Join-Path $repoRoot '.github/scripts/package-checks.ps1')

function Invoke-Checked {
    param([string]$Step, [scriptblock]$Command)
    Write-Host "`n$Step..." -ForegroundColor Cyan
    & $Command
    if ($LASTEXITCODE -ne 0) {
        throw "$Step failed with exit code $LASTEXITCODE"
    }
}

$currentVersion = & (Join-Path $repoRoot '.github/scripts/check-version.ps1') -Expected $Version
$addonId = Get-AddonId (Join-Path $scriptRoot 'extension.yaml')
Write-Host "Building $addonId $currentVersion"

$nuget = Get-PinnedNuGet
Invoke-Checked 'Restoring plugin packages' {
    & $nuget restore (Join-Path $scriptRoot 'SteamDeckProtonDb.sln') -PackagesDirectory (Join-Path $scriptRoot 'packages')
}

if (-not $SkipTests) {
    Invoke-Checked 'Restoring test packages' { dotnet restore $testProj --locked-mode }
    Invoke-Checked 'Running tests' { dotnet run --project $testProj --configuration Release --no-restore -- --noresult }
}

# Start from an empty output folder, so nothing left over from another build is packed
if (Test-Path $outputDir) {
    Remove-Item $outputDir -Recurse -Force
}
Invoke-Checked 'Building the plugin' { dotnet build $proj -c Release --no-incremental }

# Copy everything except debug symbols, which users do not need
if (Test-Path $stagingDir) {
    Remove-Item $stagingDir -Recurse -Force
}
New-Item -ItemType Directory -Path $stagingDir, $releasesDir -Force | Out-Null
Copy-Item -Path (Join-Path $outputDir '*') -Destination $stagingDir -Recurse -Force
Get-ChildItem $stagingDir -Recurse -File -Filter '*.pdb' | Remove-Item -Force

# Toolbox names the package <add-on ID>_<version with underscores>.pext
$packageName = "${addonId}_$($currentVersion.Replace('.', '_')).pext"
$packagePath = Join-Path $releasesDir $packageName
if (Test-Path $packagePath) {
    Remove-Item $packagePath -Force
}

$toolbox = Get-PinnedToolbox
Invoke-Checked 'Packing with Playnite Toolbox' { & $toolbox pack $stagingDir $releasesDir | Out-Host }
Remove-Item $stagingDir -Recurse -Force

if (-not (Test-Path $packagePath)) {
    throw "Toolbox did not create the expected package: $packagePath"
}
Assert-Package -Path $packagePath -AddonId $addonId -Version $currentVersion

$hash = (Get-FileHash $packagePath -Algorithm SHA256).Hash.ToLowerInvariant()
[IO.File]::WriteAllText((Join-Path $releasesDir 'SHA256SUMS.txt'), "$hash  $packageName`n")

Write-Host "`nCreated $packagePath" -ForegroundColor Green
Write-Host "SHA-256: $hash"
