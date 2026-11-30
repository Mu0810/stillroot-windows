using Stillroot.Core.Processes;

namespace Stillroot.Core.Parsing;

public sealed record CleanListGroup(string Description, IReadOnlyList<string> Paths);

/// <summary>
/// %USERPROFILE%\.config\mole\clean-list.txt, written by mo clean --dry-run (ANSI, CRLF): a block of '#'
/// header lines, then for each previewed row "# &lt;description&gt;" and one path per line.
/// </summary>
public static class CleanList
{
    public static IReadOnlyList<CleanListGroup> Parse(string text)
    {
        var groups = new List<CleanListGroup>();
        string? pending = null;
        List<string>? paths = null;
        foreach (string raw in TextDecoding.Lines(text))
        {
            string line = raw.Trim();
            if (line.Length == 0)
            {
                pending = null;
                continue;
            }

            if (line.StartsWith('#'))
            {
                // A '#' line names the paths that follow it; header lines are followed by more '#' lines or a blank.
                pending = line.TrimStart('#').Trim();
                continue;
            }

            if (pending is not null)
            {
                paths = [];
                groups.Add(new CleanListGroup(pending, paths));
                pending = null;
            }

            paths?.Add(line);
        }

        return groups.Where(g => g.Paths.Count > 0).ToList();
    }

    /// <summary>Reads the file Mole wrote (ANSI without a BOM); null when it is missing or unreadable.</summary>
    public static IReadOnlyList<CleanListGroup>? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            byte[] bytes = File.ReadAllBytes(path);
            bool bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
            string text = bom ? TextDecoding.Utf8.GetString(bytes, 3, bytes.Length - 3) : TextDecoding.Ansi.GetString(bytes);
            return Parse(text);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
