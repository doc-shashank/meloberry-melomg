using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Melomg.Domain.Common;
using Melomg.Domain.Documents;

namespace Melomg.Cli.Commands;

internal static partial class BatchJsonReader
{
    internal static Result<string?> ResolveInterpolatedString(
        JsonElement elem,
        string propName,
        string stepPath,
        IReadOnlyList<string?> stepIds,
        string? prevId)
    {
        var rawRes = ReadOptionalString(elem, propName, stepPath);
        if (!rawRes.IsSuccess) return rawRes.Error!;
        if (string.IsNullOrWhiteSpace(rawRes.Value))
            return new Error("Json.ParseError", $"Missing required '{propName}'.", ErrorType.Validation, Path: $"{stepPath}.{propName}");

        string raw = rawRes.Value;
        string interpolated = RefTokenRegex().Replace(raw, m =>
        {
            string key = m.Groups[1].Value;
            if (string.Equals(key, "prev", StringComparison.OrdinalIgnoreCase))
                return prevId ?? m.Value;

            if (int.TryParse(key, out int idx) && idx >= 0 && idx < stepIds.Count && !string.IsNullOrWhiteSpace(stepIds[idx]))
                return stepIds[idx]!;

            return m.Value;
        });

        if (RefTokenRegex().IsMatch(interpolated))
            return new Error("Batch.UnresolvedRef", $"Unresolved reference in '{raw}'.", ErrorType.Validation, Path: $"{stepPath}.{propName}");

        return Result<string?>.Success(interpolated);
    }

    internal static bool TryParseBboxArray(JsonElement el, out BoundingBox? bbox)
    {
        bbox = null;
        if (el.ValueKind != JsonValueKind.Array || el.GetArrayLength() != 4)
            return false;
        var arr = new double[4];
        int idx = 0;
        foreach (var item in el.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Number || !item.TryGetDouble(out arr[idx++]))
                return false;
        }
        bbox = new BoundingBox(arr[0], arr[1], arr[2], arr[3]);
        return true;
    }

    internal static Result<string?> ReadOptionalString(JsonElement el, string name, string stepPath)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return Result<string?>.Success(null);
        if (prop.ValueKind == JsonValueKind.String)
            return Result<string?>.Success(prop.GetString());
        return new Error("Json.ParseError", $"Property '{name}' must be a string.", ErrorType.Validation, Path: $"{stepPath}.{name}");
    }

    internal static Result<bool> ReadOptionalBool(JsonElement el, string name, string stepPath)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return Result<bool>.Success(false);
        if (prop.ValueKind is JsonValueKind.True or JsonValueKind.False)
            return Result<bool>.Success(prop.GetBoolean());
        return new Error("Json.ParseError", $"Property '{name}' must be a boolean.", ErrorType.Validation, Path: $"{stepPath}.{name}");
    }

    internal static Result<int?> ReadOptionalInt(JsonElement el, string name, string stepPath)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return Result<int?>.Success(null);
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int v))
            return Result<int?>.Success(v);
        return new Error("Json.ParseError", $"Property '{name}' must be an integer.", ErrorType.Validation, Path: $"{stepPath}.{name}");
    }

    internal static Result<double?> ReadOptionalDouble(JsonElement el, string name, string stepPath)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return Result<double?>.Success(null);
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out double v))
            return Result<double?>.Success(v);
        return new Error("Json.ParseError", $"Property '{name}' must be a number.", ErrorType.Validation, Path: $"{stepPath}.{name}");
    }

    internal static Result<string?> ReadOptionalQuality(JsonElement el, string name, string stepPath)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind == JsonValueKind.Null)
            return Result<string?>.Success(null);
        if (prop.ValueKind == JsonValueKind.String)
            return Result<string?>.Success(prop.GetString());
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out int q))
            return Result<string?>.Success(q.ToString(CultureInfo.InvariantCulture));
        return new Error("Json.ParseError", $"Property '{name}' must be a string or integer.", ErrorType.Validation, Path: $"{stepPath}.{name}");
    }

    [GeneratedRegex(@"\$(\d+|prev)\.id\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex RefTokenRegex();
}
