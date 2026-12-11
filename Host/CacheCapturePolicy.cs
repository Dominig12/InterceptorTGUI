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
    public bool AllowFileOrigin { get; }
    public string[] ExtraOrigins { get; }

    public CacheCapturePolicy(IConfiguration config, IEnumerable<string> allowedInterfaces)
    {
        Enabled = config.GetValue("Enabled", true);
        AllowFileOrigin = config.GetValue("AllowFileOrigin", true);
        ExtraOrigins = config.GetSection("AllowedOrigins").Get<string[]>() ?? [];
        var defaults = new Dictionary<string, string[]>(StringComparer.Ordinal)
        {
            ["Gps"] = ["currentArea", "currentCoords", "globalmode", "power", "tag", "signals", "updating"],
            ["CrewManifest"] = ["manifest", "positions", "department_names"],
            ["NtosCrewManifest"] = ["manifest", "positions", "department_names"],
            ["PowerMonitor"] = ["history", "areas"],
            ["NtosPowerMonitor"] = ["history", "areas"],
            ["SupermatterMonitor"] = ["active", "singlecrystal", "SM_uid", "SM_area_name", "SM_integrity", "SM_power", "SM_ambienttemp", "gases", "supermatters"],
            ["NtosSupermatterMonitor"] = ["active", "singlecrystal", "SM_uid", "SM_area_name", "SM_integrity", "SM_power", "SM_ambienttemp", "gases", "supermatters"],
            ["NtosAtmos"] = ["AirTemp", "AirPressure", "AirData"],
            ["AtmosAlertConsole"] = ["priority", "minor"]
        };
        Fields = allowedInterfaces.Distinct(StringComparer.Ordinal)
            .Select(name => (name, fields: config.GetSection("Fields:" + name).Get<string[]>()
                ?? defaults.GetValueOrDefault(name) ?? []))
            .Where(x => x.fields.Length > 0)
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
