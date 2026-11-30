using System.Text;
using System.Text.Json;
using Stillroot.Core.Config;
using Stillroot.Core.Engine;
using Stillroot.Core.History;
using Xunit;

namespace Stillroot.Tests;

public sealed class OperationsLogTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public OperationsLogTests()
    {
        File.Copy(Fixture.PathOf("synthetic\\operations.log"), _temp.File("operations.log"));
        File.Copy(Fixture.PathOf("synthetic\\operations.log.old"), _temp.File("operations.log.old"));
    }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Reads_old_then_current_as_utf8()
    {
        HistoryTimeline timeline = OperationsLog.Read(_temp.Path);
        Assert.Equal(new[] { "operations.log.old", "operations.log" }, timeline.FilesRead.Select(Path.GetFileName).ToArray());
        Assert.Equal(new[] { "clean", "purge", "uninstall", "optimize" }, timeline.Sessions.Select(s => s.Command).ToArray());
        Assert.Equal(8, timeline.OperationCount);
        Assert.Equal("optimize", timeline.NewestFirst.First().Command);
    }

    [Fact]
    public void Keeps_non_ascii_paths_intact()
    {
        HistoryTimeline timeline = OperationsLog.Read(_temp.Path);
        var paths = timeline.Sessions.SelectMany(s => s.Records).Select(r => r.Path).ToList();
        Assert.Contains(paths, p => p.Contains("Caf\u00e9 Notes", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Contains("\u30c9\u30ad\u30e5\u30e1\u30f3\u30c8", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Contains("Sample \u00dcn\u00efc\u00f6d\u00e9 App", StringComparison.Ordinal));
        Assert.Contains(paths, p => p.Contains("na\u00efve-app", StringComparison.Ordinal));
    }

    [Fact]
    public void Splits_the_detail_from_paths_with_parentheses()
    {
        HistoryTimeline timeline = OperationsLog.Read(_temp.Path);
        OperationRecord uninstalled = timeline.Sessions.Single(s => s.Command == "uninstall").Records[0];
        Assert.Equal("uninstalled", uninstalled.Action);
        Assert.StartsWith("C:\\Program Files (x86)\\", uninstalled.Path, StringComparison.Ordinal);
        Assert.Equal(string.Empty, uninstalled.Detail);

        OperationRecord failed = timeline.Sessions[0].Records[2];
        Assert.Equal("failed", failed.Action);
        Assert.Equal("Access is denied", failed.Detail);
        Assert.EndsWith("Locked [x86]\\data", failed.Path, StringComparison.Ordinal);
    }

    [Fact]
    public void Counts_actions_per_session_like_mole_history()
    {
        HistoryTimeline timeline = OperationsLog.Read(_temp.Path);
        Assert.Equal("removed 2, failed 1", timeline.Sessions[0].ActionSummary);
        Assert.Equal("removed 1, skipped 1", timeline.Sessions[1].ActionSummary);
        Assert.Equal("recycled 1, uninstalled 1", timeline.Sessions[2].ActionSummary);
        Assert.Equal("other 1", timeline.Sessions[3].ActionSummary);
        Assert.Equal(new DateTime(2026, 11, 28, 20, 15, 0), timeline.Sessions[1].StartedAt);
    }

    [Fact]
    public void A_record_without_its_session_marker_opens_its_own_session()
    {
        HistoryTimeline timeline = OperationsLog.Read(_temp.Path);
        OperationSession orphan = timeline.Sessions.Last();
        Assert.Equal("20261129101100-6001-2", orphan.RunId);
        Assert.Equal("2026-11-29 10:11:02", orphan.StartedAtText);
    }

    [Fact]
    public void A_missing_folder_is_an_empty_timeline()
    {
        HistoryTimeline timeline = OperationsLog.Read(Path.Combine(_temp.Path, "absent"));
        Assert.Empty(timeline.Sessions);
        Assert.Empty(timeline.FilesRead);
    }
}

public sealed class ConfigFileTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Theory]
    [InlineData(MoleConfigFiles.Whitelist)]
    [InlineData(MoleConfigFiles.PurgePaths)]
    public void Save_writes_utf8_with_bom_and_crlf(string name)
    {
        ConfigSaveResult result = MoleConfigFiles.Save(_temp.Path, name, "# comment\nC:\\Data\\Caf\u00e9\n\nD:\\Work\n");
        byte[] bytes = File.ReadAllBytes(result.Path);
        Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, bytes.Take(3).ToArray());
        string text = Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        Assert.Equal("# comment\r\nC:\\Data\\Caf\u00e9\r\n\r\nD:\\Work\r\n", text);
        Assert.Null(result.BackupPath);
        Assert.Equal(2, result.Entries);
    }

    [Fact]
    public void Save_backs_up_the_old_file_first()
    {
        string path = _temp.File(MoleConfigFiles.Whitelist);
        File.WriteAllText(path, "C:\\Old\r\n", Encoding.ASCII);
        ConfigSaveResult first = MoleConfigFiles.Save(_temp.Path, MoleConfigFiles.Whitelist, "C:\\New\r\n", new DateTime(2026, 11, 30, 4, 0, 0));
        Assert.NotNull(first.BackupPath);
        Assert.EndsWith("whitelist.txt.20261130-040000.bak", first.BackupPath, StringComparison.Ordinal);
        Assert.Equal("C:\\Old\r\n", File.ReadAllText(first.BackupPath!));
        Assert.Equal("C:\\New", MoleConfigFiles.Load(_temp.Path, MoleConfigFiles.Whitelist).Text.TrimEnd());

        ConfigSaveResult second = MoleConfigFiles.Save(_temp.Path, MoleConfigFiles.Whitelist, "C:\\Newer\r\n", new DateTime(2026, 11, 30, 4, 0, 0));
        Assert.NotEqual(first.BackupPath, second.BackupPath);
        Assert.Equal("C:\\New", File.ReadAllText(second.BackupPath!).Trim('\uFEFF', '\r', '\n'));
        Assert.Empty(Directory.GetFiles(_temp.Path, "*.tmp"));
    }

    [Fact]
    public void Load_reads_ansi_without_a_bom_and_utf8_with_one()
    {
        string path = _temp.File(MoleConfigFiles.PurgePaths);
        File.WriteAllBytes(path, Stillroot.Core.Processes.TextDecoding.Ansi.GetBytes("D:\\Projects\r\n"));
        ConfigText ansi = MoleConfigFiles.Load(_temp.Path, MoleConfigFiles.PurgePaths);
        Assert.True(ansi.Exists);
        Assert.Equal("ANSI", ansi.EncodingName);
        Assert.Equal("D:\\Projects\r\n", ansi.Text);

        MoleConfigFiles.Save(_temp.Path, MoleConfigFiles.PurgePaths, "D:\\Caf\u00e9");
        ConfigText utf8 = MoleConfigFiles.Load(_temp.Path, MoleConfigFiles.PurgePaths);
        Assert.Equal("UTF-8 with BOM", utf8.EncodingName);
        Assert.Equal("D:\\Caf\u00e9\r\n", utf8.Text);
    }

    [Fact]
    public void Load_of_a_missing_file_is_empty()
    {
        ConfigText text = MoleConfigFiles.Load(_temp.Path, MoleConfigFiles.Whitelist);
        Assert.False(text.Exists);
        Assert.Equal(string.Empty, text.Text);
    }

    [Fact]
    public void Entries_skip_comments_and_blank_lines()
    {
        Assert.Equal(new[] { "C:\\A", "C:\\B*" }, MoleConfigFiles.Entries("# head\r\n  C:\\A  \r\n\r\n#C:\\skip\r\nC:\\B*\r\n"));
    }

    [Fact]
    public void Validate_warns_about_relative_and_missing_paths()
    {
        IReadOnlyList<string> whitelist = MoleConfigFiles.Validate(MoleConfigFiles.Whitelist, "relative\\path\r\nC:\\Users\\*\\AppData\\Local\\App\r\n");
        Assert.Single(whitelist);
        Assert.Contains("Not a full path", whitelist[0], StringComparison.Ordinal);

        IReadOnlyList<string> purge = MoleConfigFiles.Validate(MoleConfigFiles.PurgePaths, _temp.Path + "\r\n" + Path.Combine(_temp.Path, "missing") + "\r\n");
        Assert.Single(purge);
        Assert.Contains("Folder not found", purge[0], StringComparison.Ordinal);
    }

    [Fact]
    public void Only_the_two_mole_files_can_be_edited()
    {
        Assert.Throws<ArgumentException>(() => MoleConfigFiles.Save(_temp.Path, "operations.log", "x"));
        Assert.Throws<ArgumentException>(() => MoleConfigFiles.Load(_temp.Path, "..\\whitelist.txt"));
        Assert.Throws<ArgumentException>(() => MoleConfigFiles.Save(_temp.Path, MoleConfigFiles.Whitelist, "C:\\A\u0000B"));
    }
}

public sealed class UpdateCheckSeedTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Seed_matches_the_engine_md_shape()
    {
        var now = new DateTime(2026, 11, 30, 0, 0, 0, DateTimeKind.Utc);
        string moleDir = Path.Combine(_temp.Path, "engine", "mole");
        string path = UpdateCheckSeed.Write(Path.Combine(_temp.Path, "cache"), moleDir, now);
        Assert.Equal("update-check.json", Path.GetFileName(path));

        byte[] bytes = File.ReadAllBytes(path);
        Assert.NotEqual(0xEF, bytes[0]);
        using JsonDocument document = JsonDocument.Parse(bytes);
        JsonElement root = document.RootElement;
        Assert.Equal(new[] { "Schema", "Key", "CheckedTicks", "Interval", "Latest" }, root.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal(1, root.GetProperty("Schema").GetInt32());
        Assert.Equal(moleDir + "|1.47.0|Portable", root.GetProperty("Key").GetString());
        Assert.Equal(now.Ticks, root.GetProperty("CheckedTicks").GetInt64());
        Assert.Equal(86400, root.GetProperty("Interval").GetInt32());
        Assert.Equal(string.Empty, root.GetProperty("Latest").GetString());
        Assert.Empty(Directory.GetFiles(Path.Combine(_temp.Path, "cache"), "*.tmp"));
    }

    [Fact]
    public void Key_drops_a_trailing_backslash()
    {
        Assert.Equal("C:\\App\\engine\\mole|1.47.0|Portable", UpdateCheckSeed.Key("C:\\App\\engine\\mole\\"));
    }
}

public sealed class EngineManifestTests : IDisposable
{
    private readonly TempFolder _temp = new();

    public EngineManifestTests()
    {
        MoleDir = Path.Combine(_temp.Path, "engine", "mole");
        Directory.CreateDirectory(Path.Combine(MoleDir, "bin"));
        File.WriteAllText(Path.Combine(MoleDir, "mo.exe"), "not really an exe");
        File.WriteAllText(Path.Combine(MoleDir, "mole.ps1"), "# router");
        File.WriteAllText(Path.Combine(MoleDir, "bin", "clean.ps1"), "# clean");
        Layout = new EngineLayout(MoleDir);
        File.WriteAllText(Layout.ManifestFile, EngineManifest.Create(MoleDir));
    }

    private string MoleDir { get; }

    private EngineLayout Layout { get; }

    public void Dispose() => _temp.Dispose();

    [Fact]
    public void Untouched_engine_verifies()
    {
        ManifestCheck check = EngineManifest.Verify(MoleDir, Layout.ManifestFile);
        Assert.True(check.Ok, string.Join("; ", check.Problems));
        Assert.Equal(3, check.FilesChecked);
        Assert.Equal(Path.Combine(_temp.Path, "engine", "mole.sha256"), Layout.ManifestFile);
    }

    [Fact]
    public void An_edited_file_fails()
    {
        File.AppendAllText(Path.Combine(MoleDir, "bin", "clean.ps1"), "\nRemove-Item C:\\ -Recurse");
        ManifestCheck check = EngineManifest.Verify(MoleDir, Layout.ManifestFile);
        Assert.False(check.Ok);
        Assert.Contains("Engine file changed: bin\\clean.ps1", check.Problems);
    }

    [Fact]
    public void An_added_or_missing_file_fails()
    {
        File.WriteAllText(Path.Combine(MoleDir, "bin", "extra.ps1"), "# new");
        File.Delete(Path.Combine(MoleDir, "mole.ps1"));
        ManifestCheck check = EngineManifest.Verify(MoleDir, Layout.ManifestFile);
        Assert.False(check.Ok);
        Assert.Contains("Engine file not in the hash list: bin\\extra.ps1", check.Problems);
        Assert.Contains("Engine file missing: mole.ps1", check.Problems);
    }

    [Fact]
    public void A_missing_or_bad_manifest_fails()
    {
        File.Delete(Layout.ManifestFile);
        Assert.False(EngineManifest.Verify(MoleDir, Layout.ManifestFile).Ok);
        File.WriteAllText(Layout.ManifestFile, "nonsense\r\n");
        Assert.False(EngineManifest.Verify(MoleDir, Layout.ManifestFile).Ok);
        File.WriteAllText(Layout.ManifestFile, new string('a', 64) + "  ..\\outside.txt\r\n");
        Assert.Contains(EngineManifest.Verify(MoleDir, Layout.ManifestFile).Problems, p => p.Contains("outside the engine", StringComparison.Ordinal));
    }

    [Fact]
    public void Locate_uses_the_exe_folder_or_the_override()
    {
        Assert.Equal(Path.Combine(_temp.Path, "engine", "mole"), EngineLayout.Locate(_temp.Path, _ => null).MoleDir);
        EngineLayout overridden = EngineLayout.Locate(_temp.Path, name => name == EngineLayout.OverrideVariable ? "\"D:\\dev\\engine\\mole\\\"" : null);
        Assert.True(overridden.FromOverride);
        Assert.Equal("D:\\dev\\engine\\mole", overridden.MoleDir);
        Assert.Equal("D:\\dev\\engine\\mole\\bin\\analyze.exe", overridden.AnalyzeExe);
    }
}
