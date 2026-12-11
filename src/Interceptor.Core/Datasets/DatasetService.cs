using System.Runtime.CompilerServices;
using System.Text.Json;

namespace Interceptor.Core.Datasets;

/// <summary>Normalized datasets are derived only from registered, active interface snapshots.
/// No source access or mutation belongs to a normalizer.</summary>
public sealed class DatasetService
{
    private readonly StateStore store;
    private sealed record Entry(DatasetDefinition Definition, IDatasetNormalizer Normalizer)
    {
        public ConditionalWeakTable<InterfaceSnapshot, Lazy<JsonElement>> Cache { get; } = new();
    }
    private readonly Dictionary<(string Module,string Name),Entry> entries = new();
    public DatasetService(StateStore store,InterfaceRegistry registry,IEnumerable<IDatasetNormalizer> normalizers)
    {
        this.store=store;
        foreach(var n in normalizers)
        {
            var definitions=registry.Definitions.Where(x=>x.Module==n.Module&&x.Dataset==n.Name).ToArray();
            var aliases=definitions.SelectMany(x=>x.Interfaces).Distinct(StringComparer.Ordinal).ToArray();
            if(aliases.Length==0)throw new ArgumentException("Normalizer has no registered interface");
            if(definitions.Any(d=>d.SchemaVersion!=n.SchemaVersion))
                throw new ArgumentException("Normalizer schema version differs from its registered interface.");
            entries.Add((n.Module,n.Name),new(new(n.Module,n.Name,n.SchemaVersion,n.Model,Array.AsReadOnly(aliases)),n));
        }
    }

    public DatasetDefinition[] List() => entries.Values.Select(x=>x.Definition)
        .OrderBy(x=>x.Module,StringComparer.Ordinal).ThenBy(x=>x.Name,StringComparer.Ordinal).ToArray();
    public bool Contains(string module,string name)=>entries.ContainsKey((module,name));
    public DatasetRecord<JsonElement>[] Read(string module,string name)
    {
        var entry=entries[(module,name)];
        return store.List().Select(s=>Project(entry,s)).OfType<DatasetRecord<JsonElement>>().ToArray();
    }
    private static DatasetRecord<JsonElement>? Project(
        Entry entry,InterfaceSnapshot s)
    {
        if(s.Status!="active"||s.DataUpdatedAt is null||
            !entry.Definition.Interfaces.Contains(s.InterfaceName,StringComparer.Ordinal))return null;
        // The key is weak: old state is not kept alive by the projection cache.
        // Lazy prevents duplicated normalization when concurrent consumers read one revision.
        var value=entry.Cache.GetValue(s,snapshot=>new Lazy<JsonElement>(
            ()=>entry.Normalizer.Normalize(snapshot.Data),LazyThreadSafetyMode.ExecutionAndPublication)).Value;
        return new(entry.Definition.Module,entry.Definition.Name,entry.Definition.SchemaVersion,
            s.Identity,s.Generation,s.Revision,s.DataUpdatedAt,value);
    }

    public async IAsyncEnumerable<DatasetFeedFrame<JsonElement>> Subscribe(string module,string name,
        [EnumeratorCancellation] CancellationToken ct=default)
    {
        var entry=entries[(module,name)];
        var visible=new HashSet<StreamIdentity>();
        await foreach(var frame in store.SubscribeFrames(ct))
        {
            if(frame.Kind=="reset")
            {
                visible.Clear();
                yield return new("reset",frame.Revision);
            }
            else if(frame.Kind=="ready")yield return new("ready",frame.Revision);
            else if(frame.Snapshot is {} s)
            {
                var projected=Project(entry,s);
                if(projected is not null)
                {
                    visible.Add(s.Identity);
                    yield return new(frame.Kind=="snapshot"?"snapshot":"upsert",frame.Revision,projected);
                }
                else if(visible.Remove(s.Identity))
                    yield return new("remove",frame.Revision,Identity:s.Identity);
            }
        }
    }
}
