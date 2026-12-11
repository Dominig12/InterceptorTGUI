using System.Globalization;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Core.Modules;
using static Interceptor.Core.Datasets.DatasetJson;

namespace Interceptor.Modules.Atmospherics;

public sealed class AtmosphericsModule : IInterceptorModule
{
    public string Id => "atmospherics";
    public string Description => "Atmospheric display contracts";
    public IReadOnlyList<DatasetRegistration> Datasets { get; } = Array.AsReadOnly(new DatasetRegistration[]
    {
        DatasetRegistration.Create<AtmosphereReading>(new("atmospherics","scan",1,["NtosAtmos"],
            ["AirTemp","AirPressure","AirData"],"Atmospheric readings"),Atmosphere),
        DatasetRegistration.Create<AtmosAlerts>(new("atmospherics","alerts",1,["AtmosAlertConsole"],
            ["priority","minor"],"Atmospheric alert display"),Alerts)
    });

    private static AtmosphereReading Atmosphere(JsonElement d) => new(Number(d,"AirTemp"),
        Number(d,"AirPressure"),Objects(Get(d,"AirData"),g=>new GasReading(Text(g,"name"),Number(g,"percentage"))));

    private static AtmosAlert Alert(JsonElement a) => new(Text(a,"zone"),Text(a,"cause"),
        Text(a,"cause_gas"),Text(a,"source"),Text(a,"clock"),Text(a,"age"));
    private static AtmosAlerts Alerts(JsonElement d) => new(Objects(Get(d,"priority"),Alert),Objects(Get(d,"minor"),Alert));
}
