using System.Text.Json;
using System.Text.Json.Nodes;

namespace Interceptor.Core;

// Matches BlueMoon backend.ts: shallow merge; dynamic data wins over static data.
public sealed class TguiProtocol : IProtocolReducer
{
    public JsonObject Merge(JsonObject prior, JsonObject payload)
    {
        var next = (JsonObject)prior.DeepClone();
        foreach (var name in new[] { "static_data", "data" })
        {
            if (!payload.TryGetPropertyValue(name, out var value)) continue;
            if (value is not JsonObject fields) throw new JsonException(name + " must be an object");
            foreach (var (key, node) in fields) next[key] = node?.DeepClone();
        }
        return next;
    }

    public JsonObject DecodeShared(JsonObject prior, JsonObject payload)
    {
        if (!payload.TryGetPropertyValue("shared", out var value))
            return (JsonObject)prior.DeepClone();
        if (value is not JsonObject fields) throw new JsonException("shared must be an object");
        var next = new JsonObject();
        foreach (var (key, node) in fields)
        {
            var encoded = JsonValues.String(node) ?? throw new JsonException("Invalid shared value");
            if (encoded.Length != 0) next[key] = JsonNode.Parse(encoded);
        }
        return next;
    }

    // Only metadata needed for lifecycle tracking is retained.
    public static JsonObject ReadConfig(JsonObject prior, JsonObject payload)
    {
        var next = (JsonObject)prior.DeepClone();
        if (!payload.TryGetPropertyValue("config", out var node)) return next;
        if (node is not JsonObject config) throw new JsonException("config must be an object");
        foreach (var name in new[] { "interface", "title", "status", "refreshing" })
            if (config.TryGetPropertyValue(name, out var value)) next[name] = value?.DeepClone();
        if (config["window"] is JsonObject window)
        {
            var safe = new JsonObject();
            if (window.TryGetPropertyValue("key", out var key)) safe["key"] = key?.DeepClone();
            next["window"] = safe;
        }
        return next;
    }

    private static readonly HashSet<string> Excluded = new(StringComparer.OrdinalIgnoreCase)
    {
        "client", "ckey", "address", "computer_id", "computerId", "ip", "ipAddress",
        "token", "access_token", "refresh_token", "authorization", "password",
        "secret", "api_key", "apiKey", "cookie", "session_token", "viewer"
    };
    public static JsonNode? Sanitize(JsonNode? node)
    {
        if (node is JsonObject obj)
        {
            var safe = new JsonObject();
            foreach (var (key, value) in obj)
                if (!Excluded.Contains(key)) safe[key] = Sanitize(value);
            return safe;
        }
        if (node is JsonArray array)
        {
            var safe = new JsonArray();
            foreach (var value in array) safe.Add(Sanitize(value));
            return safe;
        }
        return node?.DeepClone();
    }
}

