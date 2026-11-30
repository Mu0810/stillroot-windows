using System.Globalization;
using System.Text.Json;

namespace Stillroot.Core.Parsing;

public sealed class AnalyzeEntry
{
    public string Name { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public long Size { get; init; }
    public bool IsDirectory { get; init; }
    public bool Insight { get; init; }
    public string ScanStatus { get; init; } = string.Empty;
    public DateTimeOffset? LastAccess { get; init; }
}

public sealed class AnalyzeResult
{
    public string ScanStatus { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public bool Overview { get; init; }
    public IReadOnlyList<AnalyzeEntry> Entries { get; init; } = [];
    public long TotalSize { get; init; }
    public long? TotalFiles { get; init; }
}

public sealed class HistoryActions
{
    public int Removed { get; init; }
    public int Recycled { get; init; }
    public int Uninstalled { get; init; }
    public int Skipped { get; init; }
    public int Failed { get; init; }
    public int Other { get; init; }
}

public sealed class HistorySession
{
    public string Command { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public string StartedAt { get; init; } = string.Empty;
    public int OperationCount { get; init; }
    public HistoryActions Actions { get; init; } = new();
}

public sealed class HistoryOperation
{
    public string Timestamp { get; init; } = string.Empty;
    public string Command { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Detail { get; init; } = string.Empty;
}

/// <summary>mo history --json.</summary>
public sealed class HistoryReport
{
    public string OperationsLog { get; init; } = string.Empty;
    public int Limit { get; init; }
    public IReadOnlyList<HistorySession> Sessions { get; init; } = [];
    public IReadOnlyList<HistoryOperation> Operations { get; init; } = [];
}

/// <summary>One record of mo uninstall --list.</summary>
public sealed class UninstallApp
{
    public string Name { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Source { get; init; } = string.Empty;
    public string Version { get; init; } = string.Empty;
    public string Publisher { get; init; } = string.Empty;
    public string InstallPath { get; init; } = string.Empty;
    public string SizeText { get; init; } = string.Empty;
    public long? SizeBytes { get; init; }
}

/// <summary>mo --version: "Key: value" lines, the first "Mole version X".</summary>
public sealed class VersionInfo
{
    public string Version { get; init; } = string.Empty;
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();
}

public static class EngineJsonParsers
{
    public static AnalyzeResult ParseAnalyze(string json) => Guard("analyze", () =>
    {
        using JsonDocument document = JsonRead.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.Prop("entries") is null && root.Prop("total_size") is null)
        {
            throw new FormatException("Not an analyze result: entries are missing.");
        }

        return new AnalyzeResult
        {
            ScanStatus = root.Str("scan_status") ?? string.Empty,
            Path = root.Str("path") ?? string.Empty,
            Overview = root.Bool("overview") ?? false,
            TotalSize = root.Lng("total_size") ?? 0,
            TotalFiles = root.Lng("total_files"),
            Entries = root.Arr("entries").Select(e => new AnalyzeEntry
            {
                Name = e.Str("name") ?? string.Empty,
                Path = e.Str("path") ?? string.Empty,
                Size = e.Lng("size") ?? 0,
                IsDirectory = e.Bool("is_dir") ?? false,
                Insight = e.Bool("insight") ?? false,
                ScanStatus = e.Str("scan_status") ?? string.Empty,
                LastAccess = DateTimeOffset.TryParse(e.Str("last_access"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset at) ? at : null,
            }).ToList(),
        };
    });

    public static HistoryReport ParseHistory(string json) => Guard("history", () =>
    {
        using JsonDocument document = JsonRead.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object || root.Prop("logs") is null)
        {
            throw new FormatException("Not a history report: logs are missing.");
        }

        JsonElement logs = root.Prop("logs") ?? default;
        return new HistoryReport
        {
            OperationsLog = logs.Str("operations") ?? string.Empty,
            Limit = root.Int("limit") ?? 0,
            Sessions = root.Arr("sessions").Select(s =>
            {
                JsonElement actions = s.Prop("actions") ?? default;
                return new HistorySession
                {
                    Command = s.Str("command") ?? string.Empty,
                    RunId = s.Str("run_id") ?? string.Empty,
                    StartedAt = s.Str("started_at") ?? string.Empty,
                    OperationCount = s.Int("operation_count") ?? 0,
                    Actions = new HistoryActions
                    {
                        Removed = actions.Int("removed") ?? 0,
                        Recycled = actions.Int("recycled") ?? 0,
                        Uninstalled = actions.Int("uninstalled") ?? 0,
                        Skipped = actions.Int("skipped") ?? 0,
                        Failed = actions.Int("failed") ?? 0,
                        Other = actions.Int("other") ?? 0,
                    },
                };
            }).ToList(),
            Operations = root.Arr("operations").Select(o => new HistoryOperation
            {
                Timestamp = o.Str("timestamp") ?? string.Empty,
                Command = o.Str("command") ?? string.Empty,
                RunId = o.Str("run_id") ?? string.Empty,
                Action = o.Str("action") ?? string.Empty,
                Path = o.Str("path") ?? string.Empty,
                Detail = o.Str("detail") ?? string.Empty,
            }).ToList(),
        };
    });

    public static IReadOnlyList<UninstallApp> ParseUninstallList(string json) => Guard("uninstall list", () =>
    {
        using JsonDocument document = JsonRead.Parse(json);
        JsonElement root = document.RootElement;
        if (root.ValueKind is not (JsonValueKind.Array or JsonValueKind.Object))
        {
            throw new FormatException("Not an app list.");
        }

        return JsonRead.Items(root)
            .Where(a => a.ValueKind == JsonValueKind.Object)
            .Select(a => new UninstallApp
            {
                Name = a.Str("name") ?? string.Empty,
                Id = a.Str("id") ?? string.Empty,
                Source = a.Str("source") ?? string.Empty,
                Version = a.Str("version") ?? string.Empty,
                Publisher = a.Str("publisher") ?? string.Empty,
                InstallPath = a.Str("path") ?? string.Empty,
                SizeText = a.Str("size") ?? string.Empty,
                SizeBytes = a.Lng("size_bytes"),
            })
            .Where(a => a.Name.Length > 0)
            .ToList();
    });

    public static VersionInfo ParseVersion(string text)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string version = string.Empty;
        foreach (string raw in Processes.TextDecoding.Lines(Processes.TextDecoding.StripSgr(text)))
        {
            string line = raw.Trim();
            if (line.StartsWith("Mole version ", StringComparison.Ordinal))
            {
                version = line["Mole version ".Length..].Trim();
                fields["Mole version"] = version;
                continue;
            }

            int colon = line.IndexOf(':');
            if (colon > 0)
            {
                fields[line[..colon].Trim()] = line[(colon + 1)..].Trim();
            }
        }

        if (version.Length == 0)
        {
            throw new FormatException("mo --version did not print a 'Mole version' line.");
        }

        return new VersionInfo { Version = version, Fields = fields };
    }

    private static T Guard<T>(string what, Func<T> parse)
    {
        try
        {
            return parse();
        }
        catch (JsonException ex)
        {
            throw new FormatException($"The {what} JSON is not valid: {ex.Message}", ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new FormatException($"The {what} JSON has an unexpected shape: {ex.Message}", ex);
        }
    }
}
