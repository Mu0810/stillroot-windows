using System.Text;
using System.Text.Json;
using Stillroot.Core.Engine;

namespace Stillroot.Core.Config;

/// <summary>
/// ENGINE.md update-check pre-seed. Before a console (interactive) run, write
/// %USERPROFILE%\.cache\mole\update-check.json so Mole skips its GitHub lookup for 24 hours:
/// {"Schema":1,"Key":"&lt;engine\mole full path&gt;|1.47.0|Portable","CheckedTicks":&lt;UtcNow.Ticks&gt;,"Interval":86400,"Latest":""}.
/// Piped runs never check, so only the later console task needs this.
/// </summary>
public static class UpdateCheckSeed
{
    public const string FileName = "update-check.json";

    public static string DefaultCacheFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cache", "mole");

    public static string Key(string moleDir, string version = EngineLayout.ExpectedVersion) =>
        $"{Path.TrimEndingDirectorySeparator(Path.GetFullPath(moleDir))}|{version}|Portable";

    public static string Json(string moleDir, DateTime utcNow, string version = EngineLayout.ExpectedVersion)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteNumber("Schema", 1);
            writer.WriteString("Key", Key(moleDir, version));
            writer.WriteNumber("CheckedTicks", utcNow.Ticks);
            writer.WriteNumber("Interval", 86400);
            writer.WriteString("Latest", string.Empty);
            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    /// <summary>Writes the seed atomically. Refuses a linked (reparse point) folder or file, as Mole does.</summary>
    public static string Write(string cacheFolder, string moleDir, DateTime? utcNow = null, string version = EngineLayout.ExpectedVersion)
    {
        Directory.CreateDirectory(cacheFolder);
        for (DirectoryInfo? folder = new(cacheFolder); folder is not null; folder = folder.Parent)
        {
            if (folder.Exists && folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
            {
                throw new IOException($"Refusing a linked cache folder: {folder.FullName}");
            }
        }

        string path = Path.Combine(cacheFolder, FileName);
        if (File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            throw new IOException($"Refusing a linked cache file: {path}");
        }

        string temporary = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, Json(moleDir, utcNow ?? DateTime.UtcNow, version), new UTF8Encoding(false));
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }

        return path;
    }
}
