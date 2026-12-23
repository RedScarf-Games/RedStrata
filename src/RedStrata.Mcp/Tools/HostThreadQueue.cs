using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace RedStrata.Mcp.Tools;

/// <summary>Queue of tool invocations that must run on the host's main thread. Drained by Pump.</summary>
internal sealed class HostThreadQueue
{
    private const int MaxPending = 256;

    private readonly ConcurrentQueue<HostWork> _queue = new();
    private int _count;

    private sealed record HostWork(Func<Task<McpToolResult>> Run, CancellationToken Cancel, TaskCompletionSource<McpToolResult> Completion);

    internal Task<McpToolResult> Enqueue(Func<Task<McpToolResult>> run, CancellationToken cancel)
    {
        if (Interlocked.Increment(ref _count) > MaxPending)
        {
            Interlocked.Decrement(ref _count);
            return Task.FromResult(McpToolResult.Error("Host thread queue is full; try again later."));
        }
        var completion = new TaskCompletionSource<McpToolResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        _queue.Enqueue(new HostWork(run, cancel, completion));
        return completion.Task;
    }

    internal int Pump(TimeSpan budget)
    {
        long start = Stopwatch.GetTimestamp();
        int ran = 0;
        while (Stopwatch.GetElapsedTime(start) < budget && _queue.TryDequeue(out HostWork? work))
        {
            Interlocked.Decrement(ref _count);
            Execute(work);
            ran++;
        }
        return ran;
    }

    private static void Execute(HostWork work)
    {
        if (work.Cancel.IsCancellationRequested)
        {
            work.Completion.TrySetCanceled(work.Cancel);
            return;
        }
        try
        {
            Task<McpToolResult> task = work.Run();
            _ = task.ContinueWith(static (done, state) => Forward(done, (TaskCompletionSource<McpToolResult>)state!),
                work.Completion, TaskContinuationOptions.ExecuteSynchronously);
        }
        catch (Exception ex)
        {
            work.Completion.TrySetException(ex);
        }
    }

    private static void Forward(Task<McpToolResult> done, TaskCompletionSource<McpToolResult> completion)
    {
        if (done.IsCanceled) completion.TrySetCanceled();
        else if (done.IsFaulted) completion.TrySetException(done.Exception!.InnerExceptions);
        else completion.TrySetResult(done.Result);
    }
}
