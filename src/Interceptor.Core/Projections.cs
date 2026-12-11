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
    public static IEnumerable<IStateProjection> CreateProjections() =>
        CreateProjections(BuiltInInterfaceCatalog.Create());

    public static IEnumerable<IStateProjection> CreateProjections(InterfaceRegistry registry)
    {
        foreach (var schema in registry.Definitions)
            yield return new FieldProjection(schema.Module, schema.Dataset,
                schema.Interfaces.ToArray(), schema.Fields.ToArray());
    }
}
