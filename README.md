# Stillroot

**for Windows**

A native Windows app for the Mole cleaning engine. It shows you what it would remove first, and deletes nothing until you confirm the list.

![version 0.3.1](https://img.shields.io/badge/version-0.3.1-8a5cf6)
![tested on Windows 11 x64](https://img.shields.io/badge/tested%20on-Windows%2011%20x64-0078d4)
![build from source](https://img.shields.io/badge/install-build%20from%20source-555555)
![licence: all rights reserved](https://img.shields.io/badge/licence-all%20rights%20reserved-555555)

![Stillroot Clean page with a dry-run preview: 537.2MB, 61 items](docs/images/clean-preview.png)

_Safe-mode test capture; private system values redacted._

## Gallery

![Clean confirm dialog listing the items to remove](docs/images/clean-confirm.png)

_Safe-mode test capture; private system values redacted._

![Settings engine card: version, signer, integrity, safe mode](docs/images/settings-engine.png)

_Safe-mode test capture; private system values redacted._

## Features

- **Dashboard**: a health score and a quick look at the PC.
- **Analysis**: what takes up disk space.
- **History**: past sessions and operations.
- **Preview-first cleanup**: Clean shows a dry run first, then asks before it removes anything.
- **Optimize**: preview the changes, then apply them after a confirm.
- **Uninstall, Purge and Installer pickers**: pick apps, project folders or installer files in Mole's own picker.
- **Embedded console**: Mole runs in a terminal inside the app. Stillroot never types into it.

## How it works

```mermaid
flowchart TD
    Pages["Pages (WinUI 3)"] --> MoleService
    MoleService --> Runners["EngineRunners (piped/direct)"]
    Runners -. "checks first" .-> Policy["Policy\CommandPolicy"]
    Pages --> ConsoleRunner
    ConsoleRunner -. "checks first" .-> Policy
    ConsoleRunner --> ConPTY["Stillroot.Console (ConPTY)"]
    Runners --> Engine["Mole engine (fetched, unmodified)"]
    ConPTY --> Engine
```

Text version:

1. Pages -> MoleService -> EngineRunners (piped/direct, checked by CommandPolicy) -> Mole engine.
2. Pages -> ConsoleRunner (checked by CommandPolicy) -> Stillroot.Console (ConPTY) -> Mole engine.
3. The Mole engine is fetched by `engine/fetch-engine.ps1` and used unmodified; it is not in this repo.

## How to use

This repo is source only. There is no GitHub release and no installer.

1. Build it with the steps in [BUILD.md](BUILD.md).
2. `powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage app` runs the tests and a safe-mode UI check, then publishes `app\publish\win-x64\Stillroot.exe`.
3. Run that `Stillroot.exe`.

**Safe mode.** Set `STILLROOT_SAFE=1` before you start the app:

```powershell
$env:STILLROOT_SAFE = '1'
.\app\publish\win-x64\Stillroot.exe
```

In safe mode only reads and dry runs run. Every real clean, optimize, uninstall, purge and installer run is refused and logged. A "SAFE MODE" badge shows in the title bar.

## Tested

| Area | Result |
|---|---|
| x64 UI, safe mode, every page | pass |
| Dry-run previews (clean, optimize, uninstall, purge, installer) | pass |
| Real runs refused in safe mode | pass |
| Unit tests | 312 of 312 pass |
| Source build, Release | 0 warnings, 0 errors |

Not tested yet:

- Real cleanup jobs (clean, optimize, uninstall, purge, installer).
- The live Stop dialog during a real job.
- ARM64 at run time. The ARM64 build was only checked by its PE headers.
- Windows 10 (the manifest allows it).

## Legal

From [LICENSE](LICENSE):

> Copyright 2026 Manish. All rights reserved.

For the original Stillroot code and assets (LICENSE, Scope):

> No licence to copy, change or share these is granted, except as the law allows.

This repo is public. Under the [GitHub Terms of Service](https://docs.github.com/en/site-policy/github-terms/github-terms-of-service#5-license-grant-to-other-users), people can view and fork public repos on GitHub.

Cleaning engine: Mole by tw93 and contributors, GPL-3.0, fetched unmodified, not part of this repo. See [github.com/tw93/Mole](https://github.com/tw93/Mole). Stillroot is not made or endorsed by tw93.

Third-party parts keep their own licences: xterm.js 6.0.0 and addon-fit 0.11.0 (MIT) in app/src/Stillroot.Console/ConsoleWeb/vendor, and the CsWinRT licence text. Test fixtures are not covered by the all-rights-reserved terms. See LICENSE.
