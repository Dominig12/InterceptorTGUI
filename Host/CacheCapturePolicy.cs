using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Interceptor.Core;

namespace Interceptor.Host;

public sealed class CacheCapturePolicy
{
    public const string SourceId = "dreamseeker-cache";
    public string Key { get; } = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
    public string InstanceId { get; } = Guid.NewGuid().ToString("N");
    public IReadOnlyDictionary<string, string[]> Fields { get; }
    public bool Enabled { get; }
    public bool ActionsEnabled { get; }
    public bool AllowFileOrigin { get; }
    public string[] ExtraOrigins { get; }

    public CacheCapturePolicy(IConfiguration config, IEnumerable<string> allowedInterfaces, InterfaceRegistry registry, bool actionsEnabled = false)
    {
        Enabled = config.GetValue("Enabled", true);
        ActionsEnabled = Enabled && actionsEnabled;
        AllowFileOrigin = config.GetValue("AllowFileOrigin", true);
        ExtraOrigins = config.GetSection("AllowedOrigins").Get<string[]>() ?? [];
        Fields = allowedInterfaces.Distinct(StringComparer.Ordinal)
            .Select(name => (name, fields: config.GetSection("Fields:" + name).Get<string[]>()
                ?? registry.Find(name)?.Fields.ToArray() ?? []))
            .Select(x => (x.name, fields: x.name is "Techweb" or "NtosTechweb"
                ? x.fields.Intersect(registry.Find(x.name)?.Fields ?? Array.Empty<string>(), StringComparer.Ordinal).ToArray()
                : x.name == "Experimentor" ? x.fields.Where(f => f != "loaded_item_ref").ToArray() : x.fields))
            .Where(x => x.fields.Length > 0 && (x.name is not ("Techweb" or "NtosTechweb") || x.fields.Contains("locked", StringComparer.Ordinal)))
            .ToDictionary(x => x.name, x => x.fields, StringComparer.Ordinal);
    }

    public bool AllowsOrigin(string origin)
    {
        if (origin == "null") return AllowFileOrigin;
        if (ExtraOrigins.Contains(origin, StringComparer.Ordinal)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) && uri.IsLoopback &&
            uri.Scheme is "http" or "https" && uri.UserInfo.Length == 0 &&
            uri.GetLeftPart(UriPartial.Authority).Equals(origin, StringComparison.OrdinalIgnoreCase);
    }

    // The injected capability can only submit the selected fields, not use the normal ingest API.
    public SourceEvent? Filter(SourceEvent input)
    {
        if (!Enabled || input.SourceId != SourceId ||
            input.SessionId is null || !input.SessionId.StartsWith(InstanceId + "-", StringComparison.Ordinal))
            return null;
        if (input.EventType is "suspend" or "close" or "heartbeat")
            return input with { Payload = JsonValues.Freeze(new JsonObject()) };
        if (input.EventType is not ("reset" or "update") || input.Payload.ValueKind != JsonValueKind.Object)
            return null;
        var payload = JsonValues.Object(input.Payload);
        if (payload["config"] is not JsonObject cfg ||
            JsonValues.String(cfg["interface"]) is not { } name ||
            !Fields.TryGetValue(name, out var fields) ||
            cfg["window"] is not JsonObject window ||
            JsonValues.String(window["key"]) is not { } key) return null;
        var safe = new JsonObject
        {
            ["config"] = new JsonObject { ["interface"] = name, ["window"] = new JsonObject { ["key"] = key } }
        };
        if (cfg["status"] is JsonValue status && status.TryGetValue<int>(out var numericStatus))
            ((JsonObject)safe["config"]!)["status"] = numericStatus;
        // Techweb's nested static_data is a global catalog, not the current visible node list.
        // Require an explicit unlocked full snapshot for the cache capability.
        var techweb = name is "Techweb" or "NtosTechweb";
        if (techweb)
        {
            if (payload["data"] is not JsonObject dynamicData ||
                !fields.Contains("locked", StringComparer.Ordinal) ||
                dynamicData["locked"] is not JsonValue lockState ||
                !(lockState.TryGetValue<bool>(out var isLocked) && !isLocked ||
                  lockState.TryGetValue<int>(out var numericLock) && numericLock == 0))
                return null;
        }
        foreach (var section in new[] { "static_data", "data" })
        {
            if (!payload.TryGetPropertyValue(section, out var value)) continue;
            if (value is not JsonObject obj) return null;
            var filtered = new JsonObject();
            foreach (var field in fields)
                if (obj.TryGetPropertyValue(field, out var node))
                    filtered[field] = TguiProtocol.Sanitize(node);
            safe[section] = filtered;
        }
        return input with { Payload = JsonValues.Freeze(safe) };
    }
}
