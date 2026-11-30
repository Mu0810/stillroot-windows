using System.Collections;
using System.Diagnostics;
using Stillroot.Core.Processes;
using Stillroot.Core.Runners;
using Xunit;

namespace Stillroot.Tests;

/// <summary>The native launcher with harmless system tools only (cmd.exe, ping.exe, powershell.exe).</summary>
public sealed class RunnerTests
{
    private static readonly string Cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
    private static readonly string PowerShell = Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    [Fact]
    public async Task Timeout_kills_the_whole_process_tree()
    {
        // powershell.exe starts ping.exe, prints its PID and waits on it: a two-level tree like mo.exe > powershell.exe.
        int grandchild = 0;
        var spec = new ProcessSpec
        {
            FileName = PowerShell,
            Arguments =
            [
                "-NoLogo", "-NoProfile", "-NonInteractive", "-Command",
                "$p = Start-Process -FilePath ping.exe -ArgumentList '-n','120','127.0.0.1' -WindowStyle Hidden -PassThru; [Console]::Out.WriteLine('child=' + $p.Id); [Console]::Out.Flush(); Wait-Process -Id $p.Id",
            ],
            StdoutEncoding = TextDecoding.Oem,
            Timeout = TimeSpan.FromSeconds(8),
            OnStdoutLine = line =>
            {
                if (line.StartsWith("child=", StringComparison.Ordinal))
                {
                    grandchild = int.Parse(line["child=".Length..], System.Globalization.CultureInfo.InvariantCulture);
                }
            },
        };

        var clock = Stopwatch.StartNew();
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, CancellationToken.None);
        clock.Stop();

        Assert.True(result.TimedOut);
        Assert.False(result.Succeeded);
        Assert.Equal(string.Empty, result.StdOut); // partial output is dropped on timeout
        Assert.True(grandchild > 0, "the child never reported the grandchild PID");
        Assert.InRange(clock.Elapsed.TotalSeconds, 7, 30);
        Assert.True(HasExited(result.ProcessId), "powershell.exe survived the timeout");
        Assert.True(HasExited(grandchild), "ping.exe (the grandchild) survived the timeout");
    }

    [Fact]
    public async Task Timeout_also_ends_a_stuck_powershell_background_job()
    {
        // Mole's optimize starts a Start-Job child for the Windows Update query; a stuck one must not outlive the timeout.
        var spec = new ProcessSpec
        {
            FileName = PowerShell,
            Arguments = ["-NoLogo", "-NoProfile", "-NonInteractive", "-Command", "$j = Start-Job { Start-Sleep 600 }; Wait-Job $j -Timeout 600 | Out-Null"],
            StdoutEncoding = TextDecoding.Oem,
            Timeout = TimeSpan.FromSeconds(10),
        };

        var clock = Stopwatch.StartNew();
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, CancellationToken.None);
        Assert.True(result.TimedOut);
        Assert.InRange(clock.Elapsed.TotalSeconds, 9, 25);
        Assert.True(HasExited(result.ProcessId));
    }

    [Fact]
    public async Task Cancel_kills_the_tree_and_reports_canceled()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var spec = new ProcessSpec { FileName = Cmd, Arguments = ["/d", "/c", "ping -n 60 127.0.0.1 >nul"], StdoutEncoding = TextDecoding.Oem };
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, cancel.Token);
        Assert.True(result.Canceled);
        Assert.False(result.TimedOut);
        Assert.True(HasExited(result.ProcessId));
    }

    [Fact]
    public async Task Stdin_is_closed_so_a_prompt_cannot_wait()
    {
        // set /p reads stdin; with stdin closed it returns at once instead of waiting for a key.
        var spec = new ProcessSpec
        {
            FileName = Cmd,
            Arguments = ["/d", "/c", "set /p answer=Continue? (y/N) & echo after-prompt"],
            StdoutEncoding = TextDecoding.Oem,
            Timeout = TimeSpan.FromSeconds(15),
        };
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, CancellationToken.None);
        Assert.False(result.TimedOut);
        Assert.Contains("after-prompt", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public void Arguments_round_trip_through_CommandLineToArgvW_one_token_each()
    {
        string[] tokens = ["clean", "--dry-run", "a b", "C:\\Program Files (x86)\\x", "%PATH%", "q\"uote", "trailing\\", "two  spaces", "&|<>^"];
        string line = CommandLine.Build("C:\\e\\mo.exe", tokens);
        IntPtr argv = CommandLineToArgvW(line, out int count);
        try
        {
            var parsed = new List<string>();
            for (int i = 0; i < count; i++)
            {
                parsed.Add(System.Runtime.InteropServices.Marshal.PtrToStringUni(System.Runtime.InteropServices.Marshal.ReadIntPtr(argv, i * IntPtr.Size))!);
            }

            Assert.Equal(new[] { "C:\\e\\mo.exe" }.Concat(tokens).ToArray(), parsed.ToArray());
        }
        finally
        {
            LocalFree(argv);
        }
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CommandLineToArgvW(string lpCmdLine, out int pNumArgs);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [Fact]
    public async Task Exit_code_stdout_and_stderr_come_back()
    {
        var spec = new ProcessSpec
        {
            FileName = Cmd,
            Arguments = ["/d", "/c", "echo out-line & echo err-line 1>&2 & exit /b 3"],
            StdoutEncoding = TextDecoding.Oem,
            StderrEncoding = TextDecoding.Oem,
            Timeout = TimeSpan.FromSeconds(15),
        };
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, CancellationToken.None);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("out-line", result.StdOut, StringComparison.Ordinal);
        Assert.Contains("err-line", result.StdErr, StringComparison.Ordinal);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public async Task The_environment_block_is_the_one_given()
    {
        var environment = EngineEnvironment.Build(new Hashtable
        {
            ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot")!,
            ["STILLROOT_MARKER"] = "kept",
            ["MOLE_DRY_RUN"] = "1",
            ["TERM"] = "xterm",
        });
        var spec = new ProcessSpec
        {
            FileName = Cmd,
            Arguments = ["/d", "/c", "set"],
            Environment = environment,
            StdoutEncoding = TextDecoding.Oem,
            Timeout = TimeSpan.FromSeconds(15),
        };
        ProcessResult result = await new NativeProcessLauncher().RunAsync(spec, CancellationToken.None);
        Assert.Contains("STILLROOT_MARKER=kept", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("MOLE_DRY_RUN", result.StdOut, StringComparison.Ordinal);
        Assert.DoesNotContain("TERM=", result.StdOut, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_missing_exe_is_a_start_error_not_an_exception()
    {
        ProcessResult result = await new NativeProcessLauncher().RunAsync(new ProcessSpec { FileName = "C:\\nowhere\\mo.exe" }, CancellationToken.None);
        Assert.NotNull(result.StartError);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void Engine_environment_clears_the_mole_variables_and_sets_the_analyze_path()
    {
        var current = new Hashtable
        {
            ["PATH"] = "C:\\Windows",
            ["TERM"] = "xterm-256color",
            ["MOLE_DRY_RUN"] = "1",
            ["mo_analyze_path"] = "C:\\stale",
            ["MO_NO_OPLOG"] = "1",
            ["MOLE_DEBUG"] = "1",
            ["_MOLE_OPLOG_RUN_ID"] = "x",
            ["=C:"] = "C:\\",
        };
        Dictionary<string, string> overview = EngineEnvironment.Build(current);
        Assert.Equal(new[] { "PATH" }, overview.Keys.ToArray());

        Dictionary<string, string> folder = EngineEnvironment.Build(current, "D:\\Data");
        Assert.Equal("D:\\Data", folder["MO_ANALYZE_PATH"]);
        Assert.False(folder.ContainsKey("TERM"));
    }

    /// <summary>r4-review #3: in safe mode every Mole child runs with MOLE_DRY_RUN=1, whatever the parent had.</summary>
    [Theory]
    [InlineData(null)]
    [InlineData("0")]
    [InlineData("1")]
    public void Safe_mode_sets_MOLE_DRY_RUN_1_and_normal_mode_clears_it(string? inherited)
    {
        var current = new Hashtable { ["PATH"] = "C:\\Windows" };
        if (inherited is not null)
        {
            current["MOLE_DRY_RUN"] = inherited;
        }

        Assert.Equal("1", EngineEnvironment.Build(current, safeMode: true)["MOLE_DRY_RUN"]);
        Assert.Equal("1", EngineEnvironment.Build(current, "D:\\Data", safeMode: true)["MOLE_DRY_RUN"]);
        Assert.False(EngineEnvironment.Build(current, safeMode: false).ContainsKey("MOLE_DRY_RUN"));
    }

    /// <summary>The console gets the same environment as a piped run, written as changes on top of ours.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Console_changes_give_the_same_environment_as_a_piped_run(bool safe)
    {
        var current = new Hashtable
        {
            ["PATH"] = "C:\\Windows",
            ["TERM"] = "xterm-256color",
            ["MOLE_DRY_RUN"] = "0",
            ["MO_ANALYZE_PATH"] = "C:\\stale",
            ["MOLE_DEBUG"] = "1",
            ["STILLROOT_MARKER"] = "kept",
        };
        var applied = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in current)
        {
            applied[(string)entry.Key] = (string)entry.Value!;
        }

        foreach ((string name, string? value) in EngineEnvironment.Changes(safe))
        {
            if (value is null)
            {
                applied.Remove(name);
            }
            else
            {
                applied[name] = value;
            }
        }

        Dictionary<string, string> piped = EngineEnvironment.Build(current, safeMode: safe);
        Assert.Equal(piped.OrderBy(p => p.Key, StringComparer.Ordinal), applied.OrderBy(p => p.Key, StringComparer.Ordinal));
        Assert.Equal(safe, applied.ContainsKey("MOLE_DRY_RUN"));
    }

    [Theory]
    [InlineData(new[] { "--version" }, "\"C:\\e\\mo.exe\" --version")]
    [InlineData(new[] { "a b", "c" }, "\"C:\\e\\mo.exe\" \"a b\" c")]
    [InlineData(new[] { "C:\\dir\\" }, "\"C:\\e\\mo.exe\" C:\\dir\\")]
    [InlineData(new[] { "C:\\my dir\\" }, "\"C:\\e\\mo.exe\" \"C:\\my dir\\\\\"")]
    [InlineData(new[] { "say \"hi\"" }, "\"C:\\e\\mo.exe\" \"say \\\"hi\\\"\"")]
    public void Command_lines_quote_like_CommandLineToArgvW_expects(string[] args, string expected)
    {
        Assert.Equal(expected, CommandLine.Build("C:\\e\\mo.exe", args));
    }

    private static bool HasExited(int pid)
    {
        for (int attempt = 0; attempt < 30; attempt++)
        {
            try
            {
                using Process process = Process.GetProcessById(pid);
                if (process.HasExited)
                {
                    return true;
                }
            }
            catch (ArgumentException)
            {
                return true; // no such process any more
            }
            catch (InvalidOperationException)
            {
                return true;
            }

            Thread.Sleep(100);
        }

        return false;
    }
}
