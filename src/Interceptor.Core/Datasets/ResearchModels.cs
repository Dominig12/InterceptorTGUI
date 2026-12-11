namespace Interceptor.Core.Datasets;

// Tier is the source's numeric tier, not a separately inferred research status.
// CanAffordCost does not imply the server permits researching the node.
public sealed record ResearchPointBalance(string Type,double? Points,double? PointsPerSecond);
public sealed record ResearchCost(string Type,double? Points);
public sealed record ResearchNode(string Id,int? Tier,bool? CanAffordCost,ResearchCost[]? Costs);
public sealed record ResearchTechweb(string? Organization,bool? SecurityProtocolsEnabled,
    bool? Locked,bool? ResearchControlEnabled,ResearchPointBalance[]? Points,
    ResearchNode[]? Nodes);

public sealed record ResearchServer(string? Id,string? Network,bool? Connected,
    string? Location,double? IncomePointsPerTick,double? TemperatureCelsius,
    double? HighTemperatureCelsius,double? CriticalTemperatureCelsius,string? Status);
public sealed record ResearchServerStatus(int? TotalServers,int? OnlineServers,int? NetworkCount,
    double? TotalIncomePointsPerTick,bool? SecurityProtocolsDisabled,ResearchServer[]? Servers);

public sealed record ResearchBoost(string? Name,double? Points,string? Status);
public sealed record ExperimentorReading(bool? LinkedConsole,string? LoadedItem,
    bool? IsRelic,bool? RecentlyExperimented,ResearchBoost[]? Boosts);

public sealed record TelepadPowerOption(int Power,int State);
public sealed record TelescienceReading(bool? TelepadLinked,bool? GpsInserted,
    double? BearingDegrees,double? ElevationDegrees,int? Sector,int? Crystals,
    TelepadPowerOption[]? PowerOptions,string?[]? Messages,string?[]? LastTeleportation);
