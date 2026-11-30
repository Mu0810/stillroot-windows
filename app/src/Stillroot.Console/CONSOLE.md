# Stillroot.Console: the embedded Mole console

`ConsoleView` is a WinUI 3 control that runs one process in a real pseudo console (ConPTY) and shows it with xterm.js in a WebView2. The user drives Mole's key pickers and answers Mole's own `Continue? (y/N)` in it with the keyboard. The control has no Mole rules: the host decides what may start.

This is the copy in `app\src\Stillroot.Console` that the app builds and ships (r4-review #11). `Root\console` keeps the console task's evidence and is not built any more.

Versions as SPIKE.md: net10.0-windows10.0.19041.0, Microsoft.WindowsAppSDK 2.7.0, Platforms x64 and ARM64. xterm.js `@xterm/xterm` 6.0.0 and `@xterm/addon-fit` 0.11.0, MIT, from registry.npmjs.org.

## Layout (Root\app\src)
- `Stillroot.Console\`: the library. `ConsoleView.cs` (control), `PseudoConsoleSession.cs` (ConPTY, Job Object, reader and exit threads), `ConsoleStartRequest.cs` (request, decision, result, event args), `NativeMethods.cs`, this file, `fetch-xterm.ps1`.
- `Stillroot.Console\ConsoleWeb\`: `index.html`, `console.js`, `vendor\xterm\` (xterm.js, xterm.css, LICENSE, package.json), `vendor\addon-fit\` (addon-fit.js, LICENSE, package.json).
- `Stillroot.Console.Harness\`: unpackaged WinUI 3 x64 app that hosts ConsoleView from XAML and runs the checks, and `run-harness.ps1`.
- `fetch-xterm.ps1`: downloads the two pinned tarballs, checks their npm sha512, copies the files into `ConsoleWeb\vendor\` (scratch folder `app\bin\.fetch-xterm`). Rerun is a no-op. Only needed to change the pin.
- MSBuild settings come from `app\Directory.Build.props` and `app\nuget.config` (the console's empty Directory.Build files were not copied).
- Generated, never ship: `bin\`, `obj\`, `app\bin\console\` (harness logs, `CONSOLE-OK.txt`, its `.webview2-data`).

## API (namespace Stillroot.Console)
`ConsoleView : UserControl`. Create it on the UI thread. `StartAsync` and `ReadBufferAsync` must be called on the UI thread; `Kill` and `SendInputAsync` work from any thread.

| Member | What it does |
|---|---|
| `Task<ConsoleStartResult> StartAsync(ConsoleStartRequest)` | 1) `StartPolicy` decides; no policy = deny. Denied: nothing starts, the terminal shows `Not started: <reason>`, the result has `Started=false` and `NotStartedReason`. 2) Waits for the terminal page (30 s, else `TimeoutException`). 3) Runs `PreStartHook`; if it throws, the exception comes out of `StartAsync` and nothing starts. 4) Asks the page for its current size (1 s at most). 5) Clears the terminal and starts the process. One process at a time (`InvalidOperationException` otherwise). `CreateProcess` errors come out as `Win32Exception`. |
| `event Exited (ConsoleExitedEventArgs.ExitCode)` | On the UI thread, after the root process exited, the pseudo console closed and all output reached xterm.js. |
| `event PageProblem (string)` | On the UI thread when the page's browser process failed (`CoreWebView2.ProcessFailed`). Waiting reads fail at once; a renderer that exited or hung is replaced by reloading the page (the screen is lost, the process keeps running). |
| `void Kill()` | `TerminateJobObject` on the job: the whole tree ends, exit code 1. No-op when idle. During `StartAsync`, cancels the start. |
| `Task<bool> SendInputAsync(string)` | Writes UTF-8 to the console input. `false` when nothing runs. Used by the harness checks only: Stillroot.App never calls it (build.ps1 fails if it does). |
| `Task<string> ReadBufferAsync()` | The visible screen as text: one line per row, wrapped rows joined, trailing spaces and blank lines trimmed. It first flushes all output read so far, then asks the page after xterm parsed it. No scrollback. |
| `StartPolicy` | `Func<ConsoleStartRequest, ConsoleStartDecision>?`. `ConsoleStartDecision.Allow()` or `.Deny(reason)`. |
| `PreStartHook` | `Func<ConsoleStartRequest, Task>?`. Runs only for allowed requests, just before the process is created. |
| `WebView2UserDataFolder` | Default `%LOCALAPPDATA%\Stillroot\WebView2`. Set before the control loads. All views on one folder share one WebView2 environment with the default options. |
| `IsRunning`, `Columns`, `Rows` | State; `Columns`/`Rows` follow the control size. |

`ConsoleStartRequest(exePath, arguments, workingDirectory, environment)`: immutable, so the policy and the hook see exactly what starts.
- `exePath`: fully qualified; no PATH search.
- `arguments`: one token each, quoted by the control with the CommandLineToArgvW rules; no shell.
- `workingDirectory`: fully qualified, or null for the app's current folder.
- `environment`: changes on top of the app's environment; a value sets, null removes. Empty: inherit unchanged. The control sets nothing itself (no TERM).

## How a run works
1. Two pipes, `CreatePseudoConsole` at the terminal's current size, a reader thread on the output pipe.
2. A Job Object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE`.
3. `CreateProcessW` with `EXTENDED_STARTUPINFO_PRESENT`, the pseudo console attribute, `STARTF_USESTDHANDLES` with null handles (SPIKE.md), `CREATE_SUSPENDED`. Into the job, then resumed, so every descendant is in the job. If the job assignment fails the child is terminated and nothing runs.
4. Output: UTF-8 decoded with a streaming decoder, batched once per dispatcher turn, posted to the page as JSON, written with `term.write`.
5. Resize: a ResizeObserver runs the fit addon; a size change goes to the host and to `ResizePseudoConsole`. A hidden or collapsed page (navigated away, window minimised) reports no size, so the console never shrinks to 2x1 (that left the next run unreadable); the host asks again (`fit`) when the view is loaded again and before each start.
6. Exit: wait for the process, wait up to 1 s for 200 ms of quiet output (last frame), close the job (kills anything left), `ClosePseudoConsole`, join the reader, then raise `Exited`.
7. If the app dies, the OS closes the job handle and the tree dies with it.

Page hardening: CSP `default-src 'none'; script-src 'self'` (styles inline for xterm), navigation outside `https://stillroot-console.example/` cancelled, new windows blocked, messages from other origins ignored, dev tools, context menu, browser accelerator keys (F5, Ctrl+P, find, zoom) and host objects off. The page has no scripted-input seam: keys reach the process only from the user's keyboard through xterm's `onData`. Focus that reaches the page (Tab, a click, UI Automation `SetFocus`) goes to the terminal.

## In the app (R4)
- `Stillroot.App\ConsoleRunner.cs` implements `IInteractiveRunner`. Every start goes through the Core `CommandPolicy` first, safe mode included; the console channel allows only `uninstall`, `purge` and `installer`, with `--dry-run` in both modes and the real form only in normal mode after the confirm dialog (`UserConfirmed`). The view's `StartPolicy` then admits only that one approved start: `layout.MoExe`, `%USERPROFILE%` as the working folder, the piped runs' cleaned environment (`EngineEnvironment.Changes`, with `MOLE_DRY_RUN=1` in safe mode). The pre-start hook writes `%USERPROFILE%\.cache\mole\update-check.json` (ENGINE.md); if it fails, Mole does not start. No timeout; Stop kills the tree.
- `Stillroot.App\ConsolePanel.cs`: status line (Core `ConsoleScreen` reads the screen in Mole's fixed words, never a listed name), the view and Stop. The Console page runs the three `--dry-run` pickers; the Uninstall, Purge and Installer pages make their console only after the preview, the confirm dialog and the policy allowed the real start.
- `Continue? (y/N)`: the user answers it in the console. The app never sends a key and never answers a prompt.
- While a real run is live, leaving its page or closing the window asks first; only Stop or Yes kills it. A dry run ends when its page is left.

## Hosting notes
1. `<ProjectReference Include="..\Stillroot.Console\Stillroot.Console.csproj" />` in a WinUI 3 app built like SPIKE.md (`WindowsPackageType=None`, `WindowsAppSDKSelfContained=true`, `SelfContained=true`, `EnableMsixTooling=true`).
2. The control has no XAML file, no .xbf, no .resw and no ResourceDictionary: nothing to merge.
3. .pri: the library's `Stillroot.Console.pri` holds only an empty map; the app build merges it.
4. Web assets: `dotnet build` of the app puts them at `<app>\Stillroot.Console\ConsoleWeb\`; `dotnet publish` puts them at `<app>\ConsoleWeb\`. ConsoleView looks in that order and fails the start (`FileNotFoundException` from `StartAsync`) when neither has `index.html`. build.ps1 checks every file in both publish folders against the source.
5. The app's publish copies its loose .xbf files (Stillroot.App.csproj target); without them the published exe dies with 0xC000027B.
6. Kill() before you drop a running ConsoleView; the control does not kill on Unloaded.
7. Needs the WebView2 Runtime (Evergreen; 158 on the dev PC).

## Harness
`powershell -NoProfile -ExecutionPolicy Bypass -File <Root>\app\src\Stillroot.Console.Harness\run-harness.ps1` from any shell (build.ps1 runs it). It dot-sources `app\tools\dotnet-env.ps1` (SPIKE.md env vars, process only), builds both projects Release x64 without build servers, starts the harness with `--selftest app\bin\console\logs\harness-result.json --mole <Root>\engine\mole\mo.exe --webview2-data app\bin\console\.webview2-data` and waits up to 900 s. Exit 0 all passed; 1 a check failed or timed out; 2 build or setup failed. It deletes `app\bin\console\CONSOLE-OK.txt` and its logs first.

The harness shows its window without activating it, uses no keyboard or mouse automation, sends input only by `SendInputAsync` and reads output only by `ReadBufferAsync`. Its policy allows exactly four command lines. Mole only ever gets `Q`.

| Check | Passes when |
|---|---|
| deny | No policy: `mo.exe --version` denied with "No start policy is set.". Harness policy: `mo.exe clean` denied and the reason is on screen. A throwing pre-start hook: `StartAsync` throws, nothing starts. After 2 s no new child process of the harness, the hook never ran, `IsRunning` false. |
| version | `mo.exe --version`: exit 0, screen shows `Mole version 1.47.0`, the hook ran once and before the process existed. |
| uninstall-picker | `mo.exe uninstall --dry-run`: screen shows `Select Applications to Uninstall`, `SendInputAsync("Q")`, screen shows `No applications selected`, the process exits. |
| resize | A PowerShell loop prints `SIZE <cols>x<rows>`. It prints the starting size; the control shrinks by 280x160 px; it prints the new `Columns`x`Rows`; `SendInputAsync("x")` ends it with exit 0. |
| kill | `cmd.exe /c ping -n 60 127.0.0.1`: once `PING.EXE` is under cmd.exe, `Kill()`; `Exited` within 10 s with exit 1; no process of the tree and no conhost.exe child left after 5 s. |

Keyboard input through the page (xterm `onData`) is covered by the app's UI Automation smoke (`app\tools\uia-smoke.ps1`): it focuses the terminal with UI Automation and types `Q` into Mole's pickers.

## Not tested
- ARM64: the library compiles for win-arm64; nothing ran on ARM64. The harness is x64 only.
- Real (non-dry-run) uninstall, purge and installer runs, any `y` answer, Mole's search prompt (`/`), Mole's analyze and status TUIs.
- A renderer crash and the page reload after it (`PageProblem`).
- Windows 10, high DPI changes while running, very large or fast output (no flow control), mouse reporting, paste, IME input, screen readers.
- Elevated children (an elevated child cannot be put in this job).
