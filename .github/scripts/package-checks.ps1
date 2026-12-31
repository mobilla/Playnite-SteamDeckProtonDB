# Functions that inspect extension.yaml and finished .pext packages. Dot-source this file.
function Get-YamlValue {
    param([string]$Yaml, [string]$Key)
    $found = [regex]::Matches($Yaml, "(?m)^$([regex]::Escape($Key)):[ \t]*(\S+)[ \t]*\r?$")
    if ($found.Count -ne 1) {
        throw "Expected exactly one '$Key' in extension.yaml, found $($found.Count)"
    }
    return $found[0].Groups[1].Value
}

function Get-AddonId {
    param([Parameter(Mandatory)][string]$ExtensionYaml)
    return Get-YamlValue (Get-Content -LiteralPath $ExtensionYaml -Raw) 'Id'
}

function Assert-Package {
    param(
        [Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][string]$AddonId,
        [Parameter(Mandatory)][string]$Version
    )
    $required = 'SteamDeckProtonDb.dll', 'extension.yaml', 'SteamDeckProtonDbSettingsView.xaml', 'App.config', 'icon.png'
    $allowedTypes = '.dll', '.xml', '.xaml', '.yaml', '.config', '.png'

    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $names = @($zip.Entries | Where-Object Name | ForEach-Object { $_.FullName.Replace('\', '/') })
        $missing = @($required | Where-Object { $_ -notin $names })
        if ($missing) {
            throw "Package is missing: $($missing -join ', ')"
        }
        $unexpected = @($names | Where-Object { [IO.Path]::GetExtension($_) -notin $allowedTypes })
        if ($unexpected) {
            throw "Package has files that should not ship: $($unexpected -join ', ')"
        }

        $reader = [IO.StreamReader]::new($zip.GetEntry('extension.yaml').Open())
        try { $yaml = $reader.ReadToEnd() } finally { $reader.Dispose() }
    } finally {
        $zip.Dispose()
    }

    $packedId = Get-YamlValue $yaml 'Id'
    $packedVersion = Get-YamlValue $yaml 'Version'
    if ($packedId -cne $AddonId -or $packedVersion -cne $Version) {
        throw "Package has $packedId $packedVersion, expected $AddonId $Version"
    }
    Write-Host "Package has $($names.Count) files and version $packedVersion"
}
