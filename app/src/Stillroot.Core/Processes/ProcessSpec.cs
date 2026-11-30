using System.Text;

namespace Stillroot.Core.Processes;

/// <summary>One child process: exe, one token per argument, full environment, working folder.</summary>
public sealed class ProcessSpec
{
    public required string FileName { get; init; }

    public IReadOnlyList<string> Arguments { get; init; } = [];

    /// <summary>The whole environment block the child gets. Null inherits ours unchanged.</summary>
    public IReadOnlyDictionary<string, string>? Environment { get; init; }

    public string? WorkingDirectory { get; init; }

    public Encoding StdoutEncoding { get; init; } = new UTF8Encoding(false);

    public Encoding StderrEncoding { get; init; } = new UTF8Encoding(false);

    /// <summary>Kill the whole tree after this long. Null waits until exit or cancel.</summary>
    public TimeSpan? Timeout { get; init; }

    /// <summary>Keep the full stdout text in the result (off for endless streams).</summary>
    public bool CollectOutput { get; init; } = true;

    public Action<string>? OnStdoutLine { get; init; }

    public Action<string>? OnStderrLine { get; init; }
}

public sealed record ProcessResult(
    int ExitCode,
    string StdOut,
    string StdErr,
    bool TimedOut,
    bool Canceled,
    TimeSpan Elapsed,
    string? StartError = null,
    int ProcessId = 0)
{
    public bool Succeeded => StartError is null && !TimedOut && !Canceled && ExitCode == 0;

    public static ProcessResult NotStarted(string error, TimeSpan elapsed) =>
        new(-1, string.Empty, string.Empty, false, false, elapsed, error);
}

public interface IProcessLauncher
{
    /// <summary>Runs the child to the end (or timeout or cancel). Never throws for child failures.</summary>
    Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken);
}
