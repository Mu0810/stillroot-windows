using System.Globalization;
using System.Text.Json;

namespace Stillroot.Core.Parsing;

public sealed class DiskStatus
{
    public string Mount { get; init; } = string.Empty;
    public string Device { get; init; } = string.Empty;
    public long Used { get; init; }
    public long Total { get; init; }
    public double UsedPercent { get; init; }
    public string FileSystem { get; init; } = string.Empty;
    public bool External { get; init; }
}

public sealed class NetworkStatus
{
    public string Name { get; init; } = string.Empty;
    public double RxMBs { get; init; }
    public double TxMBs { get; init; }
    public string Ip { get; init; } = string.Empty;
}

public sealed class BatteryStatus
{
    public double Percent { get; init; }
    public string Status { get; init; } = string.Empty;
    public int? CycleCount { get; init; }
    public double? Capacity { get; init; }
}

public sealed class ProcessStatus
{
    public int Pid { get; init; }
    public string Name { get; init; } = string.Empty;
    public double Cpu { get; init; }
    public long MemoryBytes { get; init; }
}

/// <summary>One status.exe --json object (or one --watch line).</summary>
public sealed class StatusSnapshot
{
    public DateTimeOffset? CollectedAt { get; init; }
    public string Host { get; init; } = string.Empty;
    public string Platform { get; init; } = string.Empty;
    public string Uptime { get; init; } = string.Empty;
    public long UptimeSeconds { get; init; }
    public int ProcessCount { get; init; }
    public string HardwareModel { get; init; } = string.Empty;
    public string CpuModel { get; init; } = string.Empty;
    public string TotalRam { get; init; } = string.Empty;
    public string OsVersion { get; init; } = string.Empty;
    public int HealthScore { get; init; }
    public string HealthMessage { get; init; } = string.Empty;
    public double CpuUsage { get; init; }
    public IReadOnlyList<double> PerCore { get; init; } = [];
    public int CoreCount { get; init; }
    public int LogicalCpu { get; init; }
    public long MemoryUsed { get; init; }
    public long MemoryTotal { get; init; }
    public long MemoryAvailable { get; init; }
    public double MemoryUsedPercent { get; init; }
    public long SwapUsed { get; init; }
    public long SwapTotal { get; init; }
    public IReadOnlyList<DiskStatus> Disks { get; init; } = [];
    public double DiskReadRate { get; init; }
    public double DiskWriteRate { get; init; }
    public IReadOnlyList<NetworkStatus> Network { get; init; } = [];
    public IReadOnlyList<double> RxHistory { get; init; } = [];
    public IReadOnlyList<double> TxHistory { get; init; } = [];
    public IReadOnlyList<BatteryStatus> Batteries { get; init; } = [];
    public IReadOnlyList<ProcessStatus> TopProcesses { get; init; } = [];
}

public static class StatusParser
{
    /// <summary>Parses one JSON object. Throws <see cref="FormatException"/> when it is not a status object.</summary>
    public static StatusSnapshot Parse(string json)
    {
        try
        {
            using JsonDocument document = JsonRead.Parse(json);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.Prop("health_score") is null)
            {
                throw new FormatException("Not a status object: health_score is missing.");
            }

            JsonElement hardware = root.Prop("hardware") ?? default;
            JsonElement cpu = root.Prop("cpu") ?? default;
            JsonElement memory = root.Prop("memory") ?? default;
            JsonElement diskIo = root.Prop("disk_io") ?? default;
            JsonElement history = root.Prop("network_history") ?? default;

            return new StatusSnapshot
            {
                CollectedAt = DateTimeOffset.TryParse(root.Str("collected_at"), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset at) ? at : null,
                Host = root.Str("host") ?? string.Empty,
                Platform = root.Str("platform") ?? string.Empty,
                Uptime = root.Str("uptime") ?? string.Empty,
                UptimeSeconds = root.Lng("uptime_seconds") ?? 0,
                ProcessCount = root.Int("procs") ?? 0,
                HardwareModel = hardware.Str("model") ?? string.Empty,
                CpuModel = hardware.Str("cpu_model") ?? string.Empty,
                TotalRam = hardware.Str("total_ram") ?? string.Empty,
                OsVersion = hardware.Str("os_version") ?? string.Empty,
                HealthScore = Math.Clamp(root.Int("health_score") ?? 0, 0, 100),
                HealthMessage = root.Str("health_score_msg") ?? string.Empty,
                CpuUsage = cpu.Dbl("usage") ?? 0,
                PerCore = cpu.Doubles("per_core"),
                CoreCount = cpu.Int("core_count") ?? 0,
                LogicalCpu = cpu.Int("logical_cpu") ?? 0,
                MemoryUsed = memory.Lng("used") ?? 0,
                MemoryTotal = memory.Lng("total") ?? 0,
                MemoryAvailable = memory.Lng("available") ?? 0,
                MemoryUsedPercent = memory.Dbl("used_percent") ?? 0,
                SwapUsed = memory.Lng("swap_used") ?? 0,
                SwapTotal = memory.Lng("swap_total") ?? 0,
                Disks = root.Arr("disks").Select(d => new DiskStatus
                {
                    Mount = d.Str("mount") ?? string.Empty,
                    Device = d.Str("device") ?? string.Empty,
                    Used = d.Lng("used") ?? 0,
                    Total = d.Lng("total") ?? 0,
                    UsedPercent = d.Dbl("used_percent") ?? 0,
                    FileSystem = d.Str("fstype") ?? string.Empty,
                    External = d.Bool("external") ?? false,
                }).ToList(),
                DiskReadRate = diskIo.Dbl("read_rate") ?? 0,
                DiskWriteRate = diskIo.Dbl("write_rate") ?? 0,
                Network = root.Arr("network").Select(n => new NetworkStatus
                {
                    Name = n.Str("name") ?? string.Empty,
                    RxMBs = n.Dbl("rx_rate_mbs") ?? 0,
                    TxMBs = n.Dbl("tx_rate_mbs") ?? 0,
                    Ip = n.Str("ip") ?? string.Empty,
                }).ToList(),
                RxHistory = history.Doubles("rx_history"),
                TxHistory = history.Doubles("tx_history"),
                Batteries = root.Arr("batteries").Select(b => new BatteryStatus
                {
                    Percent = b.Dbl("percent") ?? 0,
                    Status = b.Str("status") ?? string.Empty,
                    CycleCount = b.Int("cycle_count"),
                    Capacity = b.Dbl("capacity"),
                }).ToList(),
                TopProcesses = root.Arr("top_processes").Select(p => new ProcessStatus
                {
                    Pid = p.Int("pid") ?? 0,
                    Name = p.Str("name") ?? string.Empty,
                    Cpu = p.Dbl("cpu") ?? 0,
                    MemoryBytes = p.Lng("memory_bytes") ?? 0,
                }).ToList(),
            };
        }
        catch (JsonException ex)
        {
            throw new FormatException($"Status JSON is not valid: {ex.Message}", ex);
        }
    }

    public static bool TryParse(string json, out StatusSnapshot? snapshot)
    {
        try
        {
            snapshot = Parse(json);
            return true;
        }
        catch (FormatException)
        {
            snapshot = null;
            return false;
        }
    }
}
