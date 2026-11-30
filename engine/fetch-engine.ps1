#Requires -Version 5.1
<#
.SYNOPSIS
    Fetches the pinned Mole CLI for Windows release and extracts it, unmodified, into engine\mole.

.DESCRIPTION
    1. Downloads mole-1.47.0-x64.zip and SHA256SUMS.txt from the V1.47.0-windows release.
       A cached zip in engine\download is reused only when its hash already matches the pin.
    2. Checks the zip's SHA256 against the pinned constant below, against its line in
       SHA256SUMS.txt and against the GitHub API asset digest. Any mismatch stops the script.
    3. Extracts through a staging folder and compares every file with its zip entry, byte for byte.
       A tree that already matches is left alone, so a second run changes nothing.
    4. Runs Get-AuthenticodeSignature on every .ps1 and .exe and lists any that is not Valid.

    Exit codes: 0 = ok; 1 = download or verification failed (engine\mole untouched);
    2 = extracted and verified, but at least one signature is not Valid.

    Runs in Windows PowerShell 5.1 and PowerShell 7, without admin rights. Execution policy
    is Restricted by default on Windows clients, so run it as:
        powershell.exe -NoProfile -ExecutionPolicy Bypass -File engine\fetch-engine.ps1
#>
[CmdletBinding()]
param()

Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # the 5.1 progress bar slows Invoke-WebRequest a lot

# --- Pinned release: change these together ------------------------------------------------
$Repo      = 'tw93/Mole'
$Tag       = 'V1.47.0-windows'
$ZipName   = 'mole-1.47.0-x64.zip'
$ZipSha256 = 'fdb3914ed3fa3592367bad8e68164f897032d66a0a69b26a8e1662f8efa1a149'
$SumsName  = 'SHA256SUMS.txt'
# -------------------------------------------------------------------------------------------

$EngineDir   = $PSScriptRoot
$DownloadDir = Join-Path $EngineDir 'download'
$MoleDir     = Join-Path $EngineDir 'mole'
$StageDir    = Join-Path $EngineDir 'mole.staging'
$OldDir      = Join-Path $EngineDir 'mole.old'
$BaseUrl     = "https://github.com/$Repo/releases/download/$Tag"
$ApiUrl      = "https://api.github.com/repos/$Repo/releases/tags/$Tag"
$UserAgent   = 'stillroot-fetch-engine'

# Windows PowerShell 5.1 can default to TLS 1.0; GitHub needs TLS 1.2.
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem

function Write-Step([string]$Text) { Write-Host "[fetch-engine] $Text" }

function Get-Sha256([string]$Path) {
    (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant()
}

function Save-Url([string]$Url, [string]$Path) {
    $part = "$Path.part"
    if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force }
    Invoke-WebRequest -Uri $Url -OutFile $part -UseBasicParsing -UserAgent $UserAgent
    Move-Item -LiteralPath $part -Destination $Path -Force
}

function Get-FullDir([string]$Dir) { [IO.Path]::GetFullPath($Dir).TrimEnd('\') + '\' }

# Returns the differences between a folder and the zip; an empty list means the folder holds
# exactly the zip's files with identical bytes.
function Compare-TreeWithZip([string]$ZipPath, [string]$Dir) {
    $problems = New-Object System.Collections.Generic.List[string]
    if (-not (Test-Path -LiteralPath $Dir -PathType Container)) {
        $problems.Add("folder missing: $Dir")
        return , $problems
    }
    $dirFull  = Get-FullDir $Dir
    $expected = New-Object 'System.Collections.Generic.HashSet[string]' ([StringComparer]::OrdinalIgnoreCase)
    $sha = [Security.Cryptography.SHA256]::Create()
    $zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName.EndsWith('/') -or $entry.FullName.EndsWith('\')) { continue }
            $rel = $entry.FullName.Replace('/', '\')
            [void]$expected.Add($rel)
            $file = [IO.Path]::Combine($Dir, $rel)
            if (-not (Test-Path -LiteralPath $file -PathType Leaf)) { $problems.Add("missing: $rel"); continue }
            if ((Get-Item -LiteralPath $file -Force).Length -ne $entry.Length) { $problems.Add("size differs: $rel"); continue }
            $s = $entry.Open()
            try { $want = [BitConverter]::ToString($sha.ComputeHash($s)) } finally { $s.Dispose() }
            $fs = [IO.File]::OpenRead($file)
            try { $have = [BitConverter]::ToString($sha.ComputeHash($fs)) } finally { $fs.Dispose() }
            if ($want -ne $have) { $problems.Add("content differs: $rel") }
        }
    } finally {
        $zip.Dispose()
        $sha.Dispose()
    }
    foreach ($f in Get-ChildItem -LiteralPath $Dir -Recurse -File -Force) {
        $rel = $f.FullName.Substring($dirFull.Length)
        if (-not $expected.Contains($rel)) { $problems.Add("extra file: $rel") }
    }
    return , $problems
}

# Extracts every entry, refusing any entry whose path would land outside $Dest (zip slip).
function Expand-ZipSafely([string]$ZipPath, [string]$Dest) {
    [void][IO.Directory]::CreateDirectory($Dest)
    $destFull = Get-FullDir $Dest
    $zip = [IO.Compression.ZipFile]::OpenRead($ZipPath)
    try {
        foreach ($entry in $zip.Entries) {
            $target = [IO.Path]::GetFullPath([IO.Path]::Combine($Dest, $entry.FullName))
            if (-not $target.StartsWith($destFull, [StringComparison]::OrdinalIgnoreCase)) {
                throw "Zip entry points outside the target folder: $($entry.FullName)"
            }
            if ($entry.FullName.EndsWith('/') -or $entry.FullName.EndsWith('\')) {
                [void][IO.Directory]::CreateDirectory($target)
                continue
            }
            [void][IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($target))
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $target, $false)
        }
    } finally {
        $zip.Dispose()
    }
}

try {
    [void](New-Item -ItemType Directory -Path $DownloadDir -Force)
    $zipPath  = Join-Path $DownloadDir $ZipName
    $sumsPath = Join-Path $DownloadDir $SumsName

    # 1. The zip. Reuse the cached copy only when it already matches the pin.
    if ((Test-Path -LiteralPath $zipPath) -and ((Get-Sha256 $zipPath) -eq $ZipSha256)) {
        Write-Step "Reusing cached $ZipName"
    } else {
        Write-Step "Downloading $BaseUrl/$ZipName"
        Save-Url "$BaseUrl/$ZipName" $zipPath
    }
    $zipHash = Get-Sha256 $zipPath
    if ($zipHash -ne $ZipSha256) {
        Remove-Item -LiteralPath $zipPath -Force
        throw "SHA256 of $ZipName does not match the pin. pinned=$ZipSha256 downloaded=$zipHash"
    }
    Write-Step "Pinned SHA256 matches: $zipHash"

    # 2. SHA256SUMS.txt from the same release.
    Write-Step "Downloading $BaseUrl/$SumsName"
    Save-Url "$BaseUrl/$SumsName" $sumsPath
    $sumsHash = $null
    foreach ($line in Get-Content -LiteralPath $sumsPath) {
        if ($line -match '^\s*([0-9a-fA-F]{64})\s+\*?(\S.*?)\s*$' -and $Matches[2] -eq $ZipName) {
            $sumsHash = $Matches[1].ToLowerInvariant()
        }
    }
    if (-not $sumsHash) { throw "$SumsName has no line for $ZipName" }
    if ($sumsHash -ne $ZipSha256) { throw "$SumsName lists $sumsHash for $ZipName, the pin is $ZipSha256" }
    Write-Step "$SumsName matches"

    # 3. The digest GitHub computed for the uploaded asset.
    $release = Invoke-RestMethod -Uri $ApiUrl -UserAgent $UserAgent -Headers @{ Accept = 'application/vnd.github+json' }
    $assets = @($release.assets | Where-Object { $_.name -eq $ZipName })
    if ($assets.Count -ne 1) { throw "GitHub API lists $($assets.Count) assets named $ZipName in $Tag" }
    $digest = $assets[0].PSObject.Properties['digest']
    if (-not $digest -or -not $digest.Value) { throw "GitHub API returned no digest for $ZipName" }
    $apiHash = ([string]$digest.Value -replace '^sha256:', '').ToLowerInvariant()
    if ($apiHash -ne $ZipSha256) { throw "GitHub API digest $apiHash for $ZipName does not match the pin $ZipSha256" }
    Write-Step "GitHub API digest matches"

    # 4. Extract, unless engine\mole already holds exactly the zip's files.
    $problems = Compare-TreeWithZip $zipPath $MoleDir
    if ($problems.Count -eq 0) {
        Write-Step "engine\mole already matches the zip byte for byte; left as is"
    } else {
        if (Test-Path -LiteralPath $MoleDir) {
            Write-Step "engine\mole differs from the zip ($($problems.Count) difference(s), first: $($problems[0])); replacing it"
        }
        foreach ($d in @($StageDir, $OldDir)) {
            if (Test-Path -LiteralPath $d) { Remove-Item -LiteralPath $d -Recurse -Force }
        }
        Expand-ZipSafely $zipPath $StageDir
        $staged = Compare-TreeWithZip $zipPath $StageDir
        if ($staged.Count -ne 0) { throw "Extracted files do not match the zip: $($staged[0])" }
        # Rename first, so a locked engine\mole (mo.exe running) fails before anything is deleted.
        if (Test-Path -LiteralPath $MoleDir) { Rename-Item -LiteralPath $MoleDir -NewName 'mole.old' }
        Rename-Item -LiteralPath $StageDir -NewName 'mole'
        if (Test-Path -LiteralPath $OldDir) { Remove-Item -LiteralPath $OldDir -Recurse -Force }
        Write-Step "Extracted $ZipName into $MoleDir"
    }
    if (-not (Test-Path -LiteralPath (Join-Path $MoleDir 'mo.exe') -PathType Leaf)) {
        throw "mo.exe is not at the top of $ZipName; the launch contract expects engine\mole\mo.exe"
    }
} catch {
    [Console]::Error.WriteLine("[fetch-engine] FAILED: $($_.Exception.Message)")
    if (Test-Path -LiteralPath $StageDir) { Remove-Item -LiteralPath $StageDir -Recurse -Force -ErrorAction SilentlyContinue }
    exit 1
}

# 5. Authenticode: list every .ps1 and .exe whose signature is not Valid.
$moleFull = Get-FullDir $MoleDir
$targets  = @(Get-ChildItem -LiteralPath $MoleDir -Recurse -File -Force | Where-Object { $_.Extension -eq '.ps1' -or $_.Extension -eq '.exe' })
$notValid = New-Object System.Collections.Generic.List[object]
$signers  = @{}
foreach ($f in $targets) {
    $sig = Get-AuthenticodeSignature -LiteralPath $f.FullName
    if ($sig.Status -ne [System.Management.Automation.SignatureStatus]::Valid) {
        $notValid.Add([pscustomobject]@{ File = $f.FullName.Substring($moleFull.Length); Status = [string]$sig.Status; Message = $sig.StatusMessage })
    } elseif ($sig.SignerCertificate) {
        $signers[$sig.SignerCertificate.Subject] = $true
    }
}
Write-Step ("Authenticode: {0} .ps1/.exe file(s) checked, {1} not Valid" -f $targets.Count, $notValid.Count)
foreach ($s in $signers.Keys) { Write-Step "Signer: $s" }
if ($notValid.Count -gt 0) {
    Write-Step 'Not Valid:'
    $notValid | Format-Table -AutoSize -Wrap | Out-String -Width 200 | Write-Host
    exit 2
}
Write-Step 'Done'
exit 0
