using System.Text.Json;

namespace Interceptor.Core.Datasets;

// Null means unavailable, withheld or malformed. Empty arrays mean an explicitly empty collection.
public sealed record Coordinates(int X, int Y, int Z);
public sealed record GpsSignal(string? Tag, Coordinates? Position, double? DirectionDegrees);
public sealed record GpsReading(string? Tag, string? Area, Coordinates? Position,
    bool? Powered, bool? GlobalRange, bool? AutoUpdate, GpsSignal[]? Signals);
public sealed record GasReading(string? Name, double? Percentage);
public sealed record AtmosphereReading(double? TemperatureCelsius, double? PressureKpa, GasReading[]? Gases);
public sealed record AtmosAlert(string? Zone, string? Cause, string? CauseGas,
    string? Source, string? Clock, string? Age);
public sealed record AtmosAlerts(AtmosAlert[]? Priority, AtmosAlert[]? Minor);
public sealed record PowerArea(string? Name, double? ChargePercent, int? Charging,
    string? LoadDisplay, double? LoadWatts, int? EquipmentStatus, int? LightingStatus, int? EnvironmentStatus);
public sealed record PowerReading(double? SupplyWatts, double? DemandWatts,
    double?[]? SupplyHistoryWatts, double?[]? DemandHistoryWatts, PowerArea[]? Areas);
public sealed record SupermatterSummary(string? Id, string? Area, double? IntegrityPercent);
public sealed record SupermatterGas(string? Name, double? Amount);
public sealed record SupermatterReading(bool? DetailActive, bool? SingleCrystal,
    SupermatterSummary? Selected, double? EnergyMevPerCm3, double? TemperatureKelvin,
    SupermatterGas[]? Gases, SupermatterSummary[]? Crystals);
public sealed record CrewMember(string? Name, string? Rank, bool? Head);
public sealed record CrewDepartment(string Id, string? Name, int? OpenPositions, CrewMember[]? Members);
public sealed record CrewManifest(CrewDepartment[]? Departments);

public sealed record DatasetDefinition(string Module, string Name, int SchemaVersion,
    string Model, IReadOnlyList<string> Interfaces);
public sealed record DatasetRecord<T>(string Module, string Name, int SchemaVersion,
    StreamIdentity Identity, long Generation, long Revision, DateTimeOffset? DataUpdatedAt, T Value);
public sealed record DatasetFeedFrame<T>(string Kind, long Revision, DatasetRecord<T>? Dataset = null,
    StreamIdentity? Identity = null);
