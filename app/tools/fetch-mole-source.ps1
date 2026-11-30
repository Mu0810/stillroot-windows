#Requires -Version 5.1
<#
.SYNOPSIS
  Fetches the source archive of the bundled Mole engine once into Root\engine\source and pins its SHA256.
.DESCRIPTION
  Mole is GPL-3.0. Each binary zip ships its compiled files (engine\mole), so it also ships the matching source.
  1. Downloads the GitHub archive of tag V1.47.0-windows. GitHub makes tag archives on demand, so their bytes can
     change later: fetch once, keep the file, pin its hash.
  2. Checks the archive's zip comment (git archive writes the commit id there) is the pinned commit, and that the
     GitHub API resolves the tag to the same commit.
  3. Writes <archive>.sha256 beside it ("<sha256>  <name>").
  A second run keeps an archive that matches its pin and its commit and changes nothing. Any mismatch stops the
  script (exit 1) and leaves the pinned files as they were. build.ps1 -Stage package checks the archive against the
  pin and the commit again before it ships it.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\fetch-mole-source.ps1
#>
[CmdletBinding()]
param()
Set-StrictMode -Version 2.0
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

# --- Pinned source: the tag and commit of engine\fetch-engine.ps1's release; change together ---
$Repo        = 'tw93/Mole'
$Tag         = 'V1.47.0-windows'
$Commit      = 'ed71050f2fbbd15efa5fe0d3b744aebbd614a1cd'
$ArchiveName = 'Mole-V1.47.0-windows-source.zip'
# -------------------------------------------------------------------------------------------------

$Root       = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)   # Root\app\tools -> Root
$SourceDir  = Join-Path $Root 'engine\source'
$Archive    = Join-Path $SourceDir $ArchiveName
$PinFile    = "$Archive.sha256"
$ArchiveUrl = "https://github.com/$Repo/archive/refs/tags/$Tag.zip"
$ApiUrl     = "https://api.github.com/repos/$Repo/commits/$Tag"
$UserAgent  = 'stillroot-fetch-mole-source'

[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

function Write-Step([string]$Text) { Write-Host "[fetch-mole-source] $Text" }

function Get-Sha256([string]$Path) { (Get-FileHash -LiteralPath $Path -Algorithm SHA256).Hash.ToLowerInvariant() }

# The zip file comment from the end-of-central-directory record ('' if there is none).
function Get-ZipComment([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    for ($i = $bytes.Length - 22; $i -ge [Math]::Max(0, $bytes.Length - 22 - 65535); $i--) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4B -and $bytes[$i + 2] -eq 0x05 -and $bytes[$i + 3] -eq 0x06) {
            $length = [BitConverter]::ToUInt16($bytes, $i + 20)
            if ($i + 22 + $length -ne $bytes.Length) { continue }
            return [Text.Encoding]::ASCII.GetString($bytes, $i + 22, $length)
        }
    }
    throw "no end-of-central-directory record in $Path"
}

function Test-Archive([string]$Path) {
    $comment = (Get-ZipComment $Path).Trim()
    if ($comment -ne $Commit) { throw "the archive's zip comment is '$comment', expected commit $Commit" }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [IO.Compression.ZipFile]::OpenRead($Path)
    try {
        $names = @($zip.Entries | ForEach-Object { $_.FullName })
        if (-not ($names | Where-Object { $_ -match '^[^/]+/LICENSE$' })) { throw 'the archive holds no top-level LICENSE' }
        if (-not ($names | Where-Object { $_ -match '^[^/]+/mole\.ps1$' })) { throw 'the archive holds no mole.ps1: not the Windows edition' }
        return $names.Count
    }
    finally { $zip.Dispose() }
}

try {
    [void](New-Item -ItemType Directory -Path $SourceDir -Force)
    $resolved = (Invoke-RestMethod -Uri $ApiUrl -UserAgent $UserAgent -Headers @{ Accept = 'application/vnd.github+json' }).sha
    if ($resolved -ne $Commit) { throw "GitHub resolves $Tag to $resolved, the pin is $Commit" }
    Write-Step "GitHub API: $Tag is commit $Commit"

    if (Test-Path -LiteralPath $Archive) {
        if (-not (Test-Path -LiteralPath $PinFile)) { throw "$ArchiveName exists without its pin file; move it away and run again" }
        $pinned = ((Get-Content -LiteralPath $PinFile -TotalCount 1) -split '\s+')[0].ToLowerInvariant()
        $actual = Get-Sha256 $Archive
        if ($actual -ne $pinned) { throw "$ArchiveName has SHA256 $actual, its pin is $pinned" }
        $entries = Test-Archive $Archive
        Write-Step "Kept the pinned $ArchiveName ($entries entries, SHA256 $actual, commit $Commit)"
        exit 0
    }

    $part = "$Archive.part"
    if (Test-Path -LiteralPath $part) { Remove-Item -LiteralPath $part -Force }
    Write-Step "Downloading $ArchiveUrl"
    Invoke-WebRequest -Uri $ArchiveUrl -OutFile $part -UseBasicParsing -UserAgent $UserAgent
    try { $entries = Test-Archive $part }
    catch { Remove-Item -LiteralPath $part -Force; throw }
    $hash = Get-Sha256 $part
    Move-Item -LiteralPath $part -Destination $Archive
    [IO.File]::WriteAllText($PinFile, "$hash  $ArchiveName`r`n", (New-Object Text.UTF8Encoding $false))
    Write-Step "Saved $ArchiveName ($((Get-Item -LiteralPath $Archive).Length) bytes, $entries entries, commit $Commit)"
    Write-Step "Pinned SHA256 $hash in $ArchiveName.sha256"
    exit 0
}
catch {
    [Console]::Error.WriteLine("[fetch-mole-source] FAILED: $($_.Exception.Message)")
    exit 1
}
