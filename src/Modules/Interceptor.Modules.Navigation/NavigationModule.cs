using System.Globalization;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Navigation;

public sealed class NavigationModule : IInterceptorModule
{
    public string Id => "navigation";
    public string Description => "Navigation display contracts";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<GpsReading>(new("navigation","gps",1,["Gps"],
            ["currentArea","currentCoords","globalmode","power","tag","signals","updating"],"GPS display state"),Gps)
    });

    private static GpsReading Gps(JsonElement d) => new(Text(d,"tag"),Text(d,"currentArea"),
        Position(Get(d,"currentCoords")),Flag(d,"power"),Flag(d,"globalmode"),Flag(d,"updating"),
        Objects(Get(d,"signals"),s=>new GpsSignal(Text(s,"entrytag"),Position(Get(s,"coords")),Number(s,"degrees"))));
}
