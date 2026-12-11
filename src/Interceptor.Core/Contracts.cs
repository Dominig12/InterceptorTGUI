using System.Text.Json;
using System.Text.Json.Nodes;

namespace Interceptor.Core;

public sealed record SourceEvent(string SourceId, string SessionId, string StreamId,
    long Sequence, string EventType, JsonElement Payload);
public sealed record StreamIdentity(string SourceId, string SessionId, string StreamId);
public sealed record InterfaceSnapshot(StreamIdentity Identity, long Generation,
    long Sequence, long Revision, string InterfaceName, string WindowKey, string Status,
    DateTimeOffset ObservedAt, DateTimeOffset? DataUpdatedAt,
    JsonElement Config, JsonElement Data, JsonElement Shared);
public sealed record Dataset(string Module, string Name, StreamIdentity Identity,
    long Generation, long Revision, string Status, DateTimeOffset? DataUpdatedAt, JsonElement Value);
public sealed record ApplyResult(string Outcome, long? Revision = null, string? Detail = null);
public interface IStateProjection
{
    string Module { get; }
    IReadOnlyCollection<string> Interfaces { get; }
    IEnumerable<Dataset> Project(InterfaceSnapshot snapshot);
}
public interface IProtocolReducer
{
    JsonObject Merge(JsonObject prior, JsonObject payload);
    JsonObject DecodeShared(JsonObject prior, JsonObject payload);
}
public static class JsonValues
{
    public static JsonElement Freeze(JsonNode? node) =>
        JsonSerializer.SerializeToElement(node);
    public static JsonObject Object(JsonElement element) =>
        JsonNode.Parse(element.GetRawText()) as JsonObject
        ?? throw new JsonException("Expected object");
    public static string? String(JsonNode? value) =>
        value is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;
}

// A reset starts a new baseline. Snapshot items belong to that baseline until ready.
// Change frames follow in revision order; closed items are tombstones for active views.
public sealed record StateFeedFrame(string Kind, long Revision, InterfaceSnapshot? Snapshot = null);
public sealed record StateDiagnostics(long Revision, int Streams, int Subscribers,
    IReadOnlyDictionary<string, int> ByStatus, IReadOnlyDictionary<string, int> BySource);
