<#
.SYNOPSIS
  Read-only identity check of the bundled Mole engine and the upstream archives (rebrand round, 0.3.1).
.DESCRIPTION
  Checks, and changes nothing:
  - Root\engine\mole: every file matches -Manifest (a mole.sha256, "<sha256>  <relative path>"), and the file count
    equals the manifest's line count (117 for Mole 1.47.0);
  - -BaselineManifest (optional): the engine bytes equal that earlier mole.sha256, line for line;
  - Root\engine\source\Mole-V1.47.0-windows-source.zip and Root\engine\download\mole-1.47.0-x64.zip have the pinned
    SHA256 values;
  - every .ps1 and .exe under Root\engine\mole has a Valid Authenticode signature (30 for Mole 1.47.0).
  Writes one line per check to -Out and exits 0 only when all pass.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Manifest,
    [string]$BaselineManifest,
    [Parameter(Mandatory)][string]$Out
)
$ErrorActionPreference = 'Stop'
$Root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$Engine = Join-Path $Root 'engine\mole'
$Pins = [ordered]@{
    'engine\source\Mole-V1.47.0-windows-source.zip' = '0f90f3ede53d113099680a9a8e2d00a9b346d86cf43dbe817b7e0cc4cdd34dfa'
    'engine\download\mole-1.47.0-x64.zip'           = 'fdb3914ed3fa3592367bad8e68164f897032d66a0a69b26a8e1662f8efa1a149'
}
$lines = New-Object System.Collections.Generic.List[string]
$failed = 0
function Check([bool]$ok, [string]$text) {
    $lines.Add("$(if ($ok) { 'PASS' } else { 'FAIL' }) $text")
    if (-not $ok) { $script:failed++ }
}
function Read-Manifest([string]$path) {
    $map = @{}
    foreach ($line in [IO.File]::ReadAllLines($path)) {
        if (-not $line) { continue }
        if ($line -notmatch '^([0-9a-f]{64})  (.+)$') { throw "bad manifest line in $($path): $line" }
        $map[$Matches[2]] = $Matches[1]
    }
    return $map
}

$listed = Read-Manifest $Manifest
$files = @(Get-ChildItem -LiteralPath $Engine -Recurse -File -Force)
$match = 0; $problems = @()
foreach ($file in $files) {
    $relative = $file.FullName.Substring($Engine.Length + 1)
    $hash = (Get-FileHash -Algorithm SHA256 -LiteralPath $file.FullName).Hash.ToLowerInvariant()
    if ($listed.ContainsKey($relative) -and $listed[$relative] -eq $hash) { $match++ } else { $problems += $relative }
}
Check ($match -eq $files.Count -and $files.Count -eq $listed.Count -and $problems.Count -eq 0) "engine\mole: $match/$($files.Count) files match $(Split-Path -Leaf $Manifest) ($($listed.Count) lines)$(if ($problems) { '; differ: ' + ($problems -join ', ') })"

if ($BaselineManifest) {
    $baseline = Read-Manifest $BaselineManifest
    $same = @($listed.Keys | Where-Object { $baseline.ContainsKey($_) -and $baseline[$_] -eq $listed[$_] }).Count
    Check ($same -eq $listed.Count -and $baseline.Count -eq $listed.Count) "engine bytes = baseline: $same/$($baseline.Count) entries identical to $BaselineManifest"
}

foreach ($relative in $Pins.Keys) {
    $path = Join-Path $Root $relative
    $hash = if (Test-Path -LiteralPath $path) { (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash.ToLowerInvariant() } else { 'missing' }
    Check ($hash -eq $Pins[$relative]) "$relative SHA256 $hash (pin $($Pins[$relative]))"
}

$signed = @($files | Where-Object { $_.Extension -in @('.ps1', '.exe') })
$valid = @($signed | Where-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).Status -eq 'Valid' })
$signers = @($valid | ForEach-Object { (Get-AuthenticodeSignature -LiteralPath $_.FullName).SignerCertificate.Subject -replace '^CN=([^,]+).*$', '$1' } | Sort-Object -Unique)
Check ($signed.Count -gt 0 -and $valid.Count -eq $signed.Count) "signatures: $($valid.Count)/$($signed.Count) .ps1 and .exe Valid (signer $($signers -join '; '))"

$lines.Add("RESULT: $(if ($failed -eq 0) { 'PASS' } else { "FAIL ($failed)" })")
[IO.File]::WriteAllLines($Out, $lines)
$lines | ForEach-Object { Write-Host $_ }
exit $(if ($failed -eq 0) { 0 } else { 1 })
