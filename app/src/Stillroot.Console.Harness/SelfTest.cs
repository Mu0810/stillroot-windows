using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.UI.Xaml.Controls;

namespace Stillroot.Console.Harness;

/// <summary>
/// The five ConsoleView checks. Input goes in only through SendInputAsync, output
/// comes back only through ReadBufferAsync. Mole gets "Q" and nothing else; it never sees "y".
/// Results hold no screen text (the picker shows real app names); a failed check dumps its screen
/// to logs\harness-fail-<check>.txt for diagnosis.
/// </summary>
internal sealed class SelfTest
{
    private const string DenyReason = "Harness policy: only the harness test commands may run.";
    private const string ResizeScript = """
        $last = ''
        $end = [DateTime]::UtcNow.AddSeconds(60)
        while ([DateTime]::UtcNow -lt $end) {
          $s = 'SIZE ' + [Console]::WindowWidth + 'x' + [Console]::WindowHeight
          if ($s -ne $last) { [Console]::WriteLine($s); $last = $s }
          if ([Console]::KeyAvailable) { [void][Console]::ReadKey($true); exit 0 }
          Start-Sleep -Milliseconds 100
        }
        exit 3
        """;

    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
    private static readonly string[] PingArgs = ["/c", "ping", "-n", "60", "127.0.0.1"];
    private static readonly string[] ResizeArgs =
        ["-NoLogo", "-NoProfile", "-EncodedCommand", Convert.ToBase64String(Encoding.Unicode.GetBytes(ResizeScript))];

    private readonly MainWindow _window;
    private readonly ConsoleView _view;
    private readonly string _mole;
    private readonly string _home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    private readonly List<string[]> _allowed;
    private readonly List<Dictionary<string, object?>> _results = [];
    private int _hookCalls;
    private bool _hookSawRunning;
    private string _logDir = "";

    public SelfTest(MainWindow window, string mole)
    {
        _window = window;
        _view = window.ConsoleView;
        _mole = mole;
        _allowed =
        [
            [mole, "--version"],
            [mole, "uninstall", "--dry-run"],
            [PowerShell, .. ResizeArgs],
            [Cmd, .. PingArgs],
        ];
    }

    public async Task<bool> RunAsync(string resultPath)
    {
        _logDir = Path.GetDirectoryName(Path.GetFullPath(resultPath))!;
        bool allPass = false;
        string? error = null;
        string window = "shown without activation";
        try
        {
            if (!Path.IsPathFullyQualified(_mole) || !File.Exists(_mole)) throw new FileNotFoundException("mo.exe not found: pass --mole <full path>.");
            _view.StartPolicy = Policy;
            _view.PreStartHook = _ =>
            {
                _hookCalls++;
                _hookSawRunning |= _view.IsRunning;
                return Task.CompletedTask;
            };

            try
            {
                await _view.ReadBufferAsync(); // waits for the terminal page
            }
            catch (TimeoutException)
            {
                window = "activated (content did not load while inactive)";
                _window.Activate();
                await _view.ReadBufferAsync();
            }

            await Run("deny", DenyAsync);
            await Run("version", VersionAsync);
            await Run("uninstall-picker", UninstallPickerAsync);
            await Run("resize", ResizeAsync);
            await Run("kill", KillAsync);
            allPass = _results.Count == 5 && _results.All(r => r["pass"] is true);
        }
        catch (Exception ex)
        {
            error = $"{ex.GetType().Name}: {ex.Message}";
        }

        var report = new Dictionary<string, object?>
        {
            ["allPass"] = allPass,
            ["error"] = error,
            ["window"] = window,
            ["terminal"] = $"{_view.Columns}x{_view.Rows}",
            ["checks"] = _results,
        };
        File.WriteAllText(resultPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        _window.SetStatus(allPass ? "All checks passed" : "Checks failed: " + (error ?? "see results"));
        return allPass;
    }

    private ConsoleStartDecision Policy(ConsoleStartRequest r)
    {
        string[] argv = [r.ExePath, .. r.Arguments];
        bool known = _allowed.Any(a => a.Length == argv.Length
            && string.Equals(a[0], argv[0], StringComparison.OrdinalIgnoreCase)
            && a.Skip(1).SequenceEqual(argv.Skip(1), StringComparer.Ordinal));
        return known ? ConsoleStartDecision.Allow() : ConsoleStartDecision.Deny(DenyReason);
    }

    private async Task Run(string name, Func<Task<string>> check)
    {
        _window.SetStatus("Running: " + name);
        var sw = Stopwatch.StartNew();
        bool pass;
        string detail;
        try
        {
            detail = await check();
            pass = true;
        }
        catch (Exception ex)
        {
            pass = false;
            detail = $"FAIL {ex.GetType().Name}: {ex.Message}";
            try { File.WriteAllText(Path.Combine(_logDir, $"harness-fail-{name}.txt"), await _view.ReadBufferAsync()); }
            catch (Exception) { /* diagnostics only */ }
        }
        await StopIfRunningAsync();
        _results.Add(new() { ["name"] = name, ["pass"] = pass, ["detail"] = detail, ["ms"] = sw.ElapsedMilliseconds });
    }

    // 1. A denied request starts nothing: no policy (default deny), a policy deny, and a failing pre-start hook.
    private async Task<string> DenyAsync()
    {
        List<ProcessTree.Entry> before = ProcessTree.ChildrenOf(Environment.ProcessId);
        int hooks = _hookCalls;

        _view.StartPolicy = null;
        ConsoleStartResult noPolicy = await _view.StartAsync(Mole("--version"));
        _view.StartPolicy = Policy;
        if (noPolicy.Started || noPolicy.NotStartedReason != "No start policy is set.")
            throw new CheckFailed("with no policy, mo.exe --version was not denied");

        ConsoleStartResult clean = await _view.StartAsync(Mole("clean"));
        if (clean.Started || clean.NotStartedReason != DenyReason) throw new CheckFailed("mo.exe clean was not denied");
        await WaitForTextAsync("Not started: " + DenyReason, TimeSpan.FromSeconds(5));

        Func<ConsoleStartRequest, Task>? hook = _view.PreStartHook;
        _view.PreStartHook = _ => throw new IOException("pre-start hook failed on purpose");
        bool hookStopped = false;
        try
        {
            await _view.StartAsync(Mole("--version"));
        }
        catch (IOException)
        {
            hookStopped = true;
        }
        finally
        {
            _view.PreStartHook = hook;
        }
        if (!hookStopped) throw new CheckFailed("a failing pre-start hook did not stop the start");

        await Task.Delay(2000);
        List<ProcessTree.Entry> added = ProcessTree.ChildrenOf(Environment.ProcessId)
            .Where(p => !before.Any(b => b.Pid == p.Pid)).ToList();
        if (added.Count > 0) throw new CheckFailed("new child processes: " + string.Join(", ", added.Select(p => p.Name)));
        if (_hookCalls != hooks) throw new CheckFailed("the pre-start hook ran for a denied request");
        if (_view.IsRunning) throw new CheckFailed("IsRunning is true after denied requests");
        return "no policy: --version denied; policy: mo.exe clean denied, reason on screen; throwing hook: not started; " +
               "no new child process after 2 s; hook not run";
    }

    // 2. mo.exe --version in the console.
    private async Task<string> VersionAsync()
    {
        int hooks = _hookCalls;
        Task<int> exit = ExitAsync(TimeSpan.FromSeconds(60));
        ConsoleStartResult r = await _view.StartAsync(Mole("--version"));
        if (!r.Started) throw new CheckFailed("not started: " + r.NotStartedReason);
        int code = await exit;
        await WaitForTextAsync("Mole version 1.47.0", TimeSpan.FromSeconds(5));
        if (code != 0) throw new CheckFailed($"exit code {code}");
        if (_hookCalls != hooks + 1 || _hookSawRunning) throw new CheckFailed("the pre-start hook did not run exactly once before the start");
        return "screen shows \"Mole version 1.47.0\"; exit 0; pre-start hook ran once, before the process existed";
    }

    // 3. Mole's own key picker works in the console: open it, send Q (never y), see it quit.
    private async Task<string> UninstallPickerAsync()
    {
        Task<int> exit = ExitAsync(TimeSpan.FromSeconds(300));
        ConsoleStartResult r = await _view.StartAsync(Mole("uninstall", "--dry-run"));
        if (!r.Started) throw new CheckFailed("not started: " + r.NotStartedReason);
        await WaitForTextAsync("Select Applications to Uninstall", TimeSpan.FromSeconds(240), whileRunning: true);
        if (!await _view.SendInputAsync("Q")) throw new CheckFailed("SendInputAsync(\"Q\") returned false");
        await WaitForTextAsync("No applications selected", TimeSpan.FromSeconds(30));
        int code = await exit;
        return $"picker opened (\"Select Applications to Uninstall\"); sent Q; \"No applications selected\"; exit {code}";
    }

    // 4. The pseudo console follows the control size, and the child sees it.
    private async Task<string> ResizeAsync()
    {
        int c1 = _view.Columns, r1 = _view.Rows;
        Task<int> exit = ExitAsync(TimeSpan.FromSeconds(90));
        ConsoleStartResult r = await _view.StartAsync(new ConsoleStartRequest(PowerShell, ResizeArgs, _home));
        if (!r.Started) throw new CheckFailed("not started: " + r.NotStartedReason);
        try
        {
            await WaitForTextAsync($"SIZE {c1}x{r1}", TimeSpan.FromSeconds(30), whileRunning: true);

            _view.Width = Math.Max(320, _view.ActualWidth - 280);
            _view.Height = Math.Max(200, _view.ActualHeight - 160);
            int c2 = c1, r2 = r1;
            var lastChange = DateTime.UtcNow;
            var end = DateTime.UtcNow.AddSeconds(10);
            while (DateTime.UtcNow < end)
            {
                await Task.Delay(100);
                if (_view.Columns != c2 || _view.Rows != r2)
                {
                    (c2, r2) = (_view.Columns, _view.Rows);
                    lastChange = DateTime.UtcNow;
                }
                else if ((c2, r2) != (c1, r1) && DateTime.UtcNow - lastChange > TimeSpan.FromMilliseconds(600))
                {
                    break;
                }
            }
            if ((c2, r2) == (c1, r1)) throw new CheckFailed("the terminal size did not change with the control size");
            await WaitForTextAsync($"SIZE {c2}x{r2}", TimeSpan.FromSeconds(15), whileRunning: true);

            // End the child with a key through the console input (the shipped page has no scripted-input seam;
            // keyboard input through the page is covered by the app's UI Automation smoke).
            if (!await _view.SendInputAsync("x")) throw new CheckFailed("SendInputAsync(\"x\") returned false");
            int code = await exit;
            if (code != 0) throw new CheckFailed($"exit code {code} (3 = the key never arrived)");
            return $"control resized: terminal {c1}x{r1} -> {c2}x{r2}; child printed \"SIZE {c1}x{r1}\" then \"SIZE {c2}x{r2}\"; " +
                   "key sent with SendInputAsync ended it, exit 0";
        }
        finally
        {
            _view.Width = double.NaN;
            _view.Height = double.NaN;
        }
    }

    // 5. Kill() ends the whole tree.
    private async Task<string> KillAsync()
    {
        Task<int> exit = ExitAsync(TimeSpan.FromSeconds(60));
        ConsoleStartResult r = await _view.StartAsync(new ConsoleStartRequest(Cmd, PingArgs, _home));
        if (!r.Started) throw new CheckFailed("not started: " + r.NotStartedReason);

        List<ProcessTree.Entry> tree;
        var end = DateTime.UtcNow.AddSeconds(15);
        while (true)
        {
            List<ProcessTree.Entry> snap = ProcessTree.Snapshot();
            List<ProcessTree.Entry> below = ProcessTree.Descendants(r.ProcessId, snap);
            if (below.Any(p => p.Name.Equals("PING.EXE", StringComparison.OrdinalIgnoreCase))
                && snap.FirstOrDefault(p => p.Pid == r.ProcessId) is { Name.Length: > 0 } root)
            {
                tree = [root, .. below];
                break;
            }
            if (exit.IsCompleted) throw new CheckFailed("cmd.exe exited before ping.exe started");
            if (DateTime.UtcNow > end) throw new CheckFailed("ping.exe never appeared under cmd.exe");
            await Task.Delay(200);
        }
        Dictionary<int, DateTime?> started = tree.ToDictionary(p => p.Pid, p => StartTime(p.Pid));

        var sw = Stopwatch.StartNew();
        _view.Kill();
        int code = await exit;
        long exitMs = sw.ElapsedMilliseconds;
        if (exitMs > 10000) throw new CheckFailed($"Exited came {exitMs} ms after Kill()");
        if (code != 1) throw new CheckFailed($"exit code {code}, expected 1");

        // Alive = same pid and name still listed, and the same start time when it was readable.
        bool Alive(ProcessTree.Entry p, List<ProcessTree.Entry> snap) =>
            snap.Any(s => s.Pid == p.Pid && s.Name.Equals(p.Name, StringComparison.OrdinalIgnoreCase))
            && (started[p.Pid] is not { } t || StartTime(p.Pid) == t);

        List<ProcessTree.Entry> alive = tree, hosts;
        var gone = DateTime.UtcNow.AddSeconds(5);
        while (true)
        {
            List<ProcessTree.Entry> snap = ProcessTree.Snapshot();
            alive = alive.Where(p => Alive(p, snap)).ToList();
            // The pseudo console host (conhost.exe) is our child, not the tree's; ClosePseudoConsole must end it too.
            hosts = snap.Where(p => p.ParentPid == Environment.ProcessId && p.Name.Equals("conhost.exe", StringComparison.OrdinalIgnoreCase)).ToList();
            if ((alive.Count == 0 && hosts.Count == 0) || DateTime.UtcNow > gone) break;
            await Task.Delay(200);
        }
        if (alive.Count > 0) throw new CheckFailed("still running: " + string.Join(", ", alive.Select(p => $"{p.Name} {p.Pid}")));
        if (hosts.Count > 0) throw new CheckFailed($"{hosts.Count} conhost.exe left after the pseudo console closed");
        return $"tree {string.Join(" > ", tree.Select(p => p.Name))} ({tree.Count} processes); Kill() -> Exited in {exitMs} ms, exit 1; " +
               "none of the tree left; no conhost.exe left";
    }

    private ConsoleStartRequest Mole(params string[] args) => new(_mole, args, _home);

    private Task<int> ExitAsync(TimeSpan timeout)
    {
        var tcs = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<ConsoleExitedEventArgs>? handler = null;
        handler = (_, e) =>
        {
            _view.Exited -= handler;
            tcs.TrySetResult(e.ExitCode);
        };
        _view.Exited += handler;
        return WithTimeout(tcs.Task, timeout, "the process did not exit");
    }

    private static async Task<T> WithTimeout<T>(Task<T> task, TimeSpan timeout, string what)
    {
        if (await Task.WhenAny(task, Task.Delay(timeout)) != task) throw new CheckFailed($"{what} within {timeout.TotalSeconds:0} s");
        return await task;
    }

    private async Task WaitForTextAsync(string text, TimeSpan timeout, bool whileRunning = false)
    {
        var end = DateTime.UtcNow + timeout;
        while (true)
        {
            bool running = _view.IsRunning;
            if ((await _view.ReadBufferAsync()).Contains(text, StringComparison.Ordinal)) return;
            if (whileRunning && !running) throw new CheckFailed($"the process exited before the screen showed \"{text}\"");
            if (DateTime.UtcNow > end) throw new CheckFailed($"the screen did not show \"{text}\" within {timeout.TotalSeconds:0} s");
            await Task.Delay(250);
        }
    }

    private async Task StopIfRunningAsync()
    {
        if (!_view.IsRunning) return;
        Task<int> exit = ExitAsync(TimeSpan.FromSeconds(15));
        _view.Kill();
        try { await exit; } catch (CheckFailed) { /* reported by the check itself */ }
    }

    private static DateTime? StartTime(int pid)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.HasExited ? null : p.StartTime;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private sealed class CheckFailed(string message) : Exception(message);
}
