Stillroot for Windows {{VERSION}} ({{ARCH}})

Stillroot is a desktop disk cleanup app: clean, uninstall, optimize, analyze, status, purge, installer and
history. It shows a preview first and asks before anything is removed.

Stillroot app made by Manish.
Cleaning engine: Mole by tw93 and contributors, GPL-3.0, included unmodified.
Copyright 2026 Manish. All rights reserved. LICENSE covers the original Stillroot code only; every bundled
third-party part keeps its own licence (THIRD-PARTY-NOTICES.txt).

Start
  1. Unzip this zip into a folder of its own, for example %LOCALAPPDATA%\Programs\Stillroot.
  2. Run Stillroot.exe. It needs no install and no admin rights.
  Safe mode refuses every real run and allows previews only: set STILLROOT_SAFE=1, then start Stillroot.exe.

Needs
  {{SYSTEM}}
  The WebView2 Runtime for the Console page (Windows 11 has it built in).
{{ARM64_NOTE}}
Files
  engine\mole      Mole for Windows 1.47.0, unmodified (GPL-3.0). When Stillroot starts, it checks every file
                   against engine\mole.sha256; if one changed, it runs no Mole command.
  engine\source    Mole's source code for that release (see THIRD-PARTY-NOTICES.txt).
  licenses         Licence texts of the other bundled parts.
  Stillroot keeps its logs and WebView2 data in %LOCALAPPDATA%\Stillroot. Mole keeps its settings and logs in
  %USERPROFILE%\.config\mole and its caches in %USERPROFILE%\.cache\mole.

Remove
  Close Stillroot and delete its folder. To remove its data as well, delete %LOCALAPPDATA%\Stillroot.
