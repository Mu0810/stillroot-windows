#Requires -Version 5.1
# Builds Stillroot.Console and its harness (Release x64) from app\src, runs the five ConsoleView checks, and writes
# app\bin\console\CONSOLE-OK.txt only when every check passes.
#   powershell -NoProfile -ExecutionPolicy Bypass -File <Root>\app\src\Stillroot.Console.Harness\run-harness.ps1
# Exit 0: all passed, CONSOLE-OK.txt written. 1: a check failed or the harness timed out. 2: build or setup failed.
# Writes under app\bin\console (CONSOLE-OK.txt, logs, .webview2-data) and the projects' bin and obj, plus the
# NuGet/dotnet caches under Root\.tools.
param([int]$TimeoutSec = 900)
$ErrorActionPreference = 'Stop'

$harness = $PSScriptRoot                                   # app\src\Stillroot.Console.Harness
$src = Split-Path -Parent $harness                         # app\src
$app = Split-Path -Parent $src                             # app
$library = Join-Path $src 'Stillroot.Console'
. (Join-Path $app 'tools\dotnet-env.ps1')                  # SPIKE.md shell setup, process only; sets $StillrootRoot and $Dotnet
$root = $StillrootRoot
$out = Join-Path $app 'bin\console'
$okFile = Join-Path $out 'CONSOLE-OK.txt'
$logs = Join-Path $out 'logs'
$mole = Join-Path $root 'engine\mole\mo.exe'

function Fail([string]$why, [int]$code = 1) {
    Write-Host "run-harness: FAIL: $why"
    exit $code
}

# A bar file from an earlier run never survives this one.
if (Test-Path -LiteralPath $okFile) { Remove-Item -LiteralPath $okFile -Force }
if (Test-Path -LiteralPath $logs) { Remove-Item -LiteralPath $logs -Recurse -Force }
New-Item -ItemType Directory -Force $logs | Out-Null

if (-not (Test-Path -LiteralPath $Dotnet)) { Fail "no .NET SDK at Root\.tools\dotnet (see spike\SPIKE.md)" 2 }
if (-not (Test-Path -LiteralPath $mole)) { Fail "no engine at Root\engine\mole\mo.exe (run engine\fetch-engine.ps1)" 2 }
$xtermPkg = Join-Path $library 'ConsoleWeb\vendor\xterm\package.json'
$fitPkg = Join-Path $library 'ConsoleWeb\vendor\addon-fit\package.json'
if (-not ((Test-Path -LiteralPath $xtermPkg) -and (Test-Path -LiteralPath $fitPkg))) { Fail "xterm.js missing (run app\src\Stillroot.Console\fetch-xterm.ps1)" 2 }

# Build both projects. Native stderr must not stop the script, so relax the error preference here.
foreach ($proj in @((Join-Path $library 'Stillroot.Console.csproj'), (Join-Path $harness 'Stillroot.Console.Harness.csproj'))) {
    $name = [IO.Path]::GetFileNameWithoutExtension($proj)
    $log = Join-Path $logs "build-$name.log"
    Write-Host "run-harness: building $name (Release x64)"
    $ErrorActionPreference = 'Continue'
    & $Dotnet build $proj -c Release -p:Platform=x64 -r win-x64 -nologo -v:minimal --disable-build-servers 2>&1 |
        Out-File -FilePath $log -Encoding utf8
    $buildExit = $LASTEXITCODE
    $ErrorActionPreference = 'Stop'
    if ($buildExit -ne 0) {
        Get-Content -LiteralPath $log -Tail 20 | Write-Host
        Fail "build of $name failed (exit $buildExit), see $log" 2
    }
}

$outDir = Join-Path $harness 'bin\x64\Release\net10.0-windows10.0.19041.0\win-x64'
$exe = Join-Path $outDir 'Stillroot.Console.Harness.exe'
$dll = Join-Path $outDir 'Stillroot.Console.dll'
if (-not ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $dll))) { Fail "build output missing in $outDir" 2 }
# The harness must load the library built from app\src, not a copy from anywhere else.
$builtLibrary = Join-Path $library 'bin\x64\Release\net10.0-windows10.0.19041.0\win-x64\Stillroot.Console.dll'
if ((Test-Path -LiteralPath $builtLibrary) -and ((Get-FileHash -LiteralPath $builtLibrary).Hash -ne (Get-FileHash -LiteralPath $dll).Hash)) {
    Fail "the harness folder holds a Stillroot.Console.dll that differs from the one built in $library" 2
}

# Run the checks. The harness shows its window without activating it and exits by itself.
$result = Join-Path $logs 'harness-result.json'
$webData = Join-Path $out '.webview2-data'
$psi = New-Object System.Diagnostics.ProcessStartInfo
$psi.FileName = $exe
$psi.Arguments = '--selftest "{0}" --mole "{1}" --webview2-data "{2}"' -f $result, $mole, $webData
$psi.UseShellExecute = $false
$psi.WorkingDirectory = $outDir
Write-Host "run-harness: running the checks (up to $TimeoutSec s)"
$started = Get-Date
$p = [System.Diagnostics.Process]::Start($psi)
if (-not $p.WaitForExit($TimeoutSec * 1000)) {
    & "$env:SystemRoot\System32\taskkill.exe" /PID $p.Id /T /F | Out-Null
    Fail "the harness did not finish within $TimeoutSec s"
}
$harnessExit = $p.ExitCode
$seconds = [int]((Get-Date) - $started).TotalSeconds

if (-not (Test-Path -LiteralPath $result)) { Fail "the harness wrote no result (exit $harnessExit)" }
$r = Get-Content -LiteralPath $result -Raw -Encoding UTF8 | ConvertFrom-Json
$lines = @()
foreach ($c in @($r.checks)) {
    $lines += ('{0,-17} {1}  {2}' -f $c.name, $(if ($c.pass) { 'PASS' } else { 'FAIL' }), $c.detail)
}
$lines | Write-Host
if ($r.error) { Write-Host "harness error: $($r.error)" }

$expected = @('deny', 'version', 'uninstall-picker', 'resize', 'kill')
$names = @($r.checks | ForEach-Object { $_.name })
$failed = @($r.checks | Where-Object { -not $_.pass })
$sameChecks = ($names.Count -eq $expected.Count) -and ($null -eq (Compare-Object $expected $names -SyncWindow 0))
if ($harnessExit -ne 0 -or -not $r.allPass -or -not $sameChecks -or $failed.Count -gt 0) {
    Fail "not every check passed (harness exit $harnessExit); see $result"
}

$xterm = Get-Content -LiteralPath $xtermPkg -Raw | ConvertFrom-Json
$fit = Get-Content -LiteralPath $fitPkg -Raw | ConvertFrom-Json
$hash = (Get-FileHash -LiteralPath $dll -Algorithm SHA256).Hash
$moleVersion = (Get-Content -LiteralPath (Join-Path $root 'engine\mole\VERSION') -Raw).Trim()
$os = [Environment]::OSVersion.Version.ToString()

$ok = @(
    'Stillroot.Console harness: ALL 5 CHECKS PASSED'
    "Date: $((Get-Date).ToString('yyyy-MM-ddTHH:mm:sszzz')) ($seconds s)"
    "OS: Windows $os x64; window: $($r.window); terminal $($r.terminal)"
    "xterm.js: $($xterm.name) $($xterm.version) + $($fit.name) $($fit.version) (MIT, registry.npmjs.org, sha512 checked by fetch-xterm.ps1)"
    "Library: Stillroot.Console.dll SHA256 $hash (app\src\Stillroot.Console.Harness\bin\x64\Release\net10.0-windows10.0.19041.0\win-x64, built from app\src\Stillroot.Console)"
    "Engine: Root\engine\mole\mo.exe $moleVersion"
    ''
    'Checks:'
) + $lines
Set-Content -LiteralPath $okFile -Value $ok -Encoding UTF8
Write-Host "run-harness: PASS, wrote $okFile"
exit 0
