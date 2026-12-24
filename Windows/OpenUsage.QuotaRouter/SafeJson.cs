using System.Text.Json;
using System.Text.Json.Nodes;

namespace OpenUsage.QuotaRouter;

/// <summary>Type- and bounds-checked accessors for untyped <see cref="JsonNode"/> values.</summary>
public static class SafeJson
{
    public static bool TryGetString(JsonNode? node, out string value)
    {
        if (node is JsonValue v && v.GetValueKind() == JsonValueKind.String && v.TryGetValue<string>(out var s))
        {
            value = s;
            return true;
        }
        value = string.Empty;
        return false;
    }

    public static string? GetString(JsonNode? node) => TryGetString(node, out var s) ? s : null;

    public static bool TryGetBool(JsonNode? node, out bool value)
    {
        if (node is JsonValue v && v.GetValueKind() is JsonValueKind.True or JsonValueKind.False && v.TryGetValue<bool>(out value))
            return true;
        value = false;
        return false;
    }

    public static bool? GetBool(JsonNode? node) => TryGetBool(node, out var b) ? b : null;

    public static bool TryGetInt32(JsonNode? node, out int value)
    {
        value = 0;
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        if (v.TryGetValue<JsonElement>(out var el)) return el.TryGetInt32(out value);
        if (v.TryGetValue<int>(out value)) return true;
        if (v.TryGetValue<long>(out var l) && l is >= int.MinValue and <= int.MaxValue)
        {
            value = (int)l;
            return true;
        }
        return false;
    }

    public static bool TryGetDouble(JsonNode? node, out double value)
    {
        value = 0;
        if (node is not JsonValue v || v.GetValueKind() != JsonValueKind.Number) return false;
        if (v.TryGetValue<JsonElement>(out var el)) return el.TryGetDouble(out value) && double.IsFinite(value);
        if (v.TryGetValue<double>(out value)) return double.IsFinite(value);
        if (v.TryGetValue<int>(out var i)) { value = i; return true; }
        if (v.TryGetValue<long>(out var l)) { value = l; return true; }
        if (v.TryGetValue<decimal>(out var d)) { value = (double)d; return double.IsFinite(value); }
        return false;
    }
}
