using System.Globalization;

namespace Stillroot.Core;

public static class Format
{
    public static string Bytes(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double value = Math.Max(0, bytes);
        int unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }

        return unit == 0
            ? $"{value.ToString("0", CultureInfo.CurrentCulture)} {units[unit]}"
            : $"{value.ToString(value >= 100 ? "0" : "0.0", CultureInfo.CurrentCulture)} {units[unit]}";
    }

    public static string Percent(double value) => $"{value.ToString("0", CultureInfo.CurrentCulture)}%";

    public static string Rate(double megabytesPerSecond) =>
        megabytesPerSecond >= 1
            ? $"{megabytesPerSecond.ToString("0.0", CultureInfo.CurrentCulture)} MB/s"
            : $"{(megabytesPerSecond * 1024).ToString("0", CultureInfo.CurrentCulture)} KB/s";

    public static string Count(int count, string singular, string? plural = null) =>
        $"{count.ToString("N0", CultureInfo.CurrentCulture)} {(count == 1 ? singular : plural ?? singular + "s")}";
}
