using System.Collections.Concurrent;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading.Channels;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;

namespace NothingExplorer.IO;

/// <summary>
/// Ultra-Fast Dual-Engine Search:
/// 1) Elevated NTFS Master File Table (MFT) scanner via 512 KB buffered FSCTL_ENUM_USN_DATA on NTFS.
/// 2) Barrier-free, zero-allocation ReadOnlySpan&lt;char&gt; parallel work-stealing indexer that prioritizes
///    user data drives/folders first and skips noisy OS internal directories ($Recycle.Bin, WinSxS, etc.).
/// </summary>
public sealed class DualEngineSearchService : IFastSearchService
{
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FSCTL_ENUM_USN_DATA = 0x000900B3;

    // Skipped only when scanning from a broad root (This PC or drive root) so targeted searches inside them still work.
    private static readonly HashSet<string> GlobalNoiseDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "$Recycle.Bin",
        "System Volume Information",
        "WinSxS",
        "SoftwareDistribution",
        "Installer",
        "servicing",
        "Package Cache",
        "node_modules",
        ".git",
        "Temp",
        "Cache",
        "Code Cache",
        "GPUCache"
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct MFT_ENUM_DATA_V0
    {
        public ulong StartFileReferenceNumber;
        public long LowUsn;
        public long HighUsn;
    }

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateFileW(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool DeviceIoControl(
        IntPtr hDevice,
        uint dwIoControlCode,
        ref MFT_ENUM_DATA_V0 lpInBuffer,
        int nInBufferSize,
        IntPtr lpOutBuffer,
        int nOutBufferSize,
        out uint lpBytesReturned,
        IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    public bool CanUseNtfsMft(string rootPath)
    {
        try
        {
            if (!IsRunningElevated())
            {
                return false;
            }

            if (string.Equals(rootPath, "This PC", StringComparison.OrdinalIgnoreCase))
            {
                return DriveInfo.GetDrives().Any(d =>
                    d.IsReady && string.Equals(d.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase));
            }

            var pathRoot = Path.GetPathRoot(rootPath);
            if (string.IsNullOrEmpty(pathRoot) || pathRoot.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }

            var drive = new DriveInfo(pathRoot);
            return drive.IsReady && string.Equals(drive.DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    public ChannelReader<FileSystemItem> SearchAsync(
        string rootPath,
        string query,
        bool includeHidden,
        out SearchEngineKind selectedEngine,
        CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<FileSystemItem>(new BoundedChannelOptions(1024)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait
        });

        var trimmedQuery = query.Trim();
        var useMft = CanUseNtfsMft(rootPath);
        selectedEngine = useMft ? SearchEngineKind.NtfsMft : SearchEngineKind.ParallelEnumerator;

        _ = Task.Run(async () =>
        {
            try
            {
                bool isThisPc = string.Equals(rootPath, "This PC", StringComparison.OrdinalIgnoreCase);
                bool isBroadRoot = isThisPc || rootPath.TrimEnd('\\').Length <= 2;

                if (isThisPc)
                {
                    var sysDrive = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');
                    var readyDrives = DriveInfo.GetDrives()
                        .Where(d => d.IsReady)
                        .Select(d => d.RootDirectory.FullName)
                        // Scan secondary/user data drives concurrently first, then OS drive
                        .OrderBy(r => string.Equals(r.TrimEnd('\\'), sysDrive, StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                        .ToList();

                    if (useMft)
                    {
                        var nonMftRoots = new List<string>();
                        foreach (var driveRoot in readyDrives)
                        {
                            cancellationToken.ThrowIfCancellationRequested();
                            var ok = CanUseNtfsMft(driveRoot) &&
                                     await SearchViaNtfsMftAsync(driveRoot, trimmedQuery, includeHidden, channel.Writer, cancellationToken).ConfigureAwait(false);
                            if (!ok)
                            {
                                nonMftRoots.Add(driveRoot);
                            }
                        }

                        if (nonMftRoots.Count > 0 && !cancellationToken.IsCancellationRequested)
                        {
                            await SearchViaParallelWorkersAsync(nonMftRoots, trimmedQuery, includeHidden, skipNoiseDirs: true, channel.Writer, cancellationToken).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        // Prioritize UserProfile folders first so personal files/folders appear almost instantaneously
                        var prioritizedRoots = new List<string>(readyDrives.Count + 1);
                        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                        if (!string.IsNullOrWhiteSpace(userProfile) && Directory.Exists(userProfile))
                        {
                            prioritizedRoots.Add(userProfile);
                        }

                        prioritizedRoots.AddRange(readyDrives);

                        await SearchViaParallelWorkersAsync(prioritizedRoots, trimmedQuery, includeHidden, skipNoiseDirs: true, channel.Writer, cancellationToken).ConfigureAwait(false);
                    }
                }
                else if (useMft)
                {
                    var mftSucceeded = await SearchViaNtfsMftAsync(
                        rootPath,
                        trimmedQuery,
                        includeHidden,
                        channel.Writer,
                        cancellationToken).ConfigureAwait(false);

                    if (!mftSucceeded && !cancellationToken.IsCancellationRequested)
                    {
                        await SearchViaParallelWorkersAsync(
                            [rootPath],
                            trimmedQuery,
                            includeHidden,
                            skipNoiseDirs: isBroadRoot,
                            channel.Writer,
                            cancellationToken).ConfigureAwait(false);
                    }
                }
                else
                {
                    await SearchViaParallelWorkersAsync(
                        [rootPath],
                        trimmedQuery,
                        includeHidden,
                        skipNoiseDirs: isBroadRoot,
                        channel.Writer,
                        cancellationToken).ConfigureAwait(false);
                }

                channel.Writer.TryComplete();
            }
            catch (OperationCanceledException)
            {
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
            }
        }, cancellationToken);

        return channel.Reader;
    }

    /// <summary>
    /// Barrier-free persistent worker pool with zero-allocation ReadOnlySpan&lt;char&gt; filename matching.
    /// Eliminates wave-sync stalls when one directory is large and avoids string allocations on non-matches.
    /// </summary>
    private static async Task SearchViaParallelWorkersAsync(
        IReadOnlyList<string> rootPaths,
        string query,
        bool includeHidden,
        bool skipNoiseDirs,
        ChannelWriter<FileSystemItem> writer,
        CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            ReturnSpecialDirectories = false,
            RecurseSubdirectories = false,
            AttributesToSkip = includeHidden
                ? FileAttributes.ReparsePoint
                : FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };

        var queue = new ConcurrentQueue<string>();
        var visitedDirs = new ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in rootPaths)
        {
            if (Directory.Exists(root) && visitedDirs.TryAdd(root.TrimEnd('\\'), 0))
            {
                queue.Enqueue(root);
            }
        }

        const int maxResults = 2500;
        int foundCount = 0;
        int activeWorkers = 0;
        int workerCount = Math.Clamp(Environment.ProcessorCount, 4, 12);

        var workers = new Task[workerCount];
        for (int i = 0; i < workerCount; i++)
        {
            workers[i] = Task.Run(async () =>
            {
                var spin = new SpinWait();

                while (!ct.IsCancellationRequested && Volatile.Read(ref foundCount) < maxResults)
                {
                    if (!queue.TryDequeue(out var currentDir))
                    {
                        if (Volatile.Read(ref activeWorkers) == 0 && queue.IsEmpty)
                        {
                            break;
                        }

                        spin.SpinOnce();
                        if (spin.Count > 12)
                        {
                            await Task.Delay(2, ct).ConfigureAwait(false);
                            spin.Reset();
                        }

                        continue;
                    }

                    spin.Reset();
                    Interlocked.Increment(ref activeWorkers);

                    try
                    {
                        List<FileSystemItem>? localMatches = null;

                        var enumerable = new FileSystemEnumerable<FileSystemItem?>(
                            currentDir,
                            (ref FileSystemEntry entry) =>
                            {
                                var nameSpan = entry.FileName;
                                bool isDir = entry.IsDirectory;

                                // Zero-allocation span check before allocating any string!
                                bool isMatch = nameSpan.Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase);

                                if (isDir)
                                {
                                    // Skip OS-internal/cache noise directories on broad scans
                                    if (!skipNoiseDirs || !IsNoiseDirectory(nameSpan))
                                    {
                                        var dirFullPath = entry.ToFullPath();
                                        if (visitedDirs.TryAdd(dirFullPath, 0))
                                        {
                                            queue.Enqueue(dirFullPath);
                                        }

                                        if (isMatch)
                                        {
                                            return CreateItem(dirFullPath, nameSpan.ToString(), isDir: true, ref entry);
                                        }
                                    }
                                    else if (isMatch)
                                    {
                                        return CreateItem(entry.ToFullPath(), nameSpan.ToString(), isDir: true, ref entry);
                                    }

                                    return null;
                                }

                                if (!isMatch)
                                {
                                    return null;
                                }

                                return CreateItem(entry.ToFullPath(), nameSpan.ToString(), isDir: false, ref entry);
                            },
                            options);

                        foreach (var match in enumerable)
                        {
                            if (ct.IsCancellationRequested || Volatile.Read(ref foundCount) >= maxResults)
                            {
                                break;
                            }

                            if (match is not null)
                            {
                                localMatches ??= [];
                                localMatches.Add(match);
                            }
                        }

                        if (localMatches is not null)
                        {
                            foreach (var match in localMatches)
                            {
                                if (Interlocked.Increment(ref foundCount) > maxResults)
                                {
                                    break;
                                }

                                await writer.WriteAsync(match, ct).ConfigureAwait(false);
                            }
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        break;
                    }
                    catch
                    {
                        // Ignore inaccessible folders or transient IO errors.
                    }
                    finally
                    {
                        Interlocked.Decrement(ref activeWorkers);
                    }
                }
            }, ct);
        }

        await Task.WhenAll(workers).ConfigureAwait(false);
    }

    private static bool IsNoiseDirectory(ReadOnlySpan<char> dirName)
    {
        // Fast length guard avoids ToString() for most folders
        if (dirName.Length > 28) return false;
        return GlobalNoiseDirectories.Contains(dirName.ToString());
    }

    private static FileSystemItem CreateItem(string fullPath, string name, bool isDir, ref FileSystemEntry entry)
    {
        var ext = isDir ? string.Empty : Path.GetExtension(name);
        return new FileSystemItem
        {
            FullPath = fullPath,
            Name = name,
            Extension = ext,
            TypeDescription = isDir ? "File folder" : (string.IsNullOrEmpty(ext) ? "File" : $"{ext.TrimStart('.').ToUpperInvariant()} File"),
            IsDirectory = isDir,
            IsHidden = (entry.Attributes & FileAttributes.Hidden) != 0,
            IsSystem = (entry.Attributes & FileAttributes.System) != 0,
            SizeBytes = isDir ? -1 : entry.Length,
            LastWriteTime = entry.LastWriteTimeUtc.LocalDateTime,
            CreationTime = entry.CreationTimeUtc.LocalDateTime,
            Attributes = entry.Attributes
        };
    }

    private static async Task<bool> SearchViaNtfsMftAsync(
        string rootPath,
        string query,
        bool includeHidden,
        ChannelWriter<FileSystemItem> writer,
        CancellationToken ct)
    {
        var driveRoot = Path.GetPathRoot(rootPath);
        if (string.IsNullOrEmpty(driveRoot))
        {
            return false;
        }

        var volumePath = $@"\\.\{driveRoot.TrimEnd('\\')}";
        var handle = CreateFileW(
            volumePath,
            GENERIC_READ,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);

        if (handle == IntPtr.Zero || handle == new IntPtr(-1))
        {
            return false;
        }

        // 512 KB kernel I/O buffer drastically reduces DeviceIoControl syscalls on large NTFS volumes.
        const int bufferSize = 512 * 1024;
        var outBuffer = Marshal.AllocHGlobal(bufferSize);

        try
        {
            var dirMap = new Dictionary<ulong, (ulong ParentFrn, string Name)>(65536);
            var candidateMatches = new List<(ulong ParentFrn, string Name, bool IsDir, FileAttributes Attrs)>(512);

            var enumData = new MFT_ENUM_DATA_V0
            {
                StartFileReferenceNumber = 0,
                LowUsn = 0,
                HighUsn = long.MaxValue
            };

            while (!ct.IsCancellationRequested)
            {
                if (!DeviceIoControl(
                    handle,
                    FSCTL_ENUM_USN_DATA,
                    ref enumData,
                    Marshal.SizeOf<MFT_ENUM_DATA_V0>(),
                    outBuffer,
                    bufferSize,
                    out var bytesReturned,
                    IntPtr.Zero))
                {
                    break;
                }

                if (bytesReturned <= 8)
                {
                    break;
                }

                enumData.StartFileReferenceNumber = (ulong)Marshal.ReadInt64(outBuffer, 0);

                int offset = 8;
                while (offset < bytesReturned)
                {
                    int recordLen = Marshal.ReadInt32(outBuffer, offset);
                    if (recordLen <= 0 || offset + recordLen > bytesReturned)
                    {
                        break;
                    }

                    ulong frn = (ulong)Marshal.ReadInt64(outBuffer, offset + 8);
                    ulong parentFrn = (ulong)Marshal.ReadInt64(outBuffer, offset + 16);
                    var attrs = (FileAttributes)Marshal.ReadInt32(outBuffer, offset + 52);
                    ushort nameLen = (ushort)Marshal.ReadInt16(outBuffer, offset + 56);
                    ushort nameOffset = (ushort)Marshal.ReadInt16(outBuffer, offset + 58);

                    var name = Marshal.PtrToStringUni(outBuffer + offset + nameOffset, nameLen / 2) ?? string.Empty;
                    bool isDir = (attrs & FileAttributes.Directory) != 0;

                    if (isDir)
                    {
                        dirMap[frn] = (parentFrn, name);
                    }

                    if ((includeHidden || (attrs & (FileAttributes.Hidden | FileAttributes.System)) == 0) &&
                        name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        candidateMatches.Add((parentFrn, name, isDir, attrs));
                    }

                    offset += recordLen;
                }
            }

            var normalizedRoot = rootPath.TrimEnd('\\') + "\\";
            int written = 0;

            foreach (var (parentFrn, name, isDir, attrs) in candidateMatches)
            {
                ct.ThrowIfCancellationRequested();
                if (written >= 2500) break;

                var fullPath = ResolveFullPath(driveRoot, dirMap, parentFrn, name);
                if (fullPath is null || !fullPath.StartsWith(normalizedRoot, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                long size = -1;
                DateTime lastWrite = DateTime.MinValue;
                DateTime created = DateTime.MinValue;

                try
                {
                    if (!isDir)
                    {
                        var fi = new FileInfo(fullPath);
                        if (!fi.Exists) continue;
                        size = fi.Length;
                        lastWrite = fi.LastWriteTime;
                        created = fi.CreationTime;
                    }
                    else
                    {
                        var di = new DirectoryInfo(fullPath);
                        if (!di.Exists) continue;
                        lastWrite = di.LastWriteTime;
                        created = di.CreationTime;
                    }
                }
                catch
                {
                    continue;
                }

                var ext = isDir ? string.Empty : Path.GetExtension(name);
                await writer.WriteAsync(new FileSystemItem
                {
                    FullPath = fullPath,
                    Name = name,
                    Extension = ext,
                    TypeDescription = isDir ? "File folder" : $"{ext.TrimStart('.').ToUpperInvariant()} File",
                    IsDirectory = isDir,
                    IsHidden = (attrs & FileAttributes.Hidden) != 0,
                    IsSystem = (attrs & FileAttributes.System) != 0,
                    SizeBytes = size,
                    LastWriteTime = lastWrite,
                    CreationTime = created,
                    Attributes = attrs
                }, ct).ConfigureAwait(false);

                written++;
            }

            return true;
        }
        finally
        {
            Marshal.FreeHGlobal(outBuffer);
            CloseHandle(handle);
        }
    }

    private static string? ResolveFullPath(
        string driveRoot,
        Dictionary<ulong, (ulong ParentFrn, string Name)> dirMap,
        ulong parentFrn,
        string leafName)
    {
        var segments = new Stack<string>();
        segments.Push(leafName);

        var current = parentFrn;
        int guard = 0;

        while (dirMap.TryGetValue(current, out var entry) && guard++ < 128)
        {
            segments.Push(entry.Name);
            if (entry.ParentFrn == current)
            {
                break;
            }

            current = entry.ParentFrn;
        }

        return Path.Combine(driveRoot, Path.Combine(segments.ToArray()));
    }

    private static bool IsRunningElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var principal = new WindowsPrincipal(identity);
        return principal.IsInRole(WindowsBuiltInRole.Administrator);
    }
}
