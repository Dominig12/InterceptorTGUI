using System.Globalization;
using System.Text.Json;

namespace Interceptor.Core.Datasets;

/// <summary>Shared, non-throwing readers for optional TGUI fields.</summary>
public static class DatasetJson
{
    public static JsonElement Get(JsonElement o,string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key,out var v) ? v : default;
    public static string? Text(JsonElement v) => v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    public static string? Text(JsonElement o,string key) => Text(Get(o,key));
    public static string? Identifier(JsonElement v) => Text(v) ?? (v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null);
    public static double? Number(JsonElement v)
    {
        double n;
        if ((v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out n)) ||
            (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out n)))
            return double.IsFinite(n) ? n : null;
        return null;
    }
    public static double? Number(JsonElement o,string key) => Number(Get(o,key));
    public static int? Integer(JsonElement v) =>
        Number(v) is double n && n >= int.MinValue && n <= int.MaxValue && Math.Truncate(n) == n ? (int)n : null;
    public static int? Integer(JsonElement o,string key) => Integer(Get(o,key));
    public static bool? Flag(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false,
        _ => Number(v) switch { 0 => false, 1 => true, _ => null }
    };
    public static bool? Flag(JsonElement o,string key) => Flag(Get(o,key));
    public static T[]? ArrayOf<T>(JsonElement v,Func<JsonElement,T> map) =>
        v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(map).ToArray() : null;
    public static T[]? Objects<T>(JsonElement v,Func<JsonElement,T> map) =>
        v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Object).Select(map).ToArray() : null;
    public static Coordinates? Position(JsonElement v)
    {
        var text = Text(v);
        if (text is null) return null;
        var parts = text.Split(',');
        if (parts.Length != 3 ||
            !int.TryParse(parts[0],NumberStyles.Integer,CultureInfo.InvariantCulture,out var x) ||
            !int.TryParse(parts[1],NumberStyles.Integer,CultureInfo.InvariantCulture,out var y) ||
            !int.TryParse(parts[2],NumberStyles.Integer,CultureInfo.InvariantCulture,out var z)) return null;
        return new(x,y,z);
    }
}
