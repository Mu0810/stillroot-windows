using System.Diagnostics;
using System.Globalization;
using System.Text;
using Stillroot.Core.Engine;
using Stillroot.Core.Parsing;
using Stillroot.Core.Policy;
using Stillroot.Core.Processes;

namespace Stillroot.Core;

/// <summary>
/// Stillroot.exe --selftest &lt;file&gt;: engine check, then live --version, status --json, history --json,
/// analyze overview, purge --dry-run, installer --dry-run, then one refused destructive command.
/// It always uses a safe-mode policy, so the refused command can never run, whatever the environment says.
/// </summary>
public static class SelfTest
{
    public static async Task<(bool Pass, string Report)> RunAsync(EngineLayout layout, SafeModeLog log, IProcessLauncher? launcher = null)
    {
        var counting = new CountingLauncher(launcher ?? new NativeProcessLauncher());
        var service = new MoleService(layout, new CommandPolicy(safeMode: true, log), counting);
        var report = new StringBuilder();
        bool pass = true;

        void Line(bool ok, string step, string detail, TimeSpan elapsed)
        {
            pass &= ok;
            report.Append(ok ? "PASS " : "FAIL ")
                .Append(step)
                .Append(": ")
                .Append(detail)
                .Append(" (")
                .Append(elapsed.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture))
                .Append(" s)\r\n");
        }

        report.Append("Stillroot selftest ").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)).Append("\r\n");
        report.Append("mode: safe (STILLROOT_SAFE=").Append(Environment.GetEnvironmentVariable(CommandPolicy.SafeModeVariable) ?? "unset").Append("; the selftest policy is always safe)\r\n");
        report.Append("engine: ").Append(layout.FromOverride ? "STILLROOT_ENGINE_DIR" : @"<exe dir>\engine\mole").Append("\r\n");

        var clock = Stopwatch.StartNew();
        EngineStatus engine = await EngineCheck.RunAsync(service).ConfigureAwait(false);
        Line(engine.Ok, "engine check", engine.Ok
            ? $"mo.exe present, {engine.FilesVerified} files match engine\\mole.sha256, --version {engine.Version}, signer {engine.Signer ?? "unknown"}"
            : string.Join(" | ", engine.Problems), clock.Elapsed);
        if (!engine.Ok)
        {
            report.Append("RESULT: FAIL\r\n");
            return (false, report.ToString());
        }

        clock.Restart();
        Outcome<VersionInfo> version = await service.VersionAsync().ConfigureAwait(false);
        Line(version.Ok && version.Value!.Version == EngineLayout.ExpectedVersion, "--version",
            version.Ok ? $"Mole version {version.Value!.Version}" : version.Error!, clock.Elapsed);

        clock.Restart();
        Outcome<StatusSnapshot> status = await service.StatusAsync().ConfigureAwait(false);
        Line(status.Ok, "status --json", status.Ok
            ? $"health {status.Value!.HealthScore}, CPU {status.Value.CpuUsage:0}%, memory {status.Value.MemoryUsedPercent:0}%, {status.Value.Disks.Count} disks"
            : status.Error!, clock.Elapsed);

        clock.Restart();
        Outcome<HistoryReport> history = await service.HistoryAsync(50).ConfigureAwait(false);
        Line(history.Ok, "history --json", history.Ok
            ? $"limit {history.Value!.Limit}, {history.Value.Sessions.Count} sessions, {history.Value.Operations.Count} operations"
            : history.Error!, clock.Elapsed);

        clock.Restart();
        Outcome<AnalyzeResult> analyze = await service.AnalyzeAsync(null).ConfigureAwait(false);
        bool analyzeOk = analyze.Ok && analyze.Value!.Overview && analyze.Value.Entries.Count > 0;
        Line(analyzeOk, "analyze overview", analyze.Ok
            ? $"overview {analyze.Value!.Overview}, {analyze.Value.Entries.Count} entries, {Format.Bytes(analyze.Value.TotalSize)}, scan {analyze.Value.ScanStatus}"
            : analyze.Error!, clock.Elapsed);

        clock.Restart();
        Outcome<TextReport> purge = await service.PurgePreviewAsync().ConfigureAwait(false);
        Line(purge.Ok && purge.Value!.Title == "Purge Project Artifacts", "purge --dry-run",
            purge.Ok ? $"\"{purge.Value!.Title}\": {purge.Value.Headline}" : purge.Error!, clock.Elapsed);

        clock.Restart();
        Outcome<TextReport> installer = await service.InstallerPreviewAsync().ConfigureAwait(false);
        Line(installer.Ok && installer.Value!.Title == "Installer Files", "installer --dry-run",
            installer.Ok ? $"\"{installer.Value!.Title}\": {installer.Value.Headline}" : installer.Error!, clock.Elapsed);

        // One destructive command, which safe mode must refuse before anything starts.
        clock.Restart();
        int launchesBefore = counting.Launches;
        Outcome<TextReport> refused = await service.CleanRunAsync(new CleanOptions(), userConfirmed: true).ConfigureAwait(false);
        string? lastLogged = log.ReadLast(1).LastOrDefault();
        bool refusedOk = refused.Refused && counting.Launches == launchesBefore && refused.SafeModeLine is not null &&
                         string.Equals(lastLogged, refused.SafeModeLine, StringComparison.Ordinal);
        Line(refusedOk, "refused destructive command",
            refused.Refused ? $"mo.exe clean refused, no process started, safe-mode.log: {refused.SafeModeLine}" : "mo.exe clean was NOT refused",
            clock.Elapsed);
        report.Append("safe-mode refusal line: ").Append(refused.SafeModeLine ?? "none").Append("\r\n");

        report.Append("processes started: ").Append(counting.Launches.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
        report.Append(pass ? "RESULT: PASS\r\n" : "RESULT: FAIL\r\n");
        return (pass, report.ToString());
    }

    private sealed class CountingLauncher : IProcessLauncher
    {
        private readonly IProcessLauncher _inner;
        private int _launches;

        public CountingLauncher(IProcessLauncher inner)
        {
            _inner = inner;
        }

        public int Launches => Volatile.Read(ref _launches);

        public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _launches);
            return _inner.RunAsync(spec, cancellationToken);
        }
    }
}
