using Interceptor.Core;
using System.Threading.Channels;

namespace Interceptor.Host;

public sealed class Ingestion(StateStore store) : BackgroundService
{
    private sealed record Work(SourceEvent Event, TaskCompletionSource<ApplyResult> Completion);
    private readonly Channel<Work> queue = Channel.CreateBounded<Work>(
        new BoundedChannelOptions(64) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });

    public async Task<ApplyResult> SubmitAsync(SourceEvent value, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<ApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(new(value, completion))) return new("busy");
        return await completion.Task.WaitAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in queue.Reader.ReadAllAsync(stoppingToken))
            {
                try { work.Completion.TrySetResult(store.Apply(work.Event)); }
                catch (Exception ex) { work.Completion.TrySetException(ex); }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var work)) work.Completion.TrySetResult(new("busy"));
        }
    }
}

