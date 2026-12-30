using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using Vanara.PInvoke;

namespace NothingExplorer.Core.Services;

/// <summary>
/// Smart dynamic icon resolver for the Nothing OS vector icon system:
/// - Special Quick Access folders (Desktop, Downloads, Documents, Pictures, Music, Videos)
/// - State-aware empty vs non-empty folders (NothingEmptyFolderIcon vs NothingFolderIcon)
/// - Per-folder custom overrides via IThemeService
/// - System / ≥85% high-usage drives (NothingSystemDriveIcon) vs standard drives (NothingDriveIcon)
/// - Live Win32 SHQueryRecycleBin empty vs full canister icon
/// - Crisp vector fallback (NothingGenericFileIcon) for files without thumbnails
/// </summary>
public sealed class IconProviderService : IIconProviderService
{
    private readonly IThemeService _themeService;
    private readonly Dictionary<string, string> _specialFolderResourceMap;
    private readonly string _systemDriveRoot;

    public IconProviderService(IThemeService themeService)
    {
        _themeService = themeService;
        _systemDriveRoot = (Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\").TrimEnd('\\');

        _specialFolderResourceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        RegisterSpecialFolder(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "NothingDesktopFolderIcon");
        RegisterSpecialFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "NothingDownloadsFolderIcon");
        RegisterSpecialFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "NothingDocumentsFolderIcon");
        RegisterSpecialFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "NothingPicturesFolderIcon");
        RegisterSpecialFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "NothingMusicFolderIcon");
        RegisterSpecialFolder(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "NothingVideosFolderIcon");
    }

    public ImageSource GetFolderIcon(string? folderPath, bool? isEmptyOverride = null)
    {
        if (!string.IsNullOrWhiteSpace(folderPath))
        {
            // 1. Respect explicit per-folder user customization
            if (_themeService.GetFolderOverride(folderPath) is not null)
            {
                return _themeService.GetFolderIcon(folderPath);
            }

            // 2. Match Special Quick Access Folders
            var normalized = NormalizePath(folderPath);
            if (_specialFolderResourceMap.TryGetValue(normalized, out var specialKey))
            {
                return ResolveResource(specialKey);
            }

            // 3. State-aware empty vs non-empty folder
            if (isEmptyOverride == true)
            {
                return ResolveResource("NothingEmptyFolderIcon");
            }
        }

        return ResolveResource("NothingFolderIcon");
    }

    public ImageSource GetSpecialFolderIcon(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return ResolveResource("NothingFolderIcon");
        }

        if (folderPath.StartsWith("shell:RecycleBinFolder", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveResource("NothingRecycleBinEmptyIcon");
        }

        var normalized = NormalizePath(folderPath);
        if (_specialFolderResourceMap.TryGetValue(normalized, out var key))
        {
            return ResolveResource(key);
        }

        return ResolveResource("NothingFolderIcon");
    }

    public ImageSource GetDriveIcon(DriveMetrics drive)
    {
        var driveRoot = drive.RootPath.TrimEnd('\\');
        bool isSystemDrive = string.Equals(driveRoot, _systemDriveRoot, StringComparison.OrdinalIgnoreCase);

        return (isSystemDrive || drive.IsLowSpace)
            ? ResolveResource("NothingSystemDriveIcon")
            : ResolveResource("NothingDriveIcon");
    }

    public ImageSource GetBreadcrumbIcon(string? currentPath)
    {
        if (string.IsNullOrWhiteSpace(currentPath) ||
            string.Equals(currentPath, "This PC", StringComparison.OrdinalIgnoreCase))
        {
            return ResolveResource("NothingSystemDriveIcon");
        }

        var trimmed = currentPath.TrimEnd('\\');
        if (trimmed.Length == 2 && trimmed[1] == ':')
        {
            bool isSys = string.Equals(trimmed, _systemDriveRoot, StringComparison.OrdinalIgnoreCase);
            return ResolveResource(isSys ? "NothingSystemDriveIcon" : "NothingDriveIcon");
        }

        return GetFolderIcon(currentPath, isEmptyOverride: false);
    }

    public ImageSource GetGenericFileIcon() => ResolveResource("NothingGenericFileIcon");

    public ImageSource GetRecycleBinIcon(bool isFull)
        => ResolveResource(isFull ? "NothingRecycleBinFullIcon" : "NothingRecycleBinEmptyIcon");

    public Task<bool> IsDirectoryEmptyAsync(string folderPath, CancellationToken cancellationToken)
    {
        return Task.Run(() =>
        {
            if (cancellationToken.IsCancellationRequested || string.IsNullOrWhiteSpace(folderPath))
            {
                return false;
            }

            try
            {
                var opts = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    ReturnSpecialDirectories = false,
                    RecurseSubdirectories = false
                };

                return !Directory.EnumerateFileSystemEntries(folderPath, "*", opts).Any();
            }
            catch
            {
                return false;
            }
        }, cancellationToken);
    }

    public Task<(long ItemCount, ImageSource Icon)> QueryRecycleBinAsync()
    {
        return Task.Run(() =>
        {
            long count = 0;
            try
            {
                var info = new Shell32.SHQUERYRBINFO
                {
                    cbSize = (uint)Marshal.SizeOf<Shell32.SHQUERYRBINFO>()
                };

                if (Shell32.SHQueryRecycleBin(null, ref info).Succeeded)
                {
                    count = info.i64NumItems;
                }
            }
            catch
            {
                count = 0;
            }

            return (count, GetRecycleBinIcon(count > 0));
        });
    }

    private void RegisterSpecialFolder(string? path, string resourceKey)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _specialFolderResourceMap[NormalizePath(path)] = resourceKey;
        }
    }

    private static string NormalizePath(string path) => path.Trim().TrimEnd('\\', '/');

    private static ImageSource ResolveResource(string key)
    {
        if (Application.Current?.TryFindResource(key) is ImageSource img)
        {
            return img;
        }

        return new DrawingImage();
    }
}
