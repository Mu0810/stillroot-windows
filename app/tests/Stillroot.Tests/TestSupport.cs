using System.Text;
using Stillroot.Core.Processes;

namespace Stillroot.Tests;

internal static class Fixture
{
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "Fixtures");

    public static string PathOf(string name) => Path.Combine(Folder, name);

    /// <summary>Fixtures keep the engine's bytes: PowerShell output is OEM 437 here, Go output UTF-8.</summary>
    public static string Oem(string name) => Decode(name, TextDecoding.FromCodePage(437));

    public static string Utf8(string name) => Decode(name, new UTF8Encoding(false));

    private static string Decode(string name, Encoding encoding) => encoding.GetString(File.ReadAllBytes(PathOf(name)));
}

/// <summary>A folder under %TEMP% that disappears after the test; editors and logs never see the real profile.</summary>
internal sealed class TempFolder : IDisposable
{
    public TempFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "stillroot-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string File(string name) => System.IO.Path.Combine(Path, name);

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Records every launch and answers with canned output. Nothing real ever starts.</summary>
internal sealed class FakeLauncher : IProcessLauncher
{
    private readonly Func<ProcessSpec, (int ExitCode, string StdOut, string StdErr)> _answer;

    public FakeLauncher(Func<ProcessSpec, (int ExitCode, string StdOut, string StdErr)> answer)
    {
        _answer = answer;
    }

    public List<ProcessSpec> Launches { get; } = [];

    public Task<ProcessResult> RunAsync(ProcessSpec spec, CancellationToken cancellationToken)
    {
        Launches.Add(spec);
        (int exitCode, string stdout, string stderr) = _answer(spec);
        if (spec.OnStdoutLine is { } onLine)
        {
            foreach (string line in TextDecoding.Lines(stdout))
            {
                onLine(line);
            }
        }

        return Task.FromResult(new ProcessResult(exitCode, spec.CollectOutput ? stdout : string.Empty, stderr, false, false, TimeSpan.FromMilliseconds(5), null, 4242));
    }
}
