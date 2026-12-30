using System.IO;
using System.IO.Enumeration;
using System.Threading.Channels;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;

namespace NothingExplorer.IO;

/// <summary>
/// High-performance asynchronous directory enumerator built on FileSystemEnumerable and
/// System.Threading.Channels with immediate CancellationToken cancellation.
/// </summary>
public sealed class AsyncFileSystemEnumerator : IFileSystemEnumerator
{
    public ChannelReader<FileSystemItem> EnumerateDirectoryAsync(
        string directoryPath,
        bool includeHidden,
        CancellationToken cancellationToken)
    {
        var channel = Channel.CreateBounded<FileSystemItem>(new BoundedChannelOptions(512)
        {
            SingleWriter = true,
            SingleReader = true,
            FullMode = BoundedChannelFullMode.Wait
        });

        _ = Task.Run(async () =>
        {
            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    RecurseSubdirectories = false,
                    AttributesToSkip = includeHidden
                        ? FileAttributes.None
                        : FileAttributes.Hidden | FileAttributes.System
                };

                var enumerable = new FileSystemEnumerable<FileSystemItem>(
                    directoryPath,
                    (ref FileSystemEntry entry) =>
                    {
                        var fullPath = entry.ToFullPath();
                        var name = entry.FileName.ToString();
                        var isDir = entry.IsDirectory;
                        var ext = isDir ? string.Empty : Path.GetExtension(name);
                        var attrs = entry.Attributes;

                        return new FileSystemItem
                        {
                            FullPath = fullPath,
                            Name = name,
                            Extension = ext,
                            TypeDescription = BuildTypeDescription(isDir, ext),
                            IsDirectory = isDir,
                            IsHidden = (attrs & FileAttributes.Hidden) != 0,
                            IsSystem = (attrs & FileAttributes.System) != 0,
                            SizeBytes = isDir ? -1 : entry.Length,
                            LastWriteTime = entry.LastWriteTimeUtc.LocalDateTime,
                            CreationTime = entry.CreationTimeUtc.LocalDateTime,
                            Attributes = attrs
                        };
                    },
                    options);

                foreach (var item in enumerable)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await channel.Writer.WriteAsync(item, cancellationToken).ConfigureAwait(false);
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

    public Task<IReadOnlyList<DriveMetrics>> GetDrivesAsync(CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<DriveMetrics>>(() =>
        {
            var list = new List<DriveMetrics>();
            foreach (var drive in DriveInfo.GetDrives())
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    if (!drive.IsReady)
                    {
                        list.Add(new DriveMetrics
                        {
                            RootPath = drive.Name,
                            VolumeLabel = "Not Ready",
                            DriveFormat = "—",
                            DriveType = drive.DriveType,
                            TotalBytes = 0,
                            FreeBytes = 0,
                            IsReady = false
                        });
                        continue;
                    }

                    list.Add(new DriveMetrics
                    {
                        RootPath = drive.Name,
                        VolumeLabel = drive.VolumeLabel,
                        DriveFormat = drive.DriveFormat,
                        DriveType = drive.DriveType,
                        TotalBytes = drive.TotalSize,
                        FreeBytes = drive.AvailableFreeSpace,
                        IsReady = true
                    });
                }
                catch
                {
                    // Skip transient or inaccessible removable drives.
                }
            }

            return list;
        }, cancellationToken);
    }

    public Task<IReadOnlyList<FileSystemItem>> GetSubdirectoriesAsync(
        string directoryPath,
        bool includeHidden,
        CancellationToken cancellationToken)
    {
        return Task.Run<IReadOnlyList<FileSystemItem>>(() =>
        {
            var results = new List<FileSystemItem>();
            try
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    RecurseSubdirectories = false,
                    AttributesToSkip = includeHidden
                        ? FileAttributes.None
                        : FileAttributes.Hidden | FileAttributes.System
                };

                var enumerable = new FileSystemEnumerable<FileSystemItem>(
                    directoryPath,
                    (ref FileSystemEntry entry) => new FileSystemItem
                    {
                        FullPath = entry.ToFullPath(),
                        Name = entry.FileName.ToString(),
                        Extension = string.Empty,
                        TypeDescription = "Folder",
                        IsDirectory = true,
                        IsHidden = (entry.Attributes & FileAttributes.Hidden) != 0,
                        IsSystem = (entry.Attributes & FileAttributes.System) != 0,
                        SizeBytes = -1,
                        LastWriteTime = entry.LastWriteTimeUtc.LocalDateTime,
                        CreationTime = entry.CreationTimeUtc.LocalDateTime,
                        Attributes = entry.Attributes
                    },
                    options)
                {
                    ShouldIncludePredicate = (ref FileSystemEntry entry) => entry.IsDirectory
                };

                foreach (var item in enumerable)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    results.Add(item);
                }

                results.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
            }
            catch
            {
                // Access denied or removed media.
            }

            return results;
        }, cancellationToken);
    }

    private static string BuildTypeDescription(bool isDirectory, string ext)
    {
        if (isDirectory)
        {
            return "File folder";
        }

        if (string.IsNullOrEmpty(ext))
        {
            return "File";
        }

        return ext.ToLowerInvariant() switch
        {
            ".txt" => "Text Document",
            ".md" => "Markdown Document",
            ".pdf" => "PDF Document",
            ".cs" => "C# Source File",
            ".xaml" => "XAML Markup",
            ".json" => "JSON Data",
            ".xml" => "XML Document",
            ".png" => "PNG Image",
            ".jpg" or ".jpeg" => "JPEG Image",
            ".webp" => "WebP Image",
            ".svg" => "SVG Vector",
            ".mp4" or ".mkv" or ".mov" => "Video Clip",
            ".mp3" or ".wav" or ".flac" => "Audio File",
            ".zip" or ".7z" or ".rar" => "Compressed Archive",
            ".exe" => "Application",
            ".dll" => "Application Extension",
            ".lnk" => "Shortcut",
            ".ps1" => "PowerShell Script",
            ".bat" or ".cmd" => "Batch Script",
            _ => $"{ext.TrimStart('.').ToUpperInvariant()} File"
        };
    }
}
