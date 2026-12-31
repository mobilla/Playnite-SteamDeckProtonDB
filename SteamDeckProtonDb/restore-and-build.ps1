#Requires -Version 7
param()

# Restores NuGet packages with the pinned nuget.exe, builds the project and runs the tests.
$ErrorActionPreference = 'Stop'
$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Definition
$solution = Join-Path $scriptRoot 'SteamDeckProtonDb.sln'
$proj = Join-Path $scriptRoot 'SteamDeckProtonDb.csproj'

# Downloads nuget.exe if needed and stops if its SHA-256 is wrong
. (Join-Path $scriptRoot '..' '.github' 'scripts' 'pinned-tools.ps1')
$nugetPath = Get-PinnedNuGet

Write-Host "Restoring NuGet packages for solution: $solution"
& $nugetPath restore $solution -PackagesDirectory (Join-Path $scriptRoot 'packages')
if ($LASTEXITCODE -ne 0) {
    Write-Error "nuget restore failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host "Running dotnet build for project: $proj"
dotnet clean $proj
dotnet build $proj /property:GenerateFullPaths=true "/consoleloggerparameters:NoSummary;ForceNoAlign"
if ($LASTEXITCODE -ne 0) {
    Write-Error "dotnet build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Write-Host "Build completed successfully."

# Verify XAML file is copied to output directory
$xamlOutputPath = Join-Path $scriptRoot 'bin' 'Debug' 'SteamDeckProtonDbSettingsView.xaml'
if (-not (Test-Path $xamlOutputPath)) {
    Write-Error "XAML file not found in output directory: $xamlOutputPath"
    exit 1
}
Write-Host "XAML file verified in output directory."

# Build and run tests
$testProj = Join-Path (Split-Path $scriptRoot -Parent) 'SteamDeckProtonDb.Tests' 'SteamDeckProtonDb.Tests.csproj'
Write-Host "Building and running tests: $testProj"
dotnet restore $testProj --locked-mode
if ($LASTEXITCODE -ne 0) {
    Write-Error "Test restore failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}
dotnet build $testProj --no-restore
if ($LASTEXITCODE -ne 0) {
    Write-Error "Test build failed with exit code $LASTEXITCODE"
    exit $LASTEXITCODE
}

Push-Location (Split-Path $testProj -Parent)
try {
    dotnet run --no-build
    if ($LASTEXITCODE -ne 0) {
        Write-Error "Tests failed with exit code $LASTEXITCODE"
        exit $LASTEXITCODE
    }
    Write-Host "All tests passed successfully."
} finally {
    Pop-Location
}

Write-Host "Build and test completed successfully. Manifest verification skipped for local builds."
