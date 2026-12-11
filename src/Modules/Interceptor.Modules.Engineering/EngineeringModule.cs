using System.Globalization;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Engineering;

public sealed class EngineeringModule : IInterceptorModule
{
    public string Id => "engineering";
    public string Description => "Power and supermatter display contracts";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<PowerReading>(new("engineering","power",1,["PowerMonitor","NtosPowerMonitor"],
            ["history","areas"],"Power monitor display"),Power),
        DatasetRegistration.Create<SupermatterReading>(new("engineering","supermatter",1,["SupermatterMonitor","NtosSupermatterMonitor"],
            ["active","singlecrystal","SM_uid","SM_area_name","SM_integrity","SM_power","SM_ambienttemp","gases","supermatters"],"Supermatter monitor display"),Supermatter)
    });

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
}
