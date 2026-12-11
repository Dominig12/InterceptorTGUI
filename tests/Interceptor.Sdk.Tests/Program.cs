using System.Net;
using System.Text;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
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
var family=DatasetKeys.Gps;
var dc=new DatasetCache<GpsReading>(family);
var reading=new GpsReading("test",null,new Coordinates(1,2,3),true,null,null,[new GpsSignal("a",null,null)]);
var record=new DatasetRecord<GpsReading>(family.Module,family.Name,1,id,1,3,DateTimeOffset.UtcNow,reading);
dc.Apply(new("reset",5));dc.Apply(new("snapshot",3,record));
Check(!dc.Read().IsSynchronized&&dc.Read().Records.Count==0,"dataset baseline hidden");
dc.Apply(new("ready",5));
Check(dc.Read().IsSynchronized&&dc.Read().Records.Count==1,"dataset baseline published");
reading.Signals![0]=new GpsSignal("mutated input",null,null);
dc.Read().Records[0].Value.Signals![0]=new GpsSignal("mutated output",null,null);
Check(dc.Read().Records[0].Value.Signals![0].Tag=="a","dataset cache isolates mutable DTOs");
dc.Apply(new("upsert",9,record with { Revision=9 }));
Check(dc.Read().Revision==9,"filtered revision gaps accepted");
dc.Apply(new("remove",12,Identity:id));
Check(dc.Read().Records.Count==0,"dataset removal");
try
{
    dc.Apply(new("upsert",11,record with { Revision=11 }));
    throw new Exception("Regressing revision accepted");
}
catch(InvalidDataException){}
Check(!dc.Read().IsSynchronized,"invalid dataset clears cache");
dc.Apply(new("reset",3));
try
{
    dc.Apply(new("snapshot",3,record with { SchemaVersion=2 }));
    throw new Exception("Wrong schema accepted");
}
catch(InvalidDataException){}
Check(!dc.Read().IsSynchronized,"schema mismatch rejected");
using var datasetHandler=new DatasetDemoHandler(record);
using var datasetHttp=new HttpClient(datasetHandler){BaseAddress=new Uri("http://127.0.0.1:5000")};
var datasetClient=new InterceptorClient(datasetHttp,"read-test");
using var datasetCt=new CancellationTokenSource(TimeSpan.FromSeconds(5));
await using var dw=datasetClient.WatchDatasetCacheAsync(family,datasetCt.Token).GetAsyncEnumerator();
Check(await dw.MoveNextAsync()&&!dw.Current.IsSynchronized,"dataset watch reset");
Check(await dw.MoveNextAsync()&&dw.Current.IsSynchronized,"dataset watch ready");
Check(await dw.MoveNextAsync()&&!dw.Current.IsSynchronized,"dataset watch disconnect");
Check(await dw.MoveNextAsync()&&!dw.Current.IsSynchronized,"dataset watch reconnect reset");
Check(await dw.MoveNextAsync()&&dw.Current.IsSynchronized&&datasetHandler.Calls==2,"dataset watch resynchronized");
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

sealed class DatasetDemoHandler(DatasetRecord<GpsReading> snapshot):HttpMessageHandler
{
    public int Calls {get;private set;}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,CancellationToken ct)
    {
        if(request.RequestUri?.AbsolutePath!="/api/v1/datasets/navigation/gps/feed"||
            request.Headers.Authorization?.Parameter!="read-test")throw new Exception("Wrong dataset request");
        Calls++;
        var frames=new DatasetFeedFrame<GpsReading>[] {new("reset",5),new("snapshot",3,snapshot),new("ready",5)};
        var options=new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var body=string.Concat(frames.Select(x=>"data: "+JsonSerializer.Serialize(x,options)+"\n\n"));
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {Content=new StringContent(body,Encoding.UTF8,"text/event-stream")});
    }
}
