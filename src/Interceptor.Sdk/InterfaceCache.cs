using Interceptor.Core;

namespace Interceptor.Sdk;

public sealed record InterfaceCacheView(bool IsSynchronized, long Revision,
    IReadOnlyList<InterfaceSnapshot> Interfaces);

/// <summary>Thread-safe active view for applications consuming WatchAsync.
/// A disconnect invalidates the entire view, and baseline snapshots become visible
/// atomically when ready arrives. Closed streams are omitted.</summary>
public sealed class InterfaceCache
{
    private readonly object gate = new();
    private readonly Dictionary<StreamIdentity, InterfaceSnapshot> current = new();
    private Dictionary<StreamIdentity, InterfaceSnapshot>? staging;
    private long baseline, revision;
    private bool ready;

    public void Apply(StateFeedFrame frame)
    {
        lock (gate)
        {
            switch (frame.Kind)
            {
                case "disconnected":
                    Clear();
                    break;
                case "reset":
                    Clear();
                    baseline = frame.Revision;
                    staging = new();
                    break;
                case "snapshot":
                    if (staging is null || frame.Snapshot is not { } initial ||
                        initial.Revision != frame.Revision || frame.Revision > baseline)
                    { Clear(); throw new InvalidDataException("Invalid baseline frame"); }
                    Put(staging, initial);
                    break;
                case "ready":
                    if (staging is null || frame.Revision != baseline)
                    { Clear(); throw new InvalidDataException("Invalid ready frame"); }
                    foreach (var pair in staging) current.Add(pair.Key, pair.Value);
                    staging = null;
                    revision = baseline;
                    ready = true;
                    break;
                case "change":
                    if (!ready || frame.Snapshot is not { } update ||
                        update.Revision != frame.Revision || frame.Revision != revision + 1)
                    { Clear(); throw new InvalidDataException("Invalid change sequence"); }
                    Put(current, update);
                    revision = frame.Revision;
                    break;
                default:
                    Clear();
                    throw new InvalidDataException("Unknown state feed frame");
            }
        }
    }

    public InterfaceCacheView Read()
    {
        lock (gate)
            return new(ready, revision, Array.AsReadOnly(current.Values.OrderBy(x => x.Revision).ToArray()));
    }

    private void Clear()
    {
        ready = false;
        revision = 0;
        current.Clear();
        staging = null;
    }

    private static void Put(Dictionary<StreamIdentity, InterfaceSnapshot> target, InterfaceSnapshot snapshot)
    {
        if (snapshot.Status == "closed") target.Remove(snapshot.Identity);
        else target[snapshot.Identity] = snapshot;
    }
}
