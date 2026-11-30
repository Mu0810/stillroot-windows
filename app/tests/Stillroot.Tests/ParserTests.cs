using System.Globalization;
using Stillroot.Core.Parsing;
using Xunit;

namespace Stillroot.Tests;

/// <summary>Parsers on sanitized copies of the real engine output, plus synthetic purge and installer output.</summary>
public sealed class ParserTests
{
    [Fact]
    public void Version_reads_the_first_line_and_the_fields()
    {
        VersionInfo info = EngineJsonParsers.ParseVersion(Fixture.Oem("version.stdout.txt"));
        Assert.Equal("1.47.0", info.Version);
        Assert.Equal("Portable", info.Fields["Install"]);
        Assert.Equal("AMD64", info.Fields["Architecture"]);
        Assert.Equal(6, info.Fields.Count);
    }

    [Fact]
    public void Version_without_the_version_line_is_an_error()
    {
        Assert.Throws<FormatException>(() => EngineJsonParsers.ParseVersion("Windows: something\n"));
    }

    [Theory]
    [InlineData("status-json.stdout.txt")]
    [InlineData("direct-status-json.stdout.txt")]
    public void Status_snapshot_has_health_cpu_memory_disks_and_network(string name)
    {
        StatusSnapshot status = StatusParser.Parse(Fixture.Utf8(name));
        Assert.InRange(status.HealthScore, 1, 100);
        Assert.Equal("sample-pc", status.Host);
        Assert.Equal(4, status.LogicalCpu);
        Assert.Equal(4, status.PerCore.Count);
        Assert.True(status.MemoryTotal > status.MemoryUsed && status.MemoryUsed > 0);
        Assert.Equal(2, status.Disks.Count);
        Assert.Equal("C:\\", status.Disks[0].Mount);
        Assert.Single(status.Network);
        Assert.Equal("Wi-Fi", status.Network[0].Name);
        Assert.NotEmpty(status.TopProcesses);
        Assert.NotNull(status.CollectedAt);
    }

    [Fact]
    public void Status_values_match_the_fixture()
    {
        StatusSnapshot status = StatusParser.Parse(Fixture.Utf8("status-json.stdout.txt"));
        Assert.Equal(95, status.HealthScore);
        Assert.Equal(43.409, status.CpuUsage, 3);
        Assert.Equal(21247614976, status.MemoryTotal);
        Assert.Equal(21.79, status.Disks[0].UsedPercent, 2);
        Assert.Equal("Sample Laptop", status.HardwareModel);
    }

    [Fact]
    public void Status_watch_is_one_snapshot_per_line()
    {
        string[] lines = File.ReadAllLines(Fixture.PathOf("status-watch.stdout.txt"));
        Assert.Equal(5, lines.Length);
        var snapshots = lines.Select(StatusParser.Parse).ToList();
        Assert.All(snapshots, s => Assert.InRange(s.HealthScore, 1, 100));
        Assert.Equal(5, snapshots.Last().RxHistory.Count);
        Assert.True(snapshots.Select(s => s.CollectedAt).Distinct().Count() > 1);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("{\"cpu\":{}}")]
    [InlineData("[1,2]")]
    public void Status_rejects_what_is_not_a_status_object(string text)
    {
        Assert.False(StatusParser.TryParse(text, out _));
    }

    [Theory]
    [InlineData("analyze-overview.stdout.txt")]
    [InlineData("direct-analyze-overview.stdout.txt")]
    public void Analyze_overview_lists_drives_folders_and_caches(string name)
    {
        AnalyzeResult result = EngineJsonParsers.ParseAnalyze(Fixture.Utf8(name));
        Assert.True(result.Overview);
        Assert.Equal(string.Empty, result.Path);
        Assert.Equal(10, result.Entries.Count);
        Assert.Equal("partial", result.ScanStatus);
        Assert.Equal("C:\\", result.Entries[0].Path);
        Assert.True(result.Entries.All(e => e.IsDirectory));
        Assert.Equal(3, result.Entries.Count(e => e.Insight));
        Assert.True(result.TotalSize > 0);
        Assert.Null(result.TotalFiles);
    }

    [Fact]
    public void Analyze_folder_has_files_sorted_by_size_and_a_file_count()
    {
        AnalyzeResult result = EngineJsonParsers.ParseAnalyze(Fixture.Utf8("analyze-folder.stdout.txt"));
        Assert.False(result.Overview);
        Assert.Equal(4, result.TotalFiles);
        Assert.Equal(281600, result.TotalSize);
        Assert.Equal(new[] { "sub", "b.bin", "a.txt" }, result.Entries.Select(e => e.Name).ToArray());
        Assert.True(result.Entries[0].IsDirectory);
        Assert.False(result.Entries[1].IsDirectory);
        Assert.NotNull(result.Entries[1].LastAccess);
        Assert.Contains("\\Users\\sample\\", result.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void History_json_with_no_runs_is_empty_but_valid()
    {
        HistoryReport report = EngineJsonParsers.ParseHistory(Fixture.Oem("history.stdout.txt"));
        Assert.Equal(50, report.Limit);
        Assert.Empty(report.Sessions);
        Assert.Empty(report.Operations);
        Assert.EndsWith(".config\\mole\\operations.log", report.OperationsLog, StringComparison.Ordinal);
    }

    [Fact]
    public void History_json_reads_sessions_and_a_lone_object_as_an_array()
    {
        const string json = """
            {
                "logs":  { "operations":  "C:\\Users\\sample\\.config\\mole\\operations.log" },
                "limit":  20,
                "sessions":  { "command": "clean", "run_id": "r1", "started_at": "2026-11-01 09:30:00", "operation_count": 3,
                               "actions": { "removed": 2, "recycled": 0, "uninstalled": 0, "skipped": 0, "failed": 1, "other": 0 } },
                "operations":  [ { "timestamp": "2026-11-01 09:30:01", "command": "clean", "run_id": "r1", "action": "removed", "path": "C:\\x", "detail": "1MB" } ]
            }
            """;
        HistoryReport report = EngineJsonParsers.ParseHistory(json);
        Assert.Single(report.Sessions);
        Assert.Equal(2, report.Sessions[0].Actions.Removed);
        Assert.Equal(1, report.Sessions[0].Actions.Failed);
        Assert.Equal("removed", report.Operations[0].Action);
    }

    [Fact]
    public void Uninstall_list_has_every_app_and_decodes_escapes()
    {
        IReadOnlyList<UninstallApp> apps = EngineJsonParsers.ParseUninstallList(Fixture.Oem("uninstall-list.stdout.txt"));
        Assert.Equal(61, apps.Count);
        Assert.Equal("Sample App 01", apps[0].Name);
        Assert.Equal(3089937408, apps[0].SizeBytes);
        Assert.Equal("2.88GB", apps[0].SizeText);
        Assert.Equal("Registry", apps[0].Source);
        Assert.Contains(apps, a => a.Source == "WindowsStore" && a.Id.StartsWith("package:", StringComparison.Ordinal));
        Assert.Equal(4, apps.Count(a => a.SizeBytes is null));
        Assert.Contains(apps, a => a.Name.Contains('\u2014', StringComparison.Ordinal));
        Assert.Contains(apps, a => a.Name.Contains('&', StringComparison.Ordinal));
        Assert.Contains(apps, a => a.InstallPath.Length == 0);
    }

    [Theory]
    [InlineData("[]", 0)]
    [InlineData("{\"name\":\"Solo\",\"id\":\"registry:x\",\"size_bytes\":null}", 1)]
    public void Uninstall_list_accepts_empty_and_single_records(string json, int count)
    {
        Assert.Equal(count, EngineJsonParsers.ParseUninstallList(json).Count);
    }

    [Fact]
    public void Clean_dry_run_has_sections_items_and_the_summary()
    {
        TextReport report = TextReportParser.Parse(Fixture.Oem("clean-dry-run.stdout.txt"));
        Assert.Equal("Clean Your Windows", report.Title);
        Assert.True(report.IsDryRun);
        Assert.StartsWith("Dry Run Mode", report.ModeLine, StringComparison.Ordinal);
        Assert.Contains("Free space:", report.SystemLine, StringComparison.Ordinal);
        Assert.Equal(new[] { "User essentials", "Browser caches", "Application caches", "Developer tools", "Applications" }, report.Sections.Select(s => s.Title).ToArray());

        ReportItem edge = report.Sections[1].Items[0];
        Assert.Equal("Edge Cache", edge.Name);
        Assert.Equal(2, edge.Count);
        Assert.Equal("142.9MB", edge.SizeText);
        Assert.True(edge.Dry);
        Assert.Equal(LineTone.Pending, edge.Tone);
        Assert.Equal(TextReportParser.ParseSize("142.9MB"), edge.SizeBytes);

        Assert.Equal(LineTone.Success, report.Sections[0].Items[0].Tone);
        Assert.Equal("Nothing to tidy", report.Sections[0].Items[0].Name);
        Assert.Contains(report.Sections[3].Items, i => i.Name == "Bun cache" && i.SizeBytes is null);
        Assert.Equal("OneDrive logs (>7d old)", report.Sections[4].Items[0].Name);

        SummaryBlock summary = Assert.IsType<SummaryBlock>(report.Summary);
        Assert.Equal("Dry run complete - no changes made", summary.Heading);
        Assert.Equal("Potential space", summary.SpaceLabel);
        Assert.Equal("736.8MB", summary.SpaceText);
        Assert.Equal(54, summary.Items);
        Assert.Equal("271.71GB", summary.FreeSpace);
        Assert.EndsWith("\\.config\\mole\\clean-list.txt", summary.DetailedListPath, StringComparison.Ordinal);
        Assert.Equal("Potential space: 736.8MB | Items: 54", report.Headline);
    }

    [Fact]
    public void Clean_debug_output_parses_the_same_and_keeps_debug_off_the_sections()
    {
        TextReport plain = TextReportParser.Parse(Fixture.Oem("clean-dry-run.stdout.txt"));
        TextReport debug = TextReportParser.Parse(Fixture.Oem("clean-dry-run-debug.stdout.txt"));
        Assert.Equal(plain.Sections.Select(s => s.Title), debug.Sections.Select(s => s.Title));
        Assert.Equal(plain.Summary!.SpaceText, debug.Summary!.SpaceText);
        Assert.Equal(plain.AllItems.Count(i => i.Dry), debug.AllItems.Count(i => i.Dry));
    }

    [Fact]
    public void Optimize_dry_run_has_checks_and_the_count()
    {
        TextReport report = TextReportParser.Parse(Fixture.Oem("optimize-dry-run.stdout.txt"));
        Assert.Equal("Optimize and Maintain", report.Title);
        Assert.True(report.IsDryRun);
        Assert.StartsWith("DRY RUN MODE", report.ModeLine, StringComparison.Ordinal);
        Assert.StartsWith("System", report.SystemLine, StringComparison.Ordinal);
        Assert.Equal(7, report.Sections.Count);
        Assert.Equal("Disk Health", report.Sections[0].Title);
        Assert.Equal(LineTone.Success, report.Sections[0].Items[0].Tone);
        Assert.Equal("Would flush DNS cache", report.Sections.Single(s => s.Title == "DNS Cache").Items[0].Text);
        Assert.Equal(LineTone.Muted, report.Sections.Single(s => s.Title == "Startup Programs").Items[0].Tone);
        Assert.Equal(1, report.Summary!.Optimizations);
        Assert.Equal("Would apply 1 optimization", report.Headline);
    }

    [Fact]
    public void Purge_and_installer_with_nothing_found()
    {
        TextReport purge = TextReportParser.Parse(Fixture.Oem("purge-dry-run.stdout.txt"));
        Assert.Equal("Purge Project Artifacts", purge.Title);
        Assert.Null(purge.Summary);
        Assert.Equal("No cleanable artifacts found", purge.Headline);
        Assert.Contains(purge.Notes, n => n.Tone == LineTone.Info && n.Text.StartsWith("Searching in 1", StringComparison.Ordinal));

        TextReport installer = TextReportParser.Parse(Fixture.Oem("installer-dry-run.stdout.txt"));
        Assert.Equal("Installer Files", installer.Title);
        Assert.Equal("No old installer files found", installer.Headline);
    }

    [Fact]
    public void Purge_preview_lists_projects_artifacts_and_the_potential_space()
    {
        TextReport report = TextReportParser.Parse(Fixture.Oem("synthetic\\purge-dry-run-found.stdout.txt"));
        Assert.Equal(2, report.FoundCount);
        Assert.Equal("1.25GB", report.FoundSizeText);
        Assert.Equal("The following will be cleaned (1.25GB)", report.ListHeading);
        Assert.Equal(2, report.Listed.Count);
        Assert.Equal("~\\Projects\\web-shop", report.Listed[0].Name);
        Assert.Equal("1.13GB", report.Listed[0].SizeText);
        Assert.Equal(new[] { "node_modules", "dist" }, report.Listed[0].Children.Select(c => c.Name).ToArray());
        Assert.Equal("122.9MB", report.Listed[1].Children[0].SizeText);
        Assert.Equal(new[] { "~\\Projects\\web-shop", "~\\Projects\\rust-tool" }, report.Sections.Select(s => s.Title).ToArray());
        Assert.Equal(3, report.AllItems.Count(i => i.Dry));
        Assert.Equal("1.25GB", report.Summary!.SpaceText);
        Assert.Equal(3, report.Summary.Items);
    }

    [Fact]
    public void Installer_preview_lists_files_once_and_the_recycle_total()
    {
        TextReport report = TextReportParser.Parse(Fixture.Oem("synthetic\\installer-dry-run-found.stdout.txt"));
        Assert.Equal(2, report.FoundCount);
        Assert.Equal("The following will be moved to the Recycle Bin (180.5MB)", report.ListHeading);
        Assert.Equal(new[] { "setup-tool-2.1.msi", "driver-pack.msi" }, report.Listed.Select(l => l.Name).ToArray());
        Assert.Equal(TextReportParser.ParseSize("60.5MB"), report.Listed[1].SizeBytes);
        Assert.Equal(2, report.Notes.Count(n => n.Dry));
        Assert.Equal("Would move to Recycle Bin", report.Summary!.SpaceLabel);
        Assert.Equal(2, report.Summary.Items);
    }

    [Fact]
    public void Real_clean_output_reports_removed_items()
    {
        TextReport report = TextReportParser.Parse(Fixture.Oem("synthetic\\clean-real-run.stdout.txt"));
        Assert.False(report.IsDryRun);
        Assert.Equal(3, report.Sections.Count);
        Assert.Contains(report.Notes, n => n.Tone == LineTone.Muted && n.Text.Contains("--dry-run", StringComparison.Ordinal));
        ReportItem edge = report.Sections[1].Items[0];
        Assert.False(edge.Dry);
        Assert.Equal(LineTone.Success, edge.Tone);
        Assert.Equal("Cleanup complete", report.Summary!.Heading);
        Assert.Equal("Removed", report.Summary.SpaceLabel);
        Assert.Equal(5, report.Summary.Items);
    }

    [Fact]
    public void Lines_can_arrive_one_at_a_time()
    {
        var parser = new TextReportParser();
        foreach (string line in File.ReadAllLines(Fixture.PathOf("synthetic\\clean-real-run.stdout.txt"), Stillroot.Core.Processes.TextDecoding.FromCodePage(437)))
        {
            parser.Add(line);
            if (line.Contains("Developer tools", StringComparison.Ordinal))
            {
                Assert.Equal("Developer tools", parser.CurrentSection);
            }
        }

        Assert.Equal("Removed", parser.Report.Summary!.SpaceLabel);
    }

    [Theory]
    [InlineData("144B", 144L)]
    [InlineData("544KB", 544L * 1024)]
    [InlineData("1.6MB", 1677722L)]
    [InlineData("2.88GB", 3092376453L)]
    [InlineData("1.00TB", 1099511627776L)]
    [InlineData("1,024KB", 1048576L)]
    [InlineData("12 MB", 12582912L)]
    public void Sizes_parse_like_Format_ByteSize_prints_them(string text, long bytes)
    {
        using var culture = new CultureScope("en-US");
        Assert.Equal(bytes, TextReportParser.ParseSize(text));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lots")]
    [InlineData("12 parsecs")]
    public void Unknown_sizes_are_null(string? text)
    {
        Assert.Null(TextReportParser.ParseSize(text));
    }

    [Fact]
    public void Clean_list_groups_paths_under_their_row_and_skips_the_header()
    {
        IReadOnlyList<CleanListGroup> groups = CleanList.Parse(Fixture.Oem("clean-dry-run.clean-list.txt"));
        Assert.Equal("Edge Cache", groups[0].Description);
        Assert.Equal(2, groups[0].Paths.Count);
        Assert.All(groups.SelectMany(g => g.Paths), p => Assert.Matches(@"^[A-Za-z]:\\", p));
        Assert.DoesNotContain(groups, g => g.Description.StartsWith("Mole Cleanup Preview", StringComparison.Ordinal));
        Assert.Contains(groups, g => g.Description == "NuGet HTTP cache");
        Assert.Equal(11, groups.Count);
    }

    [Fact]
    public void Clean_list_read_returns_null_for_a_missing_file()
    {
        Assert.Null(CleanList.Read(Path.Combine(Path.GetTempPath(), "stillroot-no-such-" + Guid.NewGuid().ToString("N"), "clean-list.txt")));
    }

    [Fact]
    public void Help_text_strips_to_plain_lines()
    {
        string text = Stillroot.Core.Processes.TextDecoding.StripSgr(Fixture.Oem("help.stdout.txt"));
        Assert.DoesNotContain('\u001b', text);
        Assert.Contains("mo clean --dry-run", text, StringComparison.Ordinal);
    }

    private sealed class CultureScope : IDisposable
    {
        private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

        public CultureScope(string name)
        {
            CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);
        }

        public void Dispose() => CultureInfo.CurrentCulture = _previous;
    }
}
