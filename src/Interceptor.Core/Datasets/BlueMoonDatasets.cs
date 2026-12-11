using System.Globalization;
using System.Text.Json;

namespace Interceptor.Core.Datasets;

public interface IDatasetNormalizer
{
    string Module { get; }
    string Name { get; }
    int SchemaVersion { get; }
    string Model { get; }
    JsonElement Normalize(JsonElement data);
}

public sealed class DatasetNormalizer<T>(string module, string name, Func<JsonElement,T> normalize)
    : IDatasetNormalizer
{
    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
    public string Module => module;
    public string Name => name;
    public int SchemaVersion => 1;
    public string Model => typeof(T).Name;
    public JsonElement Normalize(JsonElement data) => JsonSerializer.SerializeToElement(normalize(data),Options);
}

public static class BlueMoonDatasets
{
    public static IEnumerable<IDatasetNormalizer> Create()
    {
        yield return new DatasetNormalizer<GpsReading>("navigation","gps",Gps);
        yield return new DatasetNormalizer<CrewManifest>("personnel","manifest",Manifest);
        yield return new DatasetNormalizer<PowerReading>("engineering","power",Power);
        yield return new DatasetNormalizer<SupermatterReading>("engineering","supermatter",Supermatter);
        yield return new DatasetNormalizer<AtmosphereReading>("atmospherics","scan",Atmosphere);
        yield return new DatasetNormalizer<AtmosAlerts>("atmospherics","alerts",Alerts);
    }

    private static JsonElement Get(JsonElement o,string key) =>
        o.ValueKind == JsonValueKind.Object && o.TryGetProperty(key,out var v) ? v : default;
    private static string? Text(JsonElement v) => v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static string? Text(JsonElement o,string key) => Text(Get(o,key));
    private static string? Identifier(JsonElement v) => Text(v) ?? (v.ValueKind == JsonValueKind.Number ? v.GetRawText() : null);
    private static double? Number(JsonElement v)
    {
        double n;
        if ((v.ValueKind == JsonValueKind.Number && v.TryGetDouble(out n)) ||
            (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(),NumberStyles.Float,CultureInfo.InvariantCulture,out n)))
            return double.IsFinite(n) ? n : null;
        return null;
    }
    private static double? Number(JsonElement o,string key) => Number(Get(o,key));
    private static int? Integer(JsonElement v) =>
        Number(v) is double n && n >= int.MinValue && n <= int.MaxValue && Math.Truncate(n) == n ? (int)n : null;
    private static int? Integer(JsonElement o,string key) => Integer(Get(o,key));
    private static bool? Flag(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.True => true, JsonValueKind.False => false,
        _ => Number(v) switch { 0 => false, 1 => true, _ => null }
    };
    private static bool? Flag(JsonElement o,string key) => Flag(Get(o,key));
    private static T[]? ArrayOf<T>(JsonElement v,Func<JsonElement,T> map) =>
        v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Select(map).ToArray() : null;
    private static T[]? Objects<T>(JsonElement v,Func<JsonElement,T> map) =>
        v.ValueKind == JsonValueKind.Array ? v.EnumerateArray().Where(x=>x.ValueKind==JsonValueKind.Object).Select(map).ToArray() : null;
    private static Coordinates? Position(JsonElement v)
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

    private static GpsReading Gps(JsonElement d) => new(Text(d,"tag"),Text(d,"currentArea"),
        Position(Get(d,"currentCoords")),Flag(d,"power"),Flag(d,"globalmode"),Flag(d,"updating"),
        Objects(Get(d,"signals"),s=>new GpsSignal(Text(s,"entrytag"),Position(Get(s,"coords")),Number(s,"degrees"))));

    private static AtmosphereReading Atmosphere(JsonElement d) => new(Number(d,"AirTemp"),
        Number(d,"AirPressure"),Objects(Get(d,"AirData"),g=>new GasReading(Text(g,"name"),Number(g,"percentage"))));

    private static AtmosAlert Alert(JsonElement a) => new(Text(a,"zone"),Text(a,"cause"),
        Text(a,"cause_gas"),Text(a,"source"),Text(a,"clock"),Text(a,"age"));
    private static AtmosAlerts Alerts(JsonElement d) => new(Objects(Get(d,"priority"),Alert),Objects(Get(d,"minor"),Alert));

    private static double? Watts(string? raw)
    {
        if (raw is null) return null;
        var parts = raw.Split((char[]?)null,StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length != 2 || !double.TryParse(parts[0],NumberStyles.Float,CultureInfo.InvariantCulture,out var value)) return null;
        var multiplier = parts[1].ToLowerInvariant() switch { "w"=>1d,"kw"=>1e3,"mw"=>1e6,"gw"=>1e9,_=>double.NaN };
        var watts = value * multiplier;
        return double.IsFinite(watts) ? watts : null;
    }
    private static PowerReading Power(JsonElement d)
    {
        var history = Get(d,"history");
        var supply = ArrayOf(Get(history,"supply"),Number);
        var demand = ArrayOf(Get(history,"demand"),Number);
        return new(supply?.LastOrDefault(),demand?.LastOrDefault(),supply,demand,
            Objects(Get(d,"areas"),a=>new PowerArea(Text(a,"name"),Number(a,"charge"),Integer(a,"charging"),
                Text(a,"load"),Watts(Text(a,"load")),Integer(a,"eqp"),Integer(a,"lgt"),Integer(a,"env"))));
    }

    private static SupermatterReading Supermatter(JsonElement d)
    {
        var active=Flag(d,"active");
        var crystals=Objects(Get(d,"supermatters"),s=>new SupermatterSummary(Identifier(Get(s,"uid")),Text(s,"area_name"),Number(s,"integrity")));
        // The interface switches between the list and selected-crystal view. Do not expose retained
        // details from a prior selection when the list is visible.
        if (active != true) return new(active,Flag(d,"singlecrystal"),null,null,null,null,crystals);
        return new(active,Flag(d,"singlecrystal"),
            new(Identifier(Get(d,"SM_uid")),Text(d,"SM_area_name"),Number(d,"SM_integrity")),
            Number(d,"SM_power"),Number(d,"SM_ambienttemp"),
            Objects(Get(d,"gases"),g=>new SupermatterGas(Text(g,"name"),Number(g,"amount"))),crystals);
    }

    private static CrewMember Member(JsonElement m) => new(Text(m,"name"),Text(m,"rank"),Flag(m,"head"));
    private static CrewMember[]? Members(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Array => Objects(v,Member),
        JsonValueKind.Object => v.EnumerateObject().Where(x=>x.Value.ValueKind==JsonValueKind.Object)
            .Select(x=>Member(x.Value)).ToArray(),
        _ => null
    };
    private static CrewManifest Manifest(JsonElement d)
    {
        var manifest=Get(d,"manifest");
        if(manifest.ValueKind!=JsonValueKind.Object)return new(null);
        var names=Get(d,"department_names");var positions=Get(d,"positions");
        return new(manifest.EnumerateObject().Select(p=>new CrewDepartment(p.Name,
            Text(names,p.Name),Integer(positions,p.Name),Members(p.Value))).ToArray());
    }
}
