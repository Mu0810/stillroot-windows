using System.Security.Cryptography.X509Certificates;

namespace Stillroot.Core.Engine;

public sealed record EngineStatus(
    bool Ok,
    EngineLayout Layout,
    string? Version,
    string? Signer,
    int FilesVerified,
    IReadOnlyList<string> Problems);

/// <summary>Start-up check: mo.exe present, every engine file matches engine\mole.sha256, --version reads 1.47.0.</summary>
public static class EngineCheck
{
    public static async Task<EngineStatus> RunAsync(MoleService service, CancellationToken cancellationToken = default)
    {
        EngineLayout layout = service.Layout;
        var problems = new List<string>();
        if (!File.Exists(layout.MoExe))
        {
            problems.Add($"mo.exe is missing: {layout.MoExe}");
            return new EngineStatus(false, layout, null, null, 0, problems);
        }

        ManifestCheck manifest = await Task.Run(() => EngineManifest.Verify(layout.MoleDir, layout.ManifestFile), cancellationToken).ConfigureAwait(false);
        if (!manifest.Ok)
        {
            // An edited or incomplete engine is never started.
            problems.AddRange(manifest.Problems.Take(12));
            if (manifest.Problems.Count > 12)
            {
                problems.Add($"...and {manifest.Problems.Count - 12} more.");
            }

            return new EngineStatus(false, layout, null, ReadSigner(layout.MoExe), manifest.FilesChecked, problems);
        }

        Outcome<Parsing.VersionInfo> version = await service.VersionAsync(cancellationToken).ConfigureAwait(false);
        string? versionText = version.Value?.Version;
        if (!version.Ok)
        {
            problems.Add($"mo --version failed: {version.Error}");
        }
        else if (!string.Equals(versionText, EngineLayout.ExpectedVersion, StringComparison.Ordinal))
        {
            problems.Add($"mo --version reads {versionText}; Stillroot needs {EngineLayout.ExpectedVersion}.");
        }

        return new EngineStatus(problems.Count == 0, layout, versionText, ReadSigner(layout.MoExe), manifest.FilesChecked, problems);
    }

    /// <summary>The Authenticode signer's name from the file's embedded certificate (not an online check).</summary>
    public static string? ReadSigner(string path)
    {
        try
        {
#pragma warning disable SYSLIB0057
            using X509Certificate signer = X509Certificate.CreateFromSignedFile(path);
            using var certificate = new X509Certificate2(signer);
#pragma warning restore SYSLIB0057
            return certificate.GetNameInfo(X509NameType.SimpleName, forIssuer: false);
        }
        catch (Exception ex) when (ex is System.Security.Cryptography.CryptographicException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
