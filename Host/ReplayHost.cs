using System.Diagnostics;
using Interceptor.Core;
using Interceptor.Core.Recording;

namespace Interceptor.Host;

public sealed record ReplayOptions(SessionRecording Recording,double Speed);
public sealed record ReplayStatus(string State,int Applied,int Total,double Speed,long OffsetMs);

public sealed class ReplayPlayback(ReplayOptions options,StateStore store,IHostApplicationLifetime lifetime,
    ILogger<ReplayPlayback> logger):BackgroundService
{
    private readonly object gate=new();
    private ReplayStatus status=new("waiting",0,options.Recording.Events.Length,options.Speed,0);
    public ReplayStatus Read(){lock(gate)return status;}
    private void Set(string state,int applied,long offset)
    {lock(gate)status=new(state,applied,options.Recording.Events.Length,options.Speed,offset);}

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var ready=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration=lifetime.ApplicationStarted.Register(()=>ready.TrySetResult());
        int count=0;long offset=0;
        try
        {
            await ready.Task.WaitAsync(stoppingToken);
            // Give local consumers a chance to subscribe; late consumers still receive a baseline.
            await Task.Delay(TimeSpan.FromSeconds(2),stoppingToken);
            Set("playing",0,0);
            var timer=Stopwatch.StartNew();
            var session=Guid.NewGuid().ToString("N");
            foreach(var scheduled in RecordingFormat.Schedule(options.Recording,session))
            {
                var due=TimeSpan.FromMilliseconds(scheduled.OffsetMs/options.Speed);
                var remaining=due-timer.Elapsed;
                if(remaining>TimeSpan.Zero)await Task.Delay(remaining,stoppingToken);
                stoppingToken.ThrowIfCancellationRequested();
                var result=store.Apply(scheduled.Event);
                if(result.Outcome!="accepted")throw new InvalidDataException("Replay reducer rejected a validated event.");
                count++;offset=scheduled.OffsetMs;Set("playing",count,offset);
            }
            var tail=TimeSpan.FromMilliseconds(options.Recording.DurationMs/options.Speed)-timer.Elapsed;
            if(tail>TimeSpan.Zero)await Task.Delay(tail,stoppingToken);
            Set("completed",count,options.Recording.DurationMs);
            // Keep the final state available for inspection until the replay host is stopped.
        }
        catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested)
        {Set("stopped",count,offset);}
        catch(Exception ex)
        {
            Set("failed",count,offset);
            logger.LogError("Replay stopped ({Type})",ex.GetType().Name);
        }
    }
}
