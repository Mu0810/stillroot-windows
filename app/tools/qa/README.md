# QA kit for Stillroot for Windows

For the tester who checks a build. Run everything from `Root` in Windows PowerShell; no admin rights.

1. Build first: `powershell -NoProfile -ExecutionPolicy Bypass -File app\build.ps1 -Stage app` makes `app\publish\win-x64`.
2. Fixtures, so purge and installer have something to show:
   `powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\fixtures.ps1 -Create`
   It makes `%TEMP%\stillroot-qa-<id>\stillroot-qa-web` (package.json and node_modules), lists that folder in
   `%USERPROFILE%\.config\mole\purge_paths.txt` and writes `%USERPROFILE%\Downloads\stillroot-qa-<id>.msi`
   (1.5 KB, an installer header only, dated 30 days back). It records every path and the SHA256 of
   `purge_paths.txt` and `whitelist.txt` in `%LOCALAPPDATA%\Stillroot\qa-fixtures\state.json`.
3. Start the app in safe mode: `powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\start-safe.ps1`
   It sets `STILLROOT_SAFE=1`, starts `app\publish\win-x64\Stillroot.exe` and waits for the SAFE MODE badge (exit 0).
   Without the badge it closes the app again (exit 1). In safe mode every real run is refused and logged to
   `%LOCALAPPDATA%\Stillroot\safe-mode.log`, and every Mole child runs with `MOLE_DRY_RUN=1`.
4. Check by hand, for example: the Purge and Installer previews list the fixtures; the Console page opens Mole's
   three pickers as dry runs (click into the console, press Q to close a picker); Purge in the console, Remove in the
   console and Uninstall in the console end in a safe-mode refusal that names the exact command.
   Do not run the app without safe mode while the fixtures exist: a real purge or installer run would offer them.
5. Remove the fixtures: `powershell -NoProfile -ExecutionPolicy Bypass -File app\tools\qa\fixtures.ps1 -Remove`
   It deletes only the recorded paths, restores `purge_paths.txt` and `whitelist.txt`, and fails (exit 1) unless
   both match their SHA256 (or absence) from before `-Create`.

`app\build.ps1 -Stage app -WithFixtures` does steps 2 and 5 around its UI Automation smoke.
