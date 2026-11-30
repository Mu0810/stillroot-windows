using Stillroot.Core.Engine;
using Stillroot.Core.Parsing;
using Stillroot.Core.Policy;
using Stillroot.Core.Processes;
using Stillroot.Core.Runners;

namespace Stillroot.Core;

/// <summary>A parsed result, or why there is none (refused, failed, unreadable).</summary>
public sealed class Outcome<T>
    where T : class
{
    public Outcome(EngineRun run, T? value, string? error)
    {
        Run = run;
        Value = value;
        Error = error;
    }

    public EngineRun Run { get; }

    public T? Value { get; }

    public string? Error { get; }

    public bool Ok => Value is not null && Error is null;

    public bool Refused => Run.Refused;

    public bool Canceled => Run.Process?.Canceled == true;

    /// <summary>The safe-mode refusal line, when safe mode refused this command.</summary>
    public string? SafeModeLine => Run.Decision.SafeModeLogLine;
}

/// <summary>Every engine command the app uses, each through the policy and a runner, each parsed.</summary>
public sealed class MoleService
{
    public MoleService(EngineLayout layout, CommandPolicy policy, IProcessLauncher launcher)
    {
        Layout = layout;
        Policy = policy;
        Piped = new MoleRunner(layout, policy, launcher);
        Direct = new DirectRunner(layout, policy, launcher);
    }

    public EngineLayout Layout { get; }

    public CommandPolicy Policy { get; }

    public MoleRunner Piped { get; }

    public DirectRunner Direct { get; }

    public static MoleService CreateDefault(EngineLayout layout, bool? safeMode = null) =>
        new(layout, new CommandPolicy(safeMode ?? CommandPolicy.SafeModeFromEnvironment(), new SafeModeLog(SafeModeLog.DefaultPath)), new NativeProcessLauncher());

    public async Task<Outcome<VersionInfo>> VersionAsync(CancellationToken cancellationToken = default) =>
        Parse(await Piped.RunAsync(MoleCommands.Version(), null, cancellationToken).ConfigureAwait(false), EngineJsonParsers.ParseVersion);

    public async Task<Outcome<StatusSnapshot>> StatusAsync(CancellationToken cancellationToken = default) =>
        Parse(await Direct.RunAsync(MoleCommands.StatusJson(), cancellationToken).ConfigureAwait(false), StatusParser.Parse);

    public StatusWatch WatchStatus(int intervalSeconds = 1) => Direct.Watch(intervalSeconds);

    public async Task<Outcome<AnalyzeResult>> AnalyzeAsync(string? path, CancellationToken cancellationToken = default) =>
        Parse(await Direct.RunAsync(MoleCommands.Analyze(path), cancellationToken).ConfigureAwait(false), EngineJsonParsers.ParseAnalyze);

    public async Task<Outcome<HistoryReport>> HistoryAsync(int limit = 200, CancellationToken cancellationToken = default) =>
        Parse(await Piped.RunAsync(MoleCommands.History(limit), null, cancellationToken).ConfigureAwait(false), EngineJsonParsers.ParseHistory);

    public async Task<Outcome<IReadOnlyList<UninstallApp>>> UninstallListAsync(bool rescan, CancellationToken cancellationToken = default) =>
        Parse(await Piped.RunAsync(MoleCommands.UninstallList(rescan), null, cancellationToken).ConfigureAwait(false), EngineJsonParsers.ParseUninstallList);

    public async Task<Outcome<IReadOnlyList<UninstallApp>>> UninstallPreviewAsync(CancellationToken cancellationToken = default) =>
        Parse(await Piped.RunAsync(MoleCommands.UninstallDryRun(), null, cancellationToken).ConfigureAwait(false), EngineJsonParsers.ParseUninstallList);

    public Task<Outcome<TextReport>> CleanPreviewAsync(CleanOptions options, Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Clean(options, dryRun: true), onLine, cancellationToken);

    /// <summary>The real clean. Only the confirm dialog passes userConfirmed=true; safe mode refuses it.</summary>
    public Task<Outcome<TextReport>> CleanRunAsync(CleanOptions options, bool userConfirmed, Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Clean(options, dryRun: false, userConfirmed), onLine, cancellationToken);

    public Task<Outcome<TextReport>> OptimizePreviewAsync(Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Optimize(dryRun: true), onLine, cancellationToken);

    public Task<Outcome<TextReport>> OptimizeRunAsync(bool userConfirmed, Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Optimize(dryRun: false, userConfirmed), onLine, cancellationToken);

    public Task<Outcome<TextReport>> PurgePreviewAsync(Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Purge(dryRun: true), onLine, cancellationToken);

    public Task<Outcome<TextReport>> InstallerPreviewAsync(Action<string>? onLine = null, CancellationToken cancellationToken = default) =>
        ReportAsync(MoleCommands.Installer(dryRun: true), onLine, cancellationToken);

    private async Task<Outcome<TextReport>> ReportAsync(LaunchRequest request, Action<string>? onLine, CancellationToken cancellationToken)
    {
        EngineRun run = await Piped.RunAsync(request, onLine, cancellationToken).ConfigureAwait(false);
        if (!run.Succeeded)
        {
            return new Outcome<TextReport>(run, run.Process is { StdOut.Length: > 0 } ? TextReportParser.Parse(run.StdOut) : null, run.Describe());
        }

        return new Outcome<TextReport>(run, TextReportParser.Parse(run.StdOut), null);
    }

    private static Outcome<T> Parse<T>(EngineRun run, Func<string, T> parse)
        where T : class
    {
        if (!run.Succeeded)
        {
            return new Outcome<T>(run, null, run.Describe());
        }

        try
        {
            return new Outcome<T>(run, parse(run.StdOut), null);
        }
        catch (FormatException ex)
        {
            return new Outcome<T>(run, null, ex.Message);
        }
    }
}

/// <summary>status.exe --watch: one snapshot per NDJSON line until disposed.</summary>
public sealed class StatusWatch : IDisposable
{
    private readonly DirectRunner _runner;
    private readonly LaunchRequest _request;
    private readonly CancellationTokenSource _stop = new();
    private Task? _task;

    internal StatusWatch(DirectRunner runner, LaunchRequest request)
    {
        _runner = runner;
        _request = request;
    }

    public event Action<StatusSnapshot>? Snapshot;

    /// <summary>The stream ended on its own (not by Dispose); the text says why.</summary>
    public event Action<string>? Ended;

    public void Start()
    {
        _task ??= Task.Run(async () =>
        {
            EngineRun run = await _runner.StreamAsync(_request, OnLine, _stop.Token).ConfigureAwait(false);
            if (!_stop.IsCancellationRequested)
            {
                Ended?.Invoke(run.Refused ? run.Describe() : $"The status stream stopped. {run.Describe()}");
            }
        });
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }

    private void OnLine(string line)
    {
        if (line.TrimStart().StartsWith('{') && StatusParser.TryParse(line, out StatusSnapshot? snapshot) && snapshot is not null)
        {
            Snapshot?.Invoke(snapshot);
        }
    }
}
