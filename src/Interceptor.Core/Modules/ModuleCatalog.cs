using System.Text.Json;
using Interceptor.Core.Datasets;

namespace Interceptor.Core.Modules;

/// <summary>One declaration binds an interface schema, normalizer and serialized CLR contract.</summary>
public sealed class DatasetRegistration
{
    public InterfaceDefinition Definition { get; }
    public IDatasetNormalizer Normalizer { get; }
    public Type ValueType { get; }

    private DatasetRegistration(InterfaceDefinition definition,IDatasetNormalizer normalizer,Type valueType)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(definition.Interfaces);
        ArgumentNullException.ThrowIfNull(definition.Fields);
        Definition=definition with
        {
            Interfaces=Array.AsReadOnly(definition.Interfaces.Distinct(StringComparer.Ordinal).ToArray()),
            Fields=Array.AsReadOnly(definition.Fields.Distinct(StringComparer.Ordinal).ToArray())
        };
        Normalizer=normalizer;
        ValueType=valueType;
    }

    public static DatasetRegistration Create<T>(InterfaceDefinition definition,Func<JsonElement,T> normalize)
        where T:class
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(normalize);
        return new(definition,new DatasetNormalizer<T>(definition.Module,definition.Dataset,normalize,definition.SchemaVersion),typeof(T));
    }
}

public interface IInterceptorModule
{
    string Id { get; }
    string Description { get; }
    IReadOnlyList<DatasetRegistration> Datasets { get; }
}

public sealed record ModuleDescriptor(string Id,string Description,IReadOnlyList<DatasetDefinition> Datasets);

/// <summary>Validated immutable composition of explicitly registered, trusted modules.
/// No assembly scanning, runtime plugin loading, or implicit permission changes.</summary>
public sealed class ModuleCatalog
{
    public InterfaceRegistry Registry { get; }
    public IReadOnlyList<DatasetRegistration> Registrations { get; }
    public IReadOnlyList<ModuleDescriptor> Modules { get; }

    public ModuleCatalog(IEnumerable<IInterceptorModule> modules)
    {
        ArgumentNullException.ThrowIfNull(modules);
        var ids=new HashSet<string>(StringComparer.Ordinal);
        var keys=new HashSet<(string,string)>();
        var models=new HashSet<string>(["StreamIdentity","DatasetDefinition","ModuleDescriptor","DatasetRecord","DatasetFeedFrame"],StringComparer.Ordinal);
        var registrations=new List<DatasetRegistration>();
        var descriptors=new List<ModuleDescriptor>();
        foreach(var module in modules)
        {
            if(module is null||!ValidName(module.Id)||!ids.Add(module.Id)||
                string.IsNullOrWhiteSpace(module.Description)||module.Datasets is null||module.Datasets.Count==0)
                throw new ArgumentException("Invalid or duplicate module.");
            var datasets=new List<DatasetDefinition>();
            foreach(var registration in module.Datasets)
            {
                if(registration is null)throw new ArgumentException("Missing dataset registration.");
                var d=registration.Definition;
                var n=registration.Normalizer;
                if(d.Module!=module.Id||!ValidName(d.Dataset)||!keys.Add((d.Module,d.Dataset))||
                    d.SchemaVersion<1||d.SchemaVersion!=n.SchemaVersion||d.Module!=n.Module||d.Dataset!=n.Name||
                    !ValidSchemaName(n.Model)||!models.Add(n.Model)||!models.Add(n.Model+"Record"))
                    throw new ArgumentException("Invalid or duplicate dataset registration.");
                if(d.Interfaces is null||d.Fields is null)throw new ArgumentException("Missing dataset schema.");
                registrations.Add(registration);
                datasets.Add(new(d.Module,d.Dataset,d.SchemaVersion,n.Model,d.Interfaces));
            }
            descriptors.Add(new(module.Id,module.Description,Array.AsReadOnly(datasets.ToArray())));
        }
        if(registrations.Count==0)throw new ArgumentException("No modules registered.");
        Registry=new InterfaceRegistry(registrations.Select(r=>r.Definition));
        Registrations=Array.AsReadOnly(registrations.ToArray());
        Modules=Array.AsReadOnly(descriptors.OrderBy(d=>d.Id,StringComparer.Ordinal).ToArray());
    }

    private static bool ValidName(string? name)=>name is {Length:>0 and <=64}&&
        name.All(c=>c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-');
    private static bool ValidSchemaName(string? name)=>name is {Length:>0 and <=128}&&
        name.All(c=>char.IsAsciiLetterOrDigit(c)||c=='_');

    public IEnumerable<IDatasetNormalizer> Normalizers()=>Registrations.Select(r=>r.Normalizer);
    public IEnumerable<IStateProjection> Projections()=>Registry.Definitions.Select(d=>
        new FieldProjection(d.Module,d.Dataset,d.Interfaces.ToArray(),d.Fields.ToArray()));
}
