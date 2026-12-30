# Writes the CHANGELOG.md bullets for one version to a file.
param(
    [Parameter(Mandatory)][string]$Version,
    [Parameter(Mandatory)][string]$OutFile,
    [string]$ChangelogPath = 'CHANGELOG.md',
    [switch]$AllowMissing
)

$ErrorActionPreference = 'Stop'

$heading = "^##\s+\[?$([regex]::Escape($Version))\]?(\s.*)?$"
$notes = @()
$inSection = $false

foreach ($line in Get-Content -Path $ChangelogPath -Encoding UTF8) {
    if ($line -match '^##\s') {
        $inSection = $line -match $heading
    } elseif ($inSection) {
        if ($line -match '^\s*[-*]\s+(.+?)\s*$') {
            $notes += "- $($matches[1])"
        } elseif ($notes.Count -gt 0 -and $line -match '^\s+(\S.*?)\s*$') {
            # Wrapped continuation of the previous bullet
            $notes[-1] = "$($notes[-1]) $($matches[1])"
        }
    }
}

if ($notes.Count -eq 0 -and -not $AllowMissing) {
    throw "$ChangelogPath has no bullet points under '## $Version'. Add them before tagging the release."
}

Set-Content -Path $OutFile -Value $notes -Encoding UTF8
Write-Host "Wrote $($notes.Count) changelog entries for $Version to $OutFile"
