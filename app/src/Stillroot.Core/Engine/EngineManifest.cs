using System.Security.Cryptography;
using System.Text;

namespace Stillroot.Core.Engine;

public sealed record ManifestEntry(string Sha256, string RelativePath);

public sealed record ManifestCheck(bool Ok, int FilesChecked, IReadOnlyList<string> Problems);

/// <summary>
/// engine\mole.sha256: one "&lt;sha256&gt;  &lt;path relative to engine\mole&gt;" line per engine file.
/// build.ps1 writes it after copying the engine; the app checks it before it runs anything.
/// </summary>
public static class EngineManifest
{
    public static IReadOnlyList<ManifestEntry> Parse(string text)
    {
        var entries = new List<ManifestEntry>();
        foreach (string raw in text.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            if (line.Length == 0 || line.StartsWith('#'))
            {
                continue;
            }

            int space = line.IndexOf(' ');
            if (space != 64)
            {
                throw new FormatException($"Bad manifest line: {line}");
            }

            string hash = line[..64];
            string path = line[64..].TrimStart(' ', '*');
            if (!hash.All(Uri.IsHexDigit) || path.Length == 0)
            {
                throw new FormatException($"Bad manifest line: {line}");
            }

            entries.Add(new ManifestEntry(hash.ToLowerInvariant(), path.Replace('/', '\\')));
        }

        return entries;
    }

    /// <summary>Builds the manifest text for a folder (tests; build.ps1 does the same in PowerShell).</summary>
    public static string Create(string moleDir)
    {
        var sb = new StringBuilder();
        foreach (string relative in ListFiles(moleDir))
        {
            sb.Append(HashFile(Path.Combine(moleDir, relative))).Append("  ").Append(relative).Append("\r\n");
        }

        return sb.ToString();
    }

    public static ManifestCheck Verify(string moleDir, string manifestFile)
    {
        var problems = new List<string>();
        if (!File.Exists(manifestFile))
        {
            problems.Add($"The engine hash list is missing: {manifestFile}");
            return new ManifestCheck(false, 0, problems);
        }

        IReadOnlyList<ManifestEntry> entries;
        try
        {
            entries = Parse(File.ReadAllText(manifestFile));
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"The engine hash list cannot be read: {ex.Message}");
            return new ManifestCheck(false, 0, problems);
        }

        if (entries.Count == 0)
        {
            problems.Add("The engine hash list is empty.");
            return new ManifestCheck(false, 0, problems);
        }

        var listed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int checkedCount = 0;
        foreach (ManifestEntry entry in entries)
        {
            listed.Add(entry.RelativePath);
            string full = Path.GetFullPath(Path.Combine(moleDir, entry.RelativePath));
            if (!full.StartsWith(moleDir + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"The hash list names a path outside the engine: {entry.RelativePath}");
                continue;
            }

            if (!File.Exists(full))
            {
                problems.Add($"Engine file missing: {entry.RelativePath}");
                continue;
            }

            string actual = HashFile(full);
            if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                problems.Add($"Engine file changed: {entry.RelativePath}");
                continue;
            }

            checkedCount++;
        }

        if (Directory.Exists(moleDir))
        {
            foreach (string relative in ListFiles(moleDir))
            {
                if (!listed.Contains(relative))
                {
                    problems.Add($"Engine file not in the hash list: {relative}");
                }
            }
        }

        return new ManifestCheck(problems.Count == 0, checkedCount, problems);
    }

    internal static IEnumerable<string> ListFiles(string moleDir) =>
        Directory.EnumerateFiles(moleDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(moleDir, f))
            .OrderBy(f => f, StringComparer.Ordinal);

    internal static string HashFile(string path)
    {
        using FileStream stream = new(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
