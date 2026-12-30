using System.IO;
using System.IO.Pipes;
using System.Text;

namespace NothingExplorer.Core.Services;

/// <summary>
/// Single-Instance Mutex + NamedPipe IPC service.
/// When Nothing Explorer is already running, launching NothingExplorer.exe [path]
/// forwards the path to the resident instance in &lt;15ms instead of cold-starting a second CLR process.
/// </summary>
public sealed class SingleInstanceService : IDisposable
{
    private const string MutexName = @"Local\NothingExplorer_SingleInstance_v1";
    private const string PipeName = "NothingExplorer_IPC_v1";

    private Mutex? _mutex;
    private CancellationTokenSource? _serverCts;

    public bool IsPrimaryInstance { get; private set; }
    public event EventHandler<string>? PathReceived;

    public bool TryAcquirePrimary()
    {
        _mutex = new Mutex(initiallyOwned: true, MutexName, out var createdNew);
        IsPrimaryInstance = createdNew;
        return createdNew;
    }

    public static bool TryForwardToPrimary(string? path)
    {
        try
        {
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(timeout: 800);
            var payload = Encoding.UTF8.GetBytes(path ?? string.Empty);
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void StartListening()
    {
        if (!IsPrimaryInstance || _serverCts is not null)
        {
            return;
        }

        _serverCts = new CancellationTokenSource();
        var ct = _serverCts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    await using var server = new NamedPipeServerStream(
                        PipeName,
                        PipeDirection.In,
                        NamedPipeServerStream.MaxAllowedServerInstances,
                        PipeTransmissionMode.Byte,
                        PipeOptions.Asynchronous);

                    await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                    using var reader = new StreamReader(server, Encoding.UTF8);
                    var received = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
                    PathReceived?.Invoke(this, received.Trim());
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch
                {
                    // Keep IPC listener resilient against transient pipe disconnects.
                }
            }
        }, ct);
    }

    public void Dispose()
    {
        _serverCts?.Cancel();
        _serverCts?.Dispose();
        _serverCts = null;

        if (_mutex is not null)
        {
            if (IsPrimaryInstance)
            {
                try { _mutex.ReleaseMutex(); } catch { }
            }

            _mutex.Dispose();
            _mutex = null;
        }
    }
}
