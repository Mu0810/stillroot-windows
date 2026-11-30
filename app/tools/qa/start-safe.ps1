<#
.SYNOPSIS
  Starts the published x64 Stillroot in safe mode for a tester and waits until its window shows the SAFE MODE badge.
.DESCRIPTION
  Sets STILLROOT_SAFE=1 (this process and the app only), clears STILLROOT_ENGINE_DIR so the app uses its own
  engine\mole, starts app\publish\win-x64\Stillroot.exe and finds the badge (AutomationId SafeModeBadge) with UI
  Automation: no keys, no mouse. In safe mode every real clean, optimize, uninstall, purge and installer run is
  refused and logged to %LOCALAPPDATA%\Stillroot\safe-mode.log, and every Mole child runs with MOLE_DRY_RUN=1.
  If the badge does not show within the timeout, the app is closed again: it may not be in safe mode.
  Exit 0 badge seen (the app keeps running), 1 no badge (app stopped), 2 no published app.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\start-safe.ps1
#>
[CmdletBinding()]
param(
    # Default: app\publish\win-x64\Stillroot.exe next to this kit (set below: Windows PowerShell has no
    # $PSScriptRoot inside param defaults).
    [string]$Exe,
    [int]$TimeoutSec = 120
)
$ErrorActionPreference = 'Stop'
if (-not $Exe) { $Exe = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'publish\win-x64\Stillroot.exe' }

if (-not (Test-Path -LiteralPath $Exe)) {
    Write-Host "start-safe: no published app at $Exe (run app\build.ps1 -Stage app first)"
    exit 2
}

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$A = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]

$env:STILLROOT_SAFE = '1'
Remove-Item Env:STILLROOT_ENGINE_DIR -ErrorAction SilentlyContinue
$process = Start-Process -FilePath $Exe -PassThru
$null = $process.Handle
Write-Host "start-safe: started $Exe (pid $($process.Id)) with STILLROOT_SAFE=1"

$byProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id)
$byBadge = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, 'SafeModeBadge')
$deadline = (Get-Date).AddSeconds($TimeoutSec)
$badge = $null
while (-not $badge -and (Get-Date) -lt $deadline) {
    if ($process.HasExited) {
        Write-Host ('start-safe: FAIL: the app exited (code 0x{0:X8}) before the badge showed' -f $process.ExitCode)
        exit 1
    }
    $window = $A::RootElement.FindFirst($Scope::Children, $byProcess)
    if ($window) { $badge = $window.FindFirst($Scope::Descendants, $byBadge) }
    if (-not $badge) { Start-Sleep -Milliseconds 500 }
}

if (-not $badge) {
    Write-Host "start-safe: FAIL: no SAFE MODE badge within $TimeoutSec s; stopping the app, which may not be in safe mode"
    Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
    exit 1
}

Write-Host "start-safe: SAFE MODE badge shown ('$($badge.Current.Name)'); Stillroot runs in safe mode (pid $($process.Id))"
exit 0
