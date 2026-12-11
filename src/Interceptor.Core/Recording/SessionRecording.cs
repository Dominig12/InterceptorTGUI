using System.Text.Json;
using System.Text.Json.Nodes;

namespace Interceptor.Core.Recording;

public sealed record RecordingEvent(long OffsetMs,string StreamId,string InterfaceName,
    string EventType,JsonElement Data);
public sealed record SessionRecording(int FormatVersion,string[] Interfaces,long DurationMs,
    RecordingEvent[] Events);
public sealed record ScheduledEvent(long OffsetMs,SourceEvent Event);

public static class RecordingFormat
{
    public const int Version=1;
    public const int MaxBytes=16*1024*1024;
    public const int MaxEvents=10000;
    public const int MaxStreams=128;
    public const long MaxDurationMs=3600000;
    public const string ReplaySource="session-replay";
    internal static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web)
    { MaxDepth=64 };

    public static SessionRecording Load(string path,InterfaceRegistry registry)
    {
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length>MaxBytes)throw new InvalidDataException("Recording exceeds size limit.");
        var bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Recording changed while reading.");
        var recording=JsonSerializer.Deserialize<SessionRecording>(bytes,Options)
            ?? throw new InvalidDataException("Empty recording.");
        Validate(recording,registry);
        return recording;
    }

    public static void SaveNew(string path,SessionRecording recording,InterfaceRegistry registry)
    {
        Validate(recording,registry);
        var bytes=JsonSerializer.SerializeToUtf8Bytes(recording,Options);
        if(bytes.Length>MaxBytes)throw new InvalidDataException("Recording exceeds size limit.");
        var full=Path.GetFullPath(path);
        var temporary=full+"."+Guid.NewGuid().ToString("N")+".tmp";
        try
        {
            using(var stream=new FileStream(temporary,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            { stream.Write(bytes);stream.Flush(true); }
            File.Move(temporary,full,overwrite:false);
        }
        finally { if(File.Exists(temporary))File.Delete(temporary); }
    }

    public static void Validate(SessionRecording recording,InterfaceRegistry registry)
    {
        if(recording.FormatVersion!=Version||recording.Interfaces is null||
            recording.Interfaces.Length is <1 or >128||recording.Events is null||
            recording.Events.Length>MaxEvents||recording.DurationMs is <0 or >MaxDurationMs)
            throw new InvalidDataException("Invalid recording header.");
        var allowed=recording.Interfaces.ToHashSet(StringComparer.Ordinal);
        if(allowed.Count!=recording.Interfaces.Length||allowed.Any(n=>string.IsNullOrWhiteSpace(n)||registry.Find(n) is null))
            throw new InvalidDataException("Unknown or duplicate recording interface.");

        // Preflight the complete replay against a private reducer before exposing any state.
        var store=new StateStore(new TguiProtocol(),allowed,maxStreams:MaxStreams);
        var active=new Dictionary<string,string>(StringComparer.Ordinal);
        long previous=0;
        foreach(var item in recording.Events)
        {
            if(item is null||item.OffsetMs<previous||item.OffsetMs>recording.DurationMs||
                !ValidStream(item.StreamId)||item.InterfaceName is null||!allowed.Contains(item.InterfaceName)||
                item.EventType is not ("reset" or "update" or "close")||item.Data.ValueKind!=JsonValueKind.Object)
                throw new InvalidDataException("Invalid recording event.");
            previous=item.OffsetMs;
            var data=JsonValues.Object(item.Data);
            if(item.EventType=="close")
            {
                if(data.Count!=0||!active.TryGetValue(item.StreamId,out var name)||name!=item.InterfaceName)
                    throw new InvalidDataException("Invalid close event.");
                active.Remove(item.StreamId);
            }
            else
            {
                var definition=registry.Find(item.InterfaceName)!;
                if(data.Any(p=>!definition.Fields.Contains(p.Key,StringComparer.Ordinal))||
                    !JsonNode.DeepEquals(data,TguiProtocol.Sanitize(data)))
                    throw new InvalidDataException("Recording contains fields outside its approved schema.");
                if(item.EventType=="update")
                {
                    if(!active.TryGetValue(item.StreamId,out var name)||name!=item.InterfaceName)
                        throw new InvalidDataException("Update without an active matching stream.");
                    var prior=store.List().Single(s=>s.Identity.StreamId==item.StreamId);
                    if(prior.Data.EnumerateObject().Any(p=>!data.ContainsKey(p.Name)))
                        throw new InvalidDataException("A full update removed fields; reset required.");
                }
                else active[item.StreamId]=item.InterfaceName;
            }
            // Sequence for validation is private to each synthetic stream.
            var seq=store.List().FirstOrDefault(s=>s.Identity.StreamId==item.StreamId)?.Sequence+1??1;
            var result=store.Apply(ToSourceEvent(item,"validation",seq));
            if(result.Outcome!="accepted")throw new InvalidDataException("Recording violates state contract: "+result.Outcome);
        }
    }

    public static IEnumerable<ScheduledEvent> Schedule(SessionRecording recording,string sessionId)
    {
        var sequence=new Dictionary<string,long>(StringComparer.Ordinal);
        foreach(var item in recording.Events)
        {
            var next=sequence.GetValueOrDefault(item.StreamId)+1;
            sequence[item.StreamId]=next;
            yield return new(item.OffsetMs,ToSourceEvent(item,sessionId,next));
        }
    }

    private static bool ValidStream(string? id)=>
        id is not null&&id.Length is >=2 and <=4&&id[0]=='w'&&
        int.TryParse(id.AsSpan(1),System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture,out var number)&&
        number is >=1 and <=MaxStreams&&id=="w"+number;

    private static SourceEvent ToSourceEvent(RecordingEvent item,string session,long sequence)
    {
        var payload=item.EventType=="close"
            ? new JsonObject()
            : new JsonObject
            {
                ["config"]=new JsonObject{["interface"]=item.InterfaceName,
                    ["window"]=new JsonObject{["key"]=item.StreamId}},
                ["data"]=JsonValues.Object(item.Data)
            };
        return new(ReplaySource,session,item.StreamId,sequence,item.EventType,JsonValues.Freeze(payload));
    }
}

/// <summary>Converts authorized state snapshots to a compact, bounded replay timeline.
/// Original client/session/window identifiers and shared state are not persisted.</summary>
public sealed class RecordingBuilder
{
    private sealed record StreamState(string Id,string InterfaceName,long Generation,JsonObject Data,bool Active);
    private readonly InterfaceRegistry registry;
    private readonly HashSet<string> allowed;
    private readonly Dictionary<StreamIdentity,StreamState> streams=new();
    private readonly List<RecordingEvent> events=new();
    private long offset;
    private int bytes=4096; // reserve header and framing space

    public RecordingBuilder(InterfaceRegistry registry,IEnumerable<string> interfaces)
    {
        this.registry=registry;allowed=interfaces.ToHashSet(StringComparer.Ordinal);
        if(allowed.Count is <1 or >128||allowed.Any(n=>string.IsNullOrWhiteSpace(n)||registry.Find(n) is null))
            throw new ArgumentException("Select registered interfaces explicitly.");
    }

    public void Observe(InterfaceSnapshot snapshot,long offsetMs)
    {
        if(offsetMs<offset||offsetMs>RecordingFormat.MaxDurationMs)
            throw new InvalidDataException("Recording timeline is out of range.");
        offset=offsetMs;
        streams.TryGetValue(snapshot.Identity,out var prior);
        var selected=allowed.Contains(snapshot.InterfaceName)&&snapshot.Status=="active"&&snapshot.DataUpdatedAt is not null;
        if(!selected)
        {
            if(prior is { Active:true })
            {
                Add(new(offset,prior.Id,prior.InterfaceName,"close",JsonValues.Freeze(new JsonObject())));
                streams[snapshot.Identity]=prior with { Active=false,Data=new JsonObject() };
            }
            return;
        }
        if(prior is null&&streams.Count>=RecordingFormat.MaxStreams)
            throw new InvalidDataException("Recording stream limit reached.");
        var definition=registry.Find(snapshot.InterfaceName)!;
        var source=JsonValues.Object(snapshot.Data);var data=new JsonObject();
        foreach(var field in definition.Fields)
            if(source.TryGetPropertyValue(field,out var value))data[field]=TguiProtocol.Sanitize(value);
        // No changes from heartbeat/config-only revisions. A reset is required after window reuse,
        // reactivation, or removal of any previously present top-level field.
        var id=prior?.Id??"w"+(streams.Count+1);
        var reset=prior is null||!prior.Active||prior.InterfaceName!=snapshot.InterfaceName||
            prior.Generation!=snapshot.Generation||prior.Data.Any(p=>!data.ContainsKey(p.Key));
        if(!reset&&JsonNode.DeepEquals(prior!.Data,data))return;
        Add(new(offset,id,snapshot.InterfaceName,reset?"reset":"update",JsonValues.Freeze(data)));
        streams[snapshot.Identity]=new(id,snapshot.InterfaceName,snapshot.Generation,data,true);
    }

    private void Add(RecordingEvent item)
    {
        var size=JsonSerializer.SerializeToUtf8Bytes(item,RecordingFormat.Options).Length+1;
        if(events.Count>=RecordingFormat.MaxEvents||(long)bytes+size>RecordingFormat.MaxBytes)
            throw new InvalidDataException("Recording limit reached; no incomplete recording will be saved.");
        events.Add(item);bytes+=size;
    }

    public SessionRecording Complete(long durationMs)
    {
        if(durationMs<offset||durationMs>RecordingFormat.MaxDurationMs)
            throw new InvalidDataException("Invalid recording duration.");
        var result=new SessionRecording(RecordingFormat.Version,allowed.Order(StringComparer.Ordinal).ToArray(),
            durationMs,events.ToArray());
        RecordingFormat.Validate(result,registry);
        return result;
    }
}
