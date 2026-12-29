# Records a stable release in the plugin version files and Playnite add-on manifests.
# Adds (or replaces) this version's installer entry and keeps all older ones.
param(
    [Parameter(Mandatory)][ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [Parameter(Mandatory)][string]$PackageUrl,
    [Parameter(Mandatory)][string]$InstallerManifestUrl,
    [Parameter(Mandatory)][string]$NotesPath,
    [string]$Root = (Get-Location).Path,
    [string]$RequiredApiVersion = '6.2.0'
)

$ErrorActionPreference = 'Stop'

function Edit-File {
    param([string]$RelativePath, [scriptblock]$Transform)
    $path = Join-Path $Root $RelativePath
    $content = Get-Content -Path $path -Raw -Encoding UTF8
    Set-Content -Path $path -Value (& $Transform $content) -Encoding UTF8 -NoNewline
}

$notes = @(Get-Content -Path $NotesPath -Encoding UTF8 | Where-Object { $_ -match '^- ' })
if ($notes.Count -eq 0) {
    throw "No changelog entries found in $NotesPath"
}

Edit-File 'SteamDeckProtonDb/extension.yaml' {
    param($content)
    $content -replace '(?m)^Version:[^\r\n]*', "Version: $Version"
}

Edit-File 'SteamDeckProtonDb/Properties/AssemblyInfo.cs' {
    param($content)
    $content -replace '(?m)^(\s*\[assembly:\s*Assembly(File)?Version\(")[^"]*', "`${1}$Version.0"
}

Edit-File 'docs/addon-manifests/SteamDeckProtonDb-installer.yaml' {
    param($content)
    $nl = if ($content -match "`r`n") { "`r`n" } else { "`n" }

    $entry = @(
        "  - Version: $Version"
        "    RequiredApiVersion: $RequiredApiVersion"
        "    ReleaseDate: $((Get-Date).ToString('yyyy-MM-dd'))"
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
    "${before}Packages:$nl$entry$nl$after".TrimEnd() + $nl
}

Edit-File 'docs/addon-manifests/SteamDeckProtonDb-addon.yaml' {
    param($content)
    $content -replace '(?m)^InstallerManifestUrl:[^\r\n]*', "InstallerManifestUrl: $InstallerManifestUrl"
}

Write-Host "Updated version files and manifests for $Version"
