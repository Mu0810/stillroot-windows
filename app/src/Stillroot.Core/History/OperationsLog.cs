using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Stillroot.Core.History;

public sealed record OperationRecord(DateTime? Timestamp, string TimestampText, string Command, string RunId, string Action, string Path, string Detail);

public sealed class OperationSession
{
    public required string Command { get; init; }
    public required string RunId { get; init; }
    public required string StartedAtText { get; init; }
    public DateTime? StartedAt { get; init; }
    public List<OperationRecord> Records { get; } = [];

    public int Count(string action) => Records.Count(r => string.Equals(r.Action, action, StringComparison.OrdinalIgnoreCase));

    /// <summary>"removed 12, failed 1" in Mole's own order, or "no file actions".</summary>
    public string ActionSummary
    {
        get
        {
            var parts = new List<string>();
            foreach (string action in new[] { "removed", "recycled", "uninstalled", "skipped", "failed" })
            {
                int count = Count(action);
                if (count > 0)
                {
                    parts.Add($"{action} {count}");
                }
            }

            int other = Records.Count(r => r.Action is not ("removed" or "recycled" or "uninstalled" or "skipped" or "failed"));
            if (other > 0)
            {
                parts.Add($"other {other}");
            }

            return parts.Count == 0 ? "no file actions" : string.Join(", ", parts);
        }
    }
}

public sealed class HistoryTimeline
{
    /// <summary>Sessions in log order (oldest first): operations.log.old, then operations.log.</summary>
    public List<OperationSession> Sessions { get; } = [];

    public List<string> FilesRead { get; } = [];

    public int OperationCount => Sessions.Sum(s => s.Records.Count);

    public IEnumerable<OperationSession> NewestFirst => Enumerable.Reverse(Sessions);
}

/// <summary>
/// Reads %USERPROFILE%\.config\mole\operations.log and its rotated .old as UTF-8 (r3-review #9: mo history
/// reads only the current file and prints OEM text). Same record format as lib\core\history.ps1.
/// </summary>
public static partial class OperationsLog
{
    public const string FileName = "operations.log";

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config", "mole");

    public static HistoryTimeline Read(string folder)
    {
        var timeline = new HistoryTimeline();
        var parser = new Builder(timeline);
        foreach (string name in new[] { FileName + ".old", FileName })
        {
            string path = Path.Combine(folder, name);
            if (!File.Exists(path))
            {
                continue;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            while (reader.ReadLine() is { } line)
            {
                parser.Add(line);
            }

            timeline.FilesRead.Add(path);
        }

        return timeline;
    }

    public static HistoryTimeline Parse(IEnumerable<string> lines)
    {
        var timeline = new HistoryTimeline();
        var parser = new Builder(timeline);
        foreach (string line in lines)
        {
            parser.Add(line);
        }

        return timeline;
    }

    private static DateTime? ParseTime(string text) =>
        DateTime.TryParseExact(text, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out DateTime value)
            ? value
            : null;

    [GeneratedRegex(@"^# ========== (\S+)(?: run=(\S+))? session started at (.+) ==========$")]
    private static partial Regex SessionPattern();

    // The detail is the last parenthesis-free "(...)"; everything before it is the path.
    [GeneratedRegex(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\] \[(\S+)(?: run=(\S+))?\] ([A-Z]+) (.+) \(([^()]*)\)$")]
    private static partial Regex RecordPattern();

    private sealed class Builder
    {
        private readonly HistoryTimeline _timeline;
        private readonly Dictionary<string, OperationSession> _byRun = new(StringComparer.Ordinal);

        public Builder(HistoryTimeline timeline)
        {
            _timeline = timeline;
        }

        public void Add(string rawLine)
        {
            string line = rawLine.TrimEnd('\r').TrimStart('\uFEFF');
            Match session = SessionPattern().Match(line);
            if (session.Success)
            {
                var opened = new OperationSession
                {
                    Command = session.Groups[1].Value,
                    RunId = session.Groups[2].Value,
                    StartedAtText = session.Groups[3].Value,
                    StartedAt = ParseTime(session.Groups[3].Value),
                };
                _timeline.Sessions.Add(opened);
                _byRun[$"{opened.Command}|{opened.RunId}"] = opened;
                return;
            }

            Match record = RecordPattern().Match(line);
            if (!record.Success)
            {
                return;
            }

            string detail = record.Groups[6].Value;
            var operation = new OperationRecord(
                ParseTime(record.Groups[1].Value),
                record.Groups[1].Value,
                record.Groups[2].Value,
                record.Groups[3].Value,
                record.Groups[4].Value.ToLowerInvariant(),
                record.Groups[5].Value,
                detail == "-" ? string.Empty : detail);

            string key = $"{operation.Command}|{operation.RunId}";
            if (!_byRun.TryGetValue(key, out OperationSession? owner))
            {
                // A record whose start marker was cut by rotation opens its own session, as Mole does.
                owner = new OperationSession
                {
                    Command = operation.Command,
                    RunId = operation.RunId,
                    StartedAtText = operation.TimestampText,
                    StartedAt = operation.Timestamp,
                };
                _timeline.Sessions.Add(owner);
                _byRun[key] = owner;
            }

            owner.Records.Add(operation);
        }
    }
}
