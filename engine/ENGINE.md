# Mole engine contract (Stillroot for Windows)

Mole CLI for Windows 1.47.0 (V1.47.0-windows), x64. Zip SHA256 `fdb3914ed3fa3592367bad8e68164f897032d66a0a69b26a8e1662f8efa1a149`.
Fetch: `powershell -NoProfile -ExecutionPolicy Bypass -File engine\fetch-engine.ps1` (pin, SHA256SUMS.txt, API digest; rerun is a no-op; exit 0 ok, 1 hash/download, 2 signature). 30 .ps1/.exe Valid, signer Faberon Technology Limited.
Fixtures: `engine\fixtures\<name>.stdout.txt|.stderr.txt|.meta.json` (argv, exit, time), index `engine\fixtures\index.json`, from `engine\capture-fixtures.ps1`. Real paths and app names: never ship `engine\fixtures`.

## Launch contract
- exe `engine\mole\mo.exe`: runs System32 `powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -Command "& '<dir>\mole.ps1' '<arg>'...; exit $LASTEXITCODE"` (pwsh.exe if that cannot start), returns its exit code, ignores Ctrl+C.
- argv: one token per arg, no shell (`--interval=1s`, `--limit 50`).
- streams: redirect stdin (close it), stdout, stderr; CreateNoWindow. Then no pickers, no update check.
- env: inherit; never set TERM, MOLE_DRY_RUN, MO_ANALYZE_PATH, MO_NO_OPLOG.
- cwd: `%USERPROFILE%`; pass absolute paths.
- spawn ~2.5-3 s per call. Tree: mo.exe > powershell.exe > Go tool; stop it with a Job Object (KILL_ON_JOB_CLOSE) or `taskkill /PID <pid> /T /F`, never mo.exe alone.
- timeouts: 20 s reads; 120 s analyze, uninstall --list; 300 s clean/optimize dry runs.
- direct, same as bin\analyze.ps1 / bin\status.ps1: `bin\analyze.exe --json` with env MO_ANALYZE_PATH=`<path>` (unset = overview; `--debug` adds MOLE_DEBUG=1); `bin\status.exe --json` or `--watch --interval=1s`. mole.ps1 also sets `_MOLE_OPLOG_RUN_COMMAND=<cmd>`, `_MOLE_OPLOG_RUN_ID=<yyyyMMddHHmmss>-<pid>-<rand>` (analyze TUI delete log only). Env beats argv: clear an inherited MO_ANALYZE_PATH. Never run analyze.exe without `--json` (its TUI deletes). status.exe prints JSON whenever piped. Direct: status 0.33 s, overview 2.7 s (`direct-*`).

## Piped encoding
- Go JSON (analyze, status): UTF-8, LF, no BOM or ESC.
- PowerShell JSON (history, uninstall): CRLF, OEM code page (437 here); uninstall escapes non-ASCII as `\uXXXX`, history turns it into `?`.
- Text (help, dry runs): LF, SGR `ESC[..m` even piped, icons as OEM bytes. Decode OEM, strip `\x1b\[[0-9;]*m`, match lines.

## Commands (fixture names)
**--version** (`version`): 6 `Key: value` lines, first `Mole version 1.47.0`. 3.7 s; start-up probe.
**--help** (`help`): SGR text, 2.4 s.
**status** (`status-json`, `status-watch`): one object (health_score, cpu, memory, disks, network...; no temps), 3.4 s. `--watch`: NDJSON, ~2.2 KB per line, 5 lines in 6.4 s, runs until killed (exit 1; no status.exe left).
**analyze** (`analyze-overview`, `analyze-folder`): one object. Overview: `overview:true`, `path:""`, 10 entries (drives, folders, caches), `scan_status:partial`, 7.4 s. Folder adds `total_files`, sorted by size, empty fields omitted, 2.8 s. Bad path: stderr `path does not exist`, exit 1.
**history** (`history`): `logs.operations`, `limit`, `sessions[]`, `operations[]` (empty: no real runs). `--limit` 1-200 else exit 2. 3.1 s.
**uninstall** (`uninstall-list`, `uninstall-dry-run`): JSON array, 61 apps, `size_bytes` may be null. 34.6 s cold, then ~3 s from `%USERPROFILE%\.cache\mole\app_scan_cache_v7.json` (24 h; `--rescan`). Piped `--dry-run` = same bytes.
**clean** (`clean-dry-run`, `clean-dry-run-debug`, `clean-dry-run.clean-list.txt`): sections `? <name>`, items `<name> (<n> items, <size> dry)`, `Potential space: 736.8MB | Items: 54`. 45 s. Paths: `clean-list.txt` (ANSI, CRLF, `#` headers, one path per line). `--debug`: lines on stderr + `mole_debug_session.log`, 37 s. Admin: `--system`, preview too.
**optimize** (`optimize-dry-run`): text, 23 s. Admin-only: Disk Optimization, Network Optimization, System Image. Real run ends with an SFC y/N.
**purge**, **installer** (`purge-dry-run`, `installer-dry-run`): text, ~3 s.

## Console vs pipe
Interactive (lib\core\log.ps1:290) = host ConsoleHost, stdout and stdin not redirected, TERM not `dumb`. In a console: bare `mo` menu; analyze/status TUIs; purge, installer, uninstall pickers (with `--dry-run` too), real runs then `Continue? (y/N)`; uninstall search prompt; optimize SFC y/N; remove y/N; `clean --whitelist`, `purge --paths` open Notepad and wait. Real clean starts at once.
Update check (lib\core\update_check.ps1): interactive, stderr not redirected, MOLE_DRY_RUN not 1, command clean/uninstall/optimize/purge/installer/analyze/status or bare `mo`, no `--json/--watch/--help/--version/--list/--dry-run/--whitelist`. Portable copy: hidden powershell.exe calls `api.github.com/repos/tw93/Mole/releases?per_page=100`. Off without edits: pipe it, or before each console run write `%USERPROFILE%\.cache\mole\update-check.json` = `{"Schema":1,"Key":"<engine\mole full path>|1.47.0|Portable","CheckedTicks":<UtcNow.Ticks>,"Interval":86400,"Latest":""}` (24 h; tested: no lookup, no notice).

## State files (`%USERPROFILE%\.config\mole\`)
- `operations.log`: UTF-8, CRLF, `[yyyy-MM-dd HH:mm:ss] [<cmd> run=<id>] <action> <path> (<detail or ->)`, a `# ==========` header per run, >5 MB -> `.old`. Dry runs write nothing.
- `whitelist.txt`: one path or wildcard per line, `#`/blank skipped, case-insensitive, read as ANSI without BOM (write UTF-8 BOM); unreadable keeps all.
- `purge_paths.txt`: one folder per line, `#` skipped, missing dropped, none -> defaults.
Elevated runs may use another user's `%USERPROFILE%`.

## Failure modes
- Engine missing: no mo.exe, start fails; no mole.ps1, `mo: mole.ps1 not found next to ...` exit 1. Rerun fetch.
- Signature not Valid: fetch exit 2 lists them (HashMismatch = edited). Refuse to run.
- Policy: Bypass beats user/machine policy, not Group Policy or AppLocker/WDAC; `mo --version` fails, PowerShell error on stderr. Show it.
- Timeout: kill the tree, drop partial JSON.
- Exit: 0 ok; 1 error or killed; 2 unknown command/option or bad value.
