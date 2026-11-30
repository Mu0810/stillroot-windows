using System.Globalization;
using System.Text.RegularExpressions;

namespace Stillroot.Core.Policy;

public enum CommandKind
{
    Refused,
    Read,
    Stream,
    DryRun,
    RealPiped,
    RealInteractive,
}

public enum OutputFormat
{
    Text,
    Json,
    NdJson,
}

public sealed record PolicyDecision(bool Allowed, CommandKind Kind, string Reason, TimeSpan? Timeout, OutputFormat Output)
{
    /// <summary>The line written to safe-mode.log when safe mode refused this request.</summary>
    public string? SafeModeLogLine { get; init; }
}

/// <summary>
/// The one allowlist every launch path goes through (r3-review #4). Anything not listed is refused.
/// Piped, safe mode (STILLROOT_SAFE=1): --version, --help, &lt;cmd&gt; --help, history --json, status --json/--watch,
/// analyze.exe --json, uninstall --list, and clean/optimize/purge/installer/uninstall with --dry-run.
/// Piped, normal mode adds a real clean and a real optimize, only after the confirm dialog.
/// The console channel (r4-review #2, #10) runs only uninstall, purge and installer: their --dry-run in both
/// modes, the real form only in normal mode and only after the confirm dialog. Console runs have no timeout:
/// the user is picking. Always refused: bare mo, the analyze and status TUIs, update, remove, --whitelist,
/// --paths, --system and any elevation.
/// </summary>
public sealed partial class CommandPolicy
{
    public const string SafeModeVariable = "STILLROOT_SAFE";

    public static readonly TimeSpan ReadTimeout = TimeSpan.FromSeconds(20);
    public static readonly TimeSpan LongReadTimeout = TimeSpan.FromSeconds(120);
    public static readonly TimeSpan DryRunTimeout = TimeSpan.FromSeconds(300);
    public static readonly TimeSpan RealRunTimeout = TimeSpan.FromHours(1);

    private static readonly HashSet<string> KnownCommands = new(StringComparer.Ordinal)
    {
        "clean", "uninstall", "optimize", "analyze", "status", "purge", "installer", "history",
    };

    private static readonly HashSet<string> CleanFlags = new(StringComparer.Ordinal)
    {
        "--dry-run", "--game-media", "--gpu-shaders",
    };

    public CommandPolicy(bool safeMode, SafeModeLog log)
    {
        SafeMode = safeMode;
        Log = log;
    }

    public bool SafeMode { get; }

    public SafeModeLog Log { get; }

    public static bool SafeModeFromEnvironment(Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        return string.Equals(environment(SafeModeVariable)?.Trim(), "1", StringComparison.Ordinal);
    }

    public PolicyDecision Evaluate(LaunchRequest request)
    {
        PolicyDecision decision = Classify(request);
        if (!decision.Allowed && SafeMode)
        {
            decision = decision with { SafeModeLogLine = Log.Append(request, decision.Reason) };
        }

        return decision;
    }

    private PolicyDecision Classify(LaunchRequest request)
    {
        if (request.Elevated)
        {
            return Refuse("elevation is never allowed");
        }

        foreach (string argument in request.Args)
        {
            if (string.IsNullOrEmpty(argument) || argument.Any(char.IsControl))
            {
                return Refuse("an argument is empty or holds control characters");
            }
        }

        if (request.Channel == LaunchChannel.Interactive)
        {
            return ClassifyConsole(request);
        }

        return request.Target switch
        {
            LaunchTarget.AnalyzeExe => ClassifyAnalyzeExe(request),
            LaunchTarget.StatusExe => request.AnalyzePath is null
                ? ClassifyStatus(request.Args)
                : Refuse("MO_ANALYZE_PATH is only for analyze.exe"),
            _ => ClassifyMole(request),
        };
    }

    private static PolicyDecision ClassifyAnalyzeExe(LaunchRequest request)
    {
        if (!Same(request.Args, "--json"))
        {
            return Refuse("analyze.exe without --json opens the analyze TUI, which can delete files");
        }

        if (request.AnalyzePath is { } path && (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl)))
        {
            return Refuse("MO_ANALYZE_PATH must be an absolute path");
        }

        return Allow(CommandKind.Read, LongReadTimeout, OutputFormat.Json, "disk analysis as JSON");
    }

    private static PolicyDecision ClassifyStatus(IReadOnlyList<string> rest)
    {
        if (Same(rest, "--json"))
        {
            return Allow(CommandKind.Read, ReadTimeout, OutputFormat.Json, "one status snapshot");
        }

        if (Same(rest, "--watch") || (rest.Count == 2 && rest[0] == "--watch" && IntervalPattern().IsMatch(rest[1])))
        {
            return Allow(CommandKind.Stream, null, OutputFormat.NdJson, "status stream");
        }

        return Refuse("status without --json or --watch opens the status TUI");
    }

    private PolicyDecision ClassifyMole(LaunchRequest request)
    {
        if (request.AnalyzePath is not null)
        {
            return Refuse("MO_ANALYZE_PATH is only for analyze.exe");
        }

        IReadOnlyList<string> args = request.Args;
        if (args.Count == 0)
        {
            return Refuse("bare mo opens the menu, which can start a real clean");
        }

        if (Same(args, "--version") || Same(args, "--help"))
        {
            return Allow(CommandKind.Read, ReadTimeout, OutputFormat.Text, args[0]);
        }

        string command = args[0];
        List<string> rest = args.Skip(1).ToList();

        foreach (string argument in rest)
        {
            string flag = argument.ToLowerInvariant();
            if (flag is "--whitelist" or "-w" or "-whitelist" || flag.StartsWith("--whitelist=", StringComparison.Ordinal))
            {
                return Refuse("--whitelist opens Notepad and waits; edit it in Settings instead");
            }

            if (flag is "--paths" or "-p" or "-paths" || flag.StartsWith("--paths=", StringComparison.Ordinal))
            {
                return Refuse("--paths opens Notepad and waits; edit it in Settings instead");
            }

            if (flag is "--system" or "-s" or "-system" || flag.StartsWith("--system=", StringComparison.Ordinal))
            {
                return Refuse("--system needs administrator rights and is never run");
            }
        }

        if (command is "update" or "remove")
        {
            return Refuse($"mo {command} is never run");
        }

        if (!KnownCommands.Contains(command))
        {
            return Refuse($"unknown command: {command}");
        }

        if (Same(rest, "--help"))
        {
            return Allow(CommandKind.Read, ReadTimeout, OutputFormat.Text, $"{command} --help");
        }

        switch (command)
        {
            case "history":
                if (Same(rest, "--json") || (rest.Count == 3 && rest[0] == "--json" && rest[1] == "--limit" && IsHistoryLimit(rest[2])))
                {
                    return Allow(CommandKind.Read, ReadTimeout, OutputFormat.Json, "history as JSON");
                }

                return Refuse("only history --json [--limit 1-200] is run");

            case "status":
                return ClassifyStatus(rest);

            case "analyze":
                return Refuse(rest.Contains("--json", StringComparer.Ordinal)
                    ? "Stillroot runs bin\\analyze.exe --json directly, not through mo"
                    : "the analyze TUI can delete files");

            case "uninstall":
                if (Same(rest, "--list") || Same(rest, "--list", "--rescan"))
                {
                    return Allow(CommandKind.Read, LongReadTimeout, OutputFormat.Json, "installed apps as JSON");
                }

                if (Same(rest, "--dry-run"))
                {
                    return Allow(CommandKind.DryRun, LongReadTimeout, OutputFormat.Json, "uninstall preview");
                }

                return rest.Count == 0 ? RealInteractive("uninstall", request) : Refuse($"unsupported uninstall form: {string.Join(' ', rest)}");

            case "clean":
                if (rest.Distinct(StringComparer.Ordinal).Count() != rest.Count)
                {
                    return Refuse("a clean option is repeated");
                }

                foreach (string argument in rest)
                {
                    if (!CleanFlags.Contains(argument))
                    {
                        return Refuse($"unsupported clean option: {argument}");
                    }
                }

                return rest.Contains("--dry-run", StringComparer.Ordinal)
                    ? Allow(CommandKind.DryRun, DryRunTimeout, OutputFormat.Text, "clean preview")
                    : RealPiped("clean", request);

            case "optimize":
                if (Same(rest, "--dry-run"))
                {
                    return Allow(CommandKind.DryRun, DryRunTimeout, OutputFormat.Text, "optimize preview");
                }

                return rest.Count == 0 ? RealPiped("optimize", request) : Refuse($"unsupported optimize form: {string.Join(' ', rest)}");

            case "purge":
            case "installer":
                if (Same(rest, "--dry-run"))
                {
                    return Allow(CommandKind.DryRun, DryRunTimeout, OutputFormat.Text, $"{command} preview");
                }

                return rest.Count == 0 ? RealInteractive(command, request) : Refuse($"unsupported {command} form: {string.Join(' ', rest)}");

            default:
                return Refuse($"unknown command: {command}");
        }
    }

    private PolicyDecision RealPiped(string command, LaunchRequest request)
    {
        if (SafeMode)
        {
            return Refuse($"safe mode: a real {command} is refused");
        }

        if (request.Channel != LaunchChannel.Piped)
        {
            return Refuse($"a real {command} runs piped only");
        }

        if (!request.UserConfirmed)
        {
            return Refuse($"a real {command} runs only after the confirm dialog");
        }

        return Allow(CommandKind.RealPiped, RealRunTimeout, OutputFormat.Text, $"real {command}");
    }

    /// <summary>
    /// The console channel: mo.exe uninstall, purge or installer, alone or with --dry-run, nothing else
    /// (no reads, no streams, no clean or optimize, no analyze.exe or status.exe). No timeout.
    /// </summary>
    private PolicyDecision ClassifyConsole(LaunchRequest request)
    {
        if (request.Target != LaunchTarget.Mole || request.AnalyzePath is not null)
        {
            return Refuse("only mo.exe runs in the console");
        }

        IReadOnlyList<string> args = request.Args;
        if (args.Count is 0 or > 2 || args[0] is not ("uninstall" or "purge" or "installer"))
        {
            return Refuse("only uninstall, purge and installer run in the console");
        }

        string command = args[0];
        if (args.Count == 2)
        {
            return args[1] == "--dry-run"
                ? Allow(CommandKind.DryRun, null, OutputFormat.Text, $"{command} preview with Mole's picker in the console")
                : Refuse($"unsupported {command} form in the console: {args[1]}");
        }

        return RealInteractive(command, request);
    }

    private PolicyDecision RealInteractive(string command, LaunchRequest request)
    {
        if (SafeMode)
        {
            return Refuse($"safe mode: a real {command} is refused");
        }

        if (request.Channel != LaunchChannel.Interactive)
        {
            return Refuse($"a real {command} needs Mole's picker, which only the console runner can show");
        }

        // r4-review #2: the console must not start a real run the user has not confirmed after the preview.
        if (!request.UserConfirmed)
        {
            return Refuse($"a real {command} runs only after the confirm dialog");
        }

        return Allow(CommandKind.RealInteractive, null, OutputFormat.Text, $"real {command} in the console");
    }

    private static bool IsHistoryLimit(string value) =>
        value.Length is >= 1 and <= 3 && value.All(char.IsAsciiDigit) &&
        int.Parse(value, CultureInfo.InvariantCulture) is >= 1 and <= 200;

    private static bool Same(IReadOnlyList<string> actual, params string[] expected) =>
        actual.Count == expected.Length && actual.SequenceEqual(expected, StringComparer.Ordinal);

    private static PolicyDecision Allow(CommandKind kind, TimeSpan? timeout, OutputFormat output, string reason) =>
        new(true, kind, reason, timeout, output);

    private static PolicyDecision Refuse(string reason) =>
        new(false, CommandKind.Refused, reason, null, OutputFormat.Text);

    [GeneratedRegex("^--interval=([1-9]|[1-5][0-9]|60)s$")]
    private static partial Regex IntervalPattern();
}
