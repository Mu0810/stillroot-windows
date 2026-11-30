using System.Globalization;
using System.Text.Json;

namespace Stillroot.Core.Parsing;

/// <summary>Lenient JSON reads: PowerShell sometimes writes a lone object for a one-item array, or numbers as text.</summary>
internal static class JsonRead
{
    private static readonly JsonDocumentOptions Options = new()
    {
        AllowTrailingCommas = true,
        CommentHandling = JsonCommentHandling.Skip,
    };

    public static JsonDocument Parse(string text) => JsonDocument.Parse(text.Trim().TrimStart('\uFEFF'), Options);

    public static JsonElement? Prop(this JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out JsonElement value) &&
        value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)
            ? value
            : null;

    public static string? Str(this JsonElement element, string name) => element.Prop(name) is { } value
        ? value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null,
        }
        : null;

    public static double? Dbl(this JsonElement element, string name)
    {
        if (element.Prop(name) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetDouble(out double number))
        {
            return number;
        }

        return value.ValueKind == JsonValueKind.String &&
               double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed)
            ? parsed
            : null;
    }

    public static long? Lng(this JsonElement element, string name)
    {
        if (element.Prop(name) is not { } value)
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number)
        {
            if (value.TryGetInt64(out long whole))
            {
                return whole;
            }

            if (value.TryGetDouble(out double number))
            {
                return (long)number;
            }
        }

        return value.ValueKind == JsonValueKind.String &&
               long.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed)
            ? parsed
            : null;
    }

    public static int? Int(this JsonElement element, string name) => element.Lng(name) is { } value ? (int)Math.Clamp(value, int.MinValue, int.MaxValue) : null;

    public static bool? Bool(this JsonElement element, string name) => element.Prop(name) is { } value
        ? value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out bool parsed) ? parsed : null,
            _ => null,
        }
        : null;

    public static IEnumerable<JsonElement> Arr(this JsonElement element, string name) =>
        element.Prop(name) is { } value ? Items(value) : [];

    public static IEnumerable<JsonElement> Items(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Array => value.EnumerateArray().ToList(),
        JsonValueKind.Object => [value],
        _ => [],
    };

    public static IReadOnlyList<double> Doubles(this JsonElement element, string name) =>
        element.Arr(name)
            .Where(e => e.ValueKind == JsonValueKind.Number)
            .Select(e => e.GetDouble())
            .ToList();
}
