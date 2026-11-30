using System.Collections;
using Stillroot.Core.Engine;
using Stillroot.Core.Policy;
using Stillroot.Core.Processes;

namespace Stillroot.Core.Runners;

/// <summary>The environment every engine child gets: ours, minus the variables that change Mole's behaviour.</summary>
public static class EngineEnvironment
{
    public const string DryRunVariable = "MOLE_DRY_RUN";

    /// <summary>
    /// ENGINE.md: never pass TERM, MOLE_DRY_RUN, MO_ANALYZE_PATH or MO_NO_OPLOG through. Mole's own
    /// per-run variables (debug switch, operation-log labels) are dropped too, so a parent shell cannot leak them.
    /// </summary>
    public static readonly IReadOnlyList<string> Cleared =
    [
        "TERM", DryRunVariable, "MO_ANALYZE_PATH", "MO_NO_OPLOG", "MOLE_DEBUG", "_MOLE_OPLOG_RUN_COMMAND", "_MOLE_OPLOG_RUN_ID",
    ];

    /// <summary>
    /// The whole environment block for a piped or direct child. In safe mode every Mole child also gets
    /// MOLE_DRY_RUN=1, which Mole treats as a dry run in every job (r4-review #3): a second layer under the policy.
    /// </summary>
    public static Dictionary<string, string> Build(IDictionary? current = null, string? analyzePath = null, bool safeMode = false)
    {
        current ??= Environment.GetEnvironmentVariables();
        var environment = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (DictionaryEntry entry in current)
        {
            if (entry.Key is string key && key.Length > 0 && !key.StartsWith('='))
            {
                environment[key] = entry.Value as string ?? string.Empty;
            }
        }

        foreach ((string name, string? value) in Changes(safeMode))
        {
            if (value is null)
            {
                environment.Remove(name);
            }
            else
            {
                environment[name] = value;
            }
        }

        if (analyzePath is not null)
        {
            environment["MO_ANALYZE_PATH"] = analyzePath;
        }

        return environment;
    }

    /// <summary>
    /// The same cleaning as <see cref="Build"/>, written as changes on top of this process's environment
    /// (null removes a variable): what a console child gets through ConsoleStartRequest.
    /// </summary>
    public static IReadOnlyDictionary<string, string?> Changes(bool safeMode)
    {
        var changes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (string name in Cleared)
        {
            changes[name] = null;
        }

        if (safeMode)
        {
            changes[DryRunVariable] = "1";
        }

        return changes;
    }

    public static string WorkingDirectory => Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
}

/// <summary>One launch: what was asked, what the policy said, and what the child did.</summary>
public sealed class EngineRun
{
    public EngineRun(LaunchRequest request, PolicyDecision decision, ProcessResult? process)
    {
        Request = request;
        Decision = decision;
        Process = process;
    }

    public LaunchRequest Request { get; }

    public PolicyDecision Decision { get; }

    public ProcessResult? Process { get; }

    public bool Refused => !Decision.Allowed;

    public bool Succeeded => Decision.Allowed && Process is { Succeeded: true };

    public string StdOut => Process?.StdOut ?? string.Empty;

    public string StdErr => Process?.StdErr ?? string.Empty;

    /// <summary>A short, plain account of a failure for the UI.</summary>
    public string Describe()
    {
        if (Refused)
        {
            return $"Refused: {Decision.Reason}.";
        }

        if (Process is null)
        {
            return "Not run.";
        }

        if (Process.StartError is not null)
        {
            return Process.StartError;
        }

        if (Process.TimedOut)
        {
            return $"{Request.Display} took longer than {Decision.Timeout?.TotalSeconds:0} s and was stopped.";
        }

        if (Process.Canceled)
        {
            return "Stopped.";
        }

        if (Process.ExitCode != 0)
        {
            string detail = TextDecoding.StripSgr(Process.StdErr).Trim();
            if (detail.Length == 0)
            {
                detail = TextDecoding.StripSgr(Process.StdOut).Trim();
            }

            if (detail.Length > 400)
            {
                detail = detail[..400] + "...";
            }

            return detail.Length == 0
                ? $"{Request.Display} ended with exit code {Process.ExitCode}."
                : $"{Request.Display} ended with exit code {Process.ExitCode}: {detail}";
        }

        return "OK";
    }
}

/// <summary>
/// The piped runner: mo.exe with one token per argument, no shell, stdin closed, stdout and stderr
/// redirected, no window, cwd %USERPROFILE%, a Job Object, the ENGINE.md timeouts, OEM decoding.
/// </summary>
public sealed class MoleRunner
{
    private readonly EngineLayout _layout;
    private readonly CommandPolicy _policy;
    private readonly IProcessLauncher _launcher;

    public MoleRunner(EngineLayout layout, CommandPolicy policy, IProcessLauncher launcher)
    {
        _layout = layout;
        _policy = policy;
        _launcher = launcher;
    }

    public async Task<EngineRun> RunAsync(LaunchRequest request, Action<string>? onLine = null, CancellationToken cancellationToken = default)
    {
        if (request.Target != LaunchTarget.Mole || request.Channel != LaunchChannel.Piped)
        {
            var wrong = new PolicyDecision(false, CommandKind.Refused, "the piped runner runs only piped mo.exe requests", null, OutputFormat.Text);
            return new EngineRun(request, _policy.SafeMode ? wrong with { SafeModeLogLine = _policy.Log.Append(request, wrong.Reason) } : wrong, null);
        }

        PolicyDecision decision = _policy.Evaluate(request);
        if (!decision.Allowed || decision.Kind == CommandKind.RealInteractive)
        {
            return new EngineRun(request, decision, null);
        }

        var spec = new ProcessSpec
        {
            FileName = _layout.MoExe,
            Arguments = request.Args,
            Environment = EngineEnvironment.Build(safeMode: _policy.SafeMode),
            WorkingDirectory = EngineEnvironment.WorkingDirectory,
            StdoutEncoding = TextDecoding.Oem,
            StderrEncoding = TextDecoding.Oem,
            Timeout = decision.Timeout,
            OnStdoutLine = onLine,
        };

        ProcessResult result = await _launcher.RunAsync(spec, cancellationToken).ConfigureAwait(false);
        return new EngineRun(request, decision, result);
    }
}

/// <summary>The direct runner: bin\analyze.exe --json (MO_ANALYZE_PATH) and bin\status.exe --json / --watch.</summary>
public sealed class DirectRunner
{
    private readonly EngineLayout _layout;
    private readonly CommandPolicy _policy;
    private readonly IProcessLauncher _launcher;

    public DirectRunner(EngineLayout layout, CommandPolicy policy, IProcessLauncher launcher)
    {
        _layout = layout;
        _policy = policy;
        _launcher = launcher;
    }

    public async Task<EngineRun> RunAsync(LaunchRequest request, CancellationToken cancellationToken = default)
    {
        PolicyDecision decision = request.Target == LaunchTarget.Mole
            ? new PolicyDecision(false, CommandKind.Refused, "the direct runner runs only analyze.exe and status.exe", null, OutputFormat.Text)
            : _policy.Evaluate(request);
        if (!decision.Allowed || decision.Kind == CommandKind.Stream)
        {
            return new EngineRun(request, decision.Kind == CommandKind.Stream ? decision with { Allowed = false, Reason = "use Watch for a stream" } : decision, null);
        }

        ProcessResult result = await _launcher.RunAsync(BuildSpec(request, decision, null), cancellationToken).ConfigureAwait(false);
        return new EngineRun(request, decision, result);
    }

    /// <summary>Starts status.exe --watch; each NDJSON line becomes one snapshot until the watch is disposed.</summary>
    public StatusWatch Watch(int intervalSeconds = 1) => new(this, MoleCommands.StatusWatch(intervalSeconds));

    internal async Task<EngineRun> StreamAsync(LaunchRequest request, Action<string> onLine, CancellationToken cancellationToken)
    {
        PolicyDecision decision = _policy.Evaluate(request);
        if (!decision.Allowed || decision.Kind != CommandKind.Stream || request.Target != LaunchTarget.StatusExe)
        {
            return new EngineRun(request, decision.Allowed ? decision with { Allowed = false, Reason = "not a status stream" } : decision, null);
        }

        ProcessResult result = await _launcher.RunAsync(BuildSpec(request, decision, onLine), cancellationToken).ConfigureAwait(false);
        return new EngineRun(request, decision, result);
    }

    private ProcessSpec BuildSpec(LaunchRequest request, PolicyDecision decision, Action<string>? onLine) => new()
    {
        FileName = request.Target == LaunchTarget.AnalyzeExe ? _layout.AnalyzeExe : _layout.StatusExe,
        Arguments = request.Args,
        Environment = EngineEnvironment.Build(analyzePath: request.AnalyzePath, safeMode: _policy.SafeMode),
        WorkingDirectory = EngineEnvironment.WorkingDirectory,
        StdoutEncoding = TextDecoding.Utf8,
        StderrEncoding = TextDecoding.Utf8,
        Timeout = decision.Timeout,
        CollectOutput = onLine is null,
        OnStdoutLine = onLine,
    };
}

/// <summary>Uninstall, purge and installer with Mole's picker (and, for a real run, its y/N) in a console the user drives.</summary>
/// <remarks>Stillroot.App.ConsoleRunner implements it on the embedded console (Stillroot.Console.ConsoleView).</remarks>
public interface IInteractiveRunner
{
    /// <summary>
    /// Runs a request on <see cref="LaunchChannel.Interactive"/> after <see cref="CommandPolicy"/> allowed it. The task
    /// ends when the process exits; no timeout. Cancelling the token kills the whole process tree.
    /// </summary>
    Task<EngineRun> RunAsync(LaunchRequest request, CancellationToken cancellationToken);
}
