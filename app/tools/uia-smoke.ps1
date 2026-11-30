<#
.SYNOPSIS
  UI Automation smoke test for Stillroot (safe mode): every page with one live value each, the safe-mode refusals of
  the real clean, uninstall, purge and installer, and Mole's three pickers as console dry runs, each closed with Q.
.DESCRIPTION
  Patterns only (SelectionItem / Invoke / Window.Close) and no mouse input. Every search is scoped to this process's
  own window. Mole's picker key Q always takes one app-local path, whatever window is in the foreground: the smoke
  finds the xterm WebView2 native child (its unique Chrome_RenderWidgetHostHWND descendant, or the UIA pane's
  Chrome_WidgetWin_0 when WebView2 exposes no renderer HWND), proves IsChild(Stillroot, target), GA_ROOT = Stillroot,
  the render-window class and that the target's PID is Stillroot.exe or one of its own descendant processes, logs
  that proof, and only then posts WM_KEYDOWN, WM_CHAR and WM_KEYUP to that exact HWND. A failed proof sends nothing
  and fails the step. No global or shell-wide keyboard input, no foreground or focus change, and no message to any
  other root window (build.ps1 scans this file for the global input APIs). The app itself never sends a key to Mole. Mole never sees y.
  -WithFixtures: tools\qa\fixtures.ps1 -Create ran first, so the Purge and Installer previews and the purge and
  installer pickers must show at least one item.
  A failed attempt logs the app's exit code and any Application Error, Windows Error Reporting or .NET Runtime event
  for Stillroot.exe since that attempt started. An attempt in which the app process vanished fails the run: no retry.
  Only a UIA timing miss with the app still alive gets one more attempt, and the log names it and its reason.
  Exit 0 when every step passed, 1 otherwise. The log is written either way.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Exe,
    [Parameter(Mandatory)][string]$Log,
    [switch]$WithFixtures,
    # UI Automation dump (rebrand round): every element's AutomationId, control type and Name on each page and confirm
    # dialog, one tab-separated line each; the console terminal's own content (Mole's captured output) is left out.
    [string]$Dump,
    # Console: only the window, the badge and the Console page steps (a quick rerun; build.ps1 always runs All).
    [ValidateSet('All', 'Console')][string]$Steps = 'All'
)
$ErrorActionPreference = 'Stop'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;
public static class StillrootSmokeWindows {
    public delegate bool EnumWindowsProc(IntPtr window, IntPtr state);
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr state);
    [DllImport("user32.dll")] public static extern bool IsChild(IntPtr parent, IntPtr window);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] public static extern uint MapVirtualKey(uint code, uint mapType);
    [DllImport("user32.dll", SetLastError = true)] public static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    public static IntPtr[] ChildWindows(IntPtr parent) {
        List<IntPtr> windows = new List<IntPtr>();
        EnumChildWindows(parent, delegate(IntPtr window, IntPtr state) { windows.Add(window); return true; }, IntPtr.Zero);
        return windows.ToArray();
    }
}
'@
$A = [System.Windows.Automation.AutomationElement]
$Scope = [System.Windows.Automation.TreeScope]
$lines = New-Object System.Collections.Generic.List[string]
function Note([string]$text) {
    $line = '{0:HH:mm:ss} {1}' -f (Get-Date), $text
    $lines.Add($line)
    Write-Host $line
}
function Save-Log { [IO.File]::WriteAllLines($Log, $lines) }

$dumpLines = New-Object System.Collections.Generic.List[string]
# Every element under the Stillroot window now, except what is inside a ConsoleView (AutomationId *Terminal): that is
# Mole's captured console output, excluded from the brand scan, never rewritten.
function Add-Dump([string]$where) {
    if (-not $Dump) { return }
    $all = $script:window.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)
    $skip = @{}
    foreach ($element in $all) {
        if ($element.Current.AutomationId -like '*Terminal') {
            foreach ($inner in $element.FindAll($Scope::Descendants, [System.Windows.Automation.Condition]::TrueCondition)) { $skip[($inner.GetRuntimeId() -join '.')] = $true }
        }
    }
    $count = 0
    foreach ($element in $all) {
        if ($skip.ContainsKey(($element.GetRuntimeId() -join '.'))) { continue }
        $current = $element.Current
        $name = ($current.Name -replace '[\t\r\n]+', ' ')
        $dumpLines.Add("$where`t$($current.AutomationId)`t$($current.ControlType.ProgrammaticName -replace '^ControlType\.', '')`t$name")
        $count++
    }
    Note "dump ${where}: $count elements ($($skip.Count) console terminal elements left out)"
}

$env:STILLROOT_SAFE = '1'
Remove-Item Env:STILLROOT_ENGINE_DIR -ErrorAction SilentlyContinue
$process = $null
$started = Get-Date
$window = $null

# A wait that ran out of time while the app was alive: the only failure that may be retried.
function Fail-Timing([string]$message) { throw "TIMING: $message" }

function Find-Element([string]$id, [int]$seconds = 30) {
    $condition = New-Object System.Windows.Automation.PropertyCondition($A::AutomationIdProperty, $id)
    $deadline = (Get-Date).AddSeconds($seconds)
    do {
        if ($script:process.HasExited) { throw ("the app exited (code 0x{0:X8}) while looking for '{1}'" -f $script:process.ExitCode, $id) }
        $element = $script:window.FindFirst($Scope::Descendants, $condition)
        if ($element) { return $element }
        Start-Sleep -Milliseconds 400
    } while ((Get-Date) -lt $deadline)
    Fail-Timing "element '$id' not found within $seconds s"
}

function Wait-Text([string]$id, [string]$pattern, [int]$seconds) {
    $deadline = (Get-Date).AddSeconds($seconds)
    $last = ''
    $problem = ''
    do {
        if ($process.HasExited) { throw ("the app exited (code 0x{0:X8}) while waiting for '{1}' (last: '{2}')" -f $process.ExitCode, $id, $last) }
        try {
            $element = Find-Element $id 5
            $last = $element.Current.Name
            $problem = ''
            if ($last -match $pattern) { return $last }
        }
        catch {
            if ($process.HasExited) { throw }
            # Not there yet (page still loading) or the element was replaced: keep waiting until the deadline.
            $problem = $_.Exception.Message
        }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    Fail-Timing "'$id' never matched /$pattern/ within $seconds s (last: '$last'$(if ($problem) { "; last UIA error: $problem" }))"
}

function Select-Item([string]$id) {
    $item = Find-Element $id 30
    # The navigation stays disabled until the engine check has passed.
    $deadline = (Get-Date).AddSeconds(90)
    while (-not $item.Current.IsEnabled -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 400 }
    if (-not $item.Current.IsEnabled) { Fail-Timing "item '$id' stayed disabled (engine check failed?)" }
    $pattern = $null
    if ($item.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$pattern)) { $pattern.Select(); return 'SelectionItem.Select' }
    if ($item.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$pattern)) { $pattern.Invoke(); return 'Invoke' }
    throw "item '$id' has neither SelectionItem nor Invoke"
}

function Invoke-Button([string]$id, [int]$seconds = 60) {
    $button = Find-Element $id 30
    $deadline = (Get-Date).AddSeconds($seconds)
    while (-not $button.Current.IsEnabled -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 400 }
    if (-not $button.Current.IsEnabled) { Fail-Timing "button '$id' stayed disabled for $seconds s" }
    ($button.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
}

# Confirms a real run in its dialog only while the SAFE MODE badge shows, so the policy refuses it; then waits for
# the refusal line on the page. Without the badge the dialog is cancelled and the smoke fails.
function Confirm-Refusal([string]$name, [string]$runButton, [string]$detailId, [string]$argv) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Find-Element 'SafeModeBadge' 10 | Out-Null
    Invoke-Button $runButton
    $primary = Find-Element 'PrimaryButton' 30
    $close = Find-Element 'CloseButton' 10
    try { Find-Element 'SafeModeBadge' 10 | Out-Null }
    catch {
        ($close.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
        throw 'safe mode is not on: the confirm dialog was cancelled'
    }
    Add-Dump "$name confirm dialog"
    ($primary.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke()
    $line = Wait-Text $detailId ('refused in safe mode: ' + [regex]::Escape($argv) + ' \(') 60
    Note ("PASS safe-mode refusal on the {0} page: Invoke {1} + dialog PrimaryButton; {2} = '{3}' ({4:0.0} s)" -f $name, $runButton, $detailId, $line, $clock.Elapsed.TotalSeconds)
}

# Stillroot.exe and every process below it (its WebView2 msedgewebview2.exe tree, Mole's console children):
# pid -> image name. A target HWND must belong to one of these.
function Get-AppProcessTree {
    $all = @(Get-CimInstance Win32_Process -Property ProcessId, ParentProcessId, Name)
    $tree = @{ [uint32]$script:process.Id = 'Stillroot.exe' }
    do {
        $added = 0
        foreach ($p in $all) {
            if ($tree.ContainsKey([uint32]$p.ParentProcessId) -and -not $tree.ContainsKey([uint32]$p.ProcessId)) {
                $tree[[uint32]$p.ProcessId] = $p.Name
                $added++
            }
        }
    } while ($added -gt 0)
    return $tree
}

function Get-WindowClass([IntPtr]$hwnd) {
    $class = New-Object System.Text.StringBuilder 256
    [void][StillrootSmokeWindows]::GetClassName($hwnd, $class, $class.Capacity)
    return $class.ToString()
}

function Get-WindowPid([IntPtr]$hwnd) {
    [uint32]$owner = 0
    [void][StillrootSmokeWindows]::GetWindowThreadProcessId($hwnd, [ref]$owner)
    return $owner
}

function Format-Hwnd([IntPtr]$hwnd) { return ('0x{0:X}' -f $hwnd.ToInt64()) }

# Finds the xterm page's native WebView2 HWND. Prefer its Chrome_RenderWidgetHostHWND descendant. Windowed
# WebView2 on this PC exposes only the UIA pane itself as Chrome_WidgetWin_0; that exact pane HWND is the fallback.
# Ambiguity sends nothing.
function Find-ConsoleRenderHwnd([IntPtr]$top, $pane) {
    $paneHwnd = [IntPtr]$pane.Current.NativeWindowHandle
    $renderers = New-Object System.Collections.Generic.List[object]
    $chrome = New-Object System.Collections.Generic.List[string]
    foreach ($child in [StillrootSmokeWindows]::ChildWindows($top)) {
        $class = Get-WindowClass $child
        if ($class.StartsWith('Chrome_', [StringComparison]::Ordinal)) {
            $childPid = Get-WindowPid $child
            $chrome.Add("$(Format-Hwnd $child) '$class' pid $childPid")
        }
        if ($class -cne 'Chrome_RenderWidgetHostHWND') { continue }
        $underPane = $paneHwnd -eq [IntPtr]::Zero -or $child -eq $paneHwnd -or [StillrootSmokeWindows]::IsChild($paneHwnd, $child)
        if ($underPane) { $renderers.Add([pscustomobject]@{ Hwnd = $child; Class = $class; Pid = (Get-WindowPid $child) }) }
    }
    if ($renderers.Count -eq 1) { return $renderers[0] }
    $paneClass = if ($paneHwnd -ne [IntPtr]::Zero) { Get-WindowClass $paneHwnd } else { '' }
    if ($renderers.Count -eq 0 -and $paneClass -ceq 'Chrome_WidgetWin_0' -and [StillrootSmokeWindows]::IsChild($top, $paneHwnd)) {
        return [pscustomobject]@{ Hwnd = $paneHwnd; Class = $paneClass; Pid = (Get-WindowPid $paneHwnd) }
    }
    throw "expected one xterm WebView2 HWND below the Console pane $(Format-Hwnd $paneHwnd), found $($renderers.Count) renderer HWNDs and pane class '$paneClass'; no message sent; Chrome descendants: $(if ($chrome.Count) { $chrome -join '; ' } else { 'none' })"
}

# Sends Mole's picker Q (WM_KEYDOWN, WM_CHAR, WM_KEYUP) to the proved xterm WebView2 descendant of the Stillroot
# window, and to nothing else. Same path every time, whatever owns the foreground; no global input fallback.
function Send-ConsoleKey([string]$terminalId) {
    $terminal = Find-Element $terminalId 10
    $paneCondition = New-Object System.Windows.Automation.AndCondition(
        (New-Object System.Windows.Automation.PropertyCondition($A::ControlTypeProperty, [System.Windows.Automation.ControlType]::Pane)),
        (New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $script:process.Id)))
    $pane = $terminal.FindFirst($Scope::Children, $paneCondition)
    if (-not $pane) { throw "the console '$terminalId' has no WebView2 pane; no message sent" }

    $top = [IntPtr]$script:window.Current.NativeWindowHandle
    if ($top -eq [IntPtr]::Zero) { throw 'the Stillroot window has no native handle; no message sent' }
    $topPid = Get-WindowPid $top
    $target = Find-ConsoleRenderHwnd $top $pane
    # Required proof immediately before the messages: child of Stillroot, GA_ROOT is Stillroot, exact render class,
    # and the HWND's owner is Stillroot.exe or one of its own descendant processes. Any miss sends nothing.
    $isChild = [StillrootSmokeWindows]::IsChild($top, $target.Hwnd)
    $root = [StillrootSmokeWindows]::GetAncestor($target.Hwnd, 2)   # GA_ROOT
    $sameRoot = $root -eq $top
    $classNow = Get-WindowClass $target.Hwnd
    $validClass = $classNow -ceq 'Chrome_RenderWidgetHostHWND' -or $classNow -ceq 'Chrome_WidgetWin_0'
    $pidNow = Get-WindowPid $target.Hwnd
    $tree = Get-AppProcessTree
    $owner = if ($tree.ContainsKey([uint32]$pidNow)) { $tree[[uint32]$pidNow] } else { 'outside Stillroot' }
    $pidOk = $topPid -eq [uint32]$script:process.Id -and $pidNow -eq $target.Pid -and $tree.ContainsKey([uint32]$pidNow) -and
        $owner -notmatch '^(explorer|ShellHost|ShellExperienceHost|StartMenuExperienceHost)\.exe$'
    Note "app-local target: $(Format-Hwnd $target.Hwnd) class '$classNow' (render class $validClass) pid $pidNow ($owner, in Stillroot process tree $pidOk); Stillroot root $(Format-Hwnd $top) pid $topPid; IsChild $isChild; GetAncestor(GA_ROOT) $(Format-Hwnd $root), equals Stillroot $sameRoot"
    if (-not $isChild -or -not $sameRoot -or -not $validClass -or -not $pidOk) {
        throw 'the xterm WebView2 target failed its child/root/class/PID proof; no message sent'
    }

    $scan = [StillrootSmokeWindows]::MapVirtualKey(0x51, 0)   # VK_Q -> scan code
    if ($scan -eq 0) { throw 'MapVirtualKey(VK_Q) returned 0; no message sent' }
    $downBits = [long]1 + ([long]$scan * 0x10000)             # repeat 1, scan; previous 0, transition 0
    $upBits = $downBits + 0xC0000000L                         # previous 1, transition 1
    $down = [StillrootSmokeWindows]::PostMessage($target.Hwnd, 0x0100, [IntPtr]::new(0x51), [IntPtr]::new($downBits))
    $downError = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    $char = [StillrootSmokeWindows]::PostMessage($target.Hwnd, 0x0102, [IntPtr]::new(0x71), [IntPtr]::new($downBits))
    $charError = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    $up = [StillrootSmokeWindows]::PostMessage($target.Hwnd, 0x0101, [IntPtr]::new(0x51), [IntPtr]::new($upBits))
    $upError = [Runtime.InteropServices.Marshal]::GetLastWin32Error()
    Note ("app-local Q messages to {0}: WM_KEYDOWN VK_Q scan 0x{1:X} lParam 0x{2:X8} -> {3} (error {4}); WM_CHAR 'q' lParam 0x{2:X8} -> {5} (error {6}); WM_KEYUP VK_Q lParam 0x{7:X8} -> {8} (error {9})" -f (Format-Hwnd $target.Hwnd), $scan, $downBits, $down, $downError, $char, $charError, $upBits, $up, $upError)
    if (-not $down -or -not $char -or -not $up) { throw 'one or more app-local Q messages failed to post' }
    return "PostMessage Q to proved xterm child $(Format-Hwnd $target.Hwnd) (WM_KEYDOWN, WM_CHAR, WM_KEYUP)"
}

# One console dry run on the Console page: start it, see Mole's picker (or, without fixtures, that Mole found
# nothing), press Q in the terminal like a user, see Mole's own "nothing selected" line and exit 0.
function Test-ConsolePicker([string]$job, [string]$title, [string]$noun, [string]$nothingSelected, [bool]$mustHaveItems) {
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Invoke-Button ("Console{0}Button" -f $job)
    # Without fixtures this PC may have nothing to offer: Mole then ends by itself (exit 0) without a picker.
    $any = '^Picker open: ' + [regex]::Escape($title) + ', |^Ended \(exit 0\): '
    if ($mustHaveItems) { $any = '^Picker open: ' + [regex]::Escape($title) + ', [1-9][\d,]* ' + $noun }
    $state = Wait-Text 'ConsoleStateText' $any 240
    if ($state -match '^Ended') {
        Note ("PASS Console page {0} picker (dry run): Mole found nothing to offer; ConsoleStateText = '{1}' ({2:0.0} s)" -f $job, $state, $clock.Elapsed.TotalSeconds)
        return
    }
    $how = Send-ConsoleKey 'ConsoleTerminal'
    $end = Wait-Text 'ConsoleStateText' ('^Ended \(exit 0\): ' + [regex]::Escape($nothingSelected)) 60
    Note ("PASS Console page {0} picker (dry run): '{1}', {2}, then '{3}' ({4:0.0} s)" -f $job, $state, $how, $end, $clock.Elapsed.TotalSeconds)
}

$purgePattern = 'artifacts|Potential space|Skipped|search paths'
$installerPattern = 'installer files|Recycle Bin|Skipped|Nothing was removed'
if ($WithFixtures) {
    # fixtures.ps1 made one project with node_modules and one old .msi: both previews must find them.
    $purgePattern = '^Potential space: .+ \| Items: [1-9]'
    $installerPattern = '^Would move to Recycle Bin: .+ \| Items: [1-9]'
}
$pages = @(
    @{ Name = 'Dashboard'; Nav = 'Nav_Dashboard'; Id = 'HealthScoreValue'; Pattern = '^\d{1,3}$'; Wait = 120 },
    @{ Name = 'Analyze'; Nav = 'Nav_Analyze'; Id = 'AnalyzeSummaryText'; Pattern = '^\d[\d,.]* items? '; Wait = 200 },
    @{ Name = 'History'; Nav = 'Nav_History'; Id = 'HistorySummaryText'; Pattern = '^\d[\d,.]* sessions? '; Wait = 60 },
    @{ Name = 'Uninstall'; Nav = 'Nav_Uninstall'; Id = 'AppCountText'; Pattern = '^\d[\d,.]* apps? '; Wait = 200 },
    @{ Name = 'Clean'; Nav = 'Nav_Clean'; Invoke = 'CleanPreviewButton'; Id = 'CleanSummaryText'; Pattern = 'Potential space|reclaimable|Tool caches'; Wait = 330 },
    @{ Name = 'Optimize'; Nav = 'Nav_Optimize'; Invoke = 'OptimizePreviewButton'; Id = 'OptimizeSummaryText'; Pattern = '^Would apply \d+'; Wait = 330 },
    @{ Name = 'Purge'; Nav = 'Nav_Purge'; Invoke = 'PurgePreviewButton'; Id = 'PurgeSummaryText'; Pattern = $purgePattern; Wait = 330 },
    @{ Name = 'Installer'; Nav = 'Nav_Installer'; Invoke = 'InstallerPreviewButton'; Id = 'InstallerSummaryText'; Pattern = $installerPattern; Wait = 330 },
    @{ Name = 'Settings'; Nav = 'Nav_Settings'; Id = 'EngineVersionText'; Pattern = '^1\.47\.0$'; Wait = 60 }
)

function Invoke-Smoke {
    $script:process = Start-Process -FilePath $Exe -PassThru
    $null = $script:process.Handle   # keep a handle so ExitCode is readable after exit
    $script:started = Get-Date
    $script:window = $null
    $byProcess = New-Object System.Windows.Automation.PropertyCondition($A::ProcessIdProperty, $process.Id)
    $deadline = (Get-Date).AddSeconds(120)
    while (-not $script:window -and (Get-Date) -lt $deadline) {
        if ($script:process.HasExited) { throw ("the app exited (code 0x{0:X8}) before its window appeared" -f $script:process.ExitCode) }
        $script:window = $A::RootElement.FindFirst($Scope::Children, $byProcess)
        if (-not $script:window) { Start-Sleep -Milliseconds 500 }
    }
    if (-not $script:window) { Fail-Timing 'the Stillroot window did not appear within 120 s' }
    Note ("window '{0}' (pid {1}) after {2:0.0} s" -f $script:window.Current.Name, $process.Id, ((Get-Date) - $script:started).TotalSeconds)

    $badge = Find-Element 'SafeModeBadge' 60
    Note "safe-mode badge: '$($badge.Current.Name)'"

    if ($Steps -eq 'All') { Invoke-PageSteps }
    Invoke-ConsoleSteps

    $windowPattern = $script:window.GetCurrentPattern([System.Windows.Automation.WindowPattern]::Pattern)
    $windowPattern.Close()
    if (-not $process.WaitForExit(30000)) { throw 'the window closed but the process did not exit within 30 s' }
    Note "closed with WindowPattern.Close, exit code $($process.ExitCode)"
    if ($process.ExitCode -ne 0) { throw ("the app exited with code 0x{0:X8} after WindowPattern.Close" -f $process.ExitCode) }
}

# Every page with one live value, then the safe-mode refusals of the real clean, uninstall, purge and installer.
function Invoke-PageSteps {
    foreach ($page in $pages) {
        $clock = [Diagnostics.Stopwatch]::StartNew()
        $how = Select-Item $page.Nav
        if ($page.ContainsKey('Invoke')) { Invoke-Button $page.Invoke }
        $value = Wait-Text $page.Id $page.Pattern $page.Wait
        $action = if ($page.ContainsKey('Invoke')) { " + Invoke $($page.Invoke)" } else { '' }
        Note ("PASS {0}: {1}{2}; {3} = '{4}' ({5:0.0} s)" -f $page.Name, $how, $action, $page.Id, $value, $clock.Elapsed.TotalSeconds)
        Add-Dump $page.Name
    }

    # The real clean: Clean now, confirm, and the policy refuses before anything starts.
    Select-Item 'Nav_Clean' | Out-Null
    $run = Find-Element 'CleanRunButton' 10
    if (-not $run.Current.IsEnabled) {
        if ((Find-Element 'CleanSummaryText' 5).Current.Name -match 'Potential space') { throw 'Clean now stayed disabled after a preview that found space to free' }
        Note 'SKIP safe-mode refusal on the Clean page: the preview found nothing to clean, so Clean now is off'
    }
    else {
        Confirm-Refusal 'Clean' 'CleanRunButton' 'CleanSummaryDetail' 'mo.exe clean'
    }

    # The real uninstall: pick the first app, preview it, confirm, and safe mode refuses the console start.
    Select-Item 'Nav_Uninstall' | Out-Null
    Wait-Text 'AppCountText' '^\d[\d,.]* apps? ' 200 | Out-Null
    Select-Item 'UninstallApp_0' | Out-Null
    Invoke-Button 'UninstallPreviewButton'
    Wait-Text 'UninstallPreviewText' '^Dry run complete, nothing changed\. The picker would offer ' 200 | Out-Null
    Confirm-Refusal 'Uninstall' 'UninstallRunButton' 'UninstallRunDetail' 'mo.exe uninstall'

    # The real purge and installer runs: their previews ran above; confirm, and safe mode refuses the start.
    Select-Item 'Nav_Purge' | Out-Null
    Confirm-Refusal 'Purge' 'PurgeRunButton' 'PurgeSummaryDetail' 'mo.exe purge'
    Select-Item 'Nav_Installer' | Out-Null
    Confirm-Refusal 'Installer' 'InstallerRunButton' 'InstallerSummaryDetail' 'mo.exe installer'
}

# The Console page and Mole's three pickers as console dry runs.
function Invoke-ConsoleSteps {
    # The Console page: a dry run still open when the user leaves is stopped (r4-review #4 allows it for dry runs).
    $clock = [Diagnostics.Stopwatch]::StartNew()
    Select-Item 'Nav_Console' | Out-Null
    Invoke-Button 'ConsoleUninstallButton'
    $open = Wait-Text 'ConsoleStateText' '^Picker open: Select Applications to Uninstall, [1-9]' 240
    Select-Item 'Nav_Settings' | Out-Null
    Wait-Text 'EngineVersionText' '^1\.47\.0$' 30 | Out-Null
    Select-Item 'Nav_Console' | Out-Null
    $stopped = Wait-Text 'ConsoleStateText' '^Stopped: ' 30
    Add-Dump 'Console'
    Note ("PASS Console page: leaving with the uninstall picker open stops the dry run: '{0}' -> Settings -> back: '{1}' ({2:0.0} s)" -f $open, $stopped, $clock.Elapsed.TotalSeconds)

    # Mole's three pickers as console dry runs, each closed with Q (after the page came back from navigation).
    Test-ConsolePicker 'Uninstall' 'Select Applications to Uninstall' 'apps?' 'No applications selected' $true
    Test-ConsolePicker 'Purge' 'Select Projects to Clean' 'projects?' 'No projects selected' $WithFixtures.IsPresent
    Test-ConsolePicker 'Installer' 'Select Installers to Remove' 'files?' 'No files selected' $WithFixtures.IsPresent
    Add-Dump 'Console after pickers'
}

# Application Error (1000), Windows Error Reporting (1001) and .NET Runtime events for Stillroot.exe since $since.
# Reading the Application log needs no admin rights.
function Write-CrashEvidence([datetime]$since) {
    Start-Sleep -Seconds 5   # WER writes its event a few seconds after the crash
    $events = @()
    try {
        $events = @(Get-WinEvent -FilterHashtable @{ LogName = 'Application'; ProviderName = @('Application Error', 'Windows Error Reporting', '.NET Runtime'); StartTime = $since } -ErrorAction Stop |
            Where-Object { $_.Message -match 'Stillroot\.exe' })
    }
    catch {
        if ($_.Exception.Message -notmatch 'No events were found') { Note "crash events: Get-WinEvent failed: $($_.Exception.Message)"; return }
    }
    Note ("crash events for Stillroot.exe since {0:HH:mm:ss}: {1}" -f $since, $events.Count)
    foreach ($event in $events) {
        $text = (($event.Message -split "`r?`n") | Where-Object { $_.Trim() } | Select-Object -First 8) -join ' | '
        Note ("  {0:HH:mm:ss} {1} {2}: {3}" -f $event.TimeCreated, $event.ProviderName, $event.Id, $text)
    }
}

# The desktop is shared with other agents. A UIA timing miss with the app still alive gets one fresh retry;
# a vanished app or any other failure ends the run. Every attempt stays in the log.
$exitCode = 1
$retries = 0
foreach ($attempt in 1, 2) {
    Note "attempt $attempt"
    $attemptStart = Get-Date
    $failure = $null
    try {
        Invoke-Smoke
        Note 'RESULT: PASS'
        $exitCode = 0
    }
    catch {
        $failure = $_.Exception.Message
        Note "FAIL: $failure"
    }
    if ($exitCode -eq 0) { break }

    $vanished = $process -and $process.HasExited
    if ($vanished) {
        Note ('the app process vanished during the attempt: exit code 0x{0:X8} ({0})' -f $process.ExitCode)
    }
    elseif ($process) {
        Stop-Process -Id $process.Id -Force -ErrorAction SilentlyContinue
        Note 'the app was still alive; process stopped by the smoke script'
    }
    Write-CrashEvidence $attemptStart
    $errors = Join-Path $env:LOCALAPPDATA 'Stillroot\errors.log'
    if (Test-Path $errors) { Note "errors.log: $((Get-Content $errors -Tail 3) -join ' / ')" }

    if ($vanished) { Note 'NO RETRY: the app vanished, which fails the run whatever a retry would show'; break }
    if ($failure -notmatch '^TIMING: ') { Note 'NO RETRY: not a UIA timing miss'; break }
    if ($attempt -eq 2) { break }
    $retries++
    Note "RETRY $retries (attempt $($attempt + 1)): attempt $attempt was a UIA timing miss with the app alive: $($failure.Substring(8))"
}
Note "retries: $retries"
if ($Dump) { [IO.File]::WriteAllLines($Dump, $dumpLines, (New-Object Text.UTF8Encoding $false)); Note "dump: $($dumpLines.Count) lines in $(Split-Path -Leaf $Dump)" }
if ($exitCode -ne 0) { Note 'RESULT: FAIL' }
Save-Log
exit $exitCode
