using Interceptor.Core;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;

namespace Interceptor.Host;

public sealed record IngestionDiagnostics(int Queued, int Capacity, long Submitted,
    long Completed, long Busy, long Faulted, double MeanProcessingMs,
    IReadOnlyDictionary<string, long> Outcomes);

public sealed class Ingestion(StateStore store, ILogger<Ingestion> logger) : BackgroundService
{
    private const int Capacity = 64;
    private sealed record Work(SourceEvent Event, TaskCompletionSource<ApplyResult> Completion);
    private readonly Channel<Work> queue = Channel.CreateBounded<Work>(
        new BoundedChannelOptions(Capacity) { FullMode = BoundedChannelFullMode.Wait, SingleReader = true });
    private readonly ConcurrentDictionary<string, long> outcomes = new(StringComparer.Ordinal);
    private long submitted, completed, busy, faulted, processingTicks;

    public IngestionDiagnostics Diagnostics()
    {
        var count = Interlocked.Read(ref completed);
        return new(queue.Reader.Count, Capacity, Interlocked.Read(ref submitted), count,
            Interlocked.Read(ref busy), Interlocked.Read(ref faulted),
            count == 0 ? 0 : Interlocked.Read(ref processingTicks) * 1000d / Stopwatch.Frequency / count,
            new Dictionary<string, long>(outcomes));
    }

    public async Task<ApplyResult> SubmitAsync(SourceEvent value, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Interlocked.Increment(ref submitted);
        var completion = new TaskCompletionSource<ApplyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!queue.Writer.TryWrite(new(value, completion)))
        {
            Interlocked.Increment(ref busy);
            return new("busy");
        }
        return await completion.Task.WaitAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var work in queue.Reader.ReadAllAsync(stoppingToken))
            {
                var started = Stopwatch.GetTimestamp();
                try
                {
                    var result = store.Apply(work.Event);
                    outcomes.AddOrUpdate(result.Outcome, 1, (_, value) => value + 1);
                    work.Completion.TrySetResult(result);
                }
                catch (Exception ex)
                {
                    Interlocked.Increment(ref faulted);
                    // Never log arbitrary payloads, identifiers, or exception messages.
                    logger.LogError("Ingestion processing failed ({Type})", ex.GetType().Name);
                    work.Completion.TrySetResult(new("internal_error"));
                }
                finally
                {
                    Interlocked.Add(ref processingTicks, Stopwatch.GetTimestamp() - started);
                    Interlocked.Increment(ref completed);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var work))
            {
                Interlocked.Increment(ref busy);
                work.Completion.TrySetResult(new("busy"));
            }
        }
    }
}
