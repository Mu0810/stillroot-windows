<#
.SYNOPSIS
  Throwaway QA fixtures so Mole's purge and installer jobs have something to show: one project with node_modules
  and one old dummy .msi. -Create makes them, -Remove takes them away again.
.DESCRIPTION
  -Create (refused while fixtures from an earlier -Create exist):
    1. Records the SHA256, or the absence, of %USERPROFILE%\.config\mole\purge_paths.txt and whitelist.txt and
       copies any existing file to the state folder.
    2. Makes %TEMP%\stillroot-qa-<id>\stillroot-qa-web with package.json (Mole's project marker) and node_modules
       (bin\purge.ps1: a marker file, an artifact folder, not in a Git repository, not in use; no age rule).
    3. Registers %TEMP%\stillroot-qa-<id> in purge_paths.txt. Mole then searches only the folders listed there
       (and a file that existed keeps its lines, so Mole searches them too).
    4. Writes %USERPROFILE%\Downloads\stillroot-qa-<id>.msi: 1.5 KB with a Windows Installer database header and
       nothing else, so it cannot install anything. Created and written 30 days ago (bin\installer.ps1: an .msi
       directly in Downloads, arrived at least 14 days ago, MSI class id in the root storage).
    Every path goes into %LOCALAPPDATA%\Stillroot\qa-fixtures\state.json.
  -Remove: deletes only the paths in the state file, restores purge_paths.txt and whitelist.txt (puts the saved
  copy back, or deletes a file that did not exist before) and fails unless both match the hashes recorded before
  -Create. On success it deletes the state folder too.
  Only previews, --dry-run runs and Q in Mole's picker are meant to run while the fixtures exist: a real purge or
  installer run would offer them like any other item.
  Exit 0 ok, 1 failed (the message says what is left), 2 wrong use.
.EXAMPLE
  powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\fixtures.ps1 -Create
  powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\fixtures.ps1 -Remove
#>
[CmdletBinding()]
param(
    [switch]$Create,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest

$StateDir = Join-Path $env:LOCALAPPDATA 'Stillroot\qa-fixtures'
$StateFile = Join-Path $StateDir 'state.json'
$ConfigDir = Join-Path $env:USERPROFILE '.config\mole'
$Downloads = Join-Path $env:USERPROFILE 'Downloads'
$Utf8Bom = New-Object Text.UTF8Encoding $true

function Get-FileState([string]$path) {
    if (Test-Path -LiteralPath $path -PathType Leaf) {
        return [pscustomobject]@{ Path = $path; Existed = $true; Sha256 = (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash }
    }
    if (Test-Path -LiteralPath $path) { throw "$path exists but is not a file" }
    return [pscustomobject]@{ Path = $path; Existed = $false; Sha256 = $null }
}

function Test-SameState($recorded) {
    $now = Get-FileState $recorded.Path
    return ($now.Existed -eq $recorded.Existed) -and ($now.Sha256 -eq $recorded.Sha256)
}

# A minimal compound file: header, one directory sector with the root storage carrying the MSI class id
# {000C1084-0000-0000-C000-000000000046}, one FAT sector. bin\installer.ps1 checks exactly these bytes.
function New-DummyMsiBytes {
    $bytes = New-Object byte[] 1536
    [byte[]](0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1) | ForEach-Object -Begin { $i = 0 } -Process { $bytes[$i++] = $_ }
    $put16 = { param($offset, $value) [BitConverter]::GetBytes([uint16]$value).CopyTo($bytes, $offset) }
    $put32 = { param($offset, $value) [BitConverter]::GetBytes([uint32]$value).CopyTo($bytes, $offset) }
    & $put16 0x18 0x003E                     # minor version
    & $put16 0x1A 0x0003                     # major version 3: 512-byte sectors
    $bytes[0x1C] = 0xFE; $bytes[0x1D] = 0xFF # byte order
    & $put16 0x1E 9                          # sector shift
    & $put16 0x20 6                          # mini sector shift
    & $put32 0x2C 1                          # one FAT sector
    & $put32 0x30 0                          # first directory sector: sector 0 (file offset 512)
    & $put32 0x38 4096                       # mini stream cutoff
    & $put32 0x3C ([uint32]4294967294)       # no mini FAT (ENDOFCHAIN)
    & $put32 0x44 ([uint32]4294967294)       # no DIFAT sector
    & $put32 0x4C 1                          # DIFAT[0]: the FAT is sector 1
    for ($o = 0x50; $o -lt 0x200; $o += 4) { & $put32 $o ([uint32]4294967295) }
    # Directory sector 0 at 512: the root entry.
    $name = [Text.Encoding]::Unicode.GetBytes("Root Entry`0")
    $name.CopyTo($bytes, 512)
    & $put16 (512 + 0x40) $name.Length
    $bytes[512 + 0x42] = 5                   # root storage
    $bytes[512 + 0x43] = 1                   # black
    & $put32 (512 + 0x44) ([uint32]4294967295)
    & $put32 (512 + 0x48) ([uint32]4294967295)
    & $put32 (512 + 0x4C) ([uint32]4294967295)
    [byte[]](0x84, 0x10, 0x0C, 0x00, 0x00, 0x00, 0x00, 0x00, 0xC0, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x46) | ForEach-Object -Begin { $i = 512 + 0x50 } -Process { $bytes[$i++] = $_ }
    & $put32 (512 + 0x74) ([uint32]4294967294)  # empty mini stream
    for ($e = 1; $e -lt 4; $e++) {              # the other three entries of the sector are unused
        for ($o = 0x44; $o -le 0x4C; $o += 4) { & $put32 (512 + 128 * $e + $o) ([uint32]4294967295) }
    }
    # FAT sector 1 at 1024: sector 0 ends its chain, sector 1 is the FAT itself, the rest is free.
    & $put32 1024 ([uint32]4294967294)
    & $put32 1028 ([uint32]4294967293)
    for ($o = 1032; $o -lt 1536; $o += 4) { & $put32 $o ([uint32]4294967295) }
    return , $bytes
}

function Remove-Recorded($state) {
    $problems = New-Object System.Collections.Generic.List[string]
    $temp = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')

    if ($state.Root) {
        $root = [IO.Path]::GetFullPath($state.Root).TrimEnd('\')
        # Only the folder this script made: a stillroot-qa-<id> folder directly under %TEMP%.
        if ([IO.Path]::GetDirectoryName($root) -ne $temp -or (Split-Path -Leaf $root) -notmatch '^stillroot-qa-[0-9a-f]{8}$') {
            $problems.Add("refusing to delete $root (not a fixture folder under %TEMP%)")
        }
        elseif (Test-Path -LiteralPath $root) {
            Remove-Item -LiteralPath $root -Recurse -Force
        }
    }
    if ($state.Msi) {
        $msi = [IO.Path]::GetFullPath($state.Msi)
        if ([IO.Path]::GetDirectoryName($msi) -ne $Downloads.TrimEnd('\') -or (Split-Path -Leaf $msi) -notmatch '^stillroot-qa-[0-9a-f]{8}\.msi$') {
            $problems.Add("refusing to delete $msi (not the fixture .msi in Downloads)")
        }
        elseif (Test-Path -LiteralPath $msi) {
            Remove-Item -LiteralPath $msi -Force
        }
    }

    foreach ($file in @($state.PurgePaths, $state.Whitelist)) {
        if (-not $file) { continue }
        if (Test-SameState $file) { continue }
        if ($file.Existed) {
            Copy-Item -LiteralPath $file.Backup -Destination $file.Path -Force
        }
        elseif (Test-Path -LiteralPath $file.Path) {
            Remove-Item -LiteralPath $file.Path -Force
        }
    }

    # A config folder this script had to make goes again when it is empty.
    if ($state.ConfigDirExisted -eq $false -and (Test-Path -LiteralPath $ConfigDir) -and -not (Get-ChildItem -LiteralPath $ConfigDir -Force)) {
        Remove-Item -LiteralPath $ConfigDir -Force
    }

    foreach ($path in @($state.Root, $state.Msi)) {
        if ($path -and (Test-Path -LiteralPath $path)) { $problems.Add("still there: $path") }
    }
    foreach ($file in @($state.PurgePaths, $state.Whitelist)) {
        if (-not $file) { continue }
        $now = Get-FileState $file.Path
        $before = if ($file.Existed) { "SHA256 $($file.Sha256)" } else { 'absent' }
        $after = if ($now.Existed) { "SHA256 $($now.Sha256)" } else { 'absent' }
        if (-not (Test-SameState $file)) { $problems.Add("$(Split-Path -Leaf $file.Path) is $after, was $before before -Create") }
        else { Write-Host "  $(Split-Path -Leaf $file.Path): $after, as before -Create" }
    }
    return $problems
}

if ($Create -eq $Remove) {
    Write-Host 'fixtures: use exactly one of -Create or -Remove'
    exit 2
}

try {
    if ($Create) {
        if (Test-Path -LiteralPath $StateFile) { throw "fixtures from an earlier -Create exist ($StateFile): run -Remove first" }
        if (-not (Test-Path -LiteralPath $Downloads -PathType Container)) { throw "no Downloads folder at $Downloads" }
        New-Item -ItemType Directory -Force -Path $StateDir | Out-Null

        $id = [guid]::NewGuid().ToString('N').Substring(0, 8)
        $state = [ordered]@{
            Created = (Get-Date).ToString('o')
            Id = $id
            Root = $null
            Msi = $null
            ConfigDirExisted = Test-Path -LiteralPath $ConfigDir
            PurgePaths = Get-FileState (Join-Path $ConfigDir 'purge_paths.txt')
            Whitelist = Get-FileState (Join-Path $ConfigDir 'whitelist.txt')
        }
        foreach ($file in @($state.PurgePaths, $state.Whitelist)) {
            $backup = Join-Path $StateDir ((Split-Path -Leaf $file.Path) + '.before')
            $file | Add-Member -NotePropertyName Backup -NotePropertyValue $backup
            if ($file.Existed) { Copy-Item -LiteralPath $file.Path -Destination $backup -Force }
        }
        # Saved before anything is made, so -Remove can undo a half-finished -Create.
        $root = Join-Path ([IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')) "stillroot-qa-$id"
        $msi = Join-Path $Downloads "stillroot-qa-$id.msi"
        $state.Root = $root
        $state.Msi = $msi
        [IO.File]::WriteAllText($StateFile, ($state | ConvertTo-Json -Depth 4), (New-Object Text.UTF8Encoding $false))

        try {
            # Mole skips an artifact inside a Git repository unless git confirms it is untracked.
            for ($dir = Split-Path -Parent $root; $dir; $dir = Split-Path -Parent $dir) {
                if (Test-Path -LiteralPath (Join-Path $dir '.git')) { throw "$dir holds a .git entry: Mole would skip a project under it; set TEMP to another folder" }
            }
            $project = Join-Path $root 'stillroot-qa-web'
            $package = Join-Path $project 'node_modules\stillroot-qa-dependency'
            New-Item -ItemType Directory -Force -Path $package | Out-Null
            [IO.File]::WriteAllText((Join-Path $project 'package.json'), "{ `"name`": `"stillroot-qa-web`", `"version`": `"1.0.0`", `"private`": true }`r`n")
            [IO.File]::WriteAllText((Join-Path $package 'package.json'), "{ `"name`": `"stillroot-qa-dependency`", `"version`": `"1.0.0`" }`r`n")
            [IO.File]::WriteAllText((Join-Path $package 'index.js'), ('// Stillroot QA fixture: safe to delete.' + "`r`n") * 64)

            New-Item -ItemType Directory -Force -Path $ConfigDir | Out-Null
            $lines = "# Stillroot QA fixture: fixtures.ps1 -Remove restores this file`r`n$root`r`n"
            if ($state.PurgePaths.Existed) {
                # Keep the user's lines byte for byte and add ours in the file's own encoding: Mole reads a file
                # without a BOM in the ANSI code page (Get-Content in Windows PowerShell).
                $existing = [IO.File]::ReadAllBytes($state.PurgePaths.Path)
                $encoding = if ($existing.Length -ge 3 -and $existing[0] -eq 0xEF -and $existing[1] -eq 0xBB -and $existing[2] -eq 0xBF) { New-Object Text.UTF8Encoding $false }
                            elseif ($existing.Length -ge 2 -and $existing[0] -eq 0xFF -and $existing[1] -eq 0xFE) { [Text.Encoding]::Unicode }
                            else { [Text.Encoding]::Default }
                $separator = if ($existing.Length -gt 0 -and $existing[-1] -ne 0x0A) { "`r`n" } else { '' }
                $added = $encoding.GetBytes($separator + $lines)
                $stream = [IO.File]::Open($state.PurgePaths.Path, [IO.FileMode]::Append, [IO.FileAccess]::Write)
                try { $stream.Write($added, 0, $added.Length) } finally { $stream.Dispose() }
            }
            else {
                [IO.File]::WriteAllText($state.PurgePaths.Path, $lines, $Utf8Bom)
            }

            if (Test-Path -LiteralPath $msi) { throw "$msi exists already" }
            [IO.File]::WriteAllBytes($msi, (New-DummyMsiBytes))
            $old = (Get-Date).AddDays(-30)
            $item = Get-Item -LiteralPath $msi
            $item.CreationTime = $old
            $item.LastWriteTime = $old
            $item.LastAccessTime = $old
        }
        catch {
            $why = $_.Exception.Message
            $left = Remove-Recorded $state
            if ($left.Count -eq 0) { Remove-Item -LiteralPath $StateDir -Recurse -Force }
            throw "create failed: $why$(if ($left.Count) { '; ' + ($left -join '; ') })"
        }

        Write-Host "fixtures: created (id $id)"
        Write-Host "  project: $project (package.json, node_modules)"
        Write-Host "  purge_paths.txt: $($state.PurgePaths.Path) lists $root"
        Write-Host "  installer: $msi (1.5 KB, dated $($old.ToString('yyyy-MM-dd')))"
        Write-Host "  state: $StateFile"
        exit 0
    }

    if (-not (Test-Path -LiteralPath $StateFile)) {
        Write-Host "fixtures: nothing to remove ($StateFile not found)"
        exit 0
    }
    $state = Get-Content -LiteralPath $StateFile -Raw | ConvertFrom-Json
    $left = @(Remove-Recorded $state)
    if ($left.Count -gt 0) { throw ($left -join '; ') }
    Remove-Item -LiteralPath $StateDir -Recurse -Force
    if (Test-Path -LiteralPath $StateDir) { throw "could not delete $StateDir" }
    Write-Host "fixtures: removed (id $($state.Id)); purge_paths.txt and whitelist.txt match the state before -Create"
    exit 0
}
catch {
    Write-Host "fixtures: FAIL: $($_.Exception.Message)"
    exit 1
}
