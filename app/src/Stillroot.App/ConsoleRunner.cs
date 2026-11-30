using System.Diagnostics;
using Stillroot.Console;
using Stillroot.Core.Config;
using Stillroot.Core.Engine;
using Stillroot.Core.Policy;
using Stillroot.Core.Processes;
using Stillroot.Core.Runners;

namespace Stillroot.App;

/// <summary>
/// The console runner (IInteractiveRunner): mo.exe uninstall, purge or installer in a ConsoleView, where the user
/// drives Mole's own picker and answers Mole's own y/N. Every start goes through the Core CommandPolicy first,
/// safe mode included. The view's StartPolicy then admits only the one start the policy just allowed: layout.MoExe,
/// %USERPROFILE% as the working folder, the cleaned engine environment of a piped run (MOLE_DRY_RUN=1 in safe mode).
/// The pre-start hook writes the update-check seed (ENGINE.md); if it fails, Mole does not start. No timeout:
/// Stop (or the token) kills the whole tree through the Job Object. The runner never types into Mole.
/// Use it on the UI thread.
/// </summary>
public sealed class ConsoleRunner : IInteractiveRunner
{
    private static readonly HashSet<ConsoleRunner> LiveRunners = [];

    private readonly EngineLayout _layout;
    private readonly CommandPolicy _policy;
    private readonly Func<ConsoleView> _showView;
    private ConsoleView? _view;
    private ConsoleStartRequest? _approved;
    private bool _stopRequested;

    /// <param name="showView">Makes the page's console visible and returns its view; called only for an allowed start.</param>
    public ConsoleRunner(EngineLayout layout, CommandPolicy policy, Func<ConsoleView> showView)
    {
        _layout = layout;
        _policy = policy;
        _showView = showView;
    }

    /// <summary>Raised after the policy allowed a request, before the console starts it.</summary>
    public event Action<LaunchRequest>? Starting;

    /// <summary>Raised once Mole runs in the console.</summary>
    public event Action<LaunchRequest, int>? Started;

    /// <summary>Raised when a run that reached the console ended (exited, stopped or failed to start).</summary>
    public event Action<EngineRun>? Ended;

    /// <summary>The live real run anywhere in the app, if any: leaving its page or closing asks first (r4-review #4).</summary>
    public static ConsoleRunner? LiveRealRun => LiveRunners.FirstOrDefault(r => r.LiveKind == CommandKind.RealInteractive);

    /// <summary>Every runner with a live run.</summary>
    public static IReadOnlyList<ConsoleRunner> Live => LiveRunners.ToList();

    public bool IsBusy { get; private set; }

    public LaunchRequest? LiveRequest { get; private set; }

    /// <summary>DryRun or RealInteractive while a run is live, else null.</summary>
    public CommandKind? LiveKind { get; private set; }

    public ConsoleView? View => _view;

    /// <summary>Ends Mole and everything it started (Job Object). Only the Stop button and a Yes on the leave or close question call this for a real run.</summary>
    public void Stop()
    {
        if (IsBusy)
        {
            _stopRequested = true;
            _view?.Kill();
        }
    }

    /// <summary>Waits until the live run has ended, up to <paramref name="timeout"/>.</summary>
    public async Task<bool> WaitIdleAsync(TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        while (IsBusy && clock.Elapsed < timeout)
        {
            await Task.Delay(100);
        }

        return !IsBusy;
    }

    public async Task<EngineRun> RunAsync(LaunchRequest request, CancellationToken cancellationToken)
    {
        if (request.Target != LaunchTarget.Mole || request.Channel != LaunchChannel.Interactive)
        {
            return Refuse(request, "the console runner runs only mo.exe requests on the console channel", log: true);
        }

        if (IsBusy)
        {
            return Refuse(request, "a run is already live in this console", log: false);
        }

        PolicyDecision decision = _policy.Evaluate(request);
        if (!decision.Allowed)
        {
            return new EngineRun(request, decision, null);
        }

        if (decision.Kind is not (CommandKind.DryRun or CommandKind.RealInteractive))
        {
            return Refuse(request, "the console runs only Mole's picker jobs", log: true);
        }

        IsBusy = true;
        LiveRequest = request;
        LiveKind = decision.Kind;
        _stopRequested = false;
        LiveRunners.Add(this);
        EngineRun run;
        try
        {
            Starting?.Invoke(request);
            run = await StartAndWaitAsync(request, decision, cancellationToken);
        }
        finally
        {
            LiveRunners.Remove(this);
            IsBusy = false;
            LiveRequest = null;
            LiveKind = null;
        }

        Ended?.Invoke(run);
        return run;
    }

    private async Task<EngineRun> StartAndWaitAsync(LaunchRequest request, PolicyDecision decision, CancellationToken cancellationToken)
    {
        var clock = Stopwatch.StartNew();
        ConsoleView view = Attach(_showView());
        var start = new ConsoleStartRequest(_layout.MoExe, request.Args, EngineEnvironment.WorkingDirectory, EngineEnvironment.Changes(_policy.SafeMode));
        var exited = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnExited(object? sender, ConsoleExitedEventArgs e) => exited.TrySetResult(e.ExitCode);
        view.Exited += OnExited;
        try
        {
            ConsoleStartResult started;
            _approved = start;
            try
            {
                started = await view.StartAsync(start);
            }
            catch (Exception ex)
            {
                // The page did not load, the web assets are missing, the update-check seed failed or CreateProcess failed.
                return new EngineRun(request, decision, ProcessResult.NotStarted($"The console could not start Mole: {ex.Message}", clock.Elapsed));
            }
            finally
            {
                _approved = null;
            }

            if (!started.Started)
            {
                return new EngineRun(request, decision, ProcessResult.NotStarted(started.NotStartedReason ?? "Not started.", clock.Elapsed) with { Canceled = _stopRequested });
            }

            Started?.Invoke(request, started.ProcessId);
            int exitCode;
            using (cancellationToken.Register(() => view.DispatcherQueue.TryEnqueue(Stop)))
            {
                exitCode = await exited.Task;
            }

            return new EngineRun(request, decision, new ProcessResult(exitCode, string.Empty, string.Empty, false, _stopRequested, clock.Elapsed, null, started.ProcessId));
        }
        finally
        {
            view.Exited -= OnExited;
        }
    }

    private ConsoleView Attach(ConsoleView view)
    {
        if (!ReferenceEquals(view, _view))
        {
            view.StartPolicy = Gate;
            view.PreStartHook = SeedUpdateCheckAsync;
            _view = view;
        }

        return view;
    }

    /// <summary>The view's own start gate: only the start this runner has just had allowed by the command policy.</summary>
    private ConsoleStartDecision Gate(ConsoleStartRequest request)
    {
        if (_approved is null || !ReferenceEquals(request, _approved))
        {
            return ConsoleStartDecision.Deny("Only Stillroot's console runner starts Mole here, after the command policy allowed it.");
        }

        if (!string.Equals(request.ExePath, _layout.MoExe, StringComparison.OrdinalIgnoreCase))
        {
            return ConsoleStartDecision.Deny("Only the bundled mo.exe runs in the console.");
        }

        if (!string.Equals(request.WorkingDirectory, EngineEnvironment.WorkingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return ConsoleStartDecision.Deny("Mole runs from your user folder only.");
        }

        IReadOnlyDictionary<string, string?> expected = EngineEnvironment.Changes(_policy.SafeMode);
        bool sameEnvironment = request.Environment.Count == expected.Count &&
                               expected.All(p => request.Environment.TryGetValue(p.Key, out string? value) && value == p.Value);
        return sameEnvironment
            ? ConsoleStartDecision.Allow()
            : ConsoleStartDecision.Deny("The console environment is not the cleaned engine environment.");
    }

    /// <summary>ENGINE.md: a console run would ask GitHub for updates; the seed tells Mole it checked just now.</summary>
    private Task SeedUpdateCheckAsync(ConsoleStartRequest request)
    {
        UpdateCheckSeed.Write(UpdateCheckSeed.DefaultCacheFolder, _layout.MoleDir);
        return Task.CompletedTask;
    }

    private EngineRun Refuse(LaunchRequest request, string reason, bool log)
    {
        var refused = new PolicyDecision(false, CommandKind.Refused, reason, null, OutputFormat.Text);
        if (log && _policy.SafeMode)
        {
            refused = refused with { SafeModeLogLine = _policy.Log.Append(request, reason) };
        }

        return new EngineRun(request, refused, null);
    }
}
