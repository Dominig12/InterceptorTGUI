using System.Diagnostics;
using System.Text.Json;
using Interceptor.Core;
using Interceptor.Core.Datasets;
using Interceptor.Modules.BlueMoon;

const int streams=64;
var iterations=args.Length==0?20000:int.Parse(args[0]);
if(iterations<1000||iterations>1000000)throw new ArgumentOutOfRangeException(nameof(iterations));
var catalog=BlueMoonModules.Create();
var state=new StateStore(new TguiProtocol(),["Gps"]);
var datasets=new DatasetService(state,catalog.Registry,catalog.Normalizers());
var sequence=new long[streams];
var initial=JsonSerializer.SerializeToElement(new
{
    config=new { @interface="Gps",window=new { key="synthetic" } },
    data=new { tag="TEST",currentCoords="1, 2, 1",power=1,signals=Enumerable.Range(0,16).Select(i=>new {entrytag="S"+i,coords="2, 2, 1",degrees=0}).ToArray() }
});
var update=JsonSerializer.SerializeToElement(new {data=new {currentCoords="2, 2, 1"}});
var empty=JsonSerializer.SerializeToElement(new {});
void Apply(int index,string kind,JsonElement payload)
{
    var outcome=state.Apply(new("benchmark","synthetic","w"+index,++sequence[index],kind,payload));
    if(outcome.Outcome!="accepted")throw new InvalidOperationException(outcome.Outcome);
}
for(int i=0;i<streams;i++)Apply(i,"reset",initial);
for(int i=0;i<1000;i++)
{
    Apply(i%streams,"update",update);
    _=datasets.Read("navigation","gps");
}
GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();
long heapBefore=GC.GetTotalMemory(true);
long allocatedBefore=GC.GetTotalAllocatedBytes(true);
var samples=new long[iterations];
var timer=Stopwatch.StartNew();
for(int i=0;i<iterations;i++)
{
    long start=Stopwatch.GetTimestamp();
    Apply(i%streams,i%4==0?"heartbeat":"update",i%4==0?empty:update);
    samples[i]=Stopwatch.GetTimestamp()-start;
}
timer.Stop();
long allocated=GC.GetTotalAllocatedBytes(true)-allocatedBefore;
Array.Sort(samples);
double Percentile(double p)=>samples[(int)Math.Ceiling(samples.Length*p)-1]*1000d/Stopwatch.Frequency;
var ingestion=new
{
    events=iterations,streams,elapsedMs=timer.Elapsed.TotalMilliseconds,
    eventsPerSecond=iterations/timer.Elapsed.TotalSeconds,
    p50Ms=Percentile(.50),p95Ms=Percentile(.95),p99Ms=Percentile(.99),
    allocatedBytes=allocated,allocatedBytesPerEvent=(double)allocated/iterations
};
var reads=Stopwatch.StartNew();
int readCount=1000;
for(int i=0;i<readCount;i++)
    if(datasets.Read("navigation","gps").Length!=streams)throw new Exception("Missing normalized records");
reads.Stop();
long heapAfter=GC.GetTotalMemory(true);

// Stall a consumer deliberately. Its bounded channel must detach it, not stall the producer.
using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(10));
await using(var stalled=state.SubscribeFrames(timeout.Token).GetAsyncEnumerator())
{
    if(!await stalled.MoveNextAsync()||stalled.Current.Kind!="reset")throw new Exception("Baseline missing");
    for(int i=0;i<40;i++)Apply(0,"heartbeat",empty);
    if(state.Diagnostics().Subscribers!=0)throw new Exception("Slow subscriber was not detached");
    bool overflow=false;
    try{while(await stalled.MoveNextAsync()){}}
    catch(InvalidOperationException){overflow=true;}
    if(!overflow)throw new Exception("Overflow did not surface to consumer");
}
if(state.List().Length!=streams)throw new Exception("Stream count changed");
Console.WriteLine(JsonSerializer.Serialize(new
{
    workload="synthetic core reducer: 75% updates, 25% heartbeats",
    runtime=Environment.Version.ToString(),processors=Environment.ProcessorCount,
    ingestion,normalizedReads=new {count=readCount,elapsedMs=reads.Elapsed.TotalMilliseconds},
    managedHeapBytesBefore=heapBefore,managedHeapBytesAfter=heapAfter,
    slowSubscriberDetached=true
},new JsonSerializerOptions{WriteIndented=true}));
