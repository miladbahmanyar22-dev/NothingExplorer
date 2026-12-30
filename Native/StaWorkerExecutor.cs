using System.Threading.Channels;

namespace NothingExplorer.Native;

/// <summary>
/// Dedicated Single-Threaded Apartment (STA) execution pool with timeout and exception isolation
/// for Windows Shell COM operations (IShellItemImageFactory, SHFileOperation, IContextMenu).
/// Prevents slow or buggy third-party shell extensions from hanging or crashing the UI process.
/// </summary>
public sealed class StaWorkerExecutor : IDisposable
{
    private readonly Channel<Func<Task>> _queue;
    private readonly Thread[] _workers;
    private readonly CancellationTokenSource _shutdownCts = new();
    private bool _disposed;

    public StaWorkerExecutor(int workerCount = 2, string threadPrefix = "NothingShellSTA")
    {
        _queue = Channel.CreateUnbounded<Func<Task>>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false
        });

        _workers = new Thread[Math.Max(1, workerCount)];
        for (int i = 0; i < _workers.Length; i++)
        {
            var index = i;
            var thread = new Thread(() => WorkerLoop(_shutdownCts.Token))
            {
                Name = $"{threadPrefix}-{index}",
                IsBackground = true
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            _workers[i] = thread;
        }
    }

    public async Task<T?> RunAsync<T>(
        Func<T> work,
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (_disposed || cancellationToken.IsCancellationRequested)
        {
            return default;
        }

        var tcs = new TaskCompletionSource<T?>(TaskCreationOptions.RunContinuationsAsynchronously);

        await _queue.Writer.WriteAsync(() =>
        {
            if (cancellationToken.IsCancellationRequested || tcs.Task.IsCompleted)
            {
                tcs.TrySetCanceled(cancellationToken);
                return Task.CompletedTask;
            }

            try
            {
                var result = work();
                tcs.TrySetResult(result);
            }
            catch (Exception)
            {
                // Isolate COM / third-party shell extension faults so the host stays alive.
                tcs.TrySetResult(default);
            }

            return Task.CompletedTask;
        }, cancellationToken).ConfigureAwait(false);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(timeout);

        try
        {
            return await tcs.Task.WaitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return default;
        }
    }

    private void WorkerLoop(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (_queue.Reader.WaitToReadAsync(ct).AsTask().GetAwaiter().GetResult())
                {
                    while (_queue.Reader.TryRead(out var item))
                    {
                        try
                        {
                            item().GetAwaiter().GetResult();
                        }
                        catch
                        {
                            // Never let an unhandled COM exception tear down the STA worker.
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _queue.Writer.TryComplete();
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
    }
}
