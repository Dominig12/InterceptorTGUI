namespace Interceptor.Core;

/// <summary>A versioned schema for a dataset exposed to explicitly authorized consumers.
/// Interface aliases identify the same dataset family, not the same physical device.</summary>
public sealed record InterfaceDefinition(string Module, string Dataset, int SchemaVersion,
    IReadOnlyList<string> Interfaces, IReadOnlyList<string> Fields, string Description);

public sealed record InterfaceCatalogEntry(string InterfaceName, string Module, string Dataset,
    int SchemaVersion, string Description, bool Enabled, IReadOnlyList<string> Fields);

public sealed class InterfaceRegistry
{
    private readonly Dictionary<string, InterfaceDefinition> byName = new(StringComparer.Ordinal);
    private readonly InterfaceDefinition[] definitions;

    public InterfaceRegistry(IEnumerable<InterfaceDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        this.definitions = definitions.Select(d =>
        {
            if (string.IsNullOrWhiteSpace(d.Module) || string.IsNullOrWhiteSpace(d.Dataset) ||
                d.SchemaVersion <= 0 || d.Interfaces.Count == 0 || d.Fields.Count == 0 ||
                d.Interfaces.Any(string.IsNullOrWhiteSpace) || d.Fields.Any(string.IsNullOrWhiteSpace))
                throw new ArgumentException("Invalid interface definition");
            return d with
            {
                Interfaces = Array.AsReadOnly(d.Interfaces.Distinct(StringComparer.Ordinal).ToArray()),
                Fields = Array.AsReadOnly(d.Fields.Distinct(StringComparer.Ordinal).ToArray())
            };
        }).ToArray();
        foreach (var definition in this.definitions)
            foreach (var name in definition.Interfaces)
                if (!byName.TryAdd(name, definition))
                    throw new ArgumentException("Duplicate interface alias: " + name);
    }

    public IReadOnlyList<InterfaceDefinition> Definitions => Array.AsReadOnly(definitions);
    public InterfaceDefinition? Find(string name) => byName.GetValueOrDefault(name);

    public InterfaceCatalogEntry[] Describe(IEnumerable<string> allowedInterfaces,
        IReadOnlyDictionary<string, string[]> effectiveFields)
    {
        var allowed = allowedInterfaces.ToHashSet(StringComparer.Ordinal);
        return byName.OrderBy(x => x.Key, StringComparer.Ordinal).Select(pair =>
        {
            var name = pair.Key;
            var definition = pair.Value;
            var fields = effectiveFields.TryGetValue(name, out var actual)
                ? Array.AsReadOnly(actual.ToArray()) : definition.Fields;
            return new InterfaceCatalogEntry(name, definition.Module, definition.Dataset,
                definition.SchemaVersion, definition.Description, allowed.Contains(name), fields);
        }).ToArray();
    }
}

public static class BuiltInInterfaceCatalog
{
    public static InterfaceRegistry Create() => new(new InterfaceDefinition[]
    {
        new("navigation","gps",1,["Gps"],
            ["currentArea","currentCoords","globalmode","power","tag","signals","updating"],
            "GPS display state"),
        new("personnel","manifest",1,["CrewManifest","NtosCrewManifest"],
            ["manifest","positions","department_names"],
            "Authorized manifest display"),
        new("engineering","power",1,["PowerMonitor","NtosPowerMonitor"],
            ["history","areas"], "Power monitor display"),
        new("engineering","supermatter",1,["SupermatterMonitor","NtosSupermatterMonitor"],
            ["active","singlecrystal","SM_uid","SM_area_name","SM_integrity","SM_power","SM_ambienttemp","gases","supermatters"],
            "Supermatter monitor display"),
        new("atmospherics","scan",1,["NtosAtmos"],
            ["AirTemp","AirPressure","AirData"], "Atmospheric readings"),
        new("atmospherics","alerts",1,["AtmosAlertConsole"],
            ["priority","minor"], "Atmospheric alert display")
    });
}
