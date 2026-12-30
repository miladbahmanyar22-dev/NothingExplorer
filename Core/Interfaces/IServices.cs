using System.Threading.Channels;
using System.Windows;
using System.Windows.Media.Imaging;
using NothingExplorer.Core.Models;

namespace NothingExplorer.Core.Interfaces;

public enum SearchEngineKind
{
    ParallelEnumerator,
    NtfsMft
}

public sealed record SearchProgress(SearchEngineKind Engine, int MatchCount, bool IsCompleted);

public interface IFileSystemEnumerator
{
    ChannelReader<FileSystemItem> EnumerateDirectoryAsync(
        string directoryPath,
        bool includeHidden,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<DriveMetrics>> GetDrivesAsync(CancellationToken cancellationToken);

    Task<IReadOnlyList<FileSystemItem>> GetSubdirectoriesAsync(
        string directoryPath,
        bool includeHidden,
        CancellationToken cancellationToken);
}

public interface IFastSearchService
{
    bool CanUseNtfsMft(string rootPath);

    ChannelReader<FileSystemItem> SearchAsync(
        string rootPath,
        string query,
        bool includeHidden,
        out SearchEngineKind selectedEngine,
        CancellationToken cancellationToken);
}

public interface IIconService
{
    Task<BitmapSource?> GetThumbnailOrIconAsync(
        string fullPath,
        bool isDirectory,
        int pixelSize,
        bool preferThumbnail,
        CancellationToken cancellationToken);

    void ClearCache();
}

public interface IShellContextMenuService
{
    Task<bool> ShowContextMenuAsync(
        IReadOnlyList<string> paths,
        Point screenPoint,
        IntPtr ownerHwnd,
        CancellationToken cancellationToken = default);
}

public interface IShellService
{
    bool IsVirtualOrUnsupportedNamespace(string path);
    bool TryOpenInNativeExplorer(string path);
    bool OpenItem(string fullPath);
    bool ShowPropertiesDialog(string fullPath, IntPtr ownerHwnd);
    Task<bool> DeleteItemsAsync(IReadOnlyList<string> paths, bool permanentDelete, IntPtr ownerHwnd);
}

public interface IFileOperationsService
{
    void CopyToClipboard(IReadOnlyList<string> paths, bool isCut);
    bool CanPasteFromClipboard();
    Task<IReadOnlyList<string>> PasteFromClipboardAsync(string destinationDirectory, CancellationToken cancellationToken);
    Task<IReadOnlyList<string>> TransferItemsAsync(IReadOnlyList<string> sourcePaths, string destinationDirectory, bool isMove, CancellationToken cancellationToken);
    Task<string> CreateNewFolderAsync(string parentDirectory, string baseName = "New folder");
    Task<string> RenameItemAsync(string fullPath, string newName);
}

public interface ISettingsService
{
    AppSettings Current { get; }
    void Load();
    void Save();
}

public interface IIconProviderService
{
    System.Windows.Media.ImageSource GetFolderIcon(string? folderPath, bool? isEmptyOverride = null);
    System.Windows.Media.ImageSource GetSpecialFolderIcon(string? folderPath);
    System.Windows.Media.ImageSource GetDriveIcon(DriveMetrics drive);
    System.Windows.Media.ImageSource GetBreadcrumbIcon(string? currentPath);
    System.Windows.Media.ImageSource GetGenericFileIcon();
    System.Windows.Media.ImageSource GetRecycleBinIcon(bool isFull);
    Task<bool> IsDirectoryEmptyAsync(string folderPath, CancellationToken cancellationToken);
    Task<(long ItemCount, System.Windows.Media.ImageSource Icon)> QueryRecycleBinAsync();
}

public interface IThemeService
{
    AppTheme CurrentTheme { get; }
    event EventHandler<AppTheme>? ThemeChanged;
    event EventHandler? PersonalizationChanged;
    void ApplyTheme(AppTheme theme);
    void ToggleTheme();
    void ApplyWindowTheme(Window window);
    void ApplyPersonalization();
    System.Windows.Media.DrawingImage GetFolderIcon(string? folderPath);
    FolderCustomization? GetFolderOverride(string? folderPath);
    void SetFolderOverride(string folderPath, FolderCustomization? customization);
}

public enum TransferConflictPolicy
{
    AutoRename,
    Overwrite,
    Skip
}

public enum TransferJobStatus
{
    Queued,
    Running,
    Paused,
    VerifyingHash,
    Completed,
    CompletedHashMismatch,
    Cancelled,
    Failed
}

public interface IFolderSizeCalculator
{
    void EnqueueFolder(string folderPath, Action<long> onSizeCalculated, CancellationToken cancellationToken);
}

public interface IDefaultFileManagerService : IDisposable
{
    bool IsRegisteredAsDefault { get; }
    bool IsWinEHookActive { get; }
    bool IsStartWithWindowsEnabled { get; }
    event EventHandler? WinEPressed;
    bool EnableAsDefaultFileManager();
    bool RestoreWindowsDefault();
    bool SetStartWithWindows(bool enable);
    void StartWinEHook();
    void StopWinEHook();
}
