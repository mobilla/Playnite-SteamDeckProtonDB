# Tests for the release scripts. Needs no network and changes nothing in the repo.
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'pinned-tools.ps1')
. (Join-Path $PSScriptRoot 'package-checks.ps1')

$repo = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path
$temp = Join-Path ([IO.Path]::GetTempPath()) "release-script-tests-$([guid]::NewGuid().ToString('N'))"
$script:failed = 0

function Test-Case {
    param([string]$Name, [scriptblock]$Body)
    try {
        & $Body
        Write-Host "PASS $Name"
    } catch {
        $script:failed++
        Write-Host "FAIL $Name - $_" -ForegroundColor Red
    }
}

function Assert-Equal($Expected, $Actual) {
    if ($Expected -cne $Actual) { throw "expected '$Expected', got '$Actual'" }
}

function Assert-Throws([string]$Pattern, [scriptblock]$Body) {
    try { & $Body } catch {
        if ("$_" -match $Pattern) { return }
        throw "wrong error: $_"
    }
    throw "expected an error matching '$Pattern'"
}

# A small copy of the files the scripts read
function New-Root([string]$Yaml = '1.2.0', [string]$Assembly = '1.2.0.0', [string]$File = $Assembly) {
    $root = Join-Path $temp ([guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory "$root/SteamDeckProtonDb/Properties", "$root/docs/addon-manifests" -Force | Out-Null
    Set-Content "$root/SteamDeckProtonDb/extension.yaml" "Id: Test_Id`nVersion: $Yaml"
    Set-Content "$root/SteamDeckProtonDb/Properties/AssemblyInfo.cs" "// [assembly: AssemblyVersion(`"1.0.*`")]`n[assembly: AssemblyVersion(`"$Assembly`")]`n[assembly: AssemblyFileVersion(`"$File`")]"
    Copy-Item "$repo/docs/addon-manifests/*.yaml" "$root/docs/addon-manifests"
    return $root
}

function New-Package([string]$Version, [string[]]$Extra = @(), [string[]]$Without = @()) {
    $path = Join-Path $temp "$([guid]::NewGuid().ToString('N')).pext"
    $zip = [IO.Compression.ZipFile]::Open($path, 'Create')
    try {
        $files = @('SteamDeckProtonDb.dll', 'extension.yaml', 'SteamDeckProtonDbSettingsView.xaml', 'App.config', 'icon.png') + $Extra
        foreach ($name in $files | Where-Object { $_ -notin $Without }) {
            $writer = [IO.StreamWriter]::new($zip.CreateEntry($name).Open())
            if ($name -eq 'extension.yaml') { $writer.Write("Id: Test_Id`r`nVersion: $Version`r`n") }
            $writer.Dispose()
        }
    } finally {
        $zip.Dispose()
    }
    return $path
}

New-Item -ItemType Directory $temp -Force | Out-Null
try {
    $check = Join-Path $PSScriptRoot 'check-version.ps1'
    Test-Case 'check-version returns the version when all files agree' {
        Assert-Equal '1.2.0' (& $check -Root (New-Root) -Expected '1.2.0')
    }
    Test-Case 'check-version rejects a tag that does not match' {
        Assert-Throws "this release is '1.3.0'" { & $check -Root (New-Root) -Expected '1.3.0' }
    }
    Test-Case 'check-version rejects an old AssemblyVersion' {
        Assert-Throws 'AssemblyVersion' { & $check -Root (New-Root -Assembly '1.1.0.0' -File '1.2.0.0') }
    }
    Test-Case 'check-version rejects an old AssemblyFileVersion' {
        Assert-Throws 'AssemblyFileVersion' { & $check -Root (New-Root -File '1.1.0.0') }
    }

    Test-Case 'pinned file on disk is used when its hash matches' {
        Set-Content "$temp/good.bin" 'good'
        $tool = @{ FileName = 'good.bin'; Url = 'https://invalid.invalid/'; Sha256 = (Get-FileHash "$temp/good.bin").Hash.ToLower() }
        Assert-Equal (Resolve-Path "$temp/good.bin").Path (Get-PinnedFile -Tool $tool -Directory $temp)
    }
    Test-Case 'pinned file on disk is rejected when its hash differs' {
        Set-Content "$temp/bad.bin" 'changed'
        $tool = @{ FileName = 'bad.bin'; Url = 'https://invalid.invalid/'; Sha256 = '0' * 64 }
        Assert-Throws 'SHA-256 mismatch' { Get-PinnedFile -Tool $tool -Directory $temp }
    }
    Test-Case 'download with a wrong hash is rejected and removed' {
        # Stands in for the download, so that the test needs no network
        function Invoke-WebRequest { param($Uri, $OutFile, [switch]$UseBasicParsing) Set-Content $OutFile 'changed' }
        $tool = @{ FileName = 'new.bin'; Url = 'https://invalid.invalid/'; Sha256 = '0' * 64 }
        Assert-Throws 'SHA-256 mismatch' { Get-PinnedFile -Tool $tool -Directory $temp }
        if (Test-Path "$temp/new.bin*") { throw 'the file was left behind' }
    }
    Test-Case 'workflows run no nuget.exe except the pinned one' {
        $found = @(Select-String -Path "$repo/.github/workflows/*.yml" -Pattern 'setup-nuget', '^\s*(run:\s*)?nuget(\.exe)?\s')
        if ($found) { throw "unchecked nuget: $($found -join '; ')" }
    }

    Test-Case 'package with the right version and files passes' {
        Assert-Package -Path (New-Package '1.2.0') -AddonId 'Test_Id' -Version '1.2.0'
    }
    Test-Case 'package with another version is rejected' {
        Assert-Throws 'expected Test_Id 1.2.0' { Assert-Package -Path (New-Package '1.1.0') -AddonId 'Test_Id' -Version '1.2.0' }
    }
    Test-Case 'package with a .pdb is rejected' {
        Assert-Throws 'should not ship: Polly.pdb' { Assert-Package -Path (New-Package '1.2.0' -Extra 'Polly.pdb') -AddonId 'Test_Id' -Version '1.2.0' }
    }
    Test-Case 'package without the plugin DLL is rejected' {
        Assert-Throws 'missing: SteamDeckProtonDb.dll' { Assert-Package -Path (New-Package '1.2.0' -Without 'SteamDeckProtonDb.dll') -AddonId 'Test_Id' -Version '1.2.0' }
    }

    Test-Case 'update-manifests adds a version and changes only the installer manifest' {
        $root = New-Root
        Set-Content "$temp/notes.md" "- It's fixed: really"
        $before = Get-ChildItem $root -Recurse -File | Get-FileHash
        & (Join-Path $PSScriptRoot 'update-manifests.ps1') -Root $root -Version '9.9.9' -PackageUrl 'https://example.com/a.pext' -ReleaseDate '2030-01-02' -NotesPath "$temp/notes.md"
        $changed = @($before | Where-Object { (Get-FileHash $_.Path).Hash -ne $_.Hash } | ForEach-Object { Split-Path $_.Path -Leaf })
        Assert-Equal 'SteamDeckProtonDb-installer.yaml' ($changed -join ',')

        $old = Get-Content "$repo/docs/addon-manifests/SteamDeckProtonDb-installer.yaml"
        $new = Get-Content "$root/docs/addon-manifests/SteamDeckProtonDb-installer.yaml"
        Assert-Equal "      - 'It''s fixed: really'" $new[7]
        Assert-Equal ($old -join "`n") ((@($new[0..1]) + @($new[8..($new.Count - 1)])) -join "`n")
    }
    Test-Case 'update-manifests replaces an existing version instead of repeating it' {
        $root = New-Root
        Set-Content "$temp/notes.md" '- Fixed'
        foreach ($run in 1..2) {
            & (Join-Path $PSScriptRoot 'update-manifests.ps1') -Root $root -Version '9.9.9' -PackageUrl 'https://example.com/a.pext' -ReleaseDate '2030-01-02' -NotesPath "$temp/notes.md"
        }
        Assert-Equal 1 @(Select-String 'Version: 9.9.9' "$root/docs/addon-manifests/SteamDeckProtonDb-installer.yaml").Count
    }

    Test-Case 'release notes are required for a stable release' {
        Set-Content "$temp/CHANGELOG.md" "## 1.0.0`n- Old"
        Assert-Throws 'no bullet points' {
            & (Join-Path $PSScriptRoot 'get-release-notes.ps1') -Version '1.2.0' -OutFile "$temp/out.md" -ChangelogPath "$temp/CHANGELOG.md"
        }
    }
    Test-Case 'a prerelease without notes still gets a notes file' {
        Set-Content "$temp/CHANGELOG.md" "## 1.0.0`n- Old"
        & (Join-Path $PSScriptRoot 'get-release-notes.ps1') -Version '1.2.0' -OutFile "$temp/empty.md" -ChangelogPath "$temp/CHANGELOG.md" -AllowMissing
        if (-not (Test-Path "$temp/empty.md")) { throw 'file was not created' }
    }
} finally {
    Remove-Item $temp -Recurse -Force
}

if ($script:failed) { throw "$script:failed script test(s) failed" }
