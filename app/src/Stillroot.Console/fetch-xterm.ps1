#Requires -Version 5.1
# Fetch the pinned xterm.js packages from the npm registry, check their sha512, and copy
# the files ConsoleView needs into app\src\Stillroot.Console\ConsoleWeb\vendor. Rerun is a no-op.
# Exit 0 ok, 1 download or hash failure. Writes only ConsoleWeb\vendor and a scratch folder in app\bin.
$ErrorActionPreference = 'Stop'

$pins = @(
    @{ Name = '@xterm/xterm'; Version = '6.0.0'; Dir = 'xterm'
       Url = 'https://registry.npmjs.org/@xterm/xterm/-/xterm-6.0.0.tgz'
       Integrity = 'sha512-TQwDdQGtwwDt+2cgKDLn0IRaSxYu1tSUjgKarSDkUM0ZNiSRXFpjxEsvc/Zgc5kq5omJ+V0a8/kIM2WD3sMOYg=='
       Files = @('lib/xterm.js', 'css/xterm.css', 'LICENSE', 'package.json') },
    @{ Name = '@xterm/addon-fit'; Version = '0.11.0'; Dir = 'addon-fit'
       Url = 'https://registry.npmjs.org/@xterm/addon-fit/-/addon-fit-0.11.0.tgz'
       Integrity = 'sha512-jYcgT6xtVYhnhgxh3QgYDnnNMYTcf8ElbxxFzX0IZo+vabQqSPAjC3c1wJrKB5E19VwQei89QCiZZP86DCPF7g=='
       Files = @('lib/addon-fit.js', 'LICENSE', 'package.json') }
)

$vendor = Join-Path $PSScriptRoot 'ConsoleWeb\vendor'
# Scratch space for the tarballs: app\bin (generated output, never shipped or scanned).
$work = Join-Path (Split-Path -Parent (Split-Path -Parent $PSScriptRoot)) 'bin\.fetch-xterm'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

try {
    foreach ($p in $pins) {
        $dest = Join-Path $vendor $p.Dir
        $pkgJson = Join-Path $dest 'package.json'
        if ((Test-Path $pkgJson) -and ((Get-Content $pkgJson -Raw | ConvertFrom-Json).version -eq $p.Version)) {
            Write-Host "$($p.Name) $($p.Version): present"
            continue
        }
        New-Item -ItemType Directory -Force $work | Out-Null
        $tgz = Join-Path $work ($p.Dir + '.tgz')
        Invoke-WebRequest -UseBasicParsing -Uri $p.Url -OutFile $tgz

        $sha = [Security.Cryptography.SHA512]::Create()
        $stream = [IO.File]::OpenRead($tgz)
        try { $got = 'sha512-' + [Convert]::ToBase64String($sha.ComputeHash($stream)) } finally { $stream.Dispose() }
        if ($got -ne $p.Integrity) { throw "$($p.Name): integrity mismatch ($got)" }

        $x = Join-Path $work $p.Dir
        New-Item -ItemType Directory -Force $x | Out-Null
        & "$env:SystemRoot\System32\tar.exe" -xzf $tgz -C $x
        if ($LASTEXITCODE -ne 0) { throw "$($p.Name): tar exit $LASTEXITCODE" }

        New-Item -ItemType Directory -Force $dest | Out-Null
        foreach ($f in $p.Files) {
            Copy-Item -LiteralPath (Join-Path $x ('package/' + $f)) -Destination (Join-Path $dest (Split-Path $f -Leaf)) -Force
        }
        Write-Host "$($p.Name) $($p.Version): fetched, $got"
    }
    exit 0
}
catch {
    Write-Host "fetch-xterm: $($_.Exception.Message)"
    exit 1
}
finally {
    if (Test-Path $work) { Remove-Item -LiteralPath $work -Recurse -Force }
}
