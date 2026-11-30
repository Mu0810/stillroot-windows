# Building Stillroot for Windows 0.3.1

Run every command from this folder (Root) in Windows PowerShell 5.1, without admin rights. No Visual Studio is
needed. Root holds `app` (the sources), `engine` (how to fetch the Mole engine) and, once set up, `.tools`.

## 1. .NET SDK 10.0.404, per user

Download the signed installer https://dot.net/v1/dotnet-install.ps1 into Root, then install into `.tools\dotnet`:

    powershell -NoProfile -ExecutionPolicy Bypass -File .\dotnet-install.ps1 -Version 10.0.404 -InstallDir .tools\dotnet

In each new shell, dot-source the setup. It changes only that shell: `DOTNET_ROOT`, `DOTNET_CLI_HOME`,
`NUGET_PACKAGES` and `NUGET_HTTP_CACHE_PATH` point into `.tools`, telemetry is off, and the first run adds no PATH
entry and no HTTPS developer certificate.

    . .\app\tools\dotnet-env.ps1

## 2. The Mole engine

    powershell -NoProfile -ExecutionPolicy Bypass -File engine\fetch-engine.ps1

It downloads `mole-1.47.0-x64.zip` of release V1.47.0-windows, checks it against its pinned SHA256, the
release's SHA256SUMS.txt and the GitHub digest, and extracts it unmodified into `engine\mole`. `engine\ENGINE.md`
says how the app runs it.

## 3. Build

Everything, Release:

    & "$env:DOTNET_ROOT\dotnet.exe" build app\Stillroot.sln -c Release --disable-build-servers
    & "$env:DOTNET_ROOT\dotnet.exe" build-server shutdown

Tests, console harness, x64 and arm64 publish into `app\publish`, selftest and UI Automation smoke (safe mode):

    powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage app

Zips for `dist` (needs the Mole source archive once: `app\tools\fetch-mole-source.ps1`):

    powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage all

No build writes a PDB, and compiled paths start at `/_/` instead of Root (`app\Directory.Build.props`).
