using System.Globalization;

namespace Stillroot.Core.Policy;

public sealed record CleanOptions(bool GameMedia = false, bool GpuShaders = false);

/// <summary>The exact argv Stillroot uses for each engine command (one token per argument).</summary>
public static class MoleCommands
{
    public static LaunchRequest Version() => new(LaunchTarget.Mole, ["--version"]);

    public static LaunchRequest Help(string? command = null) =>
        command is null ? new(LaunchTarget.Mole, ["--help"]) : new(LaunchTarget.Mole, [command, "--help"]);

    public static LaunchRequest History(int limit = 200) =>
        new(LaunchTarget.Mole, ["history", "--json", "--limit", limit.ToString(CultureInfo.InvariantCulture)]);

    public static LaunchRequest StatusJson() => new(LaunchTarget.StatusExe, ["--json"]);

    public static LaunchRequest StatusWatch(int intervalSeconds = 1) =>
        new(LaunchTarget.StatusExe, ["--watch", $"--interval={intervalSeconds.ToString(CultureInfo.InvariantCulture)}s"]);

    public static LaunchRequest Analyze(string? path) => new(LaunchTarget.AnalyzeExe, ["--json"]) { AnalyzePath = path };

    public static LaunchRequest UninstallList(bool rescan = false) =>
        new(LaunchTarget.Mole, rescan ? ["uninstall", "--list", "--rescan"] : ["uninstall", "--list"]);

    public static LaunchRequest UninstallDryRun() => new(LaunchTarget.Mole, ["uninstall", "--dry-run"]);

    public static LaunchRequest Clean(CleanOptions options, bool dryRun, bool userConfirmed = false)
    {
        var args = new List<string> { "clean" };
        if (dryRun)
        {
            args.Add("--dry-run");
        }

        if (options.GameMedia)
        {
            args.Add("--game-media");
        }

        if (options.GpuShaders)
        {
            args.Add("--gpu-shaders");
        }

        return new LaunchRequest(LaunchTarget.Mole, args) { UserConfirmed = userConfirmed && !dryRun };
    }

    public static LaunchRequest Optimize(bool dryRun, bool userConfirmed = false) =>
        new(LaunchTarget.Mole, dryRun ? ["optimize", "--dry-run"] : ["optimize"]) { UserConfirmed = userConfirmed && !dryRun };

    public static LaunchRequest Purge(bool dryRun) => new(LaunchTarget.Mole, dryRun ? ["purge", "--dry-run"] : ["purge"]);

    public static LaunchRequest Installer(bool dryRun) => new(LaunchTarget.Mole, dryRun ? ["installer", "--dry-run"] : ["installer"]);

    public static LaunchRequest Uninstall() => new(LaunchTarget.Mole, ["uninstall"]);

    /// <summary>The jobs that need Mole's own picker, as the console runs them.</summary>
    public static readonly IReadOnlyList<string> PickerCommands = ["uninstall", "purge", "installer"];

    /// <summary>
    /// uninstall, purge or installer on the console channel: Mole's picker, then (real form only) its y/N, both
    /// answered by the user. Only the app's confirm dialog passes userConfirmed=true, and only for the real form.
    /// </summary>
    public static LaunchRequest Picker(string command, bool dryRun, bool userConfirmed = false)
    {
        if (!PickerCommands.Contains(command, StringComparer.Ordinal))
        {
            throw new ArgumentException($"{command} has no picker", nameof(command));
        }

        return new LaunchRequest(LaunchTarget.Mole, dryRun ? [command, "--dry-run"] : [command])
        {
            Channel = LaunchChannel.Interactive,
            UserConfirmed = userConfirmed && !dryRun,
        };
    }
}
