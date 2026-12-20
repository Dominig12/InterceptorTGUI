using System.Text.Json;

namespace Interceptor.Core.Actions;

/// <summary>Bounded, process-local command mailbox. A delivery is leased at most once;
/// lost replies are ambiguous, never automatically replayed to the game.</summary>
public sealed class ActionBroker(StateStore store,bool enabled,string captureSource,string sessionPrefix,
    IEnumerable<string> allowedInterfaces,TimeProvider? timeProvider=null)
{
    private readonly object gate=new();
    private readonly Dictionary<Guid,Entry> entries=new();
    private readonly Dictionary<StreamIdentity,Listener> listeners=new();
    private readonly HashSet<string> allowed=allowedInterfaces.ToHashSet(StringComparer.Ordinal);
    private readonly TimeProvider clock=timeProvider??TimeProvider.System;
    private static readonly TimeSpan Lifetime=TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ListenerLifetime=TimeSpan.FromSeconds(5);
    private static readonly TimeSpan Retention=TimeSpan.FromMinutes(5);
    private const int Capacity=4096, ListenerCapacity=128;

    private sealed record Listener(long Generation,DateTimeOffset At);
    private sealed class Entry(ActionRequest request,DateTimeOffset now)
    {
        public ActionRequest Request {get;}=request;
        public ActionReceipt Receipt {get;set;}=new(request.Id,"queued",null,now,now+Lifetime);
    }

    public bool Enabled=>enabled;
    private InterfaceSnapshot? Snapshot(StreamIdentity id)=>store.List().FirstOrDefault(s=>s.Identity==id);
    private bool Owned(StreamIdentity? id)=>id is not null&&id.SourceId==captureSource&&
        id.SessionId is {Length:>0 and <=160}&&id.SessionId.StartsWith(sessionPrefix,StringComparison.Ordinal)&&
        id.StreamId is {Length:>0 and <=160};
    private bool Eligible(InterfaceSnapshot? s)=>s is not null&&allowed.Contains(s.InterfaceName)&&
        Owned(s.Identity)&&ActionCatalog.Interactive(s)&&ActionCatalog.List().Any(d=>d.InterfaceName==s.InterfaceName);
    private static bool Pending(Entry entry)=>entry.Receipt.State is "queued" or "delivered";
    private TaskCompletionSource changed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private void Finish(Entry entry,string state,string? detail=null)
    {
        entry.Receipt=entry.Receipt with{State=state,Detail=detail};
        var prior=changed;
        changed=new(TaskCreationOptions.RunContinuationsAsynchronously);
        prior.TrySetResult();
    }

    /// <summary>Atomically observes a receipt and its next change signal. Periodic
    /// sweeping remains necessary for expiry and window invalidation.</summary>
    public (ActionReceipt? Receipt, Task Changed) Observe(Guid id)
    {
        lock(gate)
        {
            Sweep(clock.GetUtcNow());
            return (entries.TryGetValue(id,out var entry)?entry.Receipt:null,changed.Task);
        }
    }
    private void Sweep(DateTimeOffset now)
    {
        foreach(var id in listeners.Where(p=>now-p.Value.At>ListenerLifetime).Select(p=>p.Key).ToArray())
            listeners.Remove(id);
        foreach(var entry in entries.Values.Where(Pending))
        {
            var s=Snapshot(entry.Request.Identity);
            if(now>=entry.Receipt.ExpiresAt||!Eligible(s)||s!.Generation!=entry.Request.Generation)
                Finish(entry,entry.Receipt.State=="delivered"?"unknown":"expired",
                    "Window changed, disconnected or command deadline elapsed.");
        }
        foreach(var id in entries.Where(p=>!Pending(p.Value)&&now-p.Value.Receipt.CreatedAt>Retention).Select(p=>p.Key).ToArray())
            entries.Remove(id);
    }
    public ActionTarget[] Targets()
    {
        lock(gate)
        {
            if(!enabled)return [];
            Sweep(clock.GetUtcNow());
            // Enumerate a single coherent state snapshot; TGUI window keys can be
            // reused across sessions and are not unique action addresses.
            return store.List()
                .Where(s=>Eligible(s)&&listeners.TryGetValue(s.Identity,out var listener)&&s.Generation==listener.Generation)
                .Select(s=>new ActionTarget(s.Identity,s.Generation,s.InterfaceName,
                    s.WindowKey,ActionCatalog.List().Where(d=>d.InterfaceName==s.InterfaceName).Select(d=>d.Name).ToArray()))
                .OrderBy(t=>t.InterfaceName,StringComparer.Ordinal)
                .ThenBy(t=>t.WindowKey,StringComparer.Ordinal)
                .ThenBy(t=>t.Identity.SourceId,StringComparer.Ordinal)
                .ThenBy(t=>t.Identity.SessionId,StringComparer.Ordinal)
                .ThenBy(t=>t.Identity.StreamId,StringComparer.Ordinal)
                .ToArray();
        }
    }
    // Return a terminal rejection without storing malformed/unauthorized commands.
    public ActionReceipt Submit(ActionRequest request)
    {
        lock(gate)
        {
            var now=clock.GetUtcNow();
            Sweep(now);
            ActionReceipt Reject(string reason)=>new(request.Id,"rejected",reason,now,now);
            if(!enabled||request.Id==Guid.Empty||request.Generation<1||!Owned(request.Identity)||
                string.IsNullOrWhiteSpace(request.Action)||request.Action.Length>64||
                request.Parameters.ValueKind!=JsonValueKind.Object||request.Parameters.GetRawText().Length>512)
                return Reject("Invalid or disabled action request.");
            if(entries.TryGetValue(request.Id,out var prior))
            {
                return prior.Request.Identity==request.Identity&&prior.Request.Generation==request.Generation&&
                    prior.Request.Action==request.Action&&JsonElement.DeepEquals(prior.Request.Parameters,request.Parameters)
                    ?prior.Receipt:Reject("Request ID was already used with a different command.");
            }
            var s=Snapshot(request.Identity);
            if(!Eligible(s)||s!.Generation!=request.Generation||
                !listeners.TryGetValue(request.Identity,out var listener)||listener.Generation!=s.Generation)
                return Reject("No current interactive listener for this window generation.");
            var d=ActionCatalog.Find(s.InterfaceName,request.Action);
            if(d is null||!ActionCatalog.Available(s,d,request.Parameters))return Reject("Action or parameters unavailable.");
            if(entries.Count>=Capacity||entries.Values.Any(e=>Pending(e)&&e.Request.Identity==request.Identity))
                return Reject("Command mailbox busy.");
            var entry=new Entry(request with{Parameters=request.Parameters.Clone()},now);
            entries.Add(request.Id,entry);
            return entry.Receipt;
        }
    }
    public ActionReceipt? Get(Guid id)
    {
        lock(gate){Sweep(clock.GetUtcNow());return entries.TryGetValue(id,out var e)?e.Receipt:null;}
    }
    public ActionDelivery? Poll(ActionPoll poll)
    {
        lock(gate)
        {
            var now=clock.GetUtcNow();Sweep(now);
            var id=new StreamIdentity(captureSource,poll.SessionId,poll.StreamId);
            if(!enabled||!Owned(id))return null;
            var s=Snapshot(id);
            if(!Eligible(s)||s!.Sequence!=poll.Sequence||s.InterfaceName!=poll.InterfaceName||
                s.WindowKey!=poll.WindowKey)return null;
            if(!listeners.ContainsKey(id)&&listeners.Count>=ListenerCapacity)return null;
            listeners[id]=new(s.Generation,now);
            var entry=entries.Values.FirstOrDefault(e=>e.Receipt.State=="queued"&&e.Request.Identity==id);
            if(entry is null)return null;
            var d=ActionCatalog.Find(s.InterfaceName,entry.Request.Action);
            if(entry.Request.Generation!=s.Generation||d is null||!ActionCatalog.Available(s,d,entry.Request.Parameters))
            {Finish(entry,"rejected","Action is no longer available.");return null;}
            Finish(entry,"delivered");
            return new(entry.Request.Id,s.Generation,s.Sequence,s.InterfaceName,s.WindowKey,entry.Request.Action,entry.Request.Parameters,entry.Receipt.ExpiresAt);
        }
    }
    public bool Report(ActionReport report)
    {
        lock(gate)
        {
            Sweep(clock.GetUtcNow());
            if(!enabled||!entries.TryGetValue(report.Id,out var entry)||
                entry.Request.Identity!=new StreamIdentity(captureSource,report.SessionId,report.StreamId)||
                report.State is not ("dispatched" or "rejected" or "unknown"))return false;
            if(entry.Receipt.State==report.State)return true;
            if(entry.Receipt.State!="delivered")return false;
            Finish(entry,report.State,report.State=="dispatched"?
                "Local UI handler invoked; game-server acceptance is not confirmed.":report.State=="rejected"?report.Detail switch{
                    "capture_changed"=>"capture_changed", "control_unavailable"=>"control_unavailable",
                    "local_validation"=>"local_validation", _=>"Local UI rejected before dispatch."}:null);
            return true;
        }
    }
}

