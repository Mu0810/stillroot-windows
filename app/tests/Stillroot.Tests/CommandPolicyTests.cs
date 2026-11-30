using Stillroot.Core.Policy;
using Xunit;

namespace Stillroot.Tests;

public sealed class CommandPolicyTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    private CommandPolicy Policy(bool safe) => new(safe, new SafeModeLog(_temp.File("safe-mode.log")));

    private static LaunchRequest Mole(params string[] args) => new(LaunchTarget.Mole, args);

    public static TheoryData<string[], CommandKind> SafeAllowed => new()
    {
        { ["--version"], CommandKind.Read },
        { ["--help"], CommandKind.Read },
        { ["clean", "--help"], CommandKind.Read },
        { ["uninstall", "--help"], CommandKind.Read },
        { ["optimize", "--help"], CommandKind.Read },
        { ["analyze", "--help"], CommandKind.Read },
        { ["status", "--help"], CommandKind.Read },
        { ["purge", "--help"], CommandKind.Read },
        { ["installer", "--help"], CommandKind.Read },
        { ["history", "--help"], CommandKind.Read },
        { ["history", "--json"], CommandKind.Read },
        { ["history", "--json", "--limit", "1"], CommandKind.Read },
        { ["history", "--json", "--limit", "200"], CommandKind.Read },
        { ["status", "--json"], CommandKind.Read },
        { ["status", "--watch"], CommandKind.Stream },
        { ["status", "--watch", "--interval=1s"], CommandKind.Stream },
        { ["uninstall", "--list"], CommandKind.Read },
        { ["uninstall", "--list", "--rescan"], CommandKind.Read },
        { ["uninstall", "--dry-run"], CommandKind.DryRun },
        { ["clean", "--dry-run"], CommandKind.DryRun },
        { ["clean", "--dry-run", "--game-media"], CommandKind.DryRun },
        { ["clean", "--dry-run", "--gpu-shaders"], CommandKind.DryRun },
        { ["clean", "--dry-run", "--game-media", "--gpu-shaders"], CommandKind.DryRun },
        { ["clean", "--gpu-shaders", "--dry-run"], CommandKind.DryRun },
        { ["optimize", "--dry-run"], CommandKind.DryRun },
        { ["purge", "--dry-run"], CommandKind.DryRun },
        { ["installer", "--dry-run"], CommandKind.DryRun },
    };

    /// <summary>Refused in both modes, piped, whether or not the user confirmed anything.</summary>
    public static TheoryData<string[]> AlwaysRefused => new()
    {
        { [] },
        { ["update"] },
        { ["update", "--help"] },
        { ["remove"] },
        { ["remove", "--dry-run"] },
        { ["analyze"] },
        { ["analyze", "C:\\"] },
        { ["analyze", "--json"] },
        { ["status"] },
        { ["status", "--interval=1s"] },
        { ["status", "--watch", "--interval=0s"] },
        { ["status", "--watch", "--interval=1"] },
        { ["clean", "--whitelist"] },
        { ["clean", "-w"] },
        { ["clean", "--dry-run", "--whitelist"] },
        { ["purge", "--paths"] },
        { ["purge", "-p"] },
        { ["purge", "--dry-run", "--paths"] },
        { ["clean", "--system"] },
        { ["clean", "--dry-run", "--system"] },
        { ["clean", "-s", "--dry-run"] },
        { ["clean", "--dry-run", "--debug"] },
        { ["clean", "--dry-run", "--dry-run"] },
        { ["clean", "--DRY-RUN"] },
        { ["clean", "--dryrun"] },
        { ["optimize", "--dry-run", "--debug"] },
        { ["history"] },
        { ["history", "--json", "--limit", "0"] },
        { ["history", "--json", "--limit", "201"] },
        { ["history", "--json", "--limit", "abc"] },
        { ["uninstall", "--rescan"] },
        { ["uninstall", "--list", "--debug"] },
        { ["frobnicate"] },
        { ["--version", "--help"] },
        { ["-v"] },
        { ["clean", ""] },
        { ["clean", "--dry-run\n"] },
    };

    [Theory]
    [MemberData(nameof(SafeAllowed))]
    public void Safe_mode_allows_reads_and_dry_runs(string[] args, CommandKind kind)
    {
        PolicyDecision decision = Policy(safe: true).Evaluate(Mole(args));
        Assert.True(decision.Allowed, decision.Reason);
        Assert.Equal(kind, decision.Kind);
        Assert.Null(decision.SafeModeLogLine);
    }

    [Theory]
    [MemberData(nameof(SafeAllowed))]
    public void Normal_mode_allows_everything_safe_mode_allows(string[] args, CommandKind kind)
    {
        PolicyDecision decision = Policy(safe: false).Evaluate(Mole(args));
        Assert.True(decision.Allowed, decision.Reason);
        Assert.Equal(kind, decision.Kind);
    }

    [Theory]
    [MemberData(nameof(AlwaysRefused))]
    public void Always_refused_in_safe_mode(string[] args)
    {
        PolicyDecision decision = Policy(safe: true).Evaluate(Mole(args) with { UserConfirmed = true });
        Assert.False(decision.Allowed);
        Assert.Equal(CommandKind.Refused, decision.Kind);
    }

    [Theory]
    [MemberData(nameof(AlwaysRefused))]
    public void Always_refused_in_normal_mode(string[] args)
    {
        PolicyDecision decision = Policy(safe: false).Evaluate(Mole(args) with { UserConfirmed = true });
        Assert.False(decision.Allowed);
    }

    [Theory]
    [MemberData(nameof(AlwaysRefused))]
    public void Always_refused_on_the_interactive_channel_too(string[] args)
    {
        PolicyDecision decision = Policy(safe: false).Evaluate(Mole(args) with { UserConfirmed = true, Channel = LaunchChannel.Interactive });
        Assert.False(decision.Allowed);
    }

    public static TheoryData<string[]> RealPipedForms => new()
    {
        { ["clean"] },
        { ["clean", "--game-media"] },
        { ["clean", "--gpu-shaders"] },
        { ["clean", "--game-media", "--gpu-shaders"] },
        { ["optimize"] },
    };

    public static TheoryData<string[]> RealForms => new()
    {
        { ["clean"] },
        { ["clean", "--game-media", "--gpu-shaders"] },
        { ["optimize"] },
        { ["uninstall"] },
        { ["purge"] },
        { ["installer"] },
    };

    public static TheoryData<string[]> ConsoleDryRuns => new()
    {
        { ["uninstall", "--dry-run"] },
        { ["purge", "--dry-run"] },
        { ["installer", "--dry-run"] },
    };

    [Theory]
    [MemberData(nameof(RealPipedForms))]
    public void Normal_mode_runs_real_clean_and_optimize_after_the_confirm_dialog(string[] args)
    {
        CommandPolicy policy = Policy(safe: false);
        PolicyDecision confirmed = policy.Evaluate(Mole(args) with { UserConfirmed = true });
        Assert.True(confirmed.Allowed, confirmed.Reason);
        Assert.Equal(CommandKind.RealPiped, confirmed.Kind);
        Assert.Equal(CommandPolicy.RealRunTimeout, confirmed.Timeout);

        PolicyDecision unconfirmed = policy.Evaluate(Mole(args));
        Assert.False(unconfirmed.Allowed);
        Assert.Contains("confirm dialog", unconfirmed.Reason, StringComparison.Ordinal);

        PolicyDecision interactive = policy.Evaluate(Mole(args) with { UserConfirmed = true, Channel = LaunchChannel.Interactive });
        Assert.False(interactive.Allowed);
    }

    [Theory]
    [MemberData(nameof(RealForms))]
    public void Safe_mode_refuses_every_real_run_and_logs_its_argv(string[] args)
    {
        CommandPolicy policy = Policy(safe: true);
        PolicyDecision decision = policy.Evaluate(Mole(args) with { UserConfirmed = true });
        Assert.False(decision.Allowed);
        Assert.StartsWith("safe mode", decision.Reason, StringComparison.Ordinal);
        string expectedArgv = "mo.exe " + string.Join(' ', args);
        Assert.NotNull(decision.SafeModeLogLine);
        Assert.Contains("refused in safe mode: " + expectedArgv + " (", decision.SafeModeLogLine, StringComparison.Ordinal);
        Assert.Equal(decision.SafeModeLogLine, File.ReadAllLines(policy.Log.Path).Last());
    }

    [Theory]
    [InlineData("uninstall")]
    [InlineData("purge")]
    [InlineData("installer")]
    public void Real_uninstall_purge_and_installer_need_the_interactive_runner(string command)
    {
        CommandPolicy policy = Policy(safe: false);
        PolicyDecision piped = policy.Evaluate(Mole(command) with { UserConfirmed = true });
        Assert.False(piped.Allowed);
        Assert.Contains("console runner", piped.Reason, StringComparison.Ordinal);

        PolicyDecision interactive = policy.Evaluate(Mole(command) with { Channel = LaunchChannel.Interactive, UserConfirmed = true });
        Assert.True(interactive.Allowed, interactive.Reason);
        Assert.Equal(CommandKind.RealInteractive, interactive.Kind);
        Assert.Null(interactive.Timeout);
    }

    /// <summary>r4-review #2: the console must refuse a real run that did not come through the confirm dialog.</summary>
    [Theory]
    [InlineData("uninstall")]
    [InlineData("purge")]
    [InlineData("installer")]
    public void A_real_console_run_without_the_confirm_dialog_is_refused(string command)
    {
        CommandPolicy policy = Policy(safe: false);
        PolicyDecision decision = policy.Evaluate(Mole(command) with { Channel = LaunchChannel.Interactive });
        Assert.False(decision.Allowed);
        Assert.Equal(CommandKind.Refused, decision.Kind);
        Assert.Equal($"a real {command} runs only after the confirm dialog", decision.Reason);

        LaunchRequest built = MoleCommands.Picker(command, dryRun: false);
        Assert.False(built.UserConfirmed);
        Assert.False(policy.Evaluate(built).Allowed);
        Assert.True(policy.Evaluate(MoleCommands.Picker(command, dryRun: false, userConfirmed: true)).Allowed);
    }

    [Theory]
    [MemberData(nameof(ConsoleDryRuns))]
    public void Dry_runs_may_use_the_console_in_safe_mode(string[] args)
    {
        PolicyDecision decision = Policy(safe: true).Evaluate(Mole(args) with { Channel = LaunchChannel.Interactive });
        Assert.True(decision.Allowed, decision.Reason);
        Assert.Equal(CommandKind.DryRun, decision.Kind);
        Assert.Null(decision.Timeout);
        Assert.Null(decision.SafeModeLogLine);
    }

    /// <summary>r4-review #10: a console run has no timeout (a user may take minutes to pick); piped dry runs keep theirs.</summary>
    [Theory]
    [InlineData("uninstall")]
    [InlineData("purge")]
    [InlineData("installer")]
    public void Console_runs_have_no_timeout(string command)
    {
        CommandPolicy policy = Policy(safe: false);
        Assert.Null(policy.Evaluate(MoleCommands.Picker(command, dryRun: true)).Timeout);
        Assert.Null(policy.Evaluate(MoleCommands.Picker(command, dryRun: false, userConfirmed: true)).Timeout);
        Assert.NotNull(policy.Evaluate(Mole(command, "--dry-run")).Timeout);
    }

    /// <summary>r4-review #2, #10: the console channel starts nothing but uninstall, purge and installer.</summary>
    private static readonly LaunchRequest[] NotForTheConsole =
    [
        Mole(),
        Mole("--version"),
        Mole("--help"),
        Mole("purge", "--help"),
        Mole("history", "--json"),
        Mole("history", "--json", "--limit", "50"),
        Mole("status"),
        Mole("status", "--json"),
        Mole("status", "--watch"),
        Mole("analyze"),
        Mole("analyze", "--json"),
        Mole("clean"),
        Mole("clean", "--dry-run"),
        Mole("optimize"),
        Mole("optimize", "--dry-run"),
        Mole("uninstall", "--list"),
        Mole("uninstall", "--list", "--rescan"),
        Mole("uninstall", "--rescan"),
        Mole("uninstall", "--dry-run", "--rescan"),
        Mole("purge", "--paths"),
        Mole("purge", "--dry-run", "--debug"),
        Mole("installer", "--debug"),
        Mole("installer", "--DRY-RUN"),
        Mole("update"),
        Mole("remove"),
        MoleCommands.Analyze(null),
        MoleCommands.Analyze("C:\\"),
        MoleCommands.StatusJson(),
        MoleCommands.StatusWatch(1),
        Mole("purge", "--dry-run") with { AnalyzePath = "C:\\" },
    ];

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_console_channel_refuses_everything_but_the_three_picker_jobs(bool safe)
    {
        CommandPolicy policy = Policy(safe);
        foreach (LaunchRequest request in NotForTheConsole)
        {
            PolicyDecision decision = policy.Evaluate(request with { Channel = LaunchChannel.Interactive, UserConfirmed = true });
            Assert.False(decision.Allowed, $"{request.Display} (safe {safe}) was allowed in the console");
            Assert.Equal(CommandKind.Refused, decision.Kind);
        }
    }

    [Theory]
    [InlineData("uninstall")]
    [InlineData("purge")]
    [InlineData("installer")]
    public void Safe_mode_refuses_a_confirmed_real_console_run_and_logs_its_argv(string command)
    {
        CommandPolicy policy = Policy(safe: true);
        PolicyDecision decision = policy.Evaluate(MoleCommands.Picker(command, dryRun: false, userConfirmed: true));
        Assert.False(decision.Allowed);
        Assert.Equal($"safe mode: a real {command} is refused", decision.Reason);
        Assert.Contains($"refused in safe mode: mo.exe {command} (safe mode: a real {command} is refused)", decision.SafeModeLogLine, StringComparison.Ordinal);
        Assert.Equal(decision.SafeModeLogLine, File.ReadAllLines(policy.Log.Path).Last());
    }

    [Fact]
    public void Only_the_three_picker_jobs_have_a_console_form()
    {
        Assert.Equal(new[] { "purge", "--dry-run" }, MoleCommands.Picker("purge", dryRun: true).Args);
        Assert.Equal(LaunchChannel.Interactive, MoleCommands.Picker("installer", dryRun: true).Channel);
        Assert.False(MoleCommands.Picker("uninstall", dryRun: true, userConfirmed: true).UserConfirmed);
        Assert.Throws<ArgumentException>(() => MoleCommands.Picker("clean", dryRun: true));
    }

    [Fact]
    public void Normal_mode_writes_nothing_to_the_safe_mode_log()
    {
        CommandPolicy policy = Policy(safe: false);
        PolicyDecision decision = policy.Evaluate(Mole());
        Assert.False(decision.Allowed);
        Assert.Null(decision.SafeModeLogLine);
        Assert.False(File.Exists(policy.Log.Path));
    }

    [Fact]
    public void Safe_mode_logs_bare_mo_with_its_exact_argv()
    {
        CommandPolicy policy = Policy(safe: true);
        PolicyDecision decision = policy.Evaluate(Mole());
        Assert.Contains("refused in safe mode: mo.exe (bare mo opens the menu", decision.SafeModeLogLine, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Elevation_is_refused_in_both_modes(bool safe)
    {
        CommandPolicy policy = Policy(safe);
        Assert.False(policy.Evaluate(Mole("--version") with { Elevated = true }).Allowed);
        Assert.False(policy.Evaluate(Mole("clean", "--dry-run") with { Elevated = true }).Allowed);
        Assert.False(policy.Evaluate(MoleCommands.Analyze(null) with { Elevated = true }).Allowed);
        Assert.False(policy.Evaluate(Mole("clean") with { Elevated = true, UserConfirmed = true }).Allowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Analyze_exe_runs_only_with_json(bool safe)
    {
        CommandPolicy policy = Policy(safe);
        PolicyDecision overview = policy.Evaluate(MoleCommands.Analyze(null));
        Assert.True(overview.Allowed, overview.Reason);
        Assert.Equal(CommandPolicy.LongReadTimeout, overview.Timeout);
        Assert.True(policy.Evaluate(MoleCommands.Analyze(@"D:\Projects")).Allowed);

        Assert.False(policy.Evaluate(new LaunchRequest(LaunchTarget.AnalyzeExe, [])).Allowed);
        Assert.False(policy.Evaluate(new LaunchRequest(LaunchTarget.AnalyzeExe, ["--json", "--debug"])).Allowed);
        Assert.False(policy.Evaluate(new LaunchRequest(LaunchTarget.AnalyzeExe, ["C:\\"])).Allowed);
        Assert.False(policy.Evaluate(MoleCommands.Analyze("relative\\folder")).Allowed);
        Assert.False(policy.Evaluate(MoleCommands.Analyze("C:\\bad\npath")).Allowed);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Status_exe_runs_only_json_or_watch(bool safe)
    {
        CommandPolicy policy = Policy(safe);
        Assert.Equal(CommandKind.Read, policy.Evaluate(MoleCommands.StatusJson()).Kind);
        Assert.Equal(CommandKind.Stream, policy.Evaluate(MoleCommands.StatusWatch(1)).Kind);
        Assert.Equal(CommandKind.Stream, policy.Evaluate(MoleCommands.StatusWatch(60)).Kind);
        Assert.False(policy.Evaluate(new LaunchRequest(LaunchTarget.StatusExe, [])).Allowed);
        Assert.False(policy.Evaluate(MoleCommands.StatusWatch(61)).Allowed);
        Assert.False(policy.Evaluate(MoleCommands.StatusJson() with { AnalyzePath = "C:\\" }).Allowed);
    }

    [Fact]
    public void Mole_requests_may_not_carry_an_analyze_path()
    {
        Assert.False(Policy(safe: false).Evaluate(Mole("--version") with { AnalyzePath = "C:\\" }).Allowed);
    }

    [Fact]
    public void Timeouts_follow_engine_md()
    {
        CommandPolicy policy = Policy(safe: true);
        Assert.Equal(TimeSpan.FromSeconds(20), policy.Evaluate(MoleCommands.Version()).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(20), policy.Evaluate(MoleCommands.History(50)).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(120), policy.Evaluate(MoleCommands.UninstallList()).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(300), policy.Evaluate(MoleCommands.Clean(new CleanOptions(), dryRun: true)).Timeout);
        Assert.Equal(TimeSpan.FromSeconds(300), policy.Evaluate(MoleCommands.Optimize(dryRun: true)).Timeout);
        Assert.Null(policy.Evaluate(MoleCommands.StatusWatch()).Timeout);
    }

    [Fact]
    public void Command_builders_produce_allowed_canonical_forms()
    {
        CommandPolicy policy = Policy(safe: true);
        Assert.Equal(new[] { "clean", "--dry-run", "--game-media", "--gpu-shaders" }, MoleCommands.Clean(new CleanOptions(true, true), dryRun: true).Args);
        Assert.Equal(new[] { "clean" }, MoleCommands.Clean(new CleanOptions(), dryRun: false, userConfirmed: true).Args);
        Assert.True(MoleCommands.Clean(new CleanOptions(), dryRun: false, userConfirmed: true).UserConfirmed);
        Assert.False(MoleCommands.Clean(new CleanOptions(), dryRun: true, userConfirmed: true).UserConfirmed);
        foreach (LaunchRequest request in new[]
                 {
                     MoleCommands.Version(), MoleCommands.Help(), MoleCommands.Help("clean"), MoleCommands.History(),
                     MoleCommands.UninstallList(), MoleCommands.UninstallList(rescan: true), MoleCommands.UninstallDryRun(),
                     MoleCommands.Clean(new CleanOptions(true, false), dryRun: true), MoleCommands.Optimize(dryRun: true),
                     MoleCommands.Purge(dryRun: true), MoleCommands.Installer(dryRun: true), MoleCommands.StatusJson(),
                 })
        {
            Assert.True(policy.Evaluate(request).Allowed, request.Display);
        }
    }

    [Fact]
    public void Safe_mode_comes_from_STILLROOT_SAFE_1_only()
    {
        Assert.True(CommandPolicy.SafeModeFromEnvironment(name => name == "STILLROOT_SAFE" ? "1" : null));
        Assert.True(CommandPolicy.SafeModeFromEnvironment(name => name == "STILLROOT_SAFE" ? " 1 " : null));
        Assert.False(CommandPolicy.SafeModeFromEnvironment(name => name == "STILLROOT_SAFE" ? "0" : null));
        Assert.False(CommandPolicy.SafeModeFromEnvironment(name => name == "STILLROOT_SAFE" ? "true" : null));
        Assert.False(CommandPolicy.SafeModeFromEnvironment(_ => null));
    }
}
