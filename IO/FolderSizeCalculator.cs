using System.IO;
using System.IO.Enumeration;
using System.Threading.Channels;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.IO;

/// <summary>
/// Asynchronous background folder size calculator backed by System.Threading.Channels
/// with immediate CancellationToken cancellation when navigating away.
/// </summary>
public sealed class FolderSizeCalculator : IFolderSizeCalculator, IDisposable
{
    private sealed record FolderSizeRequest(string Path, Action<long> Callback, CancellationToken Token);

    private readonly Channel<FolderSizeRequest> _channel;
    private readonly CancellationTokenSource _shutdownCts = new();

    public FolderSizeCalculator()
    {
        _channel = Channel.CreateUnbounded<FolderSizeRequest>(new UnboundedChannelOptions
        {
            SingleReader = false,
            SingleWriter = false
        });

        // Two lightweight background workers keep disk I/O responsive without thrashing.
        for (int i = 0; i < 2; i++)
        {
            _ = Task.Run(() => WorkerLoopAsync(_shutdownCts.Token));
        }
    }

    public void EnqueueFolder(string folderPath, Action<long> onSizeCalculated, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(folderPath) || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        _channel.Writer.TryWrite(new FolderSizeRequest(folderPath, onSizeCalculated, cancellationToken));
    }

    private async Task WorkerLoopAsync(CancellationToken shutdownToken)
    {
        try
        {
            await foreach (var request in _channel.Reader.ReadAllAsync(shutdownToken).ConfigureAwait(false))
            {
                if (request.Token.IsCancellationRequested)
                {
                    continue;
                }

                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, request.Token);
                    var size = ComputeDirectorySize(request.Path, linked.Token);
                    if (!linked.Token.IsCancellationRequested)
                    {
                        request.Callback(size);
                    }
                }
                catch (OperationCanceledException)
                {
                    // Navigation cancelled this calculation.
                }
                catch
                {
                    // Skip inaccessible folders cleanly.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private static long ComputeDirectorySize(string path, CancellationToken ct)
    {
        long total = 0;
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            ReturnSpecialDirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint
        };

        var enumerable = new FileSystemEnumerable<long>(
            path,
            (ref FileSystemEntry entry) => entry.IsDirectory ? 0L : entry.Length,
            options);

        foreach (var fileLen in enumerable)
        {
            ct.ThrowIfCancellationRequested();
            total += fileLen;
        }

        return total;
    }

    public void Dispose()
    {
        _channel.Writer.TryComplete();
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
    }
}
