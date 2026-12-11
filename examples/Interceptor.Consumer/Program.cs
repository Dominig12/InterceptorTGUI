using Interceptor.Sdk;

var key=Environment.GetEnvironmentVariable("Interceptor__ReadKey");
if(string.IsNullOrWhiteSpace(key))
{
    Console.Error.WriteLine("Set Interceptor__ReadKey.");
    return 2;
}
var address=new Uri(args.Length>0?args[0]:"http://127.0.0.1:5001");
if(!address.IsLoopback||address.Scheme!="http"||address.UserInfo.Length!=0||address.AbsolutePath!="/")
    throw new ArgumentException("Use a local service URI.");
using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false};
using var http=new HttpClient(handler){BaseAddress=address,Timeout=Timeout.InfiniteTimeSpan};
var client=new InterceptorClient(http,key);
using var shutdown=new CancellationTokenSource();
Console.CancelKeyPress+=(_,e)=>{e.Cancel=true;shutdown.Cancel();};
try
{
    await foreach(var view in client.WatchDatasetCacheAsync(DatasetKeys.Gps,shutdown.Token))
    {
        if(!view.IsSynchronized){Console.WriteLine("Synchronizing / disconnected");continue;}
        Console.WriteLine($"Revision {view.Revision}, {view.Records.Count} instances");
        foreach(var record in view.Records)
        {
            var position=record.Value.Position;
            Console.WriteLine(position is null?"Position unavailable":$"Position: {position.X}, {position.Y}, {position.Z}");
        }
    }
}
catch(OperationCanceledException) when(shutdown.IsCancellationRequested){}
return 0;
