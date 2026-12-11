using System.Net;
using System.Text;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Sdk;

static void Check(bool value, string label)
{
    if (!value) throw new Exception(label);
    Console.WriteLine("PASS " + label);
}
var empty = JsonSerializer.SerializeToElement(new {});
var id = new StreamIdentity("demo","session","stream");
var first = new InterfaceSnapshot(id,1,1,1,"Example","w","active",DateTimeOffset.UtcNow,
    null,empty,empty,empty);
var cache = new InterfaceCache();
cache.Apply(new("reset",1));
cache.Apply(new("snapshot",1,first));
Check(!cache.Read().IsSynchronized && cache.Read().Interfaces.Count == 0,"baseline hidden until ready");
cache.Apply(new("ready",1));
Check(cache.Read().IsSynchronized && cache.Read().Interfaces.Count == 1,"baseline visible atomically");
cache.Apply(new("change",2,first with { Revision = 2, Status = "closed" }));
Check(cache.Read().Interfaces.Count == 0,"closed removed");
try
{
    cache.Apply(new("change",4,first with { Revision = 4 }));
    throw new Exception("Gap accepted");
}
catch (InvalidDataException) { }
Check(!cache.Read().IsSynchronized,"gap invalidates view");
cache.Apply(new("reset",1)); cache.Apply(new("snapshot",1,first)); cache.Apply(new("ready",1));
cache.Apply(new("disconnected",0));
Check(!cache.Read().IsSynchronized && cache.Read().Interfaces.Count == 0,"disconnect invalidates view");

using var handler = new DemoHandler(first);
using var http = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:5000") };
var client = new InterceptorClient(http,"read-test");
using var ct = new CancellationTokenSource(TimeSpan.FromSeconds(5));
await using var watch = client.WatchAsync(ct.Token).GetAsyncEnumerator();
foreach (var expected in new[] {"reset","snapshot","ready","disconnected","reset","snapshot","ready"})
{
    Check(await watch.MoveNextAsync() && watch.Current.Kind == expected,"watch " + expected);
    cache.Apply(watch.Current);
}
Check(handler.Calls == 2 && cache.Read().IsSynchronized,"reconnect replaces baseline");
Console.WriteLine("SDK checks passed.");

sealed class DemoHandler(InterfaceSnapshot snapshot) : HttpMessageHandler
{
    public int Calls { get; private set; }
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri?.AbsolutePath != "/api/v1/state-feed" ||
            request.Headers.Authorization?.Parameter != "read-test") throw new Exception("Invalid request");
        Calls++;
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var frames = new StateFeedFrame[] { new("reset",1), new("snapshot",1,snapshot), new("ready",1) };
        var body = string.Concat(frames.Select(x => "data: " + JsonSerializer.Serialize(x,options) + "\n\n"));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        { Content = new StringContent(body,Encoding.UTF8,"text/event-stream") });
    }
}
