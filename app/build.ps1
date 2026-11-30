<#
.SYNOPSIS
  Builds, checks and packages Stillroot for Windows, one stage at a time.
.DESCRIPTION
  Stage "app": SPIKE.md shell setup, source scan, dotnet test, the console harness (5 ConsoleView checks on the
  library in app\src\Stillroot.Console), publish win-x64 and win-arm64 (each with every .xbf and every ConsoleWeb
  file, no .pdb), copy engine\mole unmodified into each publish folder with engine\mole.sha256, list every published
  file with its SHA256 in publish\<rid>.files.sha256, run Stillroot.exe --selftest (x64, safe mode), run the UI
  Automation smoke script (x64, safe mode: every page, the safe-mode refusals of the real clean, uninstall, purge
  and installer, the Console page and Mole's pickers closed with Q), scan the sources again, check the User PATH and
  the certificate store, and only then write APP-OK.txt and INTEGRATION-OK.txt.
  -WithFixtures: tools\qa\fixtures.ps1 -Create before the smoke and -Remove after it (hashes checked), so the Purge
  and Installer previews and the purge and installer pickers must show items.
  Stage "package" (also alone, on the existing app\publish folders, for quick retries): checks each publish folder
  still matches its file list (nothing left by the selftest or the smoke), makes Root\dist\Stillroot-Windows-x64.zip,
  Stillroot-Windows-arm64.zip and Stillroot-Windows-source.zip, scans every zip entry for the user, profile and host
  names, unzips each zip into its own %TEMP% folder and checks it there (x64: selftest on its own engine; arm64: PE
  machine rules, .xbf and ConsoleWeb files; source: fetch-engine.ps1 and dotnet build), deletes those folders and
  writes SHA256SUMS.txt.
  Stage "all": stage app with fixtures, then stage package, then Root\dist\BUILD-OK.txt. Only this stage writes it.
  Any failure: no pass file of the failed stage, no BUILD-OK.txt, a non-zero exit.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage all
#>
[CmdletBinding()]
param(
    [ValidateSet('app', 'package', 'all')]
    [string]$Stage = 'app',
    [switch]$WithFixtures
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($Stage -eq 'all') { $WithFixtures = $true }   # r5-review #15: the full build always fills the pickers

# Which of the build's variables the calling shell had set already (names only, never values).
$InheritedVariables = @(@('DOTNET_ROOT', 'NUGET_PACKAGES', 'STILLROOT_SAFE', 'STILLROOT_ENGINE_DIR') | Where-Object { [Environment]::GetEnvironmentVariable($_) })

$AppDir = $PSScriptRoot
. (Join-Path $AppDir 'tools\dotnet-env.ps1')   # sets $StillrootRoot and $Dotnet, process only
$Root = $StillrootRoot
$OutDir = Join-Path $AppDir 'bin'
$LogDir = Join-Path $OutDir 'logs'
# dotnet publish output (not the build output in bin): the selftest and the UIA smoke run from here.
$PublishDir = Join-Path $AppDir 'publish'
$OkFile = Join-Path $AppDir 'APP-OK.txt'
$IntegrationFile = Join-Path $AppDir 'INTEGRATION-OK.txt'
$EngineSource = Join-Path $Root 'engine\mole'
$FixtureSource = Join-Path $Root 'engine\fixtures'
$ConsoleWebSource = Join-Path $AppDir 'src\Stillroot.Console\ConsoleWeb'
$Powershell = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
$BuildStart = Get-Date

$DistDir = Join-Path $Root 'dist'
$BuildOkFile = Join-Path $DistDir 'BUILD-OK.txt'
$SumsFile = Join-Path $DistDir 'SHA256SUMS.txt'
$PackagingDir = Join-Path $AppDir 'packaging'
$FetchEngineScript = Join-Path $Root 'engine\fetch-engine.ps1'
$EngineDoc = Join-Path $Root 'engine\ENGINE.md'
$Rids = @('win-x64', 'win-arm64')
$ZipNames = @{ 'win-x64' = 'Stillroot-Windows-x64.zip'; 'win-arm64' = 'Stillroot-Windows-arm64.zip'; 'source' = 'Stillroot-Windows-source.zip' }
# Mole is GPL-3.0: each binary zip ships the source archive of the tag and commit engine\fetch-engine.ps1 pins,
# fetched once by tools\fetch-mole-source.ps1 and pinned by the SHA256 file beside it (r5-review #5).
$MoleTag = 'V1.47.0-windows'
$MoleCommit = 'ed71050f2fbbd15efa5fe0d3b744aebbd614a1cd'
$MoleSourceName = 'Mole-V1.47.0-windows-source.zip'
$MoleSourceFile = Join-Path $Root "engine\source\$MoleSourceName"
$MoleSourceEntry = "engine/source/$MoleSourceName"
# The .NET runtime the notices name; Test-PackageVersions checks it and the other versions against deps.json.
$DotnetRuntimeVersion = '10.0.15'
$Latin1 = [Text.Encoding]::GetEncoding(28591)
$LicenseFile = Join-Path $AppDir 'LICENSE'
$BrandScan = Join-Path $AppDir 'tools\brand-scan.ps1'
$UiaDump = Join-Path $LogDir 'uia-dump.txt'

# The public owner of the original Stillroot code: <Company> of Directory.Build.props, read at run time so no script
# holds the name. Company and Authors must be that name, Copyright exactly "Copyright 2026 <owner>. All rights
# reserved.", PackageLicenseFile LICENSE. The owner's name may equal the user name of the build PC, so every
# user-name check first masks exactly these owner phrases (ordinal, case-sensitive) and, in the Stillroot assemblies
# only, the name standing alone between non-printable bytes (version resource and assembly attributes). Any other
# hit of the user name, in any case (a path, a profile folder), still fails.
function Get-Owner {
    $props = [xml](Get-Content -Raw (Join-Path $AppDir 'Directory.Build.props'))
    $read = { param([string]$name) $node = $props.SelectSingleNode("/Project/PropertyGroup/$name"); if ($node) { $node.InnerText } else { '' } }
    $name = & $read 'Company'
    if (-not $name -or $name -cnotmatch '^[A-Z][A-Za-z]+$') { throw "Directory.Build.props: <Company> '$name' is not an owner name" }
    $copyright = "Copyright 2026 $name. All rights reserved."
    $problems = @()
    if ((& $read 'Authors') -cne $name) { $problems += 'Authors' }
    if ((& $read 'Copyright') -cne $copyright) { $problems += 'Copyright' }
    if ((& $read 'PackageLicenseFile') -cne 'LICENSE') { $problems += 'PackageLicenseFile' }
    if ($props.SelectSingleNode('/Project/PropertyGroup/PackageLicenseExpression')) { $problems += 'PackageLicenseExpression (must not be set)' }
    if ($problems.Count) { throw "Directory.Build.props owner metadata is wrong: $($problems -join ', ')" }
    return [pscustomobject]@{
        Name = $name; Copyright = $copyright; MadeBy = "Stillroot app made by $name."
        Phrases = @($copyright, "Stillroot app made by $name.", "$name makes no claim to Mole.", "<Company>$name</Company>", "<Authors>$name</Authors>")
    }
}
$script:Owner = Get-Owner
$script:OwnerMasked = 0
$EngineCredit = 'Cleaning engine: Mole by tw93 and contributors, GPL-3.0, included unmodified.'

function Hide-Owner([string]$text, [bool]$assembly) {
    foreach ($phrase in $script:Owner.Phrases) {
        $at = $text.IndexOf($phrase, [StringComparison]::Ordinal)
        if ($at -lt 0) { continue }
        $script:OwnerMasked += ([regex]::Matches($text, [regex]::Escape($phrase))).Count
        $text = $text.Replace($phrase, ('#' * $phrase.Length))
    }
    if ($assembly) {
        $alone = '(?<![\x20-\x7E])' + [regex]::Escape($script:Owner.Name) + '(?![\x20-\x7E])'
        $script:OwnerMasked += ([regex]::Matches($text, $alone)).Count
        $text = [regex]::Replace($text, $alone, ('#' * $script:Owner.Name.Length))
    }
    return $text
}
$script:Summary = New-Object System.Collections.Generic.List[string]   # what passed, for BUILD-OK.txt
$script:TempDirs = New-Object System.Collections.Generic.List[string]
$script:AppPassed = $false
$script:EngineRelease = $null   # Get-EngineRelease fills it once

function Write-Step([string]$text) { Write-Host "==> $text" -ForegroundColor Cyan }

function Invoke-Dotnet([string[]]$arguments, [string]$logName) {
    $log = Join-Path $LogDir $logName
    # Windows PowerShell turns a native command's stderr lines into errors; with Stop they would end the
    # step on the first line and cut the log. The exit code decides instead.
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Dotnet @arguments *> $log
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    Get-Content $log -Tail 5 | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0) { throw "dotnet $($arguments[0]) failed (exit $code); see $log" }
}

# The values no source file may hold, learnt at run time so this script holds none of them.
function Get-ForbiddenTerms {
    $terms = New-Object System.Collections.Generic.List[string]
    foreach ($value in @($env:USERNAME, (Split-Path -Leaf $env:USERPROFILE), $env:COMPUTERNAME)) { if ($value) { $terms.Add($value) } }
    # A source copy (Stillroot-Windows-source.zip) has no engine\fixtures: then only the names above count.
    if (-not (Test-Path -LiteralPath $FixtureSource -PathType Container)) {
        return @($terms | Where-Object { $_.Trim().Length -ge 2 } | Select-Object -Unique)
    }
    $status = Join-Path $FixtureSource 'status-json.stdout.txt'
    if (Test-Path $status) {
        $hostName = ([IO.File]::ReadAllText($status) | ConvertFrom-Json).host
        if ($hostName) { $terms.Add($hostName) }
    }
    $list = Join-Path $FixtureSource 'uninstall-list.stdout.txt'
    if (-not (Test-Path $list)) { throw "fixture app list missing: $list" }
    # Windows PowerShell emits a JSON array as one object: enumerate it.
    $apps = @(([IO.File]::ReadAllText($list) | ConvertFrom-Json) | ForEach-Object { $_ })
    if ($apps.Count -lt 10) { throw "fixture app list looks wrong ($($apps.Count) apps)" }
    foreach ($app in $apps) {
        if ($app.name) { $terms.Add([string]$app.name) }
        if ($app.id) {
            $terms.Add([string]$app.id)
            $tail = ([string]$app.id) -replace '^(registry:.*\\|package:)', ''
            if ($tail.Length -ge 6) { $terms.Add($tail) }
        }
    }
    return @($terms | Where-Object { $_.Trim().Length -ge 2 } | Select-Object -Unique)
}

function Test-Sources {
    $terms = Get-ForbiddenTerms
    $files = Get-ChildItem -Path $AppDir -Recurse -File | Where-Object {
        $relative = $_.FullName.Substring($AppDir.Length).TrimStart('\')
        $segments = $relative.Split('\')
        # bin and obj anywhere, and the top-level publish folder: generated output that holds the third-party engine.
        -not ($segments | Where-Object { $_ -in @('bin', 'obj') }) -and $segments[0] -ne 'publish' -and $relative -ne 'APP-OK.txt'
    }
    $files = @($files | Where-Object { $_.FullName -notin @($OkFile, $IntegrationFile) })
    $hits = New-Object System.Collections.Generic.List[string]
    foreach ($file in $files) {
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        $texts = @((Hide-Owner ([Text.Encoding]::UTF8.GetString($bytes)) $false), (Hide-Owner ($Latin1.GetString($bytes)) $false), $file.FullName.Substring($AppDir.Length))
        foreach ($term in $terms) {
            $pattern = '(?i)(?<![A-Za-z0-9])' + [regex]::Escape($term) + '(?![A-Za-z0-9])'
            foreach ($text in $texts) {
                if ($text -match $pattern) {
                    # Report the file and the term's length only: the log must not repeat the value.
                    $hits.Add("$($file.FullName.Substring($AppDir.Length + 1)) (a forbidden value, $($term.Length) chars)")
                    break
                }
            }
        }
    }
    if ($hits.Count -gt 0) { throw "source scan failed:`n  $(($hits | Select-Object -Unique) -join "`n  ")" }
    $kinds = if (Test-Path -LiteralPath $FixtureSource -PathType Container) { 'user name, host name, fixture app names and ids' } else { 'user name, host name; no engine\fixtures here' }
    return "source scan: $($files.Count) files under app\ (bin, obj and the publish output excluded), $($terms.Count) forbidden values ($kinds), 0 hits"
}

# Every XAML file must have its compiled .xbf in the publish folder, or the published exe dies at launch (0xC000027B).
function Test-PublishedXaml([string]$publish) {
    $project = Join-Path $AppDir 'src\Stillroot.App'
    $xaml = @(Get-ChildItem -Path $project -Recurse -File -Filter *.xaml | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' })
    if ($xaml.Count -eq 0) { throw "no XAML files found under $project" }
    $missing = @()
    foreach ($file in $xaml) {
        $relative = [IO.Path]::ChangeExtension($file.FullName.Substring($project.Length + 1), '.xbf')
        if (-not (Test-Path -LiteralPath (Join-Path $publish $relative))) { $missing += $relative }
    }
    if ($missing.Count -gt 0) { throw "publish folder $publish lacks compiled XAML: $($missing -join ', ')" }
    Write-Host "    $($xaml.Count) .xbf files present (one per XAML file)"
    return $xaml.Count
}

# The console page (index.html, console.js, xterm.js, addon-fit) must be in the publish folder byte for byte, or
# every console view fails to start (ConsoleView looks for <exe dir>\ConsoleWeb\index.html after publish).
function Test-PublishedConsoleWeb([string]$publish) {
    $sources = @(Get-ChildItem -Path $ConsoleWebSource -Recurse -File)
    if ($sources.Count -eq 0 -or -not (Test-Path -LiteralPath (Join-Path $ConsoleWebSource 'index.html'))) { throw "no console web assets under $ConsoleWebSource" }
    $problems = @()
    foreach ($file in $sources) {
        $relative = $file.FullName.Substring($ConsoleWebSource.Length + 1)
        $copy = Join-Path (Join-Path $publish 'ConsoleWeb') $relative
        if (-not (Test-Path -LiteralPath $copy)) { $problems += "missing ConsoleWeb\$relative"; continue }
        if ((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $file.FullName).Hash) { $problems += "changed ConsoleWeb\$relative" }
    }
    if ($problems.Count -gt 0) { throw "publish folder $publish lacks console web assets: $($problems -join ', ')" }
    Write-Host "    $($sources.Count) ConsoleWeb files present and identical (index.html, console.js, xterm.js, addon-fit)"
    return $sources.Count
}

# The app never sends a key to Mole (r4-review #2): no call in Stillroot.App to the console's input API or to page
# script, and no scripted-input seam in the shipped terminal page. Stop (kill) is the app's only way to end a run.
function Test-NoAppKeys {
    $hits = @(Get-ChildItem -Path (Join-Path $AppDir 'src\Stillroot.App') -Recurse -File -Include *.cs, *.xaml |
        Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' } |
        Select-String -Pattern 'SendInputAsync|ExecuteScriptAsync|PostWebMessage|SendKeys|keybd_event|SendInput\b' |
        ForEach-Object { "$($_.Filename):$($_.LineNumber)" })
    $hits += @(Select-String -Path (Join-Path $ConsoleWebSource 'console.js') -Pattern 'term\.input\(|stillrootConsole' | ForEach-Object { "console.js:$($_.LineNumber)" })
    # r6-review #2: the smoke's picker Q goes only to the proved app-local HWND, never through global input.
    $hits += @(Select-String -Path (Join-Path $AppDir 'tools\uia-smoke.ps1') -Pattern 'SendKeys|SendInput|keybd_event|mouse_event|Windows\.Forms|SetForegroundWindow|AttachThreadInput|SetFocus\b' | ForEach-Object { "uia-smoke.ps1:$($_.LineNumber)" })
    if ($hits.Count -gt 0) { throw "the app must never type into Mole, but these lines can: $($hits -join ', ')" }
    return 'app keys: Stillroot.App calls no console input API (SendInputAsync, ExecuteScriptAsync, PostWebMessage, SendKeys, SendInput) and ConsoleWeb\console.js has no scripted-input seam; tools\uia-smoke.ps1 uses no global input (SendKeys, SendInput, keybd_event, mouse_event, Windows.Forms, SetForegroundWindow, AttachThreadInput, SetFocus)'
}

# tools\brand-scan.ps1 on $dirs and the UIA dump: the whole words Mole, mo.exe and tw93 only where its path+purpose
# allowlist says (class B and C); returns its first line and its allowlist counts, throws on any unexpected hit.
function Invoke-BrandScan([string[]]$dirs, [string]$reportName) {
    if (-not (Test-Path -LiteralPath $UiaDump)) { throw "no UIA dump at ${UiaDump}: the smoke did not write one" }
    $report = Join-Path $LogDir $reportName
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& $Powershell -NoProfile -ExecutionPolicy Bypass -File $BrandScan -Dir ($dirs -join ';') -Dump $UiaDump -Out $report 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $lines = if (Test-Path -LiteralPath $report) { [IO.File]::ReadAllLines($report) } else { $output }
    $lines | Where-Object { $_ -match '^(brand scan:|  [BC]\d+ |UNEXPECTED|RESULT)' } | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0 -or -not ($lines -contains 'RESULT: PASS')) { throw "brand scan failed (exit $code); see $report" }
    $counts = @($lines | Where-Object { $_ -match '^  ([BC]\d+) .*?\] (\d+) hits' } | ForEach-Object { "$($Matches[1]) $($Matches[2])" }) -join ', '
    return "$($lines[0]); allowlist hits: $counts (report: bin\logs\$reportName)"
}

# The five ConsoleView checks of the console task, now on the library copy in app\src\Stillroot.Console.
function Invoke-ConsoleHarness {
    $script = Join-Path $AppDir 'src\Stillroot.Console.Harness\run-harness.ps1'
    $log = Join-Path $LogDir 'console-harness.log'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Powershell -NoProfile -ExecutionPolicy Bypass -File $script *> $log
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    Get-Content $log | Where-Object { $_ -match 'PASS|FAIL|run-harness' } | ForEach-Object { Write-Host "    $_" }
    $ok = Join-Path $OutDir 'console\CONSOLE-OK.txt'
    if ($code -ne 0 -or -not (Test-Path -LiteralPath $ok)) { throw "console harness failed (exit $code); see $log" }
    $text = [IO.File]::ReadAllText($ok)
    if ($text -notmatch 'ALL 5 CHECKS PASSED') { throw "console harness wrote no pass line; see $ok" }
    return $text.TrimEnd()
}

# tools\qa\fixtures.ps1 -Create or -Remove; returns its output, throws on a non-zero exit.
function Invoke-Fixtures([string]$action) {
    $script = Join-Path $AppDir 'tools\qa\fixtures.ps1'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        $output = @(& $Powershell -NoProfile -ExecutionPolicy Bypass -File $script "-$action" 2>&1 | ForEach-Object { "$_" })
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    $output | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0) { throw "fixtures.ps1 -$action failed (exit $code): $($output -join ' / ')" }
    return $output
}

# Application Error, Windows Error Reporting and .NET Runtime events for Stillroot.exe since $since (no admin).
function Get-AppCrashEvents([datetime]$since) {
    try {
        return @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = @('Application Error', 'Windows Error Reporting', '.NET Runtime'); StartTime = $since } -ErrorAction Stop |
            Where-Object { $_.Message -match 'Stillroot\.exe' })
    }
    catch {
        if ($_.Exception.Message -match 'No events were found') { return @() }
        throw "Get-WinEvent failed: $($_.Exception.Message)"
    }
}

function Get-PeMachine([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    try {
        $reader = New-Object IO.BinaryReader($stream)
        $stream.Position = 0x3C
        $stream.Position = $reader.ReadInt32() + 4
        $machine = $reader.ReadUInt16()
    }
    finally { $stream.Dispose() }
    $name = switch ($machine) { 0x8664 { 'AMD64' } 0xAA64 { 'ARM64' } 0x014C { 'I386' } default { 'unknown' } }
    return ('0x{0:X4} {1}' -f $machine, $name)
}

function Get-FolderSize([string]$path) {
    $files = @(Get-ChildItem -Path $path -Recurse -File)
    $bytes = ($files | Measure-Object -Property Length -Sum).Sum
    return ('{0} files, {1:N1} MB' -f $files.Count, ($bytes / 1MB))
}

function Copy-Engine([string]$publish) {
    $engine = Join-Path $publish 'engine'
    $target = Join-Path $engine 'mole'
    if (Test-Path $engine) { Remove-Item -LiteralPath $engine -Recurse -Force }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -Path (Join-Path $EngineSource '*') -Destination $target -Recurse -Force
    $lines = New-Object System.Collections.Generic.List[string]
    $relatives = [string[]]@(Get-ChildItem -Path $EngineSource -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($EngineSource.Length + 1) })
    [Array]::Sort($relatives, [StringComparer]::Ordinal)
    foreach ($relative in $relatives) {
        $sourceHash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $EngineSource $relative)).Hash.ToLowerInvariant()
        $copyHash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $target $relative)).Hash.ToLowerInvariant()
        if ($sourceHash -ne $copyHash) { throw "engine copy differs: $relative" }
        $lines.Add("$copyHash  $relative")
    }
    $copied = @(Get-ChildItem -Path $target -Recurse -File -Force).Count
    if ($copied -ne $relatives.Count) { throw "engine copy has $copied files, source has $($relatives.Count)" }
    [IO.File]::WriteAllText((Join-Path $engine 'mole.sha256'), (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding $false))
    return $relatives.Count
}

# "<sha256>  <relative path>" for every file under $dir, in ordinal order.
function Get-TreeHashes([string]$dir) {
    $prefix = $dir.TrimEnd('\') + '\'
    $relatives = [string[]]@(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($prefix.Length) })
    [Array]::Sort($relatives, [StringComparer]::Ordinal)
    $lines = New-Object System.Collections.Generic.List[string]
    foreach ($relative in $relatives) {
        $lines.Add((Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir $relative)).Hash.ToLowerInvariant() + '  ' + $relative)
    }
    return , $lines
}

# publish\<rid>.files.sha256, written right after publish and the engine copy, before the selftest and the smoke run
# the app from that folder. -Stage package zips the folder only while it still matches this list (r5-review #10).
function Write-PublishManifest([string]$publish) {
    $lines = Get-TreeHashes $publish
    [IO.File]::WriteAllText("$publish.files.sha256", (($lines -join "`r`n") + "`r`n"), (New-Object Text.UTF8Encoding $false))
    return $lines.Count
}

function Protect-Text([string]$text) {
    # APP-OK.txt and INTEGRATION-OK.txt are shared: show the profile as %USERPROFILE% and drop the user and host names.
    # The owner phrases (Get-Owner) stay as they are.
    $text = $text.Replace($env:USERPROFILE, '%USERPROFILE%')
    $kept = @{}
    for ($i = 0; $i -lt $script:Owner.Phrases.Count; $i++) {
        $token = "@@OWNER-PHRASE-$i@@"
        if ($text.Contains($script:Owner.Phrases[$i])) { $text = $text.Replace($script:Owner.Phrases[$i], $token); $kept[$token] = $script:Owner.Phrases[$i] }
    }
    foreach ($term in @($env:USERNAME, $env:COMPUTERNAME) | Where-Object { $_ }) {
        $text = [regex]::Replace($text, '(?i)(?<![A-Za-z0-9])' + [regex]::Escape($term) + '(?![A-Za-z0-9])', '<redacted>')
    }
    foreach ($token in $kept.Keys) { $text = $text.Replace($token, $kept[$token]) }
    return $text
}

function Get-MachineState {
    $userPath = [Environment]::GetEnvironmentVariable('PATH', 'User')
    $toolsInPath = @(($userPath -split ';') | Where-Object { $_ -and $_.StartsWith((Join-Path $Root '.tools'), [StringComparison]::OrdinalIgnoreCase) }).Count
    $localhostCerts = @(Get-ChildItem Cert:\CurrentUser\My | Where-Object { $_.Subject -match 'localhost' }).Count
    $machineState = "machine state: User PATH entries under Root\.tools: $toolsInPath; Cert:\CurrentUser\My localhost certificates: $localhostCerts"
    Write-Host "    $machineState"
    if ($toolsInPath -ne 0 -or $localhostCerts -ne 0) { throw $machineState }
    return $machineState
}

function Invoke-AppStage {
    New-Item -ItemType Directory -Force -Path $LogDir, $PublishDir | Out-Null
    if (-not (Test-Path (Join-Path $EngineSource 'mo.exe'))) { throw "engine missing: $EngineSource" }

    Write-Step 'Source scan'
    $scan = Test-Sources
    Write-Host "    $scan"
    $noKeys = Test-NoAppKeys
    Write-Host "    $noKeys"

    Write-Step 'Unit tests'
    $testResults = Join-Path $LogDir 'tests'
    if (Test-Path $testResults) { Remove-Item -LiteralPath $testResults -Recurse -Force }
    Invoke-Dotnet @('test', (Join-Path $AppDir 'tests\Stillroot.Tests\Stillroot.Tests.csproj'), '-c', 'Release', '--nologo', '--disable-build-servers',
        '--logger', 'trx;LogFileName=tests.trx', '--results-directory', $testResults) 'test.log'
    $trx = [xml](Get-Content -Raw (Join-Path $testResults 'tests.trx'))
    $counters = $trx.TestRun.ResultSummary.Counters
    if ([int]$counters.failed -ne 0 -or [int]$counters.total -eq 0 -or [int]$counters.passed -ne [int]$counters.total) {
        throw "tests: $($counters.passed) of $($counters.total) passed, $($counters.failed) failed"
    }
    $tests = "tests: $($counters.total) total, $($counters.passed) passed, $($counters.failed) failed (Stillroot.Tests, Release)"
    Write-Host "    $tests"

    Write-Step 'Console harness (app\src\Stillroot.Console and its harness, Release x64)'
    $harness = Invoke-ConsoleHarness

    $builds = @(
        @{ Rid = 'win-x64'; Platform = 'x64'; Machine = 'AMD64' },
        @{ Rid = 'win-arm64'; Platform = 'ARM64'; Machine = 'ARM64' }
    )
    $published = @()
    foreach ($build in $builds) {
        Write-Step "Publish $($build.Rid)"
        $dir = Join-Path $PublishDir $build.Rid
        if (Test-Path $dir) { Remove-Item -LiteralPath $dir -Recurse -Force }
        Remove-Item -LiteralPath "$dir.files.sha256" -ErrorAction SilentlyContinue
        Invoke-Dotnet @('publish', (Join-Path $AppDir 'src\Stillroot.App\Stillroot.App.csproj'), '-c', 'Release', '-r', $build.Rid,
            "-p:Platform=$($build.Platform)", '-o', $dir, '--nologo', '--disable-build-servers') "publish-$($build.Rid).log"
        $exe = Join-Path $dir 'Stillroot.exe'
        if (-not (Test-Path $exe)) { throw "publish made no Stillroot.exe in $dir" }
        $pdbs = @(Get-ChildItem -LiteralPath $dir -Recurse -File -Filter *.pdb)
        if ($pdbs.Count -gt 0) { throw "publish $($build.Rid) holds $($pdbs.Count) .pdb files (Directory.Build.props sets DebugType=none): $(($pdbs | Select-Object -First 3 | ForEach-Object { $_.Name }) -join ', ')" }
        $xbfCount = Test-PublishedXaml $dir
        $webCount = Test-PublishedConsoleWeb $dir
        $machine = Get-PeMachine $exe
        if ($machine -notlike "*$($build.Machine)") { throw "$exe is $machine, expected $($build.Machine)" }
        $consoleDll = Join-Path $dir 'Stillroot.Console.dll'
        if (-not (Test-Path -LiteralPath $consoleDll)) { throw "publish made no Stillroot.Console.dll in $dir" }
        $consoleMachine = Get-PeMachine $consoleDll
        $engineFiles = Copy-Engine $dir
        $listed = Write-PublishManifest $dir
        $published += [pscustomobject]@{
            Rid = $build.Rid; Exe = $exe; Machine = $machine
            Sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $exe).Hash.ToLowerInvariant()
            Size = Get-FolderSize $dir; EngineFiles = $engineFiles; Xbf = $xbfCount; Web = $webCount; ConsoleMachine = $consoleMachine; Listed = $listed
        }
        Write-Host "    $($build.Rid): $machine, $(Get-FolderSize $dir), 0 .pdb, engine $engineFiles files + mole.sha256, $listed files listed in publish\$($build.Rid).files.sha256"
    }
    $x64 = $published | Where-Object { $_.Rid -eq 'win-x64' }
    # Memory is shared with other work on this PC: no idle MSBuild or compiler server stays behind.
    Invoke-Dotnet @('build-server', 'shutdown') 'build-server-shutdown.log'

    Write-Step 'Selftest (x64, safe mode)'
    $selftestFile = Join-Path $LogDir 'selftest-result.txt'
    Remove-Item -LiteralPath $selftestFile -ErrorAction SilentlyContinue
    $env:STILLROOT_SAFE = '1'
    Remove-Item Env:STILLROOT_ENGINE_DIR -ErrorAction SilentlyContinue
    $process = Start-Process -FilePath $x64.Exe -ArgumentList @('--selftest', ('"' + $selftestFile + '"')) -PassThru
    $null = $process.Handle   # keep a handle so ExitCode is readable after exit
    if (-not $process.WaitForExit(300000)) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        throw 'selftest did not finish within 300 s'
    }
    if (-not (Test-Path $selftestFile)) { throw "selftest wrote no result file (exit $($process.ExitCode))" }
    $selftest = [IO.File]::ReadAllText($selftestFile)
    Get-Content $selftestFile | ForEach-Object { Write-Host "    $_" }
    if ($process.ExitCode -ne 0 -or $selftest -notmatch 'RESULT: PASS') { throw "selftest failed (exit $($process.ExitCode))" }
    $refusal = ([regex]::Match($selftest, '(?m)^safe-mode refusal line: (.+?)\r?$')).Groups[1].Value
    if (-not $refusal -or $refusal -eq 'none') { throw 'selftest reported no safe-mode refusal line' }

    $fixtureCreate = @()
    $fixtureRemove = @()
    $fixturesLeft = 'not used (run without -WithFixtures)'
    if ($WithFixtures) {
        Write-Step 'QA fixtures: create (tools\qa\fixtures.ps1 -Create)'
        $fixtureCreate = Invoke-Fixtures 'Create'
    }
    $smokeStart = Get-Date
    try {
        Write-Step "UI Automation smoke (x64, safe mode$(if ($WithFixtures) { ', with fixtures' }))"
        $smokeLog = Join-Path $LogDir 'uia-smoke.log'
        Remove-Item -LiteralPath $smokeLog -ErrorAction SilentlyContinue
        Remove-Item -LiteralPath $UiaDump -ErrorAction SilentlyContinue
        $smokeArgs = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', (Join-Path $AppDir 'tools\uia-smoke.ps1'), '-Exe', $x64.Exe, '-Log', $smokeLog, '-Dump', $UiaDump)
        if ($WithFixtures) { $smokeArgs += '-WithFixtures' }
        $ErrorActionPreference = 'Continue'   # a stderr line from the child must not end the step; its exit code does
        & $Powershell @smokeArgs
        $smokeCode = $LASTEXITCODE
        $ErrorActionPreference = 'Stop'
        if ($smokeCode -ne 0 -or -not (Test-Path $smokeLog) -or ([IO.File]::ReadAllText($smokeLog) -notmatch 'RESULT: PASS')) {
            throw "UIA smoke failed (exit $smokeCode); see $smokeLog"
        }
        # r6-review #2: with fixtures, all three picker Qs must have gone through the logged app-local proof.
        $proofs = @([regex]::Matches([IO.File]::ReadAllText($smokeLog), '(?m)^\S+ app-local target: .+ equals Stillroot True\r?$')).Count
        if ($WithFixtures -and $proofs -lt 3) { throw "UIA smoke logged $proofs app-local Q proofs, expected 3 (one per picker); see $smokeLog" }
    }
    finally {
        if ($WithFixtures) {
            Write-Step 'QA fixtures: remove (tools\qa\fixtures.ps1 -Remove, hashes checked)'
            $fixtureRemove = Invoke-Fixtures 'Remove'
            # Nothing of the fixtures may be left: no stillroot-qa-* in %TEMP% or Downloads, no state folder.
            $left = @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'stillroot-qa-*' -Force -ErrorAction SilentlyContinue) +
                    @(Get-ChildItem -LiteralPath (Join-Path $env:USERPROFILE 'Downloads') -Filter 'stillroot-qa-*' -Force -ErrorAction SilentlyContinue)
            if (Test-Path -LiteralPath (Join-Path $env:LOCALAPPDATA 'Stillroot\qa-fixtures')) { throw 'fixtures left their state folder behind' }
            if ($left.Count -gt 0) { throw "fixtures left $($left.Count) stillroot-qa-* entries behind" }
            $fixturesLeft = 'nothing left: no stillroot-qa-* in %TEMP% or Downloads, no %LOCALAPPDATA%\Stillroot\qa-fixtures'
        }
    }
    $crashes = @(Get-AppCrashEvents $smokeStart)
    if ($crashes.Count -gt 0) { throw "$($crashes.Count) crash events for Stillroot.exe during the smoke (see uia-smoke.log)" }
    $smokeText = [IO.File]::ReadAllText($smokeLog)
    $retryLine = ([regex]::Match($smokeText, '(?m)^\S+ retries: (\d+)')).Groups[1].Value

    Write-Step 'Brand scan (publish\win-x64, publish\win-arm64 and the UIA dump of the smoke)'
    $brand = Invoke-BrandScan @((Join-Path $PublishDir 'win-x64'), (Join-Path $PublishDir 'win-arm64')) 'brand-scan-publish.txt'

    Write-Step 'Source scan (again, after the build)'
    $scan = Test-Sources

    Write-Step 'Machine state'
    $machineState = Get-MachineState

    $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz'
    $report = New-Object System.Text.StringBuilder
    [void]$report.AppendLine("Stillroot for Windows - build.ps1 -Stage app - $stamp")
    [void]$report.AppendLine('')
    [void]$report.AppendLine($tests)
    foreach ($item in $published) {
        [void]$report.AppendLine("$($item.Rid): Stillroot.exe PE machine $($item.Machine), SHA256 $($item.Sha256); publish\$($item.Rid) $($item.Size); 0 .pdb; $($item.Xbf) .xbf files; engine\mole $($item.EngineFiles) files with engine\mole.sha256")
    }
    [void]$report.AppendLine("The selftest and the UIA smoke ran the published app\publish\win-x64\Stillroot.exe (dotnet publish output, not the build output in bin). ARM64 is built only (PE header checked, not run).")
    [void]$report.AppendLine($scan)
    [void]$report.AppendLine("safe-mode refusal line: $refusal")
    [void]$report.AppendLine($machineState)
    [void]$report.AppendLine('The console, picker and fixture checks of the same run are in INTEGRATION-OK.txt.')
    [void]$report.AppendLine('')
    [void]$report.AppendLine('--- selftest result (publish\win-x64\Stillroot.exe --selftest, STILLROOT_SAFE=1) ---')
    [void]$report.AppendLine($selftest.TrimEnd())
    [void]$report.AppendLine('')
    [void]$report.AppendLine('--- UIA smoke log (tools\uia-smoke.ps1 on publish\win-x64\Stillroot.exe, STILLROOT_SAFE=1) ---')
    [void]$report.AppendLine($smokeText.TrimEnd())
    [void]$report.AppendLine('')
    [void]$report.AppendLine("logs: bin\logs (test.log, tests\tests.trx, console-harness.log, publish-*.log, selftest-result.txt, uia-smoke.log)")

    $passes = @(([regex]::Matches($smokeText, '(?m)^\S+ PASS ')) | ForEach-Object { $_.Value }).Count
    $results = New-Object System.Collections.Generic.List[string]
    $results.Add("1. $scan (before and after the build); $noKeys")
    $results.Add("2. $tests; they include the console channel policy (only uninstall, purge, installer; real form only after the confirm dialog; no timeout), MOLE_DRY_RUN=1 for every Mole child in safe mode, the console environment, and the console screen reader")
    $results.Add("3. console harness: $(([regex]::Match($harness, '(?m)^Stillroot.Console harness: .+$')).Value.Trim()) on the library copy in app\src\Stillroot.Console (Root\console untouched)")
    foreach ($item in $published) {
        $results.Add("4. publish $($item.Rid): Stillroot.exe $($item.Machine), Stillroot.Console.dll $($item.ConsoleMachine); 0 .pdb; $($item.Xbf) .xbf files (one per XAML file); $($item.Web) ConsoleWeb files identical to app\src\Stillroot.Console\ConsoleWeb; engine\mole $($item.EngineFiles) files; $($item.Listed) files listed in publish\$($item.Rid).files.sha256")
    }
    $results.Add("5. selftest (x64, safe mode): RESULT: PASS; $refusal")
    if ($WithFixtures) {
        $results.Add("6. QA fixtures created before the smoke: $(($fixtureCreate | Where-Object { $_ -match '^fixtures: created' }) -join ' ')")
    }
    else {
        $results.Add('6. QA fixtures: not used (run without -WithFixtures); purge and installer pickers may show nothing here')
    }
    $results.Add("7. UIA smoke (x64, safe mode): RESULT: PASS, $passes PASS steps, retries: $retryLine; crash events for Stillroot.exe during the smoke (Application Error, Windows Error Reporting, .NET Runtime): $($crashes.Count)")
    if ($WithFixtures) {
        $results.Add("8. QA fixtures removed after the smoke: $(($fixtureRemove | Where-Object { $_ -match '^fixtures: removed' }) -join ' '); $(($fixtureRemove | Where-Object { $_ -match '^\s+(purge_paths|whitelist)\.txt' } | ForEach-Object { $_.Trim() }) -join '; '); $fixturesLeft")
    }
    else {
        $results.Add('8. QA fixtures: not used')
    }
    $results.Add("9. $machineState")
    $results.Add("10. $brand")
    $results.Add("11. owner metadata (app\Directory.Build.props): Company = Authors = owner, Copyright '$($script:Owner.Copyright)', PackageLicenseFile LICENSE, no PackageLicenseExpression, Version $(Get-AppVersion)")

    $integration = New-Object System.Text.StringBuilder
    [void]$integration.AppendLine("Stillroot for Windows - console and picker integration - build.ps1 -Stage app$(if ($WithFixtures) { ' -WithFixtures' }) - $stamp")
    [void]$integration.AppendLine('RESULT: PASS (every check below passed in this one run; any failure writes no file)')
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine('Results')
    foreach ($line in $results) { [void]$integration.AppendLine("  $line") }
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine('Never run: a real clean, optimize, uninstall, purge or installer. Only previews, --dry-run runs (Mole got only the picker key Q) and safe-mode refusals.')
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine('--- UIA smoke log (tools\uia-smoke.ps1 on publish\win-x64\Stillroot.exe, STILLROOT_SAFE=1) ---')
    [void]$integration.AppendLine($smokeText.TrimEnd())
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine('--- console harness (bin\console\CONSOLE-OK.txt) ---')
    [void]$integration.AppendLine($harness)
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine('--- selftest result ---')
    [void]$integration.AppendLine($selftest.TrimEnd())
    if ($WithFixtures) {
        [void]$integration.AppendLine('')
        [void]$integration.AppendLine('--- fixtures.ps1 -Create ---')
        [void]$integration.AppendLine(($fixtureCreate -join "`r`n").TrimEnd())
        [void]$integration.AppendLine('--- fixtures.ps1 -Remove ---')
        [void]$integration.AppendLine(($fixtureRemove -join "`r`n").TrimEnd())
    }
    [void]$integration.AppendLine('')
    [void]$integration.AppendLine("logs: bin\logs (test.log, tests\tests.trx, console-harness.log, publish-*.log, selftest-result.txt, uia-smoke.log); bin\console (CONSOLE-OK.txt, logs)")

    # Both files only now, after every check passed.
    [IO.File]::WriteAllText($OkFile, (Protect-Text $report.ToString()), (New-Object Text.UTF8Encoding $false))
    Write-Step "Wrote $OkFile"
    [IO.File]::WriteAllText($IntegrationFile, (Protect-Text $integration.ToString()), (New-Object Text.UTF8Encoding $false))
    Write-Step "Wrote $IntegrationFile"
    $script:AppPassed = $true
    $script:Summary.Add("App stage (-Stage app$(if ($WithFixtures) { ' -WithFixtures' }), $stamp; details in app\APP-OK.txt and app\INTEGRATION-OK.txt):")
    foreach ($line in $results) { $script:Summary.Add("  A$line") }
}

# ---------------------------------------------------------------------------------------------------------------
# Stage package
# ---------------------------------------------------------------------------------------------------------------

# True when $text[$index] is [A-Za-z0-9]; an index outside the text is a word bound.
function Test-WordChar([string]$text, [int]$index) {
    if ($index -lt 0 -or $index -ge $text.Length) { return $false }
    $c = [int]$text[$index]
    return (($c -ge 48 -and $c -le 57) -or ($c -ge 65 -and $c -le 90) -or ($c -ge 97 -and $c -le 122))
}

# Hits of $term in $text with word bounds: the character before and the one after are not [A-Za-z0-9].
function Measure-Term([string]$text, [string]$term, [StringComparison]$comparison) {
    $hits = 0
    $at = $text.IndexOf($term, 0, $comparison)
    while ($at -ge 0) {
        if (-not (Test-WordChar $text ($at - 1)) -and -not (Test-WordChar $text ($at + $term.Length))) { $hits++ }
        $at = $text.IndexOf($term, $at + 1, $comparison)
    }
    return $hits
}

# Three readings of the bytes: 8-bit text (each byte one Latin-1 character, so ASCII and UTF-8 bytes read as they
# are), and UTF-16LE from byte 0 and from byte 1, so a UTF-16 string at an odd offset is read too.
function Get-Readings([byte[]]$data, [int]$length) {
    $readings = New-Object System.Collections.Generic.List[string]
    $readings.Add($Latin1.GetString($data, 0, $length))
    $readings.Add([Text.Encoding]::Unicode.GetString($data, 0, $length - ($length % 2)))
    if ($length -gt 1) { $readings.Add([Text.Encoding]::Unicode.GetString($data, 1, ($length - 1) - (($length - 1) % 2))) }
    return , $readings
}

# Hits of the leak terms in data[0, length): one object per term found, with its kind, its label (never the value
# itself) and its ASCII and UTF-16LE counts.
function Find-Leaks([byte[]]$data, [int]$length, $terms, [bool]$assembly = $false) {
    $readings = Get-Readings $data $length
    for ($i = 0; $i -lt $readings.Count; $i++) { $readings[$i] = Hide-Owner $readings[$i] $assembly }   # owner phrases only (Get-Owner)
    $found = @()
    foreach ($term in $terms) {
        $comparison = if ($term.IgnoreCase) { [StringComparison]::OrdinalIgnoreCase } else { [StringComparison]::Ordinal }
        $ascii = Measure-Term $readings[0] $term.Needle8 $comparison
        $utf16 = 0
        for ($i = 1; $i -lt $readings.Count; $i++) { $utf16 += Measure-Term $readings[$i] $term.Value $comparison }
        if ($ascii + $utf16 -gt 0) { $found += [pscustomobject]@{ Kind = $term.Kind; Label = $term.Label; Ascii = $ascii; Utf16 = $utf16 } }
    }
    return , $found
}

function Format-Leak($hit) { return "$($hit.Label) ($($hit.Ascii) ASCII, $($hit.Utf16) UTF-16LE)" }

# The values no zip entry may hold (r5-review #1): the user name and the profile path in any case, the host name in
# each of its spellings in exact case (its other cases are ordinary words in Microsoft DLLs). Word bounds on both sides.
function Get-LeakTerms {
    if (-not $env:USERNAME -or -not $env:USERPROFILE -or -not $env:COMPUTERNAME) { throw 'USERNAME, USERPROFILE or COMPUTERNAME is empty: the name scan cannot run' }
    $terms = New-Object System.Collections.Generic.List[object]
    $add = {
        param([string]$kind, [string]$label, [string]$value, [bool]$ignoreCase)
        # Needle8: the UTF-8 bytes of the value as Latin-1 characters, the form it has in the 8-bit reading.
        $terms.Add([pscustomobject]@{ Kind = $kind; Label = $label; Value = $value; Needle8 = $Latin1.GetString([Text.Encoding]::UTF8.GetBytes($value)); IgnoreCase = $ignoreCase })
    }
    foreach ($user in @($env:USERNAME, (Split-Path -Leaf $env:USERPROFILE)) | Sort-Object -Unique) { & $add 'user name' 'user name' $user $true }
    & $add 'profile path' 'profile path' $env:USERPROFILE.TrimEnd('\') $true
    $candidates = @(@('COMPUTERNAME spelling', $env:COMPUTERNAME), @('DNS spelling', [Net.Dns]::GetHostName()))
    $status = Join-Path $FixtureSource 'status-json.stdout.txt'
    if (Test-Path -LiteralPath $status) { $candidates += , @("Mole status spelling", [string](([IO.File]::ReadAllText($status) | ConvertFrom-Json).host)) }
    $hosts = New-Object System.Collections.Generic.List[string]
    foreach ($candidate in $candidates) {
        if ($candidate[1] -and -not $hosts.Contains($candidate[1])) {   # ordinal: each spelling once
            $hosts.Add($candidate[1])
            & $add 'host name' "host name, $($candidate[0])" $candidate[1] $false
        }
    }
    return , $terms
}

# The release zip engine\fetch-engine.ps1 pins (name and SHA256 from that script), checked once per run.
function Get-EngineRelease {
    if ($null -eq $script:EngineRelease) {
        $fetch = [IO.File]::ReadAllText($FetchEngineScript)
        if ($fetch -notmatch "\`$ZipName\s*=\s*'([^']+)'") { throw 'engine\fetch-engine.ps1 names no release zip' }
        $name = $Matches[1]
        if ($fetch -notmatch "\`$ZipSha256\s*=\s*'([0-9a-f]{64})'") { throw 'engine\fetch-engine.ps1 pins no zip SHA256' }
        $pin = $Matches[1]
        $path = Join-Path $Root "engine\download\$name"
        $actual = if (Test-Path -LiteralPath $path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant() } else { 'missing' }
        $script:EngineRelease = [pscustomobject]@{ Path = $path; Name = $name; Sha256 = $pin; Ok = ($actual -eq $pin) }
    }
    return $script:EngineRelease
}

# The one pinned original a shipped file maps to by its path, for the host-name rule: engine/mole/<path> is <path> in
# the release zip fetch-engine.ps1 pins; a top-level file is the same file in the .NET runtime pack of that RID.
# Problem is set when there is no such original, or more than one.
function Find-PinnedOriginal([string]$entryName, [string]$rid) {
    $none = { param([string]$why) [pscustomobject]@{ Problem = $why; Name = $null; Sha256 = $null } }
    if (-not $rid) { return (& $none 'the source zip has no pinned originals') }
    if ($entryName.StartsWith('engine/mole/', [StringComparison]::Ordinal)) {
        $relative = $entryName.Substring('engine/mole/'.Length)
        $release = Get-EngineRelease
        if (-not $release.Ok) { return (& $none "engine\download\$($release.Name) is missing or does not match its fetch-engine.ps1 pin") }
        $zip = [IO.Compression.ZipFile]::OpenRead($release.Path)
        try {
            $originals = @($zip.Entries | Where-Object { $_.FullName -ceq $relative })
            if ($originals.Count -ne 1) { return (& $none "maps to $($originals.Count) entries of engine\download\$($release.Name), not one") }
            $stream = $originals[0].Open()
            $sha = [Security.Cryptography.SHA256]::Create()
            try { $hash = ([BitConverter]::ToString($sha.ComputeHash($stream)) -replace '-', '').ToLowerInvariant() }
            finally { $stream.Dispose(); $sha.Dispose() }
        }
        finally { $zip.Dispose() }
        return [pscustomobject]@{ Problem = $null; Name = "$relative in engine\download\$($release.Name) (SHA256 $($release.Sha256), the fetch-engine.ps1 pin)"; Sha256 = $hash }
    }
    if ($entryName.Contains('/')) { return (& $none 'no pinned original for this path') }
    $pack = Join-Path $env:NUGET_PACKAGES "microsoft.netcore.app.runtime.$rid\$DotnetRuntimeVersion"
    $runtimes = Join-Path $pack "runtimes\$rid"
    $originals = @(Get-ChildItem -LiteralPath $runtimes -Recurse -File -ErrorAction SilentlyContinue | Where-Object { $_.Name -ceq $entryName })
    if ($originals.Count -ne 1) { return (& $none "maps to $($originals.Count) files in the .NET $DotnetRuntimeVersion runtime pack for $rid, not one") }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $originals[0].FullName).Hash.ToLowerInvariant()
    return [pscustomobject]@{ Problem = $null; Name = "$($originals[0].FullName.Substring($pack.Length + 1)) in the .NET $DotnetRuntimeVersion runtime pack for $rid (NUGET_PACKAGES)"; Sha256 = $hash }
}

function ConvertTo-FileOffset($sections, [long]$rva) {
    foreach ($section in $sections) {
        if ($rva -ge $section.Address -and $rva -lt $section.Address + [Math]::Max($section.VirtualSize, $section.RawSize)) { return $rva - $section.Address + $section.Raw }
    }
    return -1
}

# Machine, CLR header flags (0x1 ILONLY, 0x2 32BITREQUIRED) and PDB debug entries (type 2 CodeView: a PDB path;
# type 17: an embedded, deflated PDB a byte scan cannot read) of a PE image in a seekable stream; $null if not one.
function Read-PeInfo([IO.Stream]$stream) {
    try {
        if ($stream.Length -lt 64) { return $null }
        $reader = New-Object IO.BinaryReader($stream)
        $stream.Position = 0
        if ($reader.ReadUInt16() -ne 0x5A4D) { return $null }
        $stream.Position = 0x3C
        $pe = [long]$reader.ReadInt32()
        if ($pe -lt 0 -or $pe + 24 -gt $stream.Length) { return $null }
        $stream.Position = $pe
        if ($reader.ReadUInt32() -ne 0x4550) { return $null }
        $machine = [int]$reader.ReadUInt16()
        $sectionCount = [int]$reader.ReadUInt16()
        $stream.Position = $pe + 20
        $optionalSize = [int]$reader.ReadUInt16()
        $optional = $pe + 24
        $stream.Position = $optional
        $magic = [int]$reader.ReadUInt16()
        if ($magic -eq 0x20B) { $countAt = $optional + 108; $dirs = $optional + 112 }
        elseif ($magic -eq 0x10B) { $countAt = $optional + 92; $dirs = $optional + 96 }
        else { return $null }
        $stream.Position = $countAt
        $dirCount = $reader.ReadInt32()
        $sections = @()
        for ($i = 0; $i -lt $sectionCount; $i++) {
            $stream.Position = $optional + $optionalSize + 40 * $i + 8
            $sections += [pscustomobject]@{ VirtualSize = [long]$reader.ReadUInt32(); Address = [long]$reader.ReadUInt32(); RawSize = [long]$reader.ReadUInt32(); Raw = [long]$reader.ReadUInt32() }
        }
        $info = [pscustomobject]@{ Machine = $machine; Managed = $false; CorFlags = 0; CodeView = $false; EmbeddedPdb = $false }
        if ($dirCount -gt 14) {
            $stream.Position = $dirs + 8 * 14
            $rva = [long]$reader.ReadUInt32(); $size = [long]$reader.ReadUInt32()
            if ($rva -ne 0 -and $size -ne 0) {
                $at = ConvertTo-FileOffset $sections $rva
                if ($at -lt 0 -or $at + 20 -gt $stream.Length) { return $null }
                $stream.Position = $at + 16
                $info.Managed = $true
                $info.CorFlags = $reader.ReadInt32()
            }
        }
        if ($dirCount -gt 6) {
            $stream.Position = $dirs + 8 * 6
            $rva = [long]$reader.ReadUInt32(); $size = [long]$reader.ReadUInt32()
            $at = if ($rva -ne 0) { ConvertTo-FileOffset $sections $rva } else { -1 }
            for ($e = 0; $at -ge 0 -and $e + 28 -le $size -and $at + $e + 28 -le $stream.Length; $e += 28) {
                $stream.Position = $at + $e + 12
                $type = $reader.ReadInt32()
                if ($type -eq 2) { $info.CodeView = $true }
                if ($type -eq 17) { $info.EmbeddedPdb = $true }
            }
        }
        return $info
    }
    catch [IO.EndOfStreamException] { return $null }
}

function Get-PeInfoFile([string]$path) {
    $stream = [IO.File]::OpenRead($path)
    try { return Read-PeInfo $stream } finally { $stream.Dispose() }
}

function Get-Sha256Hex([byte[]]$data, [int]$length) {
    $sha = [Security.Cryptography.SHA256]::Create()
    try { return ([BitConverter]::ToString($sha.ComputeHash($data, 0, $length)) -replace '-', '').ToLowerInvariant() }
    finally { $sha.Dispose() }
}

function Get-AppVersion {
    $props = [xml](Get-Content -Raw (Join-Path $AppDir 'Directory.Build.props'))
    $version = $props.SelectSingleNode('/Project/PropertyGroup/Version')
    if (-not $version -or -not $version.InnerText) { throw 'no <Version> in Directory.Build.props' }
    return $version.InnerText
}

# The zip file comment from the end-of-central-directory record. git archive (and so GitHub) writes the commit id there.
function Get-ZipComment([string]$path) {
    $bytes = [IO.File]::ReadAllBytes($path)
    for ($i = $bytes.Length - 22; $i -ge [Math]::Max(0, $bytes.Length - 22 - 65535); $i--) {
        if ($bytes[$i] -eq 0x50 -and $bytes[$i + 1] -eq 0x4B -and $bytes[$i + 2] -eq 0x05 -and $bytes[$i + 3] -eq 0x06) {
            $length = [BitConverter]::ToUInt16($bytes, $i + 20)
            if ($i + 22 + $length -eq $bytes.Length) { return [Text.Encoding]::ASCII.GetString($bytes, $i + 22, $length) }
        }
    }
    throw "no end-of-central-directory record in $path"
}

# The pinned Mole source archive: SHA256 as its pin file says, zip comment = the pinned commit, and the same tag as
# the engine binaries in engine\fetch-engine.ps1.
function Get-MoleSource {
    $pin = "$MoleSourceFile.sha256"
    if (-not (Test-Path -LiteralPath $MoleSourceFile) -or -not (Test-Path -LiteralPath $pin)) {
        throw 'the Mole source archive or its pin is missing in engine\source: run app\tools\fetch-mole-source.ps1 once'
    }
    $pinLine = [string](Get-Content -LiteralPath $pin -TotalCount 1)
    if ($pinLine -notmatch ('^([0-9a-f]{64})  ' + [regex]::Escape($MoleSourceName) + '$')) { throw "engine\source\$MoleSourceName.sha256 is not '<sha256>  $MoleSourceName'" }
    $pinned = $Matches[1]
    $actual = (Get-FileHash -Algorithm SHA256 -LiteralPath $MoleSourceFile).Hash.ToLowerInvariant()
    if ($actual -ne $pinned) { throw "engine\source\$MoleSourceName has SHA256 $actual, its pin is $pinned" }
    $comment = (Get-ZipComment $MoleSourceFile).Trim()
    if ($comment -ne $MoleCommit) { throw "engine\source\$MoleSourceName is commit '$comment', not $MoleCommit" }
    $fetch = [IO.File]::ReadAllText($FetchEngineScript)
    if ($fetch -notmatch ("\`$Tag\s*=\s*'" + [regex]::Escape($MoleTag) + "'")) { throw "engine\fetch-engine.ps1 pins another tag than $MoleTag" }
    if ($fetch -notmatch "\`$ZipSha256\s*=\s*'([0-9a-f]{64})'") { throw 'engine\fetch-engine.ps1 pins no zip SHA256' }
    return [pscustomobject]@{
        Path = $MoleSourceFile; Pin = $pin; Name = $MoleSourceName; Entry = $MoleSourceEntry; Sha256 = $pinned; Commit = $comment
        EngineZipSha256 = $Matches[1]; Size = (Get-Item -LiteralPath $MoleSourceFile).Length
    }
}

# Licence texts each binary zip ships in licenses\ (from the NuGet packages the build used, and packaging\licenses).
function Get-LicenseFiles([string]$rid) {
    $packages = $env:NUGET_PACKAGES
    $list = @(
        @{ Name = 'dotnet-LICENSE.txt'; Source = Join-Path $packages "microsoft.netcore.app.runtime.$rid\$DotnetRuntimeVersion\LICENSE.TXT" },
        @{ Name = 'dotnet-THIRD-PARTY-NOTICES.txt'; Source = Join-Path $packages "microsoft.netcore.app.runtime.$rid\$DotnetRuntimeVersion\THIRD-PARTY-NOTICES.TXT" },
        @{ Name = 'WindowsAppSDK-license.txt'; Source = Join-Path $packages 'microsoft.windowsappsdk\2.7.0\license.txt' },
        @{ Name = 'WindowsAppSDK-NOTICE.txt'; Source = Join-Path $packages 'microsoft.windowsappsdk\2.7.0\NOTICE.txt' },
        @{ Name = 'WindowsML-license.txt'; Source = Join-Path $packages 'microsoft.windows.ai.machinelearning\2.5.96\license.txt' },
        @{ Name = 'WindowsML-ThirdPartyNotices.txt'; Source = Join-Path $packages 'microsoft.windows.ai.machinelearning\2.5.96\ThirdPartyNotices.txt' },
        @{ Name = 'WebView2-LICENSE.txt'; Source = Join-Path $packages 'microsoft.web.webview2\1.0.3719.77\LICENSE.txt' },
        @{ Name = 'WebView2-NOTICE.txt'; Source = Join-Path $packages 'microsoft.web.webview2\1.0.3719.77\NOTICE.txt' },
        @{ Name = 'CsWinRT-LICENSE.txt'; Source = Join-Path $PackagingDir 'licenses\CsWinRT-LICENSE.txt' }
    )
    foreach ($license in $list) { if (-not (Test-Path -LiteralPath $license.Source)) { throw "licence text missing: $($license.Source)" } }
    return $list
}

# The notices name these package versions: each must be the one the publish folder was built from.
function Test-PackageVersions([string]$publish, [string]$rid) {
    $deps = [IO.File]::ReadAllText((Join-Path $publish 'Stillroot.deps.json'))
    $expected = @(
        "runtimepack.Microsoft.NETCore.App.Runtime.$rid/$DotnetRuntimeVersion", 'Microsoft.WindowsAppSDK/2.7.0', 'Microsoft.Windows.AI.MachineLearning/2.5.96', 'Microsoft.Web.WebView2/1.0.3719.77',
        'runtimepack.Microsoft.Windows.SDK.NET.Ref/10.0.19041.57'
    )
    $missing = @($expected | Where-Object { $deps.IndexOf('"' + $_ + '"', [StringComparison]::OrdinalIgnoreCase) -lt 0 })
    if ($missing.Count -gt 0) { throw "publish\$rid was not built from the versions THIRD-PARTY-NOTICES.txt names: $($missing -join ', ')" }
    return $expected.Count
}

function Expand-Template([string]$name, [hashtable]$values) {
    $text = [IO.File]::ReadAllText((Join-Path $PackagingDir $name))
    foreach ($key in $values.Keys) { $text = $text.Replace('{{' + $key + '}}', [string]$values[$key]) }
    if ($text -match '\{\{[A-Z0-9_]+\}\}') { throw "packaging\$name keeps the placeholder $($Matches[0])" }
    return (($text -replace "`r`n", "`n") -replace "`n", "`r`n")
}

function Get-ZipTexts([string]$rid, $mole, [string]$version) {
    if ($rid -eq 'win-arm64') {
        $arch = 'Arm64'
        $system = 'Windows 11 on Arm (an Arm64 PC).'
        $readmeNote = "  Why Windows 11: the cleanup engine has no Arm64 build, so this zip bundles its x64 build, which runs under the x64`n" +
                      "  emulation of Windows 11 on Arm. Windows 10 on Arm cannot run x64 programs.`n" +
                      "  This Arm64 build was compiled and checked on an x64 PC, but not run on an Arm PC.`n"
        $noticesNote = "   Arm64 zip: Mole has no Arm64 build. The x64 files in engine\mole run under the x64 emulation of`n" +
                       "   Windows 11 on Arm; Windows 10 on Arm cannot run them.`n"
    }
    else {
        $arch = 'x64'
        $system = 'Windows 10 version 1809 (build 17763) or later, or Windows 11, on an x64 PC (checked on Windows 11 x64).'
        $readmeNote = ''
        $noticesNote = ''
    }
    $readme = Expand-Template 'README.txt' @{ VERSION = $version; ARCH = $arch; SYSTEM = $system; ARM64_NOTE = $readmeNote }
    $notices = Expand-Template 'THIRD-PARTY-NOTICES.txt' @{
        VERSION = $version; ARCH = $arch; ARM64_NOTE = $noticesNote; MOLE_COMMIT = $mole.Commit; MOLE_SOURCE_ZIP = $mole.Name
        MOLE_SOURCE_SHA256 = $mole.Sha256; MOLE_ZIP_SHA256 = $mole.EngineZipSha256
    }
    return [pscustomobject]@{ Readme = $readme; Notices = $notices }
}

function New-ZipItem([string]$entry, [string]$source, [string]$text) { return [pscustomobject]@{ Entry = $entry; Source = $source; Text = $text } }

# Writes the items in ordinal entry order; an item has a Source file or a Text (UTF-8, no BOM).
function New-Zip([string]$path, $items) {
    $sorted = New-Object 'System.Collections.Generic.SortedDictionary[string,object]' ([StringComparer]::Ordinal)
    foreach ($item in $items) {
        if ($sorted.ContainsKey($item.Entry)) { throw "two zip entries named $($item.Entry)" }
        $sorted.Add($item.Entry, $item)
    }
    $values = @($sorted.Values)
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Force }
    $utf8 = New-Object Text.UTF8Encoding $false
    $stream = New-Object IO.FileStream($path, [IO.FileMode]::CreateNew)
    try {
        $zip = New-Object IO.Compression.ZipArchive($stream, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($item in $values) {
                if ($item.Source) {
                    [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $item.Source, $item.Entry, [IO.Compression.CompressionLevel]::Optimal)
                }
                else {
                    $entry = $zip.CreateEntry($item.Entry, [IO.Compression.CompressionLevel]::Optimal)
                    $bytes = $utf8.GetBytes($item.Text)
                    $writer = $entry.Open()
                    try { $writer.Write($bytes, 0, $bytes.Length) } finally { $writer.Dispose() }
                }
            }
        }
        finally { $zip.Dispose() }
    }
    finally { $stream.Dispose() }
    return $values.Count
}

# What a selftest, smoke or test can leave in a folder (logs, WebView2 data, fixtures, pass files) and any PDB.
$LeftoverPatterns = @(
    '\.(pdb|log|trx)$', '\.log\.old$',
    '(^|\\)(logs|fixtures|TestResults|EBWebView|WebView2|\.webview2-data)(\\|$)', '\.WebView2(\\|$)',
    '(^|\\)(selftest-result[^\\]*|CONSOLE-OK\.txt|APP-OK\.txt|INTEGRATION-OK\.txt|BUILD-OK\.txt)$', 'stillroot-qa-'
)
# Never in the source zip (r5-review #12): build output, publish folders, logs, WebView2 data, the pass files,
# engine\fixtures and .tools. Paths from Root, with backslashes.
$SourceExcludePatterns = @(
    '(^|\\)(bin|obj|logs|TestResults|\.vs|EBWebView|WebView2|\.webview2-data)(\\|$)', '^app\\publish(\\|$)', '^engine\\fixtures(\\|$)',
    '^\.tools(\\|$)', '\.(log|pdb|trx|user)$', '(^|\\)(APP-OK|INTEGRATION-OK|BUILD-OK)\.txt$'
)

function Find-PathMatches([string[]]$relatives, [string[]]$patterns) {
    return , @($relatives | Where-Object { $path = $_; @($patterns | Where-Object { $path -match $_ }).Count -gt 0 })
}

# The publish folder must still be exactly what publish and the engine copy made: same files, same bytes.
function Test-PublishFolder([string]$rid) {
    $publish = Join-Path $PublishDir $rid
    $list = "$publish.files.sha256"
    if (-not (Test-Path -LiteralPath (Join-Path $publish 'Stillroot.exe'))) { throw "no published app in publish\$($rid): run build.ps1 -Stage app first" }
    if (-not (Test-Path -LiteralPath $list)) { throw "publish\$rid.files.sha256 is missing: run build.ps1 -Stage app first" }
    $expected = @{}
    foreach ($line in [IO.File]::ReadAllLines($list)) {
        if (-not $line) { continue }
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw "bad line in publish\$rid.files.sha256: $line" }
        $expected[$Matches[2]] = $Matches[1]
    }
    $problems = New-Object System.Collections.Generic.List[string]
    $actual = Get-TreeHashes $publish
    $seen = @{}
    foreach ($line in $actual) {
        $hash = $line.Substring(0, 64); $relative = $line.Substring(66)
        $seen[$relative] = $true
        if (-not $expected.ContainsKey($relative)) { $problems.Add("added after publish: $relative") }
        elseif ($expected[$relative] -ne $hash) { $problems.Add("changed after publish: $relative") }
    }
    foreach ($relative in $expected.Keys) { if (-not $seen.ContainsKey($relative)) { $problems.Add("missing: $relative") } }
    $relatives = [string[]]@($actual | ForEach-Object { $_.Substring(66) })
    foreach ($path in (Find-PathMatches $relatives $LeftoverPatterns)) { $problems.Add("leftover or debug file: $path") }
    if ($problems.Count -gt 0) { throw "publish\$rid is not as published ($($problems.Count) problems): $(($problems | Select-Object -First 8) -join '; ')" }
    $versions = Test-PackageVersions $publish $rid
    Write-Host "    publish\$($rid): $($actual.Count) files match publish\$rid.files.sha256; no .pdb, logs, WebView2 data or fixtures; $versions package versions as the notices name"
    return $actual.Count
}

function Get-BinaryItems([string]$rid, $mole, $texts) {
    $publish = Join-Path $PublishDir $rid
    $prefix = $publish.TrimEnd('\') + '\'
    $items = New-Object System.Collections.Generic.List[object]
    foreach ($file in Get-ChildItem -LiteralPath $publish -Recurse -File -Force) {
        $items.Add((New-ZipItem $file.FullName.Substring($prefix.Length).Replace('\', '/') $file.FullName $null))
    }
    $items.Add((New-ZipItem $mole.Entry $mole.Path $null))
    $items.Add((New-ZipItem "$($mole.Entry).sha256" $mole.Pin $null))
    foreach ($license in Get-LicenseFiles $rid) { $items.Add((New-ZipItem "licenses/$($license.Name)" $license.Source $null)) }
    $items.Add((New-ZipItem 'README.txt' $null $texts.Readme))
    $items.Add((New-ZipItem 'THIRD-PARTY-NOTICES.txt' $null $texts.Notices))
    $items.Add((New-ZipItem 'LICENSE' $LicenseFile $null))   # original Stillroot code only; third-party parts keep theirs
    return , $items
}

function Get-SourceItems([string]$version) {
    $prefix = $AppDir.TrimEnd('\') + '\'
    $items = New-Object System.Collections.Generic.List[object]
    foreach ($file in Get-ChildItem -LiteralPath $AppDir -Recurse -File -Force) {
        $relative = 'app\' + $file.FullName.Substring($prefix.Length)
        if ((Find-PathMatches @($relative) $SourceExcludePatterns).Count -gt 0) { continue }
        $items.Add((New-ZipItem $relative.Replace('\', '/') $file.FullName $null))
    }
    $items.Add((New-ZipItem 'engine/fetch-engine.ps1' $FetchEngineScript $null))
    $items.Add((New-ZipItem 'engine/ENGINE.md' $EngineDoc $null))
    $items.Add((New-ZipItem 'BUILD.md' $null (Expand-Template 'BUILD.md' @{ VERSION = $version })))
    $items.Add((New-ZipItem 'LICENSE' $LicenseFile $null))
    return , $items
}

# Scans every entry of a zip, uncompressed, for the leak terms in ASCII and UTF-16LE, and its name too. Skips only the
# pinned Mole source archive, and only while its bytes match the pin. A user name or profile path hit always fails;
# a host-name hit passes only in a file whose SHA256 equals that of the one pinned original its path maps to
# (Find-PinnedOriginal), and each such file is listed. Our own assemblies must carry no PDB entry.
function Test-ZipLeaks([string]$zipPath, $terms, $mole, [string]$rid) {
    $hits = New-Object System.Collections.Generic.List[string]
    $allowed = New-Object System.Collections.Generic.List[string]
    $zipName = Split-Path -Leaf $zipPath
    $buffer = New-Object byte[] (4MB)
    $entries = 0; $bytes = [long]0; $skipped = @(); $ownAssemblies = 0
    $names = New-Object System.Collections.Generic.List[string]
    $maskedBefore = $script:OwnerMasked
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($entry in $zip.Entries) {
            if ($entry.FullName.EndsWith('/')) { continue }
            $entries++
            $names.Add($entry.FullName)
            $nameBytes = [Text.Encoding]::UTF8.GetBytes($entry.FullName)
            foreach ($found in (Find-Leaks $nameBytes $nameBytes.Length $terms)) { $hits.Add("entry #$($entries)'s name: $(Format-Leak $found)") }
            $length = [int]$entry.Length
            if ($buffer.Length -lt $length) { $buffer = New-Object byte[] $length }
            $stream = $entry.Open()
            try {
                $read = 0
                while ($read -lt $length) { $n = $stream.Read($buffer, $read, $length - $read); if ($n -le 0) { break }; $read += $n }
            }
            finally { $stream.Dispose() }
            if ($read -ne $length) { throw "$($entry.FullName) in $zipPath gave $read of $length bytes" }
            $bytes += $length
            if ($mole -and $entry.FullName -ceq $mole.Entry) {
                $hash = Get-Sha256Hex $buffer $length
                if ($hash -eq $mole.Sha256) { $skipped += "$($entry.FullName) (SHA256 = the pin)"; continue }
                $hits.Add("$($entry.FullName): SHA256 $hash is not the pinned $($mole.Sha256), so it is scanned")
            }
            $entryHash = $null
            $ownAssembly = $entry.FullName -cmatch '^Stillroot(\.Core|\.Console)?\.(dll|exe)$'
            foreach ($found in (Find-Leaks $buffer $length $terms $ownAssembly)) {
                $where = "$(Protect-Text $entry.FullName): $(Format-Leak $found)"
                if ($found.Kind -ne 'host name') { $hits.Add($where); continue }
                $original = Find-PinnedOriginal $entry.FullName $rid
                if ($original.Problem) { $hits.Add("$where; $($original.Problem)"); continue }
                if ($null -eq $entryHash) { $entryHash = Get-Sha256Hex $buffer $length }
                if ($entryHash -ne $original.Sha256) { $hits.Add("$where; SHA256 $entryHash is not that of its pinned original $($original.Name) ($($original.Sha256))"); continue }
                $encodings = @(@(@('ASCII', $found.Ascii), @('UTF-16LE', $found.Utf16)) | Where-Object { $_[1] -gt 0 } | ForEach-Object { "$($_[0]) $($_[1]) hit$(if ($_[1] -ne 1) { 's' })" }) -join ', '
                $allowed.Add("$($zipName): $($entry.FullName): $($found.Label), $encodings; SHA256 $entryHash = $($original.Name)")
            }
            if ($entry.FullName -cmatch '^Stillroot(\.Core|\.Console)?\.dll$') {
                $ownAssemblies++
                $memory = [IO.MemoryStream]::new($buffer, 0, $length, $false)
                try { $pe = Read-PeInfo $memory } finally { $memory.Dispose() }
                if ($null -eq $pe -or -not $pe.Managed) { $hits.Add("$($entry.FullName): not a managed assembly") }
                elseif ($pe.CodeView -or $pe.EmbeddedPdb) { $hits.Add("$($entry.FullName): has a PDB debug entry (CodeView $($pe.CodeView), embedded $($pe.EmbeddedPdb))") }
            }
        }
    }
    finally { $zip.Dispose() }
    if ($hits.Count -gt 0) { throw "name scan of $zipName failed ($($hits.Count) hits):`n  $(($hits | Select-Object -First 20) -join "`n  ")" }
    return [pscustomobject]@{ Entries = $entries; Bytes = $bytes; Skipped = $skipped; OwnAssemblies = $ownAssemblies; Names = $names; Allowed = $allowed; OwnerMasked = $script:OwnerMasked - $maskedBefore }
}

function Expand-ToTemp([string]$zipPath, [string]$label) {
    $dir = Join-Path ([IO.Path]::GetTempPath()) ("stillroot-pkg-$label-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
    $script:TempDirs.Add($dir)
    [IO.Compression.ZipFile]::ExtractToDirectory($zipPath, $dir)
    return $dir
}

function Remove-TempDir([string]$dir) {
    for ($attempt = 1; $attempt -le 5; $attempt++) {
        try {
            if (Test-Path -LiteralPath $dir) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction Stop }
            break
        }
        catch {
            if ($attempt -eq 5) { throw "could not delete $($dir): $($_.Exception.Message)" }
            Start-Sleep -Seconds 3
        }
    }
    [void]$script:TempDirs.Remove($dir)
    if (Test-Path -LiteralPath $dir) { throw "$dir is still there" }
}

# Waits up to 20 s for every process started from $dir to end, then ends the rest; returns how many it had to end.
function Stop-FolderProcesses([string]$dir) {
    $prefix = $dir.TrimEnd('\') + '\'
    $deadline = (Get-Date).AddSeconds(20)
    while ($true) {
        $alive = @(Get-CimInstance Win32_Process | Where-Object { $_.ExecutablePath -and $_.ExecutablePath.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase) })
        if ($alive.Count -eq 0) { return 0 }
        if ((Get-Date) -gt $deadline) { break }
        Start-Sleep -Milliseconds 500
    }
    foreach ($process in $alive) { Stop-Process -Id $process.ProcessId -Force -ErrorAction SilentlyContinue }
    return $alive.Count
}

# Every file of engine\mole matches engine\mole.sha256 and nothing else is there (what the app checks at start).
function Test-EngineManifest([string]$dir) {
    $mole = Join-Path $dir 'engine\mole'
    $listed = @{}
    foreach ($line in [IO.File]::ReadAllLines((Join-Path $dir 'engine\mole.sha256'))) {
        if (-not $line) { continue }
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw "bad line in engine\mole.sha256: $line" }
        $listed[$Matches[2]] = $Matches[1]
    }
    $files = @(Get-ChildItem -LiteralPath $mole -Recurse -File -Force)
    foreach ($file in $files) {
        $relative = $file.FullName.Substring($mole.Length + 1)
        if (-not $listed.ContainsKey($relative)) { throw "engine\mole\$relative is not in engine\mole.sha256" }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant() -ne $listed[$relative]) { throw "engine\mole\$relative does not match engine\mole.sha256" }
    }
    if ($files.Count -ne $listed.Count) { throw "engine\mole has $($files.Count) files, engine\mole.sha256 lists $($listed.Count)" }
    return $files.Count
}

# LICENSE at the zip root: byte-identical to app\LICENSE, which says all rights reserved for the original Stillroot code
# only, that third-party parts keep their own licences, and that it makes no claim to Mole. One LICENSE serves all three
# zips, so it says which paths only the binary zips ship, that the source zip has no engine (fetch scripts get it), the
# third-party files the source zip carries, and that the test fixtures are captured engine output, not claimed.
# Test-UnzippedBinary and Test-UnzippedSource check those paths are true for each zip (rebrand-final-review M1, m3).
$LicenseSourceThirdParty = @(
    'app\src\Stillroot.Console\ConsoleWeb\vendor\xterm\xterm.js', 'app\src\Stillroot.Console\ConsoleWeb\vendor\xterm\xterm.css',
    'app\src\Stillroot.Console\ConsoleWeb\vendor\xterm\package.json', 'app\src\Stillroot.Console\ConsoleWeb\vendor\xterm\LICENSE',
    'app\src\Stillroot.Console\ConsoleWeb\vendor\addon-fit\addon-fit.js', 'app\src\Stillroot.Console\ConsoleWeb\vendor\addon-fit\package.json',
    'app\src\Stillroot.Console\ConsoleWeb\vendor\addon-fit\LICENSE', 'app\packaging\licenses\CsWinRT-LICENSE.txt')
$LicenseFixtureDir = 'app\tests\Stillroot.Tests\Fixtures'
function Test-RootLicense([string]$dir, [string]$label) {
    $path = Join-Path $dir 'LICENSE'
    if (-not (Test-Path -LiteralPath $path -PathType Leaf)) { throw "unzipped $label has no LICENSE at its root" }
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant()
    $expected = (Get-FileHash -Algorithm SHA256 -LiteralPath $LicenseFile).Hash.ToLowerInvariant()
    if ($hash -ne $expected) { throw "unzipped $label LICENSE has SHA256 $hash, app\LICENSE has $expected" }
    $text = [IO.File]::ReadAllText($path)
    $needles = @($script:Owner.Copyright, $script:Owner.MadeBy, 'original Stillroot code', 'own licence', "$($script:Owner.Name) makes no claim to Mole.", $EngineCredit,
        'x64 and ARM64 zips', 'THIRD-PARTY-NOTICES.txt', 'licenses\', 'ConsoleWeb\vendor\', 'engine\mole\LICENSE', 'engine\source\',
        'Source zip', 'does not include the cleaning engine or its source', 'engine\fetch-engine.ps1', 'app\tools\fetch-mole-source.ps1',
        'xterm.js 6.0.0', 'addon-fit 0.11.0', "$LicenseFixtureDir\", 'captured output of the cleaning engine', 'test data',
        'not original Stillroot code and are not covered by the all-rights-reserved') + $LicenseSourceThirdParty.ForEach({ Split-Path -Parent $_ }) + @($LicenseSourceThirdParty[-1])
    foreach ($needle in $needles) {
        if ($text.IndexOf($needle, [StringComparison]::Ordinal) -lt 0) { throw "LICENSE lacks '$needle'" }
    }
    foreach ($stale in @('Its source code for the bundled release is included in engine\source', 'part shipped with Stillroot stays')) {
        if ($text.IndexOf($stale, [StringComparison]::Ordinal) -ge 0) { throw "LICENSE still says '$stale'" }
    }
    # Every path LICENSE names for this zip must be in it (a folder with at least one file), and the source zip must
    # hold no engine. Test-UnzippedSource calls this before fetch-engine.ps1 fills engine\mole.
    if ($label -eq 'source') {
        $files = @('engine\fetch-engine.ps1', 'app\tools\fetch-mole-source.ps1') + $LicenseSourceThirdParty
        $dirs = @($LicenseFixtureDir, "$LicenseFixtureDir\synthetic")
        foreach ($absent in 'engine\mole', 'engine\source') {
            if (Test-Path -LiteralPath (Join-Path $dir $absent)) { throw "unzipped source holds $absent, but LICENSE says it has no engine or engine source" }
        }
    }
    else {
        $files = @('THIRD-PARTY-NOTICES.txt', 'engine\mole\LICENSE', 'ConsoleWeb\vendor\xterm\LICENSE', 'ConsoleWeb\vendor\addon-fit\LICENSE')
        $dirs = @('licenses', 'ConsoleWeb\vendor', 'engine\mole', 'engine\source')
    }
    foreach ($needed in $files) {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $needed) -PathType Leaf)) { throw "unzipped $label lacks $needed, which LICENSE names" }
    }
    foreach ($needed in $dirs) {
        if (@(Get-ChildItem -LiteralPath (Join-Path $dir $needed) -File -Recurse -ErrorAction SilentlyContinue).Count -eq 0) { throw "unzipped $label has no files in $needed, which LICENSE names" }
    }
    return "LICENSE at the root, SHA256 $hash = app\LICENSE; the $($files.Count) files and $($dirs.Count) folders it names for this zip are there$(if ($label -eq 'source') { ', no engine\mole or engine\source' })"
}

# Version resource of Stillroot.exe and the three Stillroot assemblies: CompanyName = the owner, LegalCopyright exact,
# FileVersion <Version>.0 and ProductVersion <Version> (or <Version>+commit).
function Test-OwnerMetadata([string]$dir, [string]$label) {
    $version = Get-AppVersion
    $problems = @()
    $names = 'Stillroot.exe', 'Stillroot.dll', 'Stillroot.Core.dll', 'Stillroot.Console.dll'
    foreach ($name in $names) {
        $info = (Get-Item -LiteralPath (Join-Path $dir $name)).VersionInfo
        if ($info.CompanyName -cne $script:Owner.Name) { $problems += "$name CompanyName" }
        if ($info.LegalCopyright -cne $script:Owner.Copyright) { $problems += "$name LegalCopyright '$($info.LegalCopyright)'" }
        if ($info.FileVersion -cne "$version.0") { $problems += "$name FileVersion '$($info.FileVersion)'" }
        if ($info.ProductVersion -cnotmatch ('^' + [regex]::Escape($version) + '(\+[0-9a-f]+)?$')) { $problems += "$name ProductVersion '$($info.ProductVersion)'" }
        if ($info.ProductName -cne 'Stillroot for Windows') { $problems += "$name ProductName '$($info.ProductName)'" }
    }
    if ($problems.Count) { throw "unzipped $label version resources are wrong: $($problems -join '; ')" }
    return "$($names -join ', '): CompanyName = owner, LegalCopyright '$($script:Owner.Copyright)', FileVersion $version.0, ProductVersion $version, ProductName Stillroot for Windows"
}

# What both unzipped binary zips must hold.
function Test-UnzippedBinary([string]$dir, [string]$rid, $mole) {
    $required = @('Stillroot.exe', 'Stillroot.dll', 'README.txt', 'THIRD-PARTY-NOTICES.txt', 'ConsoleWeb\index.html', 'engine\mole\mo.exe', 'engine\mole\LICENSE',
        'engine\mole.sha256', "engine\source\$MoleSourceName", "engine\source\$MoleSourceName.sha256") + @(Get-LicenseFiles $rid | ForEach-Object { "licenses\$($_.Name)" })
    $missing = @($required | Where-Object { -not (Test-Path -LiteralPath (Join-Path $dir $_)) })
    if ($missing.Count -gt 0) { throw "unzipped $rid lacks $($missing -join ', ')" }
    $sourceHash = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir "engine\source\$MoleSourceName")).Hash.ToLowerInvariant()
    if ($sourceHash -ne $mole.Sha256) { throw "unzipped $rid has a Mole source archive with SHA256 $sourceHash, not the pinned $($mole.Sha256)" }
    $prefix = $dir.TrimEnd('\') + '\'
    $relatives = [string[]]@(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | ForEach-Object { $_.FullName.Substring($prefix.Length) })
    $left = Find-PathMatches $relatives $LeftoverPatterns
    if ($left.Count -gt 0) { throw "unzipped $rid holds leftover or debug files: $(($left | Select-Object -First 5) -join ', ')" }
    $engineFiles = Test-EngineManifest $dir
    $xbf = Test-PublishedXaml $dir
    $web = Test-PublishedConsoleWeb $dir
    $readme = [IO.File]::ReadAllText((Join-Path $dir 'README.txt'))
    $notices = [IO.File]::ReadAllText((Join-Path $dir 'THIRD-PARTY-NOTICES.txt'))
    foreach ($needle in @('GPL-3.0', $MoleTag, $MoleCommit, 'https://github.com/tw93/Mole', 'xterm.js', 'addon-fit', '.NET', 'Windows App SDK', 'CsWinRT', 'WebView2', $mole.Sha256)) {
        if ($notices.IndexOf($needle, [StringComparison]::Ordinal) -lt 0) { throw "unzipped $rid THIRD-PARTY-NOTICES.txt does not name $needle" }
    }
    $license = Test-RootLicense $dir $rid
    foreach ($needle in @($script:Owner.MadeBy, $EngineCredit, $script:Owner.Copyright)) {
        if ($readme.IndexOf($needle, [StringComparison]::Ordinal) -lt 0) { throw "unzipped $rid README.txt lacks the line '$needle'" }
    }
    $metadata = Test-OwnerMetadata $dir $rid
    $armNote = ($readme -match 'Windows 11 on Arm') -and ($readme -match 'x64\s+emulation') -and ($notices -match 'Windows 11 on Arm') -and ($notices -match 'x64\s+emulation')
    if ($rid -eq 'win-arm64' -and -not $armNote) { throw 'the arm64 README.txt and THIRD-PARTY-NOTICES.txt must say the x64 Mole needs the x64 emulation of Windows 11 on Arm' }
    return "$($relatives.Count) files; $license; README.txt names the owner line, the engine credit and the copyright; $metadata; README.txt, THIRD-PARTY-NOTICES.txt, $(@(Get-LicenseFiles $rid).Count) licence texts, Mole source archive (pinned SHA256); 0 leftover or .pdb files; engine\mole $engineFiles files match engine\mole.sha256; $xbf .xbf; $web ConsoleWeb files$(if ($rid -eq 'win-arm64') { '; README and notices say Windows 11 on Arm (x64 emulation)' })"
}

# x64: the unzipped app runs its selftest on the engine inside that folder (STILLROOT_ENGINE_DIR cleared, safe mode).
function Test-UnzippedX64([string]$dir) {
    $exe = Join-Path $dir 'Stillroot.exe'
    $machine = Get-PeMachine $exe
    if ($machine -notlike '*AMD64') { throw "unzipped x64 Stillroot.exe is $machine" }
    $resultFile = Join-Path $LogDir 'selftest-unzipped-x64.txt'
    Remove-Item -LiteralPath $resultFile -ErrorAction SilentlyContinue
    $env:STILLROOT_SAFE = '1'
    Remove-Item Env:STILLROOT_ENGINE_DIR -ErrorAction SilentlyContinue
    $process = Start-Process -FilePath $exe -ArgumentList @('--selftest', ('"' + $resultFile + '"')) -PassThru
    $null = $process.Handle
    $ended = 0
    try {
        if (-not $process.WaitForExit(300000)) { throw 'the selftest of the unzipped x64 app did not finish within 300 s' }
    }
    finally {
        if (-not $process.HasExited) { Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue }
        $ended = Stop-FolderProcesses $dir
    }
    if (-not (Test-Path -LiteralPath $resultFile)) { throw "the unzipped x64 selftest wrote no result (exit $($process.ExitCode))" }
    $text = [IO.File]::ReadAllText($resultFile)
    Get-Content -LiteralPath $resultFile | ForEach-Object { Write-Host "    $_" }
    if ($process.ExitCode -ne 0 -or $text -notmatch '(?m)^RESULT: PASS') { throw "the unzipped x64 selftest failed (exit $($process.ExitCode)); see $resultFile" }
    if ($text -notmatch '(?m)^engine: <exe dir>\\engine\\mole\r?$') { throw 'the unzipped x64 selftest did not use the engine inside its own folder' }
    $engineLine = ([regex]::Match($text, '(?m)^PASS engine check: ([^\r\n]+)')).Groups[1].Value
    return "x64 (unzipped): Stillroot.exe $machine; --selftest with STILLROOT_ENGINE_DIR cleared, STILLROOT_SAFE=1: RESULT: PASS, engine: <exe dir>\engine\mole ($engineLine); app processes still running after exit: $ended"
}

# arm64 (built only): PE machine of every exe and dll outside engine\ (r5-review #2).
function Test-UnzippedArm64([string]$dir) {
    $prefix = $dir.TrimEnd('\') + '\'
    $native = 0; $managedArm = 0; $managedAnyCpu = 0; $engineSkipped = 0
    $problems = New-Object System.Collections.Generic.List[string]
    foreach ($file in @(Get-ChildItem -LiteralPath $dir -Recurse -File -Force | Where-Object { $_.Extension -in @('.exe', '.dll') })) {
        $relative = $file.FullName.Substring($prefix.Length)
        if ($relative.StartsWith('engine\', [StringComparison]::OrdinalIgnoreCase)) { $engineSkipped++; continue }
        $pe = Get-PeInfoFile $file.FullName
        if ($null -eq $pe) { $problems.Add("$($relative): not a PE image"); continue }
        if (-not $pe.Managed) {
            if ($pe.Machine -eq 0xAA64) { $native++ } else { $problems.Add(('{0}: native, machine 0x{1:X4}' -f $relative, $pe.Machine)) }
        }
        elseif ($pe.Machine -eq 0xAA64) { $managedArm++ }
        elseif ($pe.Machine -eq 0x014C -and ($pe.CorFlags -band 0x1) -and -not ($pe.CorFlags -band 0x2)) { $managedAnyCpu++ }
        else { $problems.Add(('{0}: managed, machine 0x{1:X4}, CorFlags 0x{2:X}' -f $relative, $pe.Machine, $pe.CorFlags)) }
    }
    if ($problems.Count -gt 0) { throw "unzipped arm64 breaks the PE rules ($($problems.Count)): $(($problems | Select-Object -First 10) -join '; ')" }
    if ($native -eq 0) { throw 'unzipped arm64 holds no native exe or dll outside engine\' }
    return "arm64 (unzipped, not run): exe and dll outside engine\: $native native 0xAA64, $managedArm managed 0xAA64, $managedAnyCpu managed 0x014C with ILONLY and without 32BITREQUIRED, 0 others (none 0x8664); $engineSkipped engine exe and dll (the x64 Mole) not counted"
}

# source: the unzipped copy fetches its engine and builds with Root's SDK and package cache (r5-review #4).
function Test-UnzippedSource([string]$dir, $names) {
    $bad = Find-PathMatches ([string[]]@($names | ForEach-Object { $_.Replace('/', '\') })) $SourceExcludePatterns
    if ($bad.Count -gt 0) { throw "the source zip holds excluded paths: $(($bad | Select-Object -First 5) -join ', ')" }
    foreach ($needed in 'BUILD.md', 'engine\fetch-engine.ps1', 'engine\ENGINE.md', 'app\Stillroot.sln', 'app\build.ps1', 'app\Directory.Build.props') {
        if (-not (Test-Path -LiteralPath (Join-Path $dir $needed))) { throw "unzipped source lacks $needed" }
    }
    if (Test-Path -LiteralPath (Join-Path $dir 'engine\fixtures')) { throw 'unzipped source holds engine\fixtures' }
    # Before fetch-engine.ps1 fills engine\mole: Test-RootLicense checks the source zip has no engine.
    $sourceLicense = Test-RootLicense $dir 'source'
    $appLicense = (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $dir 'app\LICENSE')).Hash
    if ($appLicense -ne (Get-FileHash -Algorithm SHA256 -LiteralPath $LicenseFile).Hash) { throw 'unzipped source app\LICENSE differs from app\LICENSE' }
    $sourceLicense += '; app\LICENSE the same bytes'
    $fetchLog = Join-Path $LogDir 'source-fetch-engine.log'
    $previous = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    try {
        & $Powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $dir 'engine\fetch-engine.ps1') *> $fetchLog
        $code = $LASTEXITCODE
    }
    finally { $ErrorActionPreference = $previous }
    Get-Content $fetchLog | Where-Object { $_ -match 'matches|Extracted|Authenticode|Done|FAILED' } | ForEach-Object { Write-Host "    $_" }
    if ($code -ne 0 -or -not (Test-Path -LiteralPath (Join-Path $dir 'engine\mole\mo.exe'))) { throw "fetch-engine.ps1 in the unzipped source failed (exit $code); see $fetchLog" }
    # DOTNET_ROOT, NUGET_PACKAGES, DOTNET_CLI_HOME and the rest are Root's (tools\dotnet-env.ps1 of this run).
    Invoke-Dotnet @('build', (Join-Path $dir 'app\Stillroot.sln'), '-c', 'Release', '--nologo', '--disable-build-servers') 'source-build.log'
    Invoke-Dotnet @('build-server', 'shutdown') 'source-build-server-shutdown.log'
    $built = @(Get-ChildItem -LiteralPath (Join-Path $dir 'app\src\Stillroot.App\bin') -Recurse -File -Filter 'Stillroot.exe' -ErrorAction SilentlyContinue)
    if ($built.Count -eq 0) { throw 'the build of the unzipped source made no Stillroot.exe' }
    $warnings = ([regex]::Match((Get-Content -Raw (Join-Path $LogDir 'source-build.log')), '(\d+) Warning\(s\)')).Groups[1].Value
    return "source (unzipped): $sourceLicense; engine\fetch-engine.ps1 exit 0 (pinned SHA256, SHA256SUMS.txt and GitHub digest matched; signatures Valid); dotnet build app\Stillroot.sln -c Release --disable-build-servers with Root's DOTNET_ROOT and NUGET_PACKAGES: 0 errors, $warnings warnings, Stillroot.exe built; dotnet build-server shutdown"
}

# SHA256SUMS.txt lists every other file in dist (not itself, not BUILD-OK.txt) and is read back and re-checked.
function Write-Sums {
    $others = { @(Get-ChildItem -LiteralPath $DistDir -File | Where-Object { $_.Name -notin @('SHA256SUMS.txt', 'BUILD-OK.txt') }) }
    $names = [string[]]@(& $others | ForEach-Object { $_.Name })
    if ($names.Count -eq 0) { throw 'dist holds nothing to list' }
    [Array]::Sort($names, [StringComparer]::Ordinal)
    $lines = @($names | ForEach-Object { '{0}  {1}' -f (Get-FileHash -Algorithm SHA256 -LiteralPath (Join-Path $DistDir $_)).Hash.ToLowerInvariant(), $_ })
    [IO.File]::WriteAllText($SumsFile, (($lines -join "`n") + "`n"), (New-Object Text.UTF8Encoding $false))
    $listed = @{}
    foreach ($line in [IO.File]::ReadAllLines($SumsFile)) {
        if ($line -notmatch '^([0-9a-f]{64})  ([^\\/]+)$') { throw "SHA256SUMS.txt has a bad line: $line" }
        $hash = $Matches[1]; $name = $Matches[2]
        $file = Join-Path $DistDir $name
        if (-not (Test-Path -LiteralPath $file)) { throw "SHA256SUMS.txt lists $name, which is not in dist" }
        if ((Get-FileHash -Algorithm SHA256 -LiteralPath $file).Hash.ToLowerInvariant() -ne $hash) { throw "SHA256SUMS.txt: $name does not match" }
        $listed[$name] = $hash
    }
    $now = @(& $others)
    if ($now.Count -ne $listed.Count -or @($now | Where-Object { -not $listed.ContainsKey($_.Name) }).Count -gt 0) { throw 'SHA256SUMS.txt does not list exactly the other files in dist' }
    return , $lines
}

function Test-FileLeaks([string]$path, $terms) {
    $bytes = [IO.File]::ReadAllBytes($path)
    $found = Find-Leaks $bytes $bytes.Length $terms
    if ($found.Count -gt 0) { throw "$(Split-Path -Leaf $path) holds $(($found | ForEach-Object { Format-Leak $_ }) -join ', ')" }
}

function Invoke-PackageStage {
    New-Item -ItemType Directory -Force -Path $LogDir, $DistDir | Out-Null
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    $version = Get-AppVersion
    $terms = Get-LeakTerms
    $packageStart = Get-Date

    Write-Step "Package: Mole source archive (engine\source\$MoleSourceName)"
    $mole = Get-MoleSource
    Write-Host "    $($mole.Name): $($mole.Size) bytes, SHA256 $($mole.Sha256) = its pin, zip comment = commit $($mole.Commit), tag $MoleTag as in engine\fetch-engine.ps1"

    Write-Step 'Package: publish folders as published (no selftest or smoke leftovers, no .pdb)'
    $publishCounts = @{}
    foreach ($rid in $Rids) { $publishCounts[$rid] = Test-PublishFolder $rid }

    Write-Step 'Package: zips'
    # dist holds only what this build makes: a file it does not make stops the build (never deleted, never listed).
    $made = @($ZipNames.Values) + @('SHA256SUMS.txt', 'BUILD-OK.txt')
    $foreign = @(Get-ChildItem -LiteralPath $DistDir -Force | Where-Object { $made -notcontains $_.Name })
    if ($foreign.Count -gt 0) { throw "dist holds files this build does not make: $(($foreign | ForEach-Object { $_.Name }) -join ', ')" }
    foreach ($name in $made) { Remove-Item -LiteralPath (Join-Path $DistDir $name) -Force -ErrorAction SilentlyContinue }
    $zipLines = New-Object System.Collections.Generic.List[string]
    $zipPaths = @{}
    foreach ($rid in $Rids) {
        $path = Join-Path $DistDir $ZipNames[$rid]
        $count = New-Zip $path (Get-BinaryItems $rid $mole (Get-ZipTexts $rid $mole $version))
        $zipPaths[$rid] = $path
        $zipLines.Add(('{0}: {1} entries, {2:N1} MB (publish\{3} {4} files + README.txt, THIRD-PARTY-NOTICES.txt, {5} licence texts, the Mole source archive and its pin)' -f $ZipNames[$rid], $count, ((Get-Item -LiteralPath $path).Length / 1MB), $rid, $publishCounts[$rid], @(Get-LicenseFiles $rid).Count))
        Write-Host "    $($zipLines[$zipLines.Count - 1])"
    }
    $path = Join-Path $DistDir $ZipNames['source']
    $count = New-Zip $path (Get-SourceItems $version)
    $zipPaths['source'] = $path
    $zipLines.Add(('{0}: {1} entries, {2:N1} MB (app sources, engine\fetch-engine.ps1, engine\ENGINE.md, BUILD.md)' -f $ZipNames['source'], $count, ((Get-Item -LiteralPath $path).Length / 1MB)))
    Write-Host "    $($zipLines[$zipLines.Count - 1])"

    Write-Step 'Package: name scan of every zip entry (user name and profile path any case, host name exact case; ASCII and UTF-16LE)'
    $scanLines = New-Object System.Collections.Generic.List[string]
    $sourceNames = @()
    $allowedLines = New-Object System.Collections.Generic.List[string]
    foreach ($key in @('win-x64', 'win-arm64', 'source')) {
        $isSource = $key -eq 'source'
        $result = Test-ZipLeaks $zipPaths[$key] $terms $(if ($isSource) { $null } else { $mole }) $(if ($isSource) { '' } else { $key })
        if ($isSource) { $sourceNames = $result.Names }
        elseif ($result.Skipped.Count -ne 1) { throw "$($ZipNames[$key]) holds no pinned Mole source archive" }
        elseif ($result.OwnAssemblies -ne 3) { throw "$($ZipNames[$key]) holds $($result.OwnAssemblies) of the 3 Stillroot assemblies" }
        foreach ($line in $result.Allowed) { $allowedLines.Add($line) }
        $line = '{0}: {1} entries, {2:N1} MB uncompressed; user name and profile path 0 hits; host name hits only in {3} files byte-identical to their pinned originals; owner phrases masked before the user-name check: {6}; skipped: {4}{5}' -f $ZipNames[$key], $result.Entries, ($result.Bytes / 1MB), @($result.Allowed | ForEach-Object { ($_ -split ': ')[1] } | Select-Object -Unique).Count, $(if ($result.Skipped.Count) { $result.Skipped -join ', ' } else { 'none' }), $(if ($result.OwnAssemblies) { '; Stillroot.dll, Stillroot.Core.dll, Stillroot.Console.dll have no CodeView or embedded PDB entry' } else { '' }), $result.OwnerMasked
        $scanLines.Add($line)
        Write-Host "    $line"
    }
    foreach ($line in $allowedLines) { Write-Host "    allowed: $line" }
    $termLine = "terms: $(@($terms | Where-Object { $_.Kind -eq 'user name' }).Count) user name and 1 profile path (any case, no hit allowed anywhere), $(@($terms | Where-Object { $_.Kind -eq 'host name' }).Count) host name spellings ($(($terms | Where-Object { $_.Kind -eq 'host name' } | ForEach-Object { $_.Label -replace '^host name, ', '' }) -join ', '); exact case; a hit passes only in a file whose SHA256 equals its one pinned original: engine/mole/* = the entry in engine\download\mole-1.47.0-x64.zip, top-level runtime files = the .NET $DotnetRuntimeVersion runtime pack of that RID); word bounds; entry names too"

    $unzipLines = New-Object System.Collections.Generic.List[string]
    Write-Step 'Package: unzipped x64 (selftest on its own engine)'
    $dir = Expand-ToTemp $zipPaths['win-x64'] 'x64'
    try {
        $unzipLines.Add("x64 contents: $(Test-UnzippedBinary $dir 'win-x64' $mole)")
        $unzipLines.Add("x64 brand scan (unzipped Stillroot*.dll, Stillroot.pri, .xbf, README.txt and the UIA dump): $(Invoke-BrandScan @($dir) 'brand-scan-x64-zip.txt')")
        $unzipLines.Add((Test-UnzippedX64 $dir))
    }
    finally { Remove-TempDir $dir }
    Write-Host "    $($unzipLines[$unzipLines.Count - 1])"

    Write-Step 'Package: unzipped arm64 (PE machine rules, .xbf, ConsoleWeb)'
    $dir = Expand-ToTemp $zipPaths['win-arm64'] 'arm64'
    try {
        $unzipLines.Add("arm64 contents: $(Test-UnzippedBinary $dir 'win-arm64' $mole)")
        $unzipLines.Add("arm64 brand scan (unzipped Stillroot*.dll, Stillroot.pri, .xbf, README.txt and the UIA dump): $(Invoke-BrandScan @($dir) 'brand-scan-arm64-zip.txt')")
        $unzipLines.Add((Test-UnzippedArm64 $dir))
    }
    finally { Remove-TempDir $dir }
    Write-Host "    $($unzipLines[$unzipLines.Count - 1])"

    Write-Step 'Package: unzipped source (fetch-engine.ps1, dotnet build)'
    $dir = Expand-ToTemp $zipPaths['source'] 'source'
    try { $unzipLines.Add((Test-UnzippedSource $dir $sourceNames)) }
    finally { Remove-TempDir $dir }
    Write-Host "    $($unzipLines[$unzipLines.Count - 1])"
    $leftTemp = @(Get-ChildItem -LiteralPath ([IO.Path]::GetTempPath()) -Filter 'stillroot-pkg-*' -Force -ErrorAction SilentlyContinue)
    if ($leftTemp.Count -gt 0) { throw "$($leftTemp.Count) stillroot-pkg-* folders are left in %TEMP%" }
    $unzipLines.Add('the three %TEMP%\stillroot-pkg-* folders were deleted; none is left')

    Write-Step 'Package: SHA256SUMS.txt'
    $sums = Write-Sums
    Test-FileLeaks $SumsFile $terms
    $sums | ForEach-Object { Write-Host "    $_" }

    Write-Step 'Package: machine state'
    $machineState = Get-MachineState

    $minutes = ((Get-Date) - $packageStart).TotalMinutes
    $script:Summary.Add(('Package stage ({0:N1} min):' -f $minutes))
    $script:Summary.Add('  P1. no local paths: DebugType=none and PathMap Root=/_/ for every project (app\Directory.Build.props); no .pdb in either publish folder or any zip; the 3 Stillroot assemblies in each binary zip have no CodeView or embedded PDB entry')
    $script:Summary.Add("  P2. publish folders unchanged since publish: win-x64 $($publishCounts['win-x64']) files, win-arm64 $($publishCounts['win-arm64']) files match publish\<rid>.files.sha256; no logs, WebView2 data, fixtures or pass files")
    foreach ($line in $zipLines) { $script:Summary.Add("  P3. $line") }
    $script:Summary.Add("  P4. name scan, every entry uncompressed, ASCII and UTF-16LE (both byte alignments); $termLine")
    foreach ($line in $scanLines) { $script:Summary.Add("      $line") }
    $script:Summary.Add("      allowed host-name hits ($($allowedLines.Count); file, spelling, encoding and hit count, SHA256 = pinned original):")
    foreach ($line in $allowedLines) { $script:Summary.Add("        $line") }
    foreach ($line in $unzipLines) { $script:Summary.Add("  P5. $line") }
    $script:Summary.Add("  P6. Mole source: $($mole.Name) ($($mole.Size) bytes) from https://github.com/tw93/Mole/archive/refs/tags/$MoleTag.zip, zip comment = commit $($mole.Commit), SHA256 $($mole.Sha256) = engine\source\$($mole.Name).sha256; in both binary zips at $($mole.Entry); THIRD-PARTY-NOTICES.txt names Mole 1.47.0, GPL-3.0, tag, commit and source URL, xterm.js 6.0.0, addon-fit 0.11.0, .NET $DotnetRuntimeVersion, Windows App SDK 2.7.0, CsWinRT 2.2.0, WebView2 1.0.3719.77 with their licences")
    $script:Summary.Add("  P8. LICENSE (app\LICENSE, SHA256 $((Get-FileHash -Algorithm SHA256 -LiteralPath $LicenseFile).Hash.ToLowerInvariant())) at the root of all 3 zips; owner phrases masked before the user-name checks: $($script:OwnerMasked) in this run (only '$($script:Owner.Copyright)', '$($script:Owner.MadeBy)' and the other Get-Owner phrases; any other user-name hit fails)")
    $script:Summary.Add("  P7. SHA256SUMS.txt: $($sums.Count) files (every other file in dist), read back and re-checked")
    foreach ($line in $sums) { $script:Summary.Add("      $line") }
    $script:Summary.Add("  $machineState")
    return $terms
}

function Write-BuildOk($terms) {
    $stamp = Get-Date -Format 'yyyy-MM-dd HH:mm:ss zzz'
    $shell = Get-Process -Id $PID
    $text = New-Object System.Text.StringBuilder
    [void]$text.AppendLine("Stillroot for Windows $(Get-AppVersion) - build.ps1 -Stage all - $stamp")
    [void]$text.AppendLine('RESULT: PASS (every check below passed in this one run; any failure writes no BUILD-OK.txt)')
    [void]$text.AppendLine(('run: powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage all, in its own PowerShell process (pid {0}, started {1:HH:mm:ss}); build variables the calling shell had set: {2}' -f $PID, $shell.StartTime, $(if ($InheritedVariables.Count) { $InheritedVariables -join ', ' } else { 'none' })))
    [void]$text.AppendLine(('took {0:N1} min; logs in app\bin\logs' -f ((Get-Date) - $BuildStart).TotalMinutes))
    [void]$text.AppendLine('')
    foreach ($line in $script:Summary) { [void]$text.AppendLine($line) }
    [void]$text.AppendLine('')
    [void]$text.AppendLine('Never run: a real clean, optimize, uninstall, purge or installer. Only previews, --dry-run runs (Mole got only the picker key Q), safe-mode refusals and selftests.')
    [IO.File]::WriteAllText($BuildOkFile, (Protect-Text $text.ToString()), (New-Object Text.UTF8Encoding $false))
    try { Test-FileLeaks $BuildOkFile $terms }
    catch { Remove-Item -LiteralPath $BuildOkFile -Force; throw }
    Write-Step "Wrote $BuildOkFile"
}

# Any run starts without BUILD-OK.txt: only a -Stage all that passed every check writes it again.
Remove-Item -LiteralPath $BuildOkFile -ErrorAction SilentlyContinue
if ($Stage -ne 'package') { Remove-Item -LiteralPath $OkFile, $IntegrationFile -ErrorAction SilentlyContinue }
try {
    switch ($Stage) {
        'app' { Invoke-AppStage }
        'package' { [void](Invoke-PackageStage) }
        'all' {
            Invoke-AppStage
            $terms = Invoke-PackageStage
            Write-BuildOk $terms
        }
    }
    exit 0
}
catch {
    Write-Host "BUILD FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Remove-Item -LiteralPath $BuildOkFile -ErrorAction SilentlyContinue
    if ($Stage -ne 'package' -and -not $script:AppPassed) { Remove-Item -LiteralPath $OkFile, $IntegrationFile -ErrorAction SilentlyContinue }
    exit 1
}
finally {
    foreach ($dir in @($script:TempDirs)) { Remove-Item -LiteralPath $dir -Recurse -Force -ErrorAction SilentlyContinue }
}
