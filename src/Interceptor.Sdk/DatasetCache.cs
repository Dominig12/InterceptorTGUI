using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;

namespace Interceptor.Sdk;

public sealed record DatasetCacheView<T>(bool IsSynchronized,long Revision,
    IReadOnlyList<DatasetRecord<T>> Records);

/// <summary>Thread-safe single-family cache. Frames are applied in feed order.
/// Returned values are detached copies: mutable arrays in a DTO cannot corrupt the cache.
/// Global revisions may skip numbers because the server filters by family.</summary>
public sealed class DatasetCache<T>(DatasetKey<T> key)
{
    private readonly object gate=new();
    private readonly Dictionary<StreamIdentity,JsonElement> current=new();
    private Dictionary<StreamIdentity,JsonElement>? staging;
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    private long baseline,revision,lastSnapshot;
    private bool ready;

    public void Apply(DatasetFeedFrame<T> frame)
    {
        lock(gate)
        {
            try
            {
                if(frame.Revision<0) throw Invalid();
                switch(frame.Kind)
                {
                    case "disconnected":
                        Clear();
                        return;
                    case "reset":
                        if(frame.Dataset is not null||frame.Identity is not null)throw Invalid();
                        Clear();
                        baseline=frame.Revision;
                        staging=new();
                        return;
                    case "snapshot":
                        if(staging is null||frame.Revision<=lastSnapshot||frame.Revision>baseline)
                            throw Invalid();
                        var initial=ValidateRecord(frame);
                        if(!staging.TryAdd(initial.Identity,Freeze(initial)))throw Invalid();
                        lastSnapshot=frame.Revision;
                        return;
                    case "ready":
                        if(staging is null||frame.Revision!=baseline||frame.Dataset is not null||frame.Identity is not null)
                            throw Invalid();
                        foreach(var pair in staging)current.Add(pair.Key,pair.Value);
                        staging=null;revision=baseline;ready=true;
                        return;
                    case "upsert":
                        if(!ready||frame.Revision<=revision)throw Invalid();
                        var update=ValidateRecord(frame);
                        current[update.Identity]=Freeze(update);
                        revision=frame.Revision;
                        return;
                    case "remove":
                        if(!ready||frame.Revision<=revision||frame.Dataset is not null||
                            frame.Identity is not {} id||!current.Remove(id))throw Invalid();
                        revision=frame.Revision;
                        return;
                    default:throw Invalid();
                }
            }
            catch
            {
                Clear();
                throw;
            }
        }
    }

    private DatasetRecord<T> ValidateRecord(DatasetFeedFrame<T> frame)
    {
        if(frame.Dataset is not {} d||frame.Identity is not null||d.Identity is null||
            d.Module!=key.Module||d.Name!=key.Name||d.SchemaVersion!=key.SchemaVersion||
            d.Generation<1||d.Revision!=frame.Revision||d.Value is null)
            throw Invalid();
        return d;
    }

    private static JsonElement Freeze(DatasetRecord<T> value)=>JsonSerializer.SerializeToElement(value,Options);
    private static InvalidDataException Invalid()=>new("Invalid dataset feed sequence or schema.");

    public DatasetCacheView<T> Read()
    {
        lock(gate)
        {
            var values=current.Values.Select(x=>x.Deserialize<DatasetRecord<T>>(Options)
                ?? throw Invalid()).OrderBy(x=>x.Revision).ToArray();
            return new(ready,revision,Array.AsReadOnly(values));
        }
    }

    private void Clear()
    {
        current.Clear();staging=null;ready=false;
        baseline=revision=lastSnapshot=0;
    }
}
