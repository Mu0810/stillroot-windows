namespace Stillroot.Core.Engine;

/// <summary>Where the bundled Mole engine lives: &lt;exe dir&gt;\engine\mole, or STILLROOT_ENGINE_DIR for development.</summary>
public sealed class EngineLayout
{
    public const string ExpectedVersion = "1.47.0";
    public const string OverrideVariable = "STILLROOT_ENGINE_DIR";

    public EngineLayout(string moleDir, bool fromOverride = false)
    {
        MoleDir = Path.TrimEndingDirectorySeparator(Path.GetFullPath(moleDir));
        FromOverride = fromOverride;
    }

    /// <summary>The folder that holds mo.exe, mole.ps1, bin\ and lib\.</summary>
    public string MoleDir { get; }

    public bool FromOverride { get; }

    public string MoExe => Path.Combine(MoleDir, "mo.exe");
    public string AnalyzeExe => Path.Combine(MoleDir, "bin", "analyze.exe");
    public string StatusExe => Path.Combine(MoleDir, "bin", "status.exe");
    public string LicenseFile => Path.Combine(MoleDir, "LICENSE");

    /// <summary>engine\mole.sha256, written by build.ps1 next to the engine\mole folder.</summary>
    public string ManifestFile => Path.Combine(Path.GetDirectoryName(MoleDir) ?? MoleDir, "mole.sha256");

    public static EngineLayout Locate(string? exeDir = null, Func<string, string?>? environment = null)
    {
        environment ??= Environment.GetEnvironmentVariable;
        string? overrideDir = environment(OverrideVariable);
        if (!string.IsNullOrWhiteSpace(overrideDir))
        {
            return new EngineLayout(overrideDir.Trim().Trim('"'), fromOverride: true);
        }

        exeDir ??= AppContext.BaseDirectory;
        return new EngineLayout(Path.Combine(exeDir, "engine", "mole"));
    }
}
