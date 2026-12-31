# Checks that extension.yaml and AssemblyInfo.cs hold the same version, and that it is the
# expected one if given. Returns the version. Never changes a file.
param(
    [string]$Expected,
    [string]$Root = (Join-Path $PSScriptRoot '..\..')
)

$ErrorActionPreference = 'Stop'

function Get-SingleMatch {
    param([string]$RelativePath, [string]$Pattern, [string]$Name)
    $content = Get-Content -LiteralPath (Join-Path $Root $RelativePath) -Raw -Encoding UTF8
    $found = [regex]::Matches($content, $Pattern)
    if ($found.Count -ne 1) {
        throw "Expected exactly one $Name in $RelativePath, found $($found.Count)"
    }
    return $found[0].Groups[1].Value
}

$version = Get-SingleMatch 'SteamDeckProtonDb/extension.yaml' '(?m)^Version:[ \t]*(\S+)[ \t]*\r?$' 'Version'
if ($version -notmatch '^\d+\.\d+\.\d+$') {
    throw "Version '$version' in extension.yaml must look like 1.2.3"
}

foreach ($attribute in 'AssemblyVersion', 'AssemblyFileVersion') {
    $value = Get-SingleMatch 'SteamDeckProtonDb/Properties/AssemblyInfo.cs' "(?m)^\s*\[assembly:\s*$attribute\(`"([^`"]*)`"\)\]" $attribute
    if ($value -ne "$version.0") {
        throw "$attribute in AssemblyInfo.cs is '$value', but extension.yaml has '$version'. Expected '$version.0'."
    }
}

if ($Expected -and $version -ne $Expected) {
    throw "extension.yaml has version '$version', but this release is '$Expected'. Update the version on main before tagging (see docs/DEVELOPERS.md)."
}

return $version
