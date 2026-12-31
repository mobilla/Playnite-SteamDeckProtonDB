# Adds (or replaces) one version in the installer manifest and keeps all older ones.
# Playnite installs what this file on main says, so changes to it go through a pull request.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][ValidatePattern('^https://')][string]$PackageUrl,
    [Parameter(Mandatory)][ValidatePattern('^\d{4}-\d{2}-\d{2}$')][string]$ReleaseDate,
    [Parameter(Mandatory)][string]$NotesPath,
    [string]$Root = (Get-Location).Path,
    [string]$RequiredApiVersion = '6.2.0'
)

$ErrorActionPreference = 'Stop'

$notes = @(Get-Content -Path $NotesPath -Encoding UTF8 | Where-Object { $_ -match '^- ' })
if ($notes.Count -eq 0) {
    throw "No changelog entries found in $NotesPath"
}

$path = Join-Path $Root 'docs/addon-manifests/SteamDeckProtonDb-installer.yaml'
$content = Get-Content -Path $path -Raw -Encoding UTF8
$nl = if ($content -match "`r`n") { "`r`n" } else { "`n" }

$entry = @(
    "  - Version: $Version"
    "    RequiredApiVersion: $RequiredApiVersion"
    "    ReleaseDate: $ReleaseDate"
    "    PackageUrl: $PackageUrl"
    "    Changelog:"
    # Single-quoted YAML so colons, hashes and quotes in the text stay literal
    $notes | ForEach-Object { "      - '$($_.Substring(2).Replace("'", "''"))'" }
) -join $nl

# Drop an existing entry for this version, so re-running a release does not duplicate it
$existing = "(?ms)^  - Version:[ \t]*$([regex]::Escape($Version))[ \t]*\r?$.*?(?=^  - Version:|^\S|\z)"
$content = [regex]::Replace($content, $existing, '')

$packages = [regex]'(?m)^Packages:[ \t]*\r?$\n?'
if (-not $packages.IsMatch($content)) {
    throw "Could not find a 'Packages:' section in the installer manifest"
}

$match = $packages.Match($content)
$before = $content.Substring(0, $match.Index)
$after = $content.Substring($match.Index + $match.Length)
$updated = "${before}Packages:$nl$entry$nl$after".TrimEnd() + $nl
Set-Content -Path $path -Value $updated -Encoding UTF8 -NoNewline

Write-Host "Updated the installer manifest for $Version"
