using System.Text.Json.Nodes;

namespace Interceptor.Core;

// Projections are independent of acquisition and host. Every record retains provenance.
public sealed class FieldProjection(string module, string name, string[] interfaces,
    string[] fields) : IStateProjection
{
    public string Module => module;
    public IReadOnlyCollection<string> Interfaces => interfaces;
    public IEnumerable<Dataset> Project(InterfaceSnapshot snapshot)
    {
        if (!interfaces.Contains(snapshot.InterfaceName, StringComparer.Ordinal)) yield break;
        if (snapshot.Status != "active") yield break;
        var source = JsonValues.Object(snapshot.Data);
        var value = new JsonObject();
        foreach (var field in fields)
            if (source.TryGetPropertyValue(field, out var node))
                value[field] = node?.DeepClone();
        yield return new Dataset(module, name, snapshot.Identity, snapshot.Generation,
            snapshot.Revision, snapshot.Status, snapshot.DataUpdatedAt, JsonValues.Freeze(value));
    }
}

public static class BlueMoonProfile
{
    public static IEnumerable<IStateProjection> CreateProjections()
    {
        yield return new FieldProjection("navigation", "gps", ["Gps"],
            ["currentArea", "currentCoords", "globalmode", "power", "tag", "signals", "updating"]);
        yield return new FieldProjection("personnel", "manifest", ["CrewManifest", "NtosCrewManifest"],
            ["manifest", "positions", "department_names"]);
        yield return new FieldProjection("engineering", "power", ["PowerMonitor", "NtosPowerMonitor"],
            ["history", "areas"]);
        yield return new FieldProjection("engineering", "supermatter", ["SupermatterMonitor", "NtosSupermatterMonitor"],
            ["active", "singlecrystal", "SM_uid", "SM_area_name", "SM_integrity", "SM_power", "SM_ambienttemp", "gases", "supermatters"]);
        yield return new FieldProjection("atmospherics", "scan", ["NtosAtmos"],
            ["AirTemp", "AirPressure", "AirData"]);
        yield return new FieldProjection("atmospherics", "alerts", ["AtmosAlertConsole"],
            ["priority", "minor"]);
    }
}

