# Downloads the build tools this repo pins, and checks their SHA-256 on every use,
# including copies already on disk. Dot-source this file to use the functions.
#
# To update a tool, change its version, URL and hash together. Dependabot does not cover these.
#   nuget.exe: versions at https://dist.nuget.org/tools.json. Hash the download and check that
#              Get-AuthenticodeSignature reports a valid Microsoft signature.
#   Playnite:  the .7z on https://github.com/JosefNemec/Playnite/releases, which shows its digest.
$PinnedTools = @{
    NuGet = @{
        FileName = 'nuget-8.0.1.exe'
        Url      = 'https://dist.nuget.org/win-x86-commandline/v8.0.1/nuget.exe'
        Sha256   = '9d5477e6945035f9200391f20e42446590f8eab173a0fef5dd34c00e6f2e67b7'
    }
    Playnite = @{
        FileName = 'playnite-10.68.7z'
        Url      = 'https://github.com/JosefNemec/Playnite/releases/download/10.68/10.68.7z'
        Sha256   = 'c452afea2dfe5029ca65f9b81a18db2e2a7087c67031cd9df59e8a64f7eb4d10'
    }
}
$PinnedToolsDir = Join-Path $PSScriptRoot '..\..\.tools'

function Assert-FileHash {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Sha256)
    $actual = (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash
    if ($actual -ne $Sha256) {
        throw "SHA-256 mismatch for $Path. Expected $Sha256, got $actual. The file was not used. Delete it and try again; if it still fails, do not bypass this check."
    }
}

function Get-PinnedFile {
    param([Parameter(Mandatory)][hashtable]$Tool, [string]$Directory = $PinnedToolsDir)
    New-Item -ItemType Directory -Path $Directory -Force | Out-Null
    $path = Join-Path (Resolve-Path -LiteralPath $Directory).Path $Tool.FileName
    if (-not (Test-Path -LiteralPath $path)) {
        Write-Host "Downloading $($Tool.Url)"
        $partial = "$path.partial"
        Invoke-WebRequest -Uri $Tool.Url -OutFile $partial -UseBasicParsing -ErrorAction Stop
        try {
            Assert-FileHash -Path $partial -Sha256 $Tool.Sha256
        } catch {
            Remove-Item -LiteralPath $partial
            throw
        }
        Move-Item -LiteralPath $partial -Destination $path
    }
    Assert-FileHash -Path $path -Sha256 $Tool.Sha256
    return $path
}

function Get-PinnedNuGet {
    return Get-PinnedFile -Tool $PinnedTools.NuGet
}

function Get-PinnedToolbox {
    $archive = Get-PinnedFile -Tool $PinnedTools.Playnite

    # Always extract again: only the archive's hash is pinned, not the extracted files
    $target = Join-Path (Split-Path $archive -Parent) 'playnite'
    if (Test-Path -LiteralPath $target) {
        Remove-Item -LiteralPath $target -Recurse -Force -ErrorAction Stop
    }

    $sevenZip = Join-Path $env:ProgramFiles '7-Zip\7z.exe'
    if (-not (Test-Path -LiteralPath $sevenZip)) {
        $sevenZip = (Get-Command 7z -ErrorAction Stop).Source
    }
    & $sevenZip x $archive "-o$target" -y | Out-Null
    if ($LASTEXITCODE -ne 0) {
        throw "Extracting $archive failed with exit code $LASTEXITCODE"
    }

    $toolbox = Join-Path $target 'Toolbox.exe'
    if (-not (Test-Path -LiteralPath $toolbox)) {
        throw "Toolbox.exe was not found in $archive"
    }
    return $toolbox
}
