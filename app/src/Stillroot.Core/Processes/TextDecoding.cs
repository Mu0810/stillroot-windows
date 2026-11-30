using System.Text;
using System.Text.RegularExpressions;

namespace Stillroot.Core.Processes;

/// <summary>ENGINE.md encodings: PowerShell output is in the OEM code page; Go output is UTF-8.</summary>
public static partial class TextDecoding
{
    private static readonly Lazy<Encoding> OemEncoding = new(() => FromCodePage(Native.GetOEMCP()));
    private static readonly Lazy<Encoding> AnsiEncoding = new(() => FromCodePage(Native.GetACP()));

    static TextDecoding()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    public static Encoding Oem => OemEncoding.Value;

    public static Encoding Ansi => AnsiEncoding.Value;

    public static Encoding Utf8 { get; } = new UTF8Encoding(false);

    public static Encoding Utf8Bom { get; } = new UTF8Encoding(true);

    public static Encoding FromCodePage(uint codePage)
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        try
        {
            return codePage == 65001 ? Utf8 : Encoding.GetEncoding((int)codePage);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException)
        {
            return Encoding.Latin1;
        }
    }

    /// <summary>Removes SGR colour codes (ESC[..m) and any other CSI sequence.</summary>
    public static string StripSgr(string text) => CsiPattern().Replace(text, string.Empty);

    public static IReadOnlyList<string> Lines(string text) =>
        text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');

    [GeneratedRegex(@"\x1b\[[0-9;?]*[A-Za-z]")]
    private static partial Regex CsiPattern();
}
