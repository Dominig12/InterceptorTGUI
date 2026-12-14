using Interceptor.Core.Datasets;

namespace Interceptor.Sdk;

/// <summary>A versioned dataset family and its expected CLR value type.</summary>
public sealed record DatasetKey<T>(string Module,string Name,int SchemaVersion=1);

public static class DatasetKeys
{
    public static DatasetKey<GpsReading> Gps { get; } = new("navigation","gps");
    public static DatasetKey<CrewManifest> Manifest { get; } = new("personnel","manifest");
    public static DatasetKey<PowerReading> Power { get; } = new("engineering","power");
    public static DatasetKey<SupermatterReading> Supermatter { get; } = new("engineering","supermatter");
    public static DatasetKey<AtmosphereReading> Atmosphere { get; } = new("atmospherics","scan");
    public static DatasetKey<AtmosAlerts> AtmosAlerts { get; } = new("atmospherics","alerts");
    public static DatasetKey<ResearchTechweb> Techweb { get; } = new("research","techweb");
    public static DatasetKey<ResearchServerStatus> ResearchServers { get; } = new("research","servers");
    public static DatasetKey<ExperimentorReading> Experimentor { get; } = new("research","experimentor");
    public static DatasetKey<TetrisReading> Tetris { get; } = new("games","tetris");
    public static DatasetKey<ProblemComputerReading> ProblemComputer { get; } = new("games","problem-computer");
    public static DatasetKey<ChemDispenserReading> ChemDispenser { get; } = new("chemistry","dispenser");
    public static DatasetKey<TelescienceReading> Telescience { get; } = new("research","telescience");
}
