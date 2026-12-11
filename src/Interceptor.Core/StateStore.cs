using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;

namespace Interceptor.Core;

public sealed class StateStore
{
    private readonly object gate = new();
    private readonly Dictionary<StreamIdentity, InterfaceSnapshot> states = new();
    private readonly Dictionary<long, Channel<InterfaceSnapshot>> subscribers = new();
    private readonly HashSet<string> allowed;
    private readonly IProtocolReducer reducer;
    private readonly TimeProvider clock;
    private readonly int maxStreams;
    private readonly int maxSnapshotBytes;
    private long revision, subscriptionId;

    public StateStore(IProtocolReducer reducer, IEnumerable<string> allowedInterfaces,
        TimeProvider? clock = null, int maxStreams = 128, int maxSnapshotBytes = 262144)
    {
        this.reducer = reducer;
        this.clock = clock ?? TimeProvider.System;
        this.maxStreams = maxStreams;
        this.maxSnapshotBytes = maxSnapshotBytes;
        allowed = new HashSet<string>(allowedInterfaces, StringComparer.Ordinal);
    }

    public InterfaceSnapshot[] List()
    {
        lock (gate) return states.Values.OrderBy(x => x.Revision).ToArray();
    }
    public string[] AllowedInterfaces => allowed.Order().ToArray();

    public StateDiagnostics Diagnostics()
    {
        lock (gate)
        {
            return new StateDiagnostics(revision, states.Count, subscribers.Count,
                states.Values.GroupBy(x => x.Status).ToDictionary(g => g.Key, g => g.Count()),
                states.Values.GroupBy(x => x.Identity.SourceId).ToDictionary(g => g.Key, g => g.Count()));
        }
    }

    public ApplyResult Apply(SourceEvent message)
    {
        if (!ValidId(message.SourceId) || !ValidId(message.SessionId) ||
            !ValidId(message.StreamId) || message.Sequence < 1 ||
            message.EventType is not ("reset" or "update" or "suspend" or "close" or "heartbeat"))
            return new("invalid", Detail: "Invalid identity, sequence or event type");
        var id = new StreamIdentity(message.SourceId, message.SessionId, message.StreamId);
        lock (gate)
        {
            states.TryGetValue(id, out var prior);
            if (prior is not null && message.Sequence <= prior.Sequence)
                return new("duplicate", prior.Revision);
            if (prior is null && states.Count >= maxStreams)
                return new("capacity", Detail: "Stream limit reached; restart to clear session history");
            if (message.EventType != "reset" && prior is null)
                return new("reset_required");
            if (message.EventType != "reset" && prior is not null &&
                (prior.Status is "closed" or "desynchronized" || message.Sequence != prior.Sequence + 1))
            {
                if (prior.Status is not ("closed" or "desynchronized"))
                {
                    var lost = prior with { Status = "desynchronized", Revision = ++revision };
                    Publish(lost);
                }
                return new("reset_required");
            }
            // Heartbeats carry no state changes. Reuse immutable JSON rather than parsing,
            // cloning and serializing all three documents on every liveness check.
            if (message.EventType == "heartbeat")
            {
                var heartbeat = prior! with
                {
                    Sequence = message.Sequence,
                    Revision = ++revision,
                    ObservedAt = clock.GetUtcNow()
                };
                Publish(heartbeat);
                return new("accepted", heartbeat.Revision);
            }
            try
            {
                var reset = message.EventType == "reset";
                var now = clock.GetUtcNow();
                var config = reset ? new JsonObject() : JsonValues.Object(prior!.Config);
                var data = reset ? new JsonObject() : JsonValues.Object(prior!.Data);
                var shared = reset ? new JsonObject() : JsonValues.Object(prior!.Shared);
                var status = prior?.Status ?? "active";
                var dataUpdated = reset ? null : prior?.DataUpdatedAt;
                if (message.EventType is "reset" or "update")
                {
                    if (!reset && status == "suspended") return new("reset_required");
                    var payload = JsonValues.Object(message.Payload);
                    config = TguiProtocol.ReadConfig(config, payload);
                    var name = JsonValues.String(config["interface"]);
                    var key = JsonValues.String(config["window"]?["key"]);
                    if (name is null || key is null || !ValidId(name) || !ValidId(key))
                        return new("invalid", Detail: "Missing interface identity");
                    if (!allowed.Contains(name)) return new("forbidden");
                    if (!reset && (name != prior!.InterfaceName || key != prior.WindowKey))
                        return new("reset_required");
                    data = (JsonObject)TguiProtocol.Sanitize(reducer.Merge(data, payload))!;
                    shared = (JsonObject)TguiProtocol.Sanitize(reducer.DecodeShared(shared, payload))!;
                    if (payload.ContainsKey("data") || payload.ContainsKey("static_data"))
                        dataUpdated = now;
                    status = "active";
                }
                else if (message.EventType is "suspend" or "close")
                {
                    data = new(); shared = new(); dataUpdated = null;
                    status = message.EventType == "close" ? "closed" : "suspended";
                }
                var cfg = JsonValues.Freeze(config);
                var d = JsonValues.Freeze(data);
                var sh = JsonValues.Freeze(shared);
                if ((long)cfg.GetRawText().Length + d.GetRawText().Length + sh.GetRawText().Length > maxSnapshotBytes / 4)
                    return new("capacity", Detail: "Snapshot size limit reached");
                var snapshot = new InterfaceSnapshot(id,
                    reset ? (prior?.Generation ?? 0) + 1 : prior!.Generation,
                    message.Sequence, ++revision,
                    JsonValues.String(config["interface"])!,
                    JsonValues.String(config["window"]?["key"])!,
                    status, now, dataUpdated, cfg, d, sh);
                Publish(snapshot);
                return new("accepted", snapshot.Revision);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException)
            {
                return new("invalid", Detail: "Malformed payload");
            }
        }
    }

    // Only selected live sources are expired; replay and other explicit exporters are unaffected.
    public void ExpireSource(string sourceId, TimeSpan inactiveFor, TimeSpan retainClosedFor)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            foreach (var state in states.Values.Where(x => x.Identity.SourceId == sourceId).ToArray())
            {
                if (state.Status == "closed")
                {
                    if (now - state.ObservedAt >= retainClosedFor) states.Remove(state.Identity);
                    continue;
                }
                if (now - state.ObservedAt < inactiveFor) continue;
                var empty = JsonValues.Freeze(new JsonObject());
                Publish(state with { Status = "closed", Revision = ++revision, ObservedAt = now,
                    DataUpdatedAt = null, Data = empty, Shared = empty });
            }
        }
    }

    private static bool ValidId(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Length <= 160 && !value.Any(char.IsControl);

    private void Publish(InterfaceSnapshot snapshot)
    {
        states[snapshot.Identity] = snapshot;
        // A slow reader must reconnect and fetch a new snapshot; never silently lose deltas.
        foreach (var (key, channel) in subscribers.ToArray())
            if (!channel.Writer.TryWrite(snapshot))
            {
                channel.Writer.TryComplete(new InvalidOperationException("Subscriber overflow; resync required"));
                subscribers.Remove(key);
            }
    }

    public async IAsyncEnumerable<InterfaceSnapshot> Subscribe(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (var frame in SubscribeFrames(cancellationToken))
            if (frame.Snapshot is { } snapshot) yield return snapshot;
    }

    public async IAsyncEnumerable<StateFeedFrame> SubscribeFrames(
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        long id, baseline;
        Channel<InterfaceSnapshot> channel;
        InterfaceSnapshot[] initial;
        lock (gate)
        {
            if (subscribers.Count >= 32) throw new InvalidOperationException("Subscriber limit reached");
            id = ++subscriptionId;
            channel = Channel.CreateBounded<InterfaceSnapshot>(new BoundedChannelOptions(32)
            { FullMode = BoundedChannelFullMode.Wait, SingleReader = true, SingleWriter = true });
            subscribers.Add(id, channel);
            baseline = revision;
            initial = states.Values.OrderBy(x => x.Revision).ToArray();
        }
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return new("reset", baseline);
            foreach (var snapshot in initial)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return new("snapshot", snapshot.Revision, snapshot);
            }
            yield return new("ready", baseline);
            await foreach (var snapshot in channel.Reader.ReadAllAsync(cancellationToken))
                yield return new("change", snapshot.Revision, snapshot);
        }
        finally
        {
            lock (gate) { subscribers.Remove(id); channel.Writer.TryComplete(); }
        }
    }
}
