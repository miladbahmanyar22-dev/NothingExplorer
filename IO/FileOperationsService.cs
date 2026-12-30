using System.Collections.Specialized;
using System.IO;
using System.Windows;
using NothingExplorer.Core.Interfaces;

namespace NothingExplorer.IO;

/// <summary>
/// Handles OS-compatible Clipboard Cut/Copy/Paste (CF_HDROP + Preferred DropEffect),
/// New Folder creation, and item renaming.
/// </summary>
public sealed class FileOperationsService : IFileOperationsService
{
    private const string PreferredDropEffectFormat = "Preferred DropEffect";
    private const int DropEffectCopy = 1;
    private const int DropEffectMove = 2;

    public void CopyToClipboard(IReadOnlyList<string> paths, bool isCut)
    {
        if (paths.Count == 0)
        {
            return;
        }

        var fileList = new StringCollection();
        foreach (var path in paths)
        {
            fileList.Add(path);
        }

        var dataObject = new DataObject();
        dataObject.SetFileDropList(fileList);

        var dropEffect = new byte[] { (byte)(isCut ? DropEffectMove : DropEffectCopy), 0, 0, 0 };
        dataObject.SetData(PreferredDropEffectFormat, new MemoryStream(dropEffect));

        Clipboard.SetDataObject(dataObject, copy: true);
    }

    public bool CanPasteFromClipboard()
    {
        try
        {
            return Clipboard.ContainsFileDropList();
        }
        catch
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> PasteFromClipboardAsync(
        string destinationDirectory,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory) || !Directory.Exists(destinationDirectory))
        {
            return [];
        }

        StringCollection? dropList = null;
        bool isMove = false;

        Application.Current.Dispatcher.Invoke(() =>
        {
            if (!Clipboard.ContainsFileDropList())
            {
                return;
            }

            dropList = Clipboard.GetFileDropList();
            var data = Clipboard.GetDataObject();
            if (data?.GetData(PreferredDropEffectFormat) is MemoryStream ms && ms.Length >= 1)
            {
                var effect = ms.ToArray()[0];
                isMove = (effect & DropEffectMove) != 0;
            }
        });

        if (dropList is null || dropList.Count == 0)
        {
            return [];
        }

        var sources = new List<string>(dropList.Count);
        foreach (string? item in dropList)
        {
            if (!string.IsNullOrWhiteSpace(item))
            {
                sources.Add(item);
            }
        }

        var createdPaths = await TransferItemsAsync(sources, destinationDirectory, isMove, cancellationToken)
            .ConfigureAwait(false);

        if (isMove && createdPaths.Count > 0)
        {
            Application.Current.Dispatcher.Invoke(Clipboard.Clear);
        }

        return createdPaths;
    }

    public async Task<IReadOnlyList<string>> TransferItemsAsync(
        IReadOnlyList<string> sourcePaths,
        string destinationDirectory,
        bool isMove,
        CancellationToken cancellationToken)
    {
        if (sourcePaths.Count == 0 || string.IsNullOrWhiteSpace(destinationDirectory) || !Directory.Exists(destinationDirectory))
        {
            return [];
        }

        var createdPaths = new List<string>();

        await Task.Run(() =>
        {
            foreach (var source in sourcePaths)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var trimmedSource = source.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var name = Path.GetFileName(trimmedSource);
                if (string.IsNullOrEmpty(name))
                {
                    continue;
                }

                var isDir = Directory.Exists(source);
                var isFile = !isDir && File.Exists(source);
                if (!isDir && !isFile)
                {
                    continue;
                }

                // Prevent moving/copying a directory into itself or its own descendant.
                if (isDir && (string.Equals(trimmedSource, destinationDirectory.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase) ||
                    destinationDirectory.StartsWith(trimmedSource + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                // Skip no-op move into the exact same parent directory.
                if (isMove && string.Equals(
                    Path.GetDirectoryName(trimmedSource)?.TrimEnd('\\'),
                    destinationDirectory.TrimEnd('\\'),
                    StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                var targetPath = ResolveUniquePath(destinationDirectory, name, isDir);

                if (isMove)
                {
                    if (isDir)
                    {
                        MoveDirectory(source, targetPath);
                    }
                    else
                    {
                        File.Move(source, targetPath);
                    }
                }
                else
                {
                    if (isDir)
                    {
                        CopyDirectory(source, targetPath, cancellationToken);
                    }
                    else
                    {
                        File.Copy(source, targetPath);
                    }
                }

                createdPaths.Add(targetPath);
            }
        }, cancellationToken).ConfigureAwait(false);

        return createdPaths;
    }

    public Task<string> CreateNewFolderAsync(string parentDirectory, string baseName = "New folder")
    {
        return Task.Run(() =>
        {
            var candidate = Path.Combine(parentDirectory, baseName);
            int counter = 2;
            while (Directory.Exists(candidate) || File.Exists(candidate))
            {
                candidate = Path.Combine(parentDirectory, $"{baseName} ({counter})");
                counter++;
            }

            Directory.CreateDirectory(candidate);
            return candidate;
        });
    }

    public Task<string> RenameItemAsync(string fullPath, string newName)
    {
        return Task.Run(() =>
        {
            var sanitized = newName.Trim();
            if (string.IsNullOrWhiteSpace(sanitized) || sanitized.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                throw new ArgumentException("Invalid file or folder name.");
            }

            var parent = Path.GetDirectoryName(fullPath)
                ?? throw new InvalidOperationException("Cannot determine parent directory.");
            var targetPath = Path.Combine(parent, sanitized);

            if (string.Equals(fullPath, targetPath, StringComparison.Ordinal))
            {
                return fullPath;
            }

            if (Directory.Exists(fullPath))
            {
                // Handle case-only rename on NTFS via temporary intermediate name.
                if (string.Equals(fullPath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    var temp = Path.Combine(parent, $"__nothing_rename_{Guid.NewGuid():N}");
                    Directory.Move(fullPath, temp);
                    Directory.Move(temp, targetPath);
                }
                else
                {
                    Directory.Move(fullPath, targetPath);
                }
            }
            else if (File.Exists(fullPath))
            {
                if (string.Equals(fullPath, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    var temp = Path.Combine(parent, $"__nothing_rename_{Guid.NewGuid():N}");
                    File.Move(fullPath, temp);
                    File.Move(temp, targetPath);
                }
                else
                {
                    File.Move(fullPath, targetPath);
                }
            }
            else
            {
                throw new FileNotFoundException("Item no longer exists.", fullPath);
            }

            return targetPath;
        });
    }

    private static string ResolveUniquePath(string destinationDir, string name, bool isDir)
    {
        var candidate = Path.Combine(destinationDir, name);
        if (!File.Exists(candidate) && !Directory.Exists(candidate))
        {
            return candidate;
        }

        var stem = isDir ? name : Path.GetFileNameWithoutExtension(name);
        var ext = isDir ? string.Empty : Path.GetExtension(name);
        int index = 1;

        while (true)
        {
            var suffix = index == 1 ? " - Copy" : $" - Copy ({index})";
            candidate = Path.Combine(destinationDir, $"{stem}{suffix}{ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate))
            {
                return candidate;
            }

            index++;
        }
    }

    private static void MoveDirectory(string sourceDir, string targetDir)
    {
        var sourceRoot = Path.GetPathRoot(sourceDir);
        var targetRoot = Path.GetPathRoot(targetDir);

        if (string.Equals(sourceRoot, targetRoot, StringComparison.OrdinalIgnoreCase))
        {
            Directory.Move(sourceDir, targetDir);
        }
        else
        {
            CopyDirectory(sourceDir, targetDir, CancellationToken.None);
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    private static void CopyDirectory(string sourceDir, string targetDir, CancellationToken ct)
    {
        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var destFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Copy(file, destFile, overwrite: false);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            ct.ThrowIfCancellationRequested();
            var destSubDir = Path.Combine(targetDir, Path.GetFileName(dir));
            CopyDirectory(dir, destSubDir, ct);
        }
    }
}
