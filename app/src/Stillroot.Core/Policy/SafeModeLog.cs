using System.Text;

namespace Stillroot.Core.Policy;

/// <summary>%LOCALAPPDATA%\Stillroot\safe-mode.log: one line per command safe mode refused.</summary>
public sealed class SafeModeLog
{
    private readonly object _gate = new();

    public SafeModeLog(string path)
    {
        Path = path;
    }

    public string Path { get; }

    public string? LastLine { get; private set; }

    public event Action<string>? LineAppended;

    public static string DefaultPath => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "Stillroot",
        "safe-mode.log");

    public string Append(LaunchRequest request, string reason, DateTime? now = null)
    {
        string line = $"{(now ?? DateTime.Now):yyyy-MM-dd HH:mm:ss} refused in safe mode: {request.Display} ({reason})";
        lock (_gate)
        {
            try
            {
                string? folder = System.IO.Path.GetDirectoryName(Path);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                File.AppendAllText(Path, line + "\r\n", new UTF8Encoding(false));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // The refusal stands even when the log cannot be written; say so in the line we show.
                line += $" [log not written: {ex.Message}]";
            }

            LastLine = line;
        }

        LineAppended?.Invoke(line);
        return line;
    }

    public IReadOnlyList<string> ReadLast(int count)
    {
        try
        {
            if (!File.Exists(Path))
            {
                return [];
            }

            using var stream = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
            {
                if (line.Length > 0)
                {
                    lines.Add(line);
                }
            }

            return lines.Skip(Math.Max(0, lines.Count - count)).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
