using Stillroot.Core.Processes;

namespace Stillroot.Core.Policy;

public enum LaunchTarget
{
    /// <summary>engine\mole\mo.exe, which runs mole.ps1 in powershell.exe.</summary>
    Mole,

    /// <summary>engine\mole\bin\analyze.exe, run directly.</summary>
    AnalyzeExe,

    /// <summary>engine\mole\bin\status.exe, run directly.</summary>
    StatusExe,
}

public enum LaunchChannel
{
    /// <summary>stdin closed, stdout and stderr redirected, no window: no pickers, no prompts.</summary>
    Piped,

    /// <summary>A console the user drives (IInteractiveRunner): uninstall, purge and installer only.</summary>
    Interactive,
}

/// <summary>Everything a launch path wants to start. Every runner hands one of these to <see cref="CommandPolicy"/>.</summary>
public sealed record LaunchRequest(LaunchTarget Target, IReadOnlyList<string> Args)
{
    public LaunchChannel Channel { get; init; } = LaunchChannel.Piped;

    /// <summary>A request to run elevated. Always refused in this release.</summary>
    public bool Elevated { get; init; }

    /// <summary>Set only by the app's confirm dialog, after the user read the preview.</summary>
    public bool UserConfirmed { get; init; }

    /// <summary>MO_ANALYZE_PATH for analyze.exe. Null means the overview.</summary>
    public string? AnalyzePath { get; init; }

    public string ExeName => Target switch
    {
        LaunchTarget.AnalyzeExe => "analyze.exe",
        LaunchTarget.StatusExe => "status.exe",
        _ => "mo.exe",
    };

    /// <summary>The exact argv, as it goes into the safe-mode log.</summary>
    public string Display
    {
        get
        {
            string argv = CommandLine.Display(ExeName, Args);
            return AnalyzePath is null ? argv : $"MO_ANALYZE_PATH={AnalyzePath} {argv}";
        }
    }

    public override string ToString() => Display;
}
