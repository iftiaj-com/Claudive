using System.Globalization;
using System.Text.Json.Nodes;

namespace Claudive.Core.Tools;

/// <summary>Forgiving readers for tool arguments. Models sometimes send "12" where 12 was meant.</summary>
internal static class JsonUtil
{
    public static string? Str(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue(out string? s)) return s;
        return v.GetValueKind() is System.Text.Json.JsonValueKind.Number ? v.ToJsonString() : null;
    }

    public static double? Num(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue(out double d)) return d;
        if (v.TryGetValue(out int i)) return i;
        if (v.TryGetValue(out long l)) return l;
        return v.TryGetValue(out string? s) && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out d) ? d : null;
    }

    public static int? Int(JsonNode? n) => Num(n) is double d ? (int)Math.Round(d) : null;

    public static bool? Bool(JsonNode? n)
    {
        if (n is not JsonValue v) return null;
        if (v.TryGetValue(out bool b)) return b;
        if (v.TryGetValue(out string? s) && bool.TryParse(s, out b)) return b;
        return null;
    }

    public static (double X, double Y)? Pair(JsonNode? n) =>
        n is JsonArray { Count: 2 } a && Num(a[0]) is double x && Num(a[1]) is double y ? (x, y) : null;

    public static double[]? Numbers(JsonNode? n, int count)
    {
        if (n is not JsonArray a || a.Count != count) return null;
        var result = new double[count];
        for (int i = 0; i < count; i++)
        {
            if (Num(a[i]) is not double d) return null;
            result[i] = d;
        }
        return result;
    }
}
