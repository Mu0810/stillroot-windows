using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;

namespace Stillroot.Console;

/// <summary>
/// What to run in a <see cref="ConsoleView"/>. Immutable: the start policy and the pre-start hook
/// see exactly the request that is started, and neither can change it.
/// </summary>
public sealed class ConsoleStartRequest
{
    /// <param name="exePath">Fully qualified path of the executable. No PATH search.</param>
    /// <param name="arguments">One token per argument. The control quotes them; no shell is involved.</param>
    /// <param name="workingDirectory">Fully qualified folder, or null for this process's current folder.</param>
    /// <param name="environment">
    /// Changes on top of this process's environment: a value sets the variable, null removes it.
    /// Null or empty: the child inherits this process's environment unchanged.
    /// </param>
    public ConsoleStartRequest(string exePath, IEnumerable<string>? arguments = null, string? workingDirectory = null,
        IReadOnlyDictionary<string, string?>? environment = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(exePath);
        if (!Path.IsPathFullyQualified(exePath) || exePath.IndexOfAny(['"', '\0']) >= 0)
            throw new ArgumentException("The exe path must be a fully qualified path.", nameof(exePath));
        if (workingDirectory is not null && (!Path.IsPathFullyQualified(workingDirectory) || workingDirectory.Contains('\0')))
            throw new ArgumentException("The working directory must be a fully qualified path.", nameof(workingDirectory));

        string[] args = arguments?.ToArray() ?? [];
        foreach (string a in args)
        {
            if (a is null || a.Contains('\0'))
                throw new ArgumentException("Arguments must not be null or contain NUL.", nameof(arguments));
        }

        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
            {
                if (string.IsNullOrEmpty(name) || name.IndexOfAny(['=', '\0']) >= 0 || (value is not null && value.Contains('\0')))
                    throw new ArgumentException($"Invalid environment variable '{name}'.", nameof(environment));
                env[name] = value;
            }
        }

        ExePath = exePath;
        Arguments = Array.AsReadOnly(args);
        WorkingDirectory = workingDirectory;
        Environment = new ReadOnlyDictionary<string, string?>(env);
    }

    public string ExePath { get; }
    public IReadOnlyList<string> Arguments { get; }
    public string? WorkingDirectory { get; }
    public IReadOnlyDictionary<string, string?> Environment { get; }
}

/// <summary>The start policy's answer: allow, or deny with a reason shown to the user.</summary>
public sealed class ConsoleStartDecision
{
    private static readonly ConsoleStartDecision s_allow = new(true, null);

    private ConsoleStartDecision(bool isAllowed, string? reason)
    {
        IsAllowed = isAllowed;
        Reason = reason;
    }

    public bool IsAllowed { get; }
    public string? Reason { get; }

    public static ConsoleStartDecision Allow() => s_allow;

    public static ConsoleStartDecision Deny(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new ConsoleStartDecision(false, reason);
    }
}

/// <summary>What <see cref="ConsoleView.StartAsync"/> did.</summary>
public sealed class ConsoleStartResult
{
    private ConsoleStartResult(bool started, int processId, string? notStartedReason)
    {
        Started = started;
        ProcessId = processId;
        NotStartedReason = notStartedReason;
    }

    /// <summary>True when a process was created.</summary>
    public bool Started { get; }

    /// <summary>The root process id, or 0 when nothing started.</summary>
    public int ProcessId { get; }

    /// <summary>The policy's deny reason (or why the start was cancelled) when nothing started.</summary>
    public string? NotStartedReason { get; }

    internal static ConsoleStartResult ForStarted(int processId) => new(true, processId, null);
    internal static ConsoleStartResult NotStarted(string reason) => new(false, 0, reason);
}

public sealed class ConsoleExitedEventArgs : EventArgs
{
    internal ConsoleExitedEventArgs(int exitCode) => ExitCode = exitCode;

    /// <summary>The root process exit code. Kill() makes it 1.</summary>
    public int ExitCode { get; }
}
