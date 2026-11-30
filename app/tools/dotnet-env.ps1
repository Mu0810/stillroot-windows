# Process-only .NET setup from spike\SPIKE.md. Dot-source it; it never touches the User or Machine PATH,
# installs no certificate and needs no admin. Root is two folders up from this file (Root\app\tools).
$script:StillrootRoot = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$env:DOTNET_ROOT = Join-Path $script:StillrootRoot '.tools\dotnet'
if (-not (($env:PATH -split ';') -contains $env:DOTNET_ROOT)) { $env:PATH = "$env:DOTNET_ROOT;$env:PATH" }
$env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
$env:DOTNET_NOLOGO = '1'
$env:DOTNET_ADD_GLOBAL_TOOLS_TO_PATH = 'false'
$env:DOTNET_GENERATE_ASPNET_CERTIFICATE = 'false'
$env:DOTNET_CLI_HOME = Join-Path $script:StillrootRoot '.tools\dotnet-home'
$env:NUGET_PACKAGES = Join-Path $script:StillrootRoot '.tools\nuget\packages'
$env:NUGET_HTTP_CACHE_PATH = Join-Path $script:StillrootRoot '.tools\nuget\http-cache'
$script:Dotnet = Join-Path $env:DOTNET_ROOT 'dotnet.exe'
