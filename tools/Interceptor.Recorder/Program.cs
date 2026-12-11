using System.Diagnostics;
using System.Globalization;
using Interceptor.Core;
using Interceptor.Core.Recording;
using Interceptor.Sdk;

// Explicitly selected, time-limited recording of a single authenticated connection.
try
{
    if(args.Length<3||!int.TryParse(args[1],NumberStyles.None,CultureInfo.InvariantCulture,out var seconds)||
        seconds is <1 or >3600)
        throw new ArgumentException("Usage: Interceptor.Recorder <new-file> <seconds 1..3600> <interface> [...]");
    var path=args[0];
    if(File.Exists(path))throw new IOException("Destination already exists.");
    var registry=BuiltInInterfaceCatalog.Create();
    var recording=new RecordingBuilder(registry,args.Skip(2));
    var key=Environment.GetEnvironmentVariable("Interceptor__ReadKey");
    if(string.IsNullOrWhiteSpace(key))throw new ArgumentException("Set Interceptor__ReadKey.");
    var url=new Uri(Environment.GetEnvironmentVariable("Interceptor__RecorderUrl")??"http://127.0.0.1:5000");
    if(!url.IsLoopback||url.Scheme!="http"||url.UserInfo.Length!=0||url.AbsolutePath!="/")
        throw new ArgumentException("Recorder requires a local HTTP service URI.");
    using var handler=new HttpClientHandler{AllowAutoRedirect=false,UseProxy=false};
    using var http=new HttpClient(handler){BaseAddress=url,Timeout=Timeout.InfiniteTimeSpan};
    var client=new InterceptorClient(http,key);
    var cache=new InterfaceCache();
    using var duration=new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
    using var interrupt=new CancellationTokenSource();
    ConsoleCancelEventHandler onCancel=(_,e)=>{e.Cancel=true;interrupt.Cancel();};
    Console.CancelKeyPress+=onCancel;
    using var linked=CancellationTokenSource.CreateLinkedTokenSource(duration.Token,interrupt.Token);
    var timer=Stopwatch.StartNew();
    long lastOffset=0;
    var ready=false;var reachedEnd=false;
    try
    {
        await foreach(var frame in client.ReadStateFeedAsync(linked.Token))
        {
            if(ready&&frame.Kind=="reset")throw new InvalidDataException("Unexpected new baseline.");
            cache.Apply(frame);
            if(frame.Kind=="ready")
            {
                foreach(var snapshot in cache.Read().Interfaces)
                    recording.Observe(snapshot,0);
                ready=true;
            }
            else if(frame.Kind=="change"&&frame.Snapshot is {} snapshot)
            {
                lastOffset=Math.Min(seconds*1000L,timer.ElapsedMilliseconds);
                recording.Observe(snapshot,lastOffset);
            }
        }
        reachedEnd=true;
    }
    catch(OperationCanceledException) when(duration.IsCancellationRequested&&!interrupt.IsCancellationRequested){}
    finally{Console.CancelKeyPress-=onCancel;}
    if(interrupt.IsCancellationRequested||!ready||reachedEnd||!duration.IsCancellationRequested)
        throw new InvalidDataException("Recording interrupted or baseline incomplete. No file saved.");
    var result=recording.Complete(seconds*1000L);
    RecordingFormat.SaveNew(path,result,registry);
    Console.WriteLine($"Saved {result.Events.Length} events ({result.DurationMs} ms). Treat the file as sensitive local data.");
    return 0;
}
catch(Exception ex) when(ex is IOException or InvalidDataException or UnauthorizedAccessException or
    ArgumentException or FormatException or System.Text.Json.JsonException or HttpRequestException or
    OperationCanceledException or InvalidOperationException)
{
    Console.Error.WriteLine("Recording failed: "+ex.GetType().Name+". No completed recording was produced.");
    return 2;
}
