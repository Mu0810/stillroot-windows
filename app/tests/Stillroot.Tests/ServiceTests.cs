using Stillroot.Core;
using Stillroot.Core.Engine;
using Stillroot.Core.Parsing;
using Stillroot.Core.Policy;
using Stillroot.Core.Processes;
using Xunit;

namespace Stillroot.Tests;

/// <summary>
/// The real clean and optimize run path, end to end, with a fake launcher: nothing real ever runs here.
/// </summary>
public sealed class ServiceTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public ServiceTests()
    {
        MoleDir = Path.Combine(_temp.Path, "engine", "mole");
        Directory.CreateDirectory(Path.Combine(MoleDir, "bin"));
        foreach (string name in new[] { "mo.exe", "mole.ps1", "bin\\analyze.exe", "bin\\status.exe" })
        {
            File.WriteAllText(Path.Combine(MoleDir, name), "fake " + name);
        }

        Layout = new EngineLayout(MoleDir);
        File.WriteAllText(Layout.ManifestFile, EngineManifest.Create(MoleDir));
    }

    private string MoleDir { get; }

    private EngineLayout Layout { get; }

    private string LogPath => _temp.File("safe-mode.log");

    public void Dispose() => _temp.Dispose();

    private (MoleService Service, FakeLauncher Launcher) Create(bool safe, Func<ProcessSpec, (int, string, string)>? answer = null)
    {
        var launcher = new FakeLauncher(answer ?? Answer);
        return (new MoleService(Layout, new CommandPolicy(safe, new SafeModeLog(LogPath)), launcher), launcher);
    }

    /// <summary>What the engine prints for each argv (sanitized fixtures).</summary>
    private static (int, string, string) Answer(ProcessSpec spec)
    {
        string exe = Path.GetFileName(spec.FileName);
        string args = string.Join(' ', spec.Arguments);
        return (exe, args) switch
        {
            ("mo.exe", "--version") => (0, Fixture.Oem("version.stdout.txt"), string.Empty),
            ("mo.exe", "history --json --limit 50") => (0, Fixture.Oem("history.stdout.txt"), string.Empty),
            ("mo.exe", "purge --dry-run") => (0, Fixture.Oem("purge-dry-run.stdout.txt"), string.Empty),
            ("mo.exe", "installer --dry-run") => (0, Fixture.Oem("installer-dry-run.stdout.txt"), string.Empty),
            ("mo.exe", "clean") => (0, Fixture.Oem("synthetic\\clean-real-run.stdout.txt"), string.Empty),
            ("mo.exe", "clean --game-media --gpu-shaders") => (0, Fixture.Oem("synthetic\\clean-real-run.stdout.txt"), string.Empty),
            ("mo.exe", "optimize") => (0, Fixture.Oem("synthetic\\optimize-real-run.stdout.txt"), string.Empty),
            ("status.exe", "--json") => (0, Fixture.Utf8("direct-status-json.stdout.txt"), string.Empty),
            ("analyze.exe", "--json") => (0, Fixture.Utf8("direct-analyze-overview.stdout.txt"), string.Empty),
            _ => (2, string.Empty, $"unexpected launch: {exe} {args}"),
        };
    }

    [Fact]
    public async Task Confirmed_real_clean_runs_piped_with_the_engine_md_launch_contract()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: false);
        var lines = new List<string>();
        Outcome<TextReport> outcome = await service.CleanRunAsync(new CleanOptions(GameMedia: true, GpuShaders: true), userConfirmed: true, lines.Add);

        Assert.True(outcome.Ok, outcome.Error);
        ProcessSpec spec = Assert.Single(launcher.Launches);
        Assert.Equal(Layout.MoExe, spec.FileName);
        Assert.Equal(new[] { "clean", "--game-media", "--gpu-shaders" }, spec.Arguments);
        Assert.Equal(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), spec.WorkingDirectory);
        Assert.Equal(TextDecoding.Oem.CodePage, spec.StdoutEncoding.CodePage);
        Assert.Equal(CommandPolicy.RealRunTimeout, spec.Timeout);
        Assert.NotNull(spec.Environment);
        foreach (string cleared in new[] { "TERM", "MOLE_DRY_RUN", "MO_ANALYZE_PATH", "MO_NO_OPLOG" })
        {
            Assert.False(spec.Environment!.ContainsKey(cleared), cleared);
        }

        Assert.NotEmpty(lines);
        Assert.Equal("Removed", outcome.Value!.Summary!.SpaceLabel);
        Assert.Equal("731.5MB", outcome.Value.Summary.SpaceText);
        Assert.Equal(5, outcome.Value.Summary.Items);
        Assert.False(File.Exists(LogPath));
    }

    [Fact]
    public async Task Confirmed_real_optimize_runs_piped()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: false);
        Outcome<TextReport> outcome = await service.OptimizeRunAsync(userConfirmed: true);
        Assert.True(outcome.Ok, outcome.Error);
        Assert.Equal(new[] { "optimize" }, Assert.Single(launcher.Launches).Arguments);
        Assert.Equal(1, outcome.Value!.Summary!.Optimizations);
        Assert.Equal("Optimization complete", outcome.Value.Summary.Heading);
    }

    [Fact]
    public async Task Unconfirmed_real_runs_never_start()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: false);
        Outcome<TextReport> clean = await service.CleanRunAsync(new CleanOptions(), userConfirmed: false);
        Outcome<TextReport> optimize = await service.OptimizeRunAsync(userConfirmed: false);
        Assert.True(clean.Refused);
        Assert.True(optimize.Refused);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task Safe_mode_refuses_real_runs_before_launch_and_logs_the_argv()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: true);
        Outcome<TextReport> clean = await service.CleanRunAsync(new CleanOptions(GameMedia: true), userConfirmed: true);
        Outcome<TextReport> optimize = await service.OptimizeRunAsync(userConfirmed: true);

        Assert.Empty(launcher.Launches);
        Assert.True(clean.Refused);
        Assert.Contains("refused in safe mode: mo.exe clean --game-media (safe mode: a real clean is refused)", clean.SafeModeLine, StringComparison.Ordinal);
        Assert.Contains("refused in safe mode: mo.exe optimize (", optimize.SafeModeLine, StringComparison.Ordinal);
        Assert.Equal(new[] { clean.SafeModeLine, optimize.SafeModeLine }, File.ReadAllLines(LogPath));
        Assert.StartsWith("Refused: safe mode", clean.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Safe_mode_still_runs_previews()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: true, spec => (0, Fixture.Oem("clean-dry-run.stdout.txt"), string.Empty));
        Outcome<TextReport> preview = await service.CleanPreviewAsync(new CleanOptions(GpuShaders: true));
        Assert.True(preview.Ok, preview.Error);
        Assert.Equal(new[] { "clean", "--dry-run", "--gpu-shaders" }, Assert.Single(launcher.Launches).Arguments);
        Assert.Equal(CommandPolicy.DryRunTimeout, launcher.Launches[0].Timeout);
        Assert.Equal(54, preview.Value!.Summary!.Items);
    }

    [Fact]
    public async Task A_failed_real_run_reports_the_engine_message()
    {
        (MoleService service, _) = Create(safe: false, spec => (1, string.Empty, "mo clean cannot remove files from this shell: writing to C:\\x was refused (Access is denied).\r\nNothing was removed."));
        Outcome<TextReport> outcome = await service.CleanRunAsync(new CleanOptions(), userConfirmed: true);
        Assert.False(outcome.Ok);
        Assert.Contains("Nothing was removed.", outcome.Error, StringComparison.Ordinal);
        Assert.Contains("exit code 1", outcome.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Direct_analyze_sets_MO_ANALYZE_PATH_only_for_a_folder()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: true, spec => (0, Fixture.Utf8("analyze-folder.stdout.txt"), string.Empty));
        Outcome<AnalyzeResult> folder = await service.AnalyzeAsync("D:\\Data");
        Outcome<AnalyzeResult> overview = await service.AnalyzeAsync(null);
        Assert.True(folder.Ok && overview.Ok);
        Assert.Equal(Layout.AnalyzeExe, launcher.Launches[0].FileName);
        Assert.Equal(new[] { "--json" }, launcher.Launches[0].Arguments);
        Assert.Equal("D:\\Data", launcher.Launches[0].Environment!["MO_ANALYZE_PATH"]);
        Assert.False(launcher.Launches[1].Environment!.ContainsKey("MO_ANALYZE_PATH"));
        Assert.Equal("utf-8", launcher.Launches[0].StdoutEncoding.WebName);
    }

    [Fact]
    public void Status_watch_turns_each_line_into_a_snapshot()
    {
        string stream = File.ReadAllText(Fixture.PathOf("status-watch.stdout.txt"));
        (MoleService service, FakeLauncher launcher) = Create(safe: true, spec => (1, stream, string.Empty));
        using var done = new ManualResetEventSlim();
        var snapshots = new List<StatusSnapshot>();
        using StatusWatch watch = service.WatchStatus(1);
        watch.Snapshot += snapshots.Add;
        watch.Ended += _ => done.Set();
        watch.Start();
        Assert.True(done.Wait(TimeSpan.FromSeconds(10)));
        Assert.Equal(5, snapshots.Count);
        Assert.Equal(new[] { "--watch", "--interval=1s" }, launcher.Launches[0].Arguments);
        Assert.Null(launcher.Launches[0].Timeout);
        Assert.False(launcher.Launches[0].CollectOutput);
    }

    [Fact]
    public async Task Safe_mode_runs_every_engine_child_with_MOLE_DRY_RUN_1()
    {
        (MoleService safe, FakeLauncher safeLauncher) = Create(safe: true);
        await safe.VersionAsync();
        await safe.PurgePreviewAsync();
        await safe.StatusAsync();
        await safe.AnalyzeAsync(null);
        Assert.Equal(4, safeLauncher.Launches.Count);
        Assert.All(safeLauncher.Launches, spec => Assert.Equal("1", spec.Environment!["MOLE_DRY_RUN"]));

        (MoleService normal, FakeLauncher normalLauncher) = Create(safe: false);
        await normal.VersionAsync();
        await normal.StatusAsync();
        Assert.All(normalLauncher.Launches, spec => Assert.False(spec.Environment!.ContainsKey("MOLE_DRY_RUN")));
    }

    [Fact]
    public async Task The_piped_runner_refuses_direct_and_interactive_requests()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: true);
        var interactive = await service.Piped.RunAsync(MoleCommands.Purge(dryRun: true) with { Channel = LaunchChannel.Interactive });
        var direct = await service.Piped.RunAsync(MoleCommands.StatusJson());
        var mole = await service.Direct.RunAsync(MoleCommands.Version());
        Assert.True(interactive.Refused && direct.Refused && mole.Refused);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task Engine_check_passes_on_an_untouched_engine_with_the_right_version()
    {
        (MoleService service, FakeLauncher launcher) = Create(safe: true);
        EngineStatus status = await EngineCheck.RunAsync(service);
        Assert.True(status.Ok, string.Join("; ", status.Problems));
        Assert.Equal("1.47.0", status.Version);
        Assert.Equal(4, status.FilesVerified);
        Assert.Single(launcher.Launches);
    }

    [Fact]
    public async Task Engine_check_never_starts_an_edited_engine()
    {
        File.AppendAllText(Path.Combine(MoleDir, "mole.ps1"), "\n# edited");
        (MoleService service, FakeLauncher launcher) = Create(safe: true);
        EngineStatus status = await EngineCheck.RunAsync(service);
        Assert.False(status.Ok);
        Assert.Contains("Engine file changed: mole.ps1", status.Problems);
        Assert.Empty(launcher.Launches);
    }

    [Fact]
    public async Task Engine_check_rejects_another_version_and_a_missing_mo_exe()
    {
        (MoleService service, _) = Create(safe: true, spec => (0, "Mole version 1.46.0\nInstall: Portable\n", string.Empty));
        EngineStatus wrong = await EngineCheck.RunAsync(service);
        Assert.False(wrong.Ok);
        Assert.Contains(wrong.Problems, p => p.Contains("1.46.0", StringComparison.Ordinal));

        File.Delete(Layout.MoExe);
        EngineStatus missing = await EngineCheck.RunAsync(Create(safe: true).Service);
        Assert.False(missing.Ok);
        Assert.StartsWith("mo.exe is missing", missing.Problems[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Selftest_passes_and_its_destructive_step_is_refused_without_a_launch()
    {
        var launcher = new FakeLauncher(Answer);
        (bool pass, string report) = await SelfTest.RunAsync(Layout, new SafeModeLog(LogPath), launcher);
        Assert.True(pass, report);
        Assert.Contains("RESULT: PASS", report, StringComparison.Ordinal);
        Assert.DoesNotContain(launcher.Launches, l => l.Arguments.SequenceEqual(new[] { "clean" }));
        Assert.Contains("refused in safe mode: mo.exe clean (safe mode: a real clean is refused)", File.ReadAllText(LogPath), StringComparison.Ordinal);
        Assert.Equal(8, report.Split('\n').Count(l => l.StartsWith("PASS ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Selftest_fails_when_the_engine_is_edited()
    {
        File.AppendAllText(Path.Combine(MoleDir, "bin", "status.exe"), "x");
        var launcher = new FakeLauncher(Answer);
        (bool pass, string report) = await SelfTest.RunAsync(Layout, new SafeModeLog(LogPath), launcher);
        Assert.False(pass);
        Assert.Contains("RESULT: FAIL", report, StringComparison.Ordinal);
        Assert.Empty(launcher.Launches);
    }
}
