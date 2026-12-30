using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Threading.Channels;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.IO;

public sealed partial class TransferJobViewModel : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _pauseGate = new(initialState: true);

    public Guid Id { get; } = Guid.NewGuid();
    public IReadOnlyList<string> SourcePaths { get; }
    public string DestinationDirectory { get; }
    public bool IsMove { get; }
    public bool VerifySha256 { get; }
    public TransferConflictPolicy ConflictPolicy { get; }
    public Func<Task>? OnCompletedCallback { get; }

    public CancellationToken CancellationToken => _cts.Token;
    public string OperationLabel => IsMove ? "MOVE" : "COPY";
    public string SummaryTitle => $"{OperationLabel} {SourcePaths.Count} ITEM(S) → {(Path.GetFileName(DestinationDirectory.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : DestinationDirectory)}";

    [ObservableProperty]
    private TransferJobStatus _status = TransferJobStatus.Queued;

    [ObservableProperty]
    private string _currentFileName = "Waiting in queue...";

    [ObservableProperty]
    private long _totalBytes;

    [ObservableProperty]
    private long _transferredBytes;

    [ObservableProperty]
    private double _progressPercent;

    [ObservableProperty]
    private string _speedTelemetry = "0 MB/s";

    [ObservableProperty]
    private string _hashTelemetry = string.Empty;

    [ObservableProperty]
    private bool _isPaused;

    public bool IsActive => Status is TransferJobStatus.Queued or TransferJobStatus.Running or TransferJobStatus.Paused or TransferJobStatus.VerifyingHash;

    public string ProgressTelemetry => TotalBytes > 0
        ? $"{FormattingHelper.FormatBytes(TransferredBytes)} / {FormattingHelper.FormatBytes(TotalBytes)}  ·  {SpeedTelemetry}"
        : $"{FormattingHelper.FormatBytes(TransferredBytes)}  ·  {SpeedTelemetry}";

    public TransferJobViewModel(
        IReadOnlyList<string> sourcePaths,
        string destinationDirectory,
        bool isMove,
        bool verifySha256,
        TransferConflictPolicy conflictPolicy,
        Func<Task>? onCompletedCallback)
    {
        SourcePaths = sourcePaths;
        DestinationDirectory = destinationDirectory;
        IsMove = isMove;
        VerifySha256 = verifySha256;
        ConflictPolicy = conflictPolicy;
        OnCompletedCallback = onCompletedCallback;
    }

    partial void OnStatusChanged(TransferJobStatus value) => OnPropertyChanged(nameof(IsActive));
    partial void OnTransferredBytesChanged(long value) => OnPropertyChanged(nameof(ProgressTelemetry));
    partial void OnTotalBytesChanged(long value) => OnPropertyChanged(nameof(ProgressTelemetry));
    partial void OnSpeedTelemetryChanged(string value) => OnPropertyChanged(nameof(ProgressTelemetry));

    public void WaitIfPaused()
    {
        _pauseGate.Wait(_cts.Token);
    }

    [RelayCommand]
    public void TogglePause()
    {
        if (!IsActive) return;

        if (IsPaused)
        {
            IsPaused = false;
            Status = TransferJobStatus.Running;
            _pauseGate.Set();
        }
        else
        {
            IsPaused = true;
            Status = TransferJobStatus.Paused;
            SpeedTelemetry = "PAUSED";
            _pauseGate.Reset();
        }
    }

    [RelayCommand]
    public void Cancel()
    {
        _pauseGate.Set();
        _cts.Cancel();
        Status = TransferJobStatus.Cancelled;
        SpeedTelemetry = "CANCELLED";
    }
}

/// <summary>
/// Non-blocking Copy/Move Transfer Manager backed by System.Threading.Channels.
/// Features chunked async I/O, Pause/Resume, live throughput telemetry, conflict resolution,
/// and optional SHA-256 post-transfer integrity verification.
/// </summary>
public sealed partial class TransferQueueService : ObservableObject, IDisposable
{
    private const int CopyBufferSize = 256 * 1024;
    private readonly Channel<TransferJobViewModel> _queue;
    private readonly CancellationTokenSource _shutdownCts = new();
    private readonly ISettingsService _settingsService;

    public ObservableCollection<TransferJobViewModel> Jobs { get; } = [];

    [ObservableProperty]
    private bool _isDrawerOpen;

    [ObservableProperty]
    private bool _verifySha256;

    [ObservableProperty]
    private TransferConflictPolicy _conflictPolicy = TransferConflictPolicy.AutoRename;

    [ObservableProperty]
    private int _activeJobCount;

    public TransferQueueService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        _verifySha256 = settingsService.Current.VerifyTransferSha256;

        _queue = Channel.CreateUnbounded<TransferJobViewModel>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = false
        });

        _ = Task.Run(() => ProcessQueueAsync(_shutdownCts.Token));
    }

    partial void OnVerifySha256Changed(bool value)
    {
        _settingsService.Current.VerifyTransferSha256 = value;
        _settingsService.Save();
    }

    public TransferJobViewModel EnqueueTransfer(
        IReadOnlyList<string> sourcePaths,
        string destinationDirectory,
        bool isMove,
        Func<Task>? onCompletedCallback = null)
    {
        var job = new TransferJobViewModel(
            sourcePaths,
            destinationDirectory,
            isMove,
            VerifySha256,
            ConflictPolicy,
            onCompletedCallback);

        RunOnUi(() =>
        {
            Jobs.Insert(0, job);
            ActiveJobCount = Jobs.Count(j => j.IsActive);
            IsDrawerOpen = true;
        });

        _queue.Writer.TryWrite(job);
        return job;
    }

    [RelayCommand]
    private void ToggleDrawer() => IsDrawerOpen = !IsDrawerOpen;

    [RelayCommand]
    private void ClearCompleted()
    {
        for (int i = Jobs.Count - 1; i >= 0; i--)
        {
            if (!Jobs[i].IsActive)
            {
                Jobs.RemoveAt(i);
            }
        }
    }

    private async Task ProcessQueueAsync(CancellationToken shutdownToken)
    {
        try
        {
            await foreach (var job in _queue.Reader.ReadAllAsync(shutdownToken).ConfigureAwait(false))
            {
                if (job.CancellationToken.IsCancellationRequested)
                {
                    UpdateActiveCount();
                    continue;
                }

                await ExecuteJobAsync(job, shutdownToken).ConfigureAwait(false);
                UpdateActiveCount();
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
    }

    private async Task ExecuteJobAsync(TransferJobViewModel job, CancellationToken shutdownToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, job.CancellationToken);
        var ct = linked.Token;

        try
        {
            RunOnUi(() => job.Status = TransferJobStatus.Running);

            var filePairs = BuildTransferPlan(job, ct, out var totalBytes);
            RunOnUi(() => job.TotalBytes = totalBytes);

            long copiedTotal = 0;
            bool hashMismatchDetected = false;
            var sw = Stopwatch.StartNew();
            var lastUiTick = Stopwatch.StartNew();
            var buffer = new byte[CopyBufferSize];

            foreach (var (sourceFile, destFile, isDirOnly) in filePairs)
            {
                ct.ThrowIfCancellationRequested();
                job.WaitIfPaused();

                if (isDirOnly)
                {
                    Directory.CreateDirectory(destFile);
                    continue;
                }

                var destDir = Path.GetDirectoryName(destFile);
                if (!string.IsNullOrEmpty(destDir))
                {
                    Directory.CreateDirectory(destDir);
                }

                var resolvedDest = ApplyConflictPolicy(destFile, job.ConflictPolicy);
                if (resolvedDest is null)
                {
                    // Skip policy
                    continue;
                }

                var displayName = Path.GetFileName(sourceFile);
                RunOnUi(() => job.CurrentFileName = displayName);

                // Fast same-volume rename for Move when SHA-256 verification is off
                if (job.IsMove && !job.VerifySha256 &&
                    string.Equals(Path.GetPathRoot(sourceFile), Path.GetPathRoot(resolvedDest), StringComparison.OrdinalIgnoreCase))
                {
                    var len = new FileInfo(sourceFile).Length;
                    File.Move(sourceFile, resolvedDest, overwrite: job.ConflictPolicy == TransferConflictPolicy.Overwrite);
                    copiedTotal += len;
                    UpdateJobProgress(job, copiedTotal, totalBytes, sw.Elapsed.TotalSeconds);
                    continue;
                }

                await using (var srcStream = new FileStream(sourceFile, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true))
                await using (var dstStream = new FileStream(resolvedDest, FileMode.Create, FileAccess.Write, FileShare.None, CopyBufferSize, useAsync: true))
                {
                    int bytesRead;
                    while ((bytesRead = await srcStream.ReadAsync(buffer.AsMemory(0, buffer.Length), ct).ConfigureAwait(false)) > 0)
                    {
                        job.WaitIfPaused();
                        await dstStream.WriteAsync(buffer.AsMemory(0, bytesRead), ct).ConfigureAwait(false);
                        copiedTotal += bytesRead;

                        if (lastUiTick.ElapsedMilliseconds >= 80)
                        {
                            UpdateJobProgress(job, copiedTotal, totalBytes, sw.Elapsed.TotalSeconds);
                            lastUiTick.Restart();
                        }
                    }
                }

                if (job.VerifySha256)
                {
                    RunOnUi(() =>
                    {
                        job.Status = TransferJobStatus.VerifyingHash;
                        job.HashTelemetry = $"VERIFYING SHA-256: {displayName}";
                    });

                    var srcHash = await ComputeSha256Async(sourceFile, ct).ConfigureAwait(false);
                    var dstHash = await ComputeSha256Async(resolvedDest, ct).ConfigureAwait(false);

                    if (!srcHash.SequenceEqual(dstHash))
                    {
                        hashMismatchDetected = true;
                        RunOnUi(() => job.HashTelemetry = $"HASH MISMATCH: {displayName}");
                    }
                    else
                    {
                        RunOnUi(() => job.HashTelemetry = $"SHA-256 VERIFIED ({Convert.ToHexString(dstHash)[..12]}...)");
                    }

                    RunOnUi(() => job.Status = TransferJobStatus.Running);
                }

                if (job.IsMove && !hashMismatchDetected)
                {
                    File.Delete(sourceFile);
                }
            }

            // Clean up moved source directories if all files succeeded
            if (job.IsMove && !hashMismatchDetected)
            {
                foreach (var src in job.SourcePaths)
                {
                    if (Directory.Exists(src))
                    {
                        try { Directory.Delete(src, recursive: true); } catch { }
                    }
                }
            }

            UpdateJobProgress(job, totalBytes > 0 ? totalBytes : copiedTotal, totalBytes, sw.Elapsed.TotalSeconds);
            RunOnUi(() =>
            {
                job.Status = hashMismatchDetected ? TransferJobStatus.CompletedHashMismatch : TransferJobStatus.Completed;
                job.ProgressPercent = 100;
                job.CurrentFileName = hashMismatchDetected ? "Completed with SHA-256 warning" : "Transfer complete";
                job.SpeedTelemetry = "DONE";
            });

            if (job.OnCompletedCallback is not null)
            {
                await job.OnCompletedCallback().ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            RunOnUi(() =>
            {
                job.Status = TransferJobStatus.Cancelled;
                job.CurrentFileName = "Transfer cancelled";
            });
        }
        catch (Exception ex)
        {
            RunOnUi(() =>
            {
                job.Status = TransferJobStatus.Failed;
                job.CurrentFileName = ex.Message;
                job.SpeedTelemetry = "ERROR";
            });
        }
    }

    private static List<(string Source, string Dest, bool IsDirOnly)> BuildTransferPlan(
        TransferJobViewModel job,
        CancellationToken ct,
        out long totalBytes)
    {
        var plan = new List<(string Source, string Dest, bool IsDirOnly)>();
        long bytes = 0;

        foreach (var rawSource in job.SourcePaths)
        {
            ct.ThrowIfCancellationRequested();
            var source = rawSource.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(source);
            if (string.IsNullOrEmpty(name)) continue;

            if (File.Exists(source))
            {
                var dest = Path.Combine(job.DestinationDirectory, name);
                if (job.IsMove && string.Equals(source, dest, StringComparison.OrdinalIgnoreCase)) continue;
                bytes += new FileInfo(source).Length;
                plan.Add((source, dest, false));
            }
            else if (Directory.Exists(source))
            {
                if (string.Equals(source, job.DestinationDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                    job.DestinationDirectory.StartsWith(source + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var targetRoot = Path.Combine(job.DestinationDirectory, name);
                if (job.ConflictPolicy == TransferConflictPolicy.AutoRename && Directory.Exists(targetRoot))
                {
                    targetRoot = ResolveUniqueDirectory(job.DestinationDirectory, name);
                }

                plan.Add((source, targetRoot, true));

                var opts = new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true };
                foreach (var entry in Directory.EnumerateFileSystemEntries(source, "*", opts))
                {
                    ct.ThrowIfCancellationRequested();
                    var relative = Path.GetRelativePath(source, entry);
                    var dest = Path.Combine(targetRoot, relative);
                    if (Directory.Exists(entry))
                    {
                        plan.Add((entry, dest, true));
                    }
                    else
                    {
                        try { bytes += new FileInfo(entry).Length; } catch { }
                        plan.Add((entry, dest, false));
                    }
                }
            }
        }

        totalBytes = bytes;
        return plan;
    }

    private static string? ApplyConflictPolicy(string destFile, TransferConflictPolicy policy)
    {
        if (!File.Exists(destFile)) return destFile;

        return policy switch
        {
            TransferConflictPolicy.Skip => null,
            TransferConflictPolicy.Overwrite => destFile,
            _ => ResolveUniqueFile(destFile)
        };
    }

    private static string ResolveUniqueFile(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        int i = 1;
        while (true)
        {
            var suffix = i == 1 ? " - Copy" : $" - Copy ({i})";
            var candidate = Path.Combine(dir, $"{stem}{suffix}{ext}");
            if (!File.Exists(candidate)) return candidate;
            i++;
        }
    }

    private static string ResolveUniqueDirectory(string parentDir, string name)
    {
        int i = 1;
        while (true)
        {
            var suffix = i == 1 ? " - Copy" : $" - Copy ({i})";
            var candidate = Path.Combine(parentDir, $"{name}{suffix}");
            if (!Directory.Exists(candidate)) return candidate;
            i++;
        }
    }

    private static async Task<byte[]> ComputeSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, CopyBufferSize, useAsync: true);
        return await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
    }

    private static void UpdateJobProgress(TransferJobViewModel job, long transferred, long total, double elapsedSeconds)
    {
        var mbPerSec = elapsedSeconds > 0.05 ? (transferred / (1024.0 * 1024.0)) / elapsedSeconds : 0;
        var pct = total > 0 ? Math.Clamp((double)transferred / total * 100.0, 0, 100) : 100;

        RunOnUi(() =>
        {
            job.TransferredBytes = transferred;
            job.ProgressPercent = pct;
            job.SpeedTelemetry = $"{mbPerSec:0.0} MB/s";
        });
    }

    private void UpdateActiveCount()
    {
        RunOnUi(() => ActiveJobCount = Jobs.Count(j => j.IsActive));
    }

    private static void RunOnUi(Action action)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            action();
        }
        else
        {
            dispatcher.InvokeAsync(action);
        }
    }

    public void Dispose()
    {
        _queue.Writer.TryComplete();
        _shutdownCts.Cancel();
        _shutdownCts.Dispose();
    }
}
