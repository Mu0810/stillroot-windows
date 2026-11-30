using System.Globalization;
using System.Text;
using Stillroot.Core.Processes;

namespace Stillroot.Core.Config;

public sealed record ConfigText(string Path, bool Exists, string Text, string EncodingName);

public sealed record ConfigSaveResult(string Path, string? BackupPath, int Entries, IReadOnlyList<string> Warnings);

/// <summary>
/// whitelist.txt and purge_paths.txt in %USERPROFILE%\.config\mole. Mole reads them with Get-Content
/// (ANSI without a BOM), so Stillroot writes UTF-8 with a BOM and keeps a dated backup of the old file.
/// Every method takes the folder, so tests never touch the real files.
/// </summary>
public static class MoleConfigFiles
{
    public const string Whitelist = "whitelist.txt";
    public const string PurgePaths = "purge_paths.txt";

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "mole");

    public static ConfigText Load(string folder, string fileName)
    {
        string path = Path.Combine(folder, CheckName(fileName));
        if (!File.Exists(path))
        {
            return new ConfigText(path, false, string.Empty, "none");
        }

        byte[] bytes = File.ReadAllBytes(path);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return new ConfigText(path, true, Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3), "UTF-8 with BOM");
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return new ConfigText(path, true, Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), "UTF-16");
        }

        // No BOM: Windows PowerShell's Get-Content reads it in the ANSI code page, and so do we.
        return new ConfigText(path, true, TextDecoding.Ansi.GetString(bytes), "ANSI");
    }

    /// <summary>The lines Mole uses: trimmed, not blank, not starting with '#'.</summary>
    public static IReadOnlyList<string> Entries(string text) =>
        TextDecoding.Lines(text)
            .Select(l => l.Trim())
            .Where(l => l.Length > 0 && !l.StartsWith('#'))
            .ToList();

    public static IReadOnlyList<string> Validate(string fileName, string text)
    {
        var warnings = new List<string>();
        foreach (string entry in Entries(text))
        {
            if (entry.Any(char.IsControl))
            {
                warnings.Add($"Control characters are not allowed: {entry}");
                continue;
            }

            bool hasWildcard = entry.Contains('*', StringComparison.Ordinal) || entry.Contains('?', StringComparison.Ordinal);
            if (!Path.IsPathFullyQualified(entry.Replace('*', 'x').Replace('?', 'x')))
            {
                warnings.Add($"Not a full path: {entry}");
            }
            else if (fileName == PurgePaths && !hasWildcard && !Directory.Exists(entry))
            {
                warnings.Add($"Folder not found (skipped): {entry}");
            }
        }

        return warnings;
    }

    public static ConfigSaveResult Save(string folder, string fileName, string text, DateTime? now = null)
    {
        string path = Path.Combine(folder, CheckName(fileName));
        if (text.Any(c => char.IsControl(c) && c is not ('\r' or '\n' or '\t')))
        {
            throw new ArgumentException("The text holds control characters.", nameof(text));
        }

        Directory.CreateDirectory(folder);
        var normalized = new StringBuilder();
        foreach (string line in TextDecoding.Lines(text.TrimEnd('\r', '\n')))
        {
            normalized.Append(line.TrimEnd()).Append("\r\n");
        }

        string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temporary, normalized.ToString(), TextDecoding.Utf8Bom);
        string? backup = null;
        try
        {
            if (File.Exists(path))
            {
                string stamp = (now ?? DateTime.Now).ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
                backup = $"{path}.{stamp}.bak";
                for (int n = 2; File.Exists(backup); n++)
                {
                    backup = $"{path}.{stamp}-{n}.bak";
                }

                // Atomic swap: the old file becomes the backup and the new text takes its place.
                File.Replace(temporary, path, backup, ignoreMetadataErrors: true);
            }
            else
            {
                File.Move(temporary, path);
            }
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }

        return new ConfigSaveResult(path, backup, Entries(text).Count, Validate(fileName, text));
    }

    private static string CheckName(string fileName) =>
        fileName is Whitelist or PurgePaths
            ? fileName
            : throw new ArgumentException($"Only {Whitelist} and {PurgePaths} can be edited.", nameof(fileName));
}
