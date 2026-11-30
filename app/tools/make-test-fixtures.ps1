<#
.SYNOPSIS
  Writes sanitized copies of Root\engine\fixtures into tests\Stillroot.Tests\Fixtures.
.DESCRIPTION
  The real fixtures hold the user name, host name, user paths and installed app names. This script
  learns those values at run time (environment, status host field, uninstall list) and replaces them,
  so no real value is ever typed into a source file. Text fixtures are rewritten byte for byte
  (Latin-1 round trip), so OEM icon bytes and SGR codes stay exactly as Mole printed them.
  Run: powershell -NoProfile -ExecutionPolicy Bypass -File tools\make-test-fixtures.ps1
#>
[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'

$app = Split-Path -Parent $PSScriptRoot
$root = Split-Path -Parent $app
$source = Join-Path $root 'engine\fixtures'
$target = Join-Path $app 'tests\Stillroot.Tests\Fixtures'
New-Item -ItemType Directory -Force -Path $target | Out-Null
$latin1 = [Text.Encoding]::GetEncoding(28591)

function Read-Bytes([string]$name) { $latin1.GetString([IO.File]::ReadAllBytes((Join-Path $source $name))) }
function Write-Bytes([string]$name, [string]$text) { [IO.File]::WriteAllBytes((Join-Path $target $name), $latin1.GetBytes($text)) }

# Values to remove, learnt at run time.
$userName = $env:USERNAME
$profileLeaf = Split-Path -Leaf $env:USERPROFILE
$status = [IO.File]::ReadAllText((Join-Path $source 'status-json.stdout.txt')) | ConvertFrom-Json
$hostNames = @($status.host, $env:COMPUTERNAME) | Where-Object { $_ } | Select-Object -Unique
# Windows PowerShell's ConvertFrom-Json emits an array as one object: enumerate it.
$apps = @(([IO.File]::ReadAllText((Join-Path $source 'uninstall-list.stdout.txt')) | ConvertFrom-Json) | ForEach-Object { $_ })

function Protect-Common([string]$text) {
    foreach ($leaf in @($profileLeaf, $userName) | Select-Object -Unique) {
        $text = $text -replace ('(?i)Users\\\\' + [regex]::Escape($leaf) + '(?![A-Za-z0-9])'), 'Users\\sample'
        $text = $text -replace ('(?i)Users\\' + [regex]::Escape($leaf) + '(?![A-Za-z0-9])'), 'Users\sample'
        $text = $text -replace ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($leaf) + '(?![A-Za-z0-9])'), 'sample'
    }
    foreach ($h in $hostNames) {
        $text = $text -replace ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($h) + '(?![A-Za-z0-9])'), 'sample-pc'
    }
    # Agent scratch folders and the tool cache named after an installed app.
    $text = $text -replace '\.kiro(\\\\|\\)crew(\\\\|\\)scratch(\\\\|\\)[0-9a-f]{8}', 'AppData$1Local$1Temp'
    $text = $text -replace '(?i)(?<![A-Za-z0-9])kiro(?![A-Za-z0-9])', 'Sample'
    return $text
}

# Plain text and Go JSON fixtures.
$copies = @(
    'version.stdout.txt', 'help.stdout.txt', 'history.stdout.txt', 'status-json.stdout.txt', 'status-watch.stdout.txt',
    'direct-status-json.stdout.txt', 'analyze-overview.stdout.txt', 'direct-analyze-overview.stdout.txt', 'analyze-folder.stdout.txt',
    'clean-dry-run.stdout.txt', 'clean-dry-run-debug.stdout.txt', 'clean-dry-run-debug.stderr.txt', 'clean-dry-run.clean-list.txt',
    'optimize-dry-run.stdout.txt', 'purge-dry-run.stdout.txt', 'installer-dry-run.stdout.txt')
foreach ($name in $copies) {
    $text = Protect-Common (Read-Bytes $name)
    if ($name -like '*status*') {
        $text = $text -replace '"model":(\s*)"[^"]*"', '"model":$1"Sample Laptop"'
        $text = $text -replace '"cpu_model":(\s*)"[^"]*"', '"cpu_model":$1"Sample CPU 4C"'
        $text = $text -replace '"ip":(\s*)"[^"]*"', '"ip":$1"192.0.2.10"'
        $script:i = 0
        $text = [regex]::Replace($text, '"name":(\s*)"[^"]*",(\s*)"command":(\s*)"[^"]*"', {
                param($m)
                $script:i++
                '"name":' + $m.Groups[1].Value + '"proc' + $script:i + '",' + $m.Groups[2].Value + '"command":' + $m.Groups[3].Value + '"proc' + $script:i + '.exe"'
            })
    }
    if ($name -like 'optimize*') {
        $text = [regex]::Replace($text, '(\x1b\[0m )[^\n]+( - Healthy)', '$1Sample SSD 512GB$2')
    }
    Write-Bytes $name $text
}

# The app list: replace each record's name, id, publisher and path, in order, keeping the exact JSON layout.
$names = @{}
for ($i = 0; $i -lt $apps.Count; $i++) { $names[$i] = 'Sample App {0:D2}' -f ($i + 1) }
$text = Read-Bytes 'uninstall-list.stdout.txt'
foreach ($field in 'name', 'id', 'publisher', 'path') {
    $script:index = 0
    $text = [regex]::Replace($text, ('"' + $field + '":  "((?:[^"\\]|\\.)*)"'), {
            param($m)
            $n = $script:index
            $script:index++
            $value = $m.Groups[1].Value
            switch ($field) {
                'name' {
                    # Keep one non-ASCII escape and one ampersand escape so the decoder is tested.
                    $label = $names[$n]
                    if ($value -match '\\u2014') { $label = $label + ' \u2014 Edition' }
                    if ($value -match '\\u0026') { $label = $label + ' \u0026 Tools' }
                    '"name":  "' + $label + '"'
                }
                'id' {
                    if ($value -like 'package:*') { '"id":  "package:Sample.App{0:D2}_1.0.0.0_x64__sample0000"' -f ($n + 1) }
                    else { '"id":  "registry:HKEY_LOCAL_MACHINE\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\SampleApp{0:D2}"' -f ($n + 1) }
                }
                'publisher' { '"publisher":  "Sample Publisher {0:D2}"' -f (($n % 7) + 1) }
                'path' {
                    if ($value.Length -eq 0) { '"path":  ""' }
                    else { '"path":  "C:\\Program Files\\Sample App {0:D2}"' -f ($n + 1) }
                }
            }
        })
}
Write-Bytes 'uninstall-list.stdout.txt' (Protect-Common $text)

# Proof: none of the removed values is left.
$terms = @($userName, $profileLeaf) + $hostNames + @($apps | ForEach-Object { $_.name }) | Where-Object { $_ } | Select-Object -Unique
$left = @()
foreach ($file in Get-ChildItem $target -File) {
    $content = $latin1.GetString([IO.File]::ReadAllBytes($file.FullName))
    foreach ($term in $terms) {
        if ($content -match ('(?i)(?<![A-Za-z0-9])' + [regex]::Escape($term) + '(?![A-Za-z0-9])')) { $left += "$($file.Name): <$($term.Length) chars>" }
    }
}
if ($left.Count -gt 0) { throw "Sanitizing left real values: $($left -join '; ')" }
Write-Host "Wrote $((Get-ChildItem $target -File).Count) sanitized fixtures to $target"
