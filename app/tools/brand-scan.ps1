<#
.SYNOPSIS
  User-facing brand scan (rebrand round, 0.3.1): finds the whole words Mole, mo.exe and tw93 in what a user sees.
.DESCRIPTION
  Scans, in -Dir: Stillroot.dll, Stillroot.Core.dll, Stillroot.Console.dll, Stillroot.pri, every .xbf and README.txt
  (when there), and every -Dump file (UI Automation dumps of tools\uia-smoke.ps1). Each file is read three ways:
  8-bit (UTF-8 and ASCII bytes as they are) and UTF-16LE from byte 0 and from byte 1. A hit is the word
  (?i)(?<![A-Za-z0-9])(Mole|mo\.exe|tw93)(?![A-Za-z0-9]); its context is the run of printable characters around it
  (a dump: the whole line). A hit passes only when one $Allow entry names its file and its context matches the
  entry's pattern; that entry's purpose says why the word stays (class B: technical names; class C: Mole's credit,
  licence and captured output). Any other hit fails. The console terminal's content (Mole's captured output) is not in
  the dumps: uia-smoke.ps1 skips the ConsoleView subtree, so it is excluded, never rewritten.
  Writes the report to -Out: per file the hits, per allow entry its count, and RESULT: PASS or FAIL. Exit 0 on PASS.
#>
[CmdletBinding()]
param(
    [string[]]$Dir = @(),
    [string[]]$Dump = @(),
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = 'Stop'
# -File passes one string: several folders come as 'a;b'.
$Dir = @($Dir | ForEach-Object { $_ -split ';' } | Where-Object { $_ })
$Dump = @($Dump | ForEach-Object { $_ -split ';' } | Where-Object { $_ })
Set-StrictMode -Version Latest

# The allowlist: File (a file name, or 'dump' for a UIA dump line), Context (regex on the context), Purpose.
# File: a regex for the file name (anchored, case-sensitive; 'dump' = a line of a UIA dump). Context: a regex for the
# context (case-sensitive). Shipped identifiers (type and member names) show in no UI and keep their names.
$Allow = @(
    # --- class B: technical names (identifiers, parser keys, engine paths and variables, engine/selftest/refusal text)
    @{ Id = 'B1'; File = 'Stillroot\.(Core\.)?dll'; Context = '^(Mole|get_Mole|_mole)$'; Purpose = 'metadata identifiers LaunchTarget.Mole and AppServices.Mole (get_Mole, _mole): type/member names, never shown' },
    @{ Id = 'B2'; File = 'Stillroot\.Core\.dll'; Context = "^(Mole version|mo --version did not print a 'Mole version' line\.)$"; Purpose = 'parser key of mo --version ("Mole version X", EngineJsonParsers) and its parse error' },
    @{ Id = 'B3'; File = 'Stillroot\.Core\.dll'; Context = '^(mole|mole\.sha256|MOLE_DRY_RUN|MOLE_DEBUG|_MOLE_OPLOG_RUN_COMMAND|_MOLE_OPLOG_RUN_ID|<exe dir>\\engine\\mole)$'; Purpose = 'engine paths and variables: engine\mole, .config\mole, .cache\mole, mole.sha256, MOLE_DRY_RUN and the variables kept from Mole children' },
    @{ Id = 'B4'; File = 'Stillroot\.Core\.dll'; Context = '^(mo\.exe|mo\.exe is missing:|mo\.exe present,|files match engine\\mole\.sha256, --version|mo\.exe clean refused, no process started, safe-mode\.log:|mo\.exe clean was NOT refused)$'; Purpose = 'engine check and selftest text: the engine file mo.exe and engine\mole.sha256' },
    @{ Id = 'B5'; File = 'Stillroot\.Core\.dll'; Context = "^(only mo\.exe runs in the console|the piped runner runs only piped mo\.exe requests|needs Mole's picker, which only the console runner can show|preview with Mole's picker in the console)$"; Purpose = 'command policy decision and refusal reasons (CommandPolicy, PipedRunner)' },
    @{ Id = 'B6'; File = 'Stillroot\.dll'; Context = "^(The console could not start Mole:|Only Stillroot's console runner starts Mole here, after the command policy allowed it\.|Only the bundled mo\.exe runs in the console\.|Mole runs from your user folder only\.|the console runner runs only mo\.exe requests on the console channel|the console runs only Mole's picker jobs)$"; Purpose = 'ConsoleRunner engine start error and start-refusal reasons' },
    @{ Id = 'B7'; File = 'README\.txt'; Context = '^(engine\\mole      Mole for Windows 1\.47\.0, unmodified \(GPL-3\.0\)\. When Stillroot starts, it checks every file|against engine\\mole\.sha256; if one changed, it runs no Mole command\.|engine\\source    Mole''s source code for that release \(see THIRD-PARTY-NOTICES\.txt\)\.|Stillroot keeps its logs and WebView2 data in %LOCALAPPDATA%\\Stillroot\. Mole keeps its settings and logs in|%USERPROFILE%\\\.config\\mole and its caches in %USERPROFILE%\\\.cache\\mole\.)$'; Purpose = 'README Files section (B): the engine folder, its checksum file, its source and Mole''s own data folders' },
    # --- class C: Mole's credit and licence, and the required engine credit
    @{ Id = 'C1'; File = '.+'; Context = '(^|\t)Cleaning engine: Mole by tw93 and contributors, GPL-3\.0, included unmodified\.$'; Purpose = 'required engine credit (owner ruling): README and Settings > About (EngineCreditText)' },
    @{ Id = 'C2'; File = 'Stillroot\.pri|SettingsPage\.xbf|dump'; Context = '(^|\t)(Mole by tw93|github\.com/tw93/Mole|https://github\.com/tw93/Mole|Mole license \(LICENSE from the engine folder\)|Stillroot runs the Mole CLI for Windows, unmodified, as its engine\. Mole is licensed under the GNU General Public License v3\.0\.)$'; Purpose = 'Settings > About credit block for Mole: name, author, link and GPL-3.0 licence (C, untouched)' }
    # --- class B in the UIA dump: whole lines, anchored. A Mole word is allowed only inside the named path or line form.
    @{ Id = 'B8'; File = 'dump'; Context = '^Settings\tEnginePathText\tText\t[A-Za-z]:\\[^\t]*\\engine\\mole$'; Purpose = 'Settings > Engine > Location: the engine folder <exe dir>\engine\mole' },
    @{ Id = 'B9'; File = 'dump'; Context = '^Settings\tEngineIntegrityText\tText\t\d+ files match mole\.sha256$'; Purpose = 'Settings > Engine integrity: the checksum file engine\mole.sha256' },
    @{ Id = 'B10'; File = 'dump'; Context = '^Settings\tSafeModeLogText\tText\t(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d refused in safe mode: mo\.exe [a-z]+( --[a-z-]+)* \(safe mode: a real [a-z]+ is refused\) ?)+$'; Purpose = 'Settings > Safe mode: the safe-mode.log refusal lines (mo.exe <command>)' },
    @{ Id = 'B11'; File = 'dump'; Context = '^History\tSourceText\tText\tFrom operations\.log in [A-Za-z]:\\Users\\[^\\\t]+\\\.config\\mole$'; Purpose = 'History: the log Mole writes, %USERPROFILE%\.config\mole\operations.log' },
    @{ Id = 'B12'; File = 'dump'; Context = '^Clean( confirm dialog)?\tCleanSummaryDetail\tText\tFree space: [\d.]+[KMGT]?B   File list: [A-Za-z]:\\Users\\[^\\\t]+\\\.config\\mole\\clean-list\.txt$'; Purpose = 'Clean preview: the file list Mole writes, %USERPROFILE%\.config\mole\clean-list.txt' },
    @{ Id = 'B13'; File = 'dump'; Context = '^Clean confirm dialog\tConfirmTotal\tText\tTotal: [\d.]+[KMGT]?B in [\d,]+ items? The detailed list names [\d,]+ paths?: [A-Za-z]:\\Users\\[^\\\t]+\\\.config\\mole\\clean-list\.txt$'; Purpose = 'Clean confirm dialog: the same clean-list.txt path' },
    @{ Id = 'B14'; File = 'dump'; Context = '^Settings\t(WhitelistStatus|PurgePathsStatus)\tText\t[A-Za-z]:\\Users\\[^\\\t]+\\\.config\\mole\\(whitelist|purge_paths)\.txt( (?:(?![Mm][Oo][Ll][Ee](?![A-Za-z0-9])|[Tt][Ww]93|[Mm][Oo]\.[Ee][Xx][Ee])[^\t])*)?$'; Purpose = 'Settings > the two config editors: their files in %USERPROFILE%\.config\mole (no other Mole word in the line)' }
)

$Word = [regex]'(?i)(?<![A-Za-z0-9])(Mole|mo\.exe|tw93)(?![A-Za-z0-9])'
$Latin1 = [Text.Encoding]::GetEncoding(28591)
$counts = @{}; foreach ($entry in $Allow) { $counts[$entry.Id] = 0 }
$report = New-Object System.Collections.Generic.List[string]
$unexpected = New-Object System.Collections.Generic.List[string]
$total = 0; $scanned = 0

function Test-Printable([char]$c) { return ([int]$c -ge 0x20 -and [int]$c -le 0x7E) -or [int]$c -eq 0x2019 }

function Get-Context([string]$text, [int]$at, [int]$length) {
    $start = $at; while ($start -gt 0 -and (Test-Printable $text[$start - 1]) -and ($at - $start) -lt 300) { $start-- }
    $end = $at + $length; while ($end -lt $text.Length -and (Test-Printable $text[$end]) -and ($end - $at) -lt 300) { $end++ }
    return $text.Substring($start, $end - $start).Trim()
}

function Find-Allow([string]$fileName, [string]$context) {
    foreach ($entry in $Allow) {
        $fileOk = $fileName -cmatch ('^(' + $entry.File + ')$')
        if ($fileOk -and $context -cmatch $entry.Context) { return $entry }
    }
    return $null
}

function Add-Hits([string]$label, [string]$fileName, [string[]]$contexts) {
    $fileHits = 0
    $seen = @{}
    foreach ($context in $contexts) {
        $fileHits++; $script:total++
        $entry = Find-Allow $fileName $context
        $key = "$context"
        if ($entry) { $counts[$entry.Id]++ ; if (-not $seen.ContainsKey($key)) { $seen[$key] = $entry.Id } }
        else { $unexpected.Add("${label}: '$context'") }
    }
    $report.Add("$label : $fileHits hits$(if ($seen.Count) { '; ' + (($seen.GetEnumerator() | Sort-Object Value, Name | ForEach-Object { "$($_.Value) '$($_.Name)'" }) -join '; ') })")
}

foreach ($d in $Dir) {
    $prefix = $d.TrimEnd('\') + '\'
    $files = @(Get-ChildItem -LiteralPath $d -File | Where-Object { $_.Name -cmatch '^(Stillroot(\.Core|\.Console)?\.dll|Stillroot\.pri|README\.txt)$' })
    $files += @(Get-ChildItem -LiteralPath $d -Recurse -File -Filter *.xbf | Where-Object { -not $_.FullName.Substring($prefix.Length).StartsWith('engine\', [StringComparison]::OrdinalIgnoreCase) })
    foreach ($name in 'Stillroot.dll', 'Stillroot.Core.dll', 'Stillroot.Console.dll', 'Stillroot.pri') {
        if (-not ($files | Where-Object { $_.Name -ceq $name })) { throw "brand scan: $name is missing in $d" }
    }
    foreach ($file in $files) {
        $scanned++
        $bytes = [IO.File]::ReadAllBytes($file.FullName)
        $readings = @($Latin1.GetString($bytes), [Text.Encoding]::Unicode.GetString($bytes, 0, $bytes.Length - ($bytes.Length % 2)))
        if ($bytes.Length -gt 1) { $readings += [Text.Encoding]::Unicode.GetString($bytes, 1, ($bytes.Length - 1) - (($bytes.Length - 1) % 2)) }
        if ($file.Name -eq 'README.txt') { $readings = @([Text.Encoding]::UTF8.GetString($bytes)) }
        $contexts = New-Object System.Collections.Generic.List[string]
        foreach ($text in $readings) { foreach ($m in $Word.Matches($text)) { $contexts.Add((Get-Context $text $m.Index $m.Length)) } }
        Add-Hits "$(Split-Path -Leaf $d)\$($file.FullName.Substring($prefix.Length))" $file.Name ([string[]]$contexts)
    }
}
foreach ($path in $Dump) {
    $scanned++
    $contexts = New-Object System.Collections.Generic.List[string]
    $lines = [IO.File]::ReadAllLines($path, [Text.Encoding]::UTF8)
    if ($lines.Count -lt 10) { throw "brand scan: the UIA dump $path has only $($lines.Count) lines" }
    foreach ($line in $lines) { foreach ($m in $Word.Matches($line)) { $contexts.Add($line) } }
    Add-Hits "$(Split-Path -Leaf $path) ($($lines.Count) elements)" 'dump' ([string[]]$contexts)
}

$report.Insert(0, "brand scan: $scanned files, whole words Mole|mo.exe|tw93 (any case), 8-bit + UTF-16LE (both alignments); $total hits, $($unexpected.Count) unexpected")
$report.Add('allowlist (id, file, count, purpose):')
foreach ($entry in $Allow) { $report.Add("  $($entry.Id) [$($entry.File)] $($counts[$entry.Id]) hits: $($entry.Purpose)") }
foreach ($line in $unexpected) { $report.Add("UNEXPECTED $line") }
$report.Add("RESULT: $(if ($unexpected.Count -eq 0) { 'PASS' } else { 'FAIL' })")
[IO.File]::WriteAllLines($Out, $report, (New-Object Text.UTF8Encoding $false))
$report | ForEach-Object { Write-Host $_ }
exit $(if ($unexpected.Count -eq 0) { 0 } else { 1 })