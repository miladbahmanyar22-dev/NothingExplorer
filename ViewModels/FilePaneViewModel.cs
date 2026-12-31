using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Cache;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using NothingExplorer.IO;
using NothingExplorer.Native;

namespace NothingExplorer.ViewModels;

/// <summary>
/// Independent file-browsing pane state (used for both Primary and Split-View Secondary panes).
/// Supports LRU-cached navigation, instant local filtering, Dual-Engine recursive search
/// (Parallel / NTFS MFT), OS Drag & Drop, and STA-isolated native shell context menus.
/// </summary>
public sealed partial class FilePaneViewModel : ObservableObject, IDisposable
{
    private readonly IFileSystemEnumerator _enumerator;
    private readonly IFastSearchService _searchService;
    private readonly IIconService _iconService;
    private readonly IIconProviderService _iconProvider;
    private readonly IShellService _shellService;
    private readonly IShellContextMenuService _contextMenuService;
    private readonly IFileOperationsService _fileOps;
    private readonly TransferQueueService _transferQueue;
    private readonly SystemTelemetryService _telemetryService;
    private readonly IFolderSizeCalculator _folderSizeCalculator;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private readonly LruCache<string, DirectorySnapshot> _snapshotCache;

    private readonly Stack<string> _backStack = new();
    private readonly Stack<string> _forwardStack = new();
    private List<FileItemViewModel> _allItems = [];
    private CancellationTokenSource? _navigationCts;
    private CancellationTokenSource? _searchCts;
    private FileSystemWatcher? _directoryWatcher;
    private CancellationTokenSource? _watcherDebounceCts;
    private CancellationTokenSource? _telemetryLoopCts;

    [ObservableProperty]
    private HardwareTelemetrySnapshot _hardwareTelemetry = new();

    public double CpuLoadRatio => Math.Clamp(HardwareTelemetry.CpuLoadPercent / 100.0, 0, 1);
    public string CpuLoadText => $"{Math.Round(HardwareTelemetry.CpuLoadPercent):0}%";
    public double RamLoadRatio => Math.Clamp(HardwareTelemetry.RamLoadPercent / 100.0, 0, 1);
    public string RamLoadText => $"{Math.Round(HardwareTelemetry.RamLoadPercent):0}%";
    public bool RamIsHigh => HardwareTelemetry.RamLoadPercent >= 85;
    public double GpuLoadRatio => Math.Clamp(HardwareTelemetry.GpuLoadPercent / 100.0, 0, 1);
    public string GpuLoadText => $"{Math.Round(HardwareTelemetry.GpuLoadPercent):0}%";

    partial void OnHardwareTelemetryChanged(HardwareTelemetrySnapshot value)
    {
        OnPropertyChanged(nameof(CpuLoadRatio));
        OnPropertyChanged(nameof(CpuLoadText));
        OnPropertyChanged(nameof(RamLoadRatio));
        OnPropertyChanged(nameof(RamLoadText));
        OnPropertyChanged(nameof(RamIsHigh));
        OnPropertyChanged(nameof(GpuLoadRatio));
        OnPropertyChanged(nameof(GpuLoadText));
    }

    public const string ThisPcPath = "This PC";

    public RangeObservableCollection<FileItemViewModel> Items { get; } = [];
    public RangeObservableCollection<BreadcrumbSegmentViewModel> Breadcrumbs { get; } = [];
    public ObservableCollection<QuickAccessPin> ThisPcFolders { get; } = [];
    public ObservableCollection<DriveCardViewModel> ThisPcDrives { get; } = [];
    public List<FileItemViewModel> SelectedItems { get; } = [];

    private sealed record CachedPaneView(
        List<FileItemViewModel> SortedItems,
        int FolderCount,
        int FileCount,
        long TotalFileBytes);

    private readonly LruCache<string, CachedPaneView> _viewCache = new(capacity: 32, comparer: StringComparer.OrdinalIgnoreCase);

    [ObservableProperty]
    private bool _isThisPcView;

    [ObservableProperty]
    private bool _isThisPcTelemetryExpanded = true;

    [ObservableProperty]
    private bool _isThisPcFoldersExpanded = true;

    [ObservableProperty]
    private string _machineTelemetry = $"{Environment.MachineName.ToUpperInvariant()} // THIS PC";

    [ObservableProperty]
    private string _systemStorageSummary = "SCANNING STORAGE...";

    [ObservableProperty]
    private double _systemStorageRatio;

    [ObservableProperty]
    private bool _systemStorageLow;

    public CancellationToken ActiveNavigationToken => _navigationCts?.Token ?? CancellationToken.None;
    public event EventHandler<string>? PathChanged;

    [ObservableProperty]
    private ImageSource? _breadcrumbIcon;

    [ObservableProperty]
    private string _currentPath = string.Empty;

    [ObservableProperty]
    private string _editablePath = string.Empty;

    [ObservableProperty]
    private bool _isEditingPath;

    [ObservableProperty]
    private bool _isFocusedPane;

    [ObservableProperty]
    private bool _isSplitMode;

    public bool ShowSplitFocusIndicator => IsSplitMode && IsFocusedPane;

    partial void OnIsFocusedPaneChanged(bool value) => OnPropertyChanged(nameof(ShowSplitFocusIndicator));
    partial void OnIsSplitModeChanged(bool value) => OnPropertyChanged(nameof(ShowSplitFocusIndicator));

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private bool _isSearching;

    public bool IsEmptyStateVisible => !IsThisPcView && !IsLoading && !IsSearching && Items.Count == 0;

    public string EmptyStateTitle => !string.IsNullOrWhiteSpace(SearchQuery)
        ? "NO MATCHING ITEMS"
        : "THIS FOLDER IS EMPTY";

    public string EmptyStateSubtitle => !string.IsNullOrWhiteSpace(SearchQuery)
        ? $"NO RESULTS FOR \"{SearchQuery.Trim().ToUpperInvariant()}\"  ·  PRESS ESC TO CLEAR"
        : "DROP FILES HERE  ·  CTRL+SHIFT+N TO CREATE A FOLDER";

    partial void OnIsThisPcViewChanged(bool value)
    {
        NotifyEmptyState();
        UpdateHardwareTelemetryPolling();
    }
    partial void OnIsLoadingChanged(bool value) => NotifyEmptyState();
    partial void OnIsSearchingChanged(bool value) => NotifyEmptyState();

    private void NotifyEmptyState()
    {
        OnPropertyChanged(nameof(IsEmptyStateVisible));
        OnPropertyChanged(nameof(EmptyStateTitle));
        OnPropertyChanged(nameof(EmptyStateSubtitle));
    }

    [ObservableProperty]
    private bool _isDeepSearchMode;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    private string _searchEngineBadge = string.Empty;

    [ObservableProperty]
    private FileViewMode _viewMode;

    [ObservableProperty]
    private SortField _sortField;

    [ObservableProperty]
    private SortDirection _sortDirection;

    [ObservableProperty]
    private string _statusTelemetry = "READY";

    [ObservableProperty]
    private string _loadTimeTelemetry = "0 ms";

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private int _selectedCount;

    [ObservableProperty]
    private FileItemViewModel? _primarySelectedItem;

    public bool CanGoBack => _backStack.Count > 0;
    public bool CanGoForward => _forwardStack.Count > 0;
    public bool CanGoUp => !string.IsNullOrWhiteSpace(CurrentPath) && !IsThisPcView;

    public string LeafTitle
    {
        get
        {
            if (IsThisPcView) return "This PC";
            if (string.IsNullOrWhiteSpace(CurrentPath)) return "New Tab";
            var trimmed = CurrentPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var leaf = Path.GetFileName(trimmed);
            return string.IsNullOrEmpty(leaf) ? trimmed : leaf;
        }
    }

    public FilePaneViewModel(
        IFileSystemEnumerator enumerator,
        IFastSearchService searchService,
        IIconService iconService,
        IIconProviderService iconProvider,
        IShellService shellService,
        IShellContextMenuService contextMenuService,
        IFileOperationsService fileOps,
        TransferQueueService transferQueue,
        SystemTelemetryService telemetryService,
        IFolderSizeCalculator folderSizeCalculator,
        ISettingsService settingsService,
        IThemeService themeService,
        LruCache<string, DirectorySnapshot> snapshotCache)
    {
        _enumerator = enumerator;
        _searchService = searchService;
        _iconService = iconService;
        _iconProvider = iconProvider;
        _shellService = shellService;
        _contextMenuService = contextMenuService;
        _fileOps = fileOps;
        _transferQueue = transferQueue;
        _telemetryService = telemetryService;
        _folderSizeCalculator = folderSizeCalculator;
        _settingsService = settingsService;
        _themeService = themeService;
        _snapshotCache = snapshotCache;

        _viewMode = settingsService.Current.DefaultViewMode;
        _sortField = settingsService.Current.SortField;
        _sortDirection = settingsService.Current.SortDirection;
        _isThisPcTelemetryExpanded = settingsService.Current.ThisPcTelemetryExpanded;
        _isThisPcFoldersExpanded = settingsService.Current.ThisPcFoldersExpanded;
        _themeService.PersonalizationChanged += OnPersonalizationChanged;
    }

    partial void OnIsThisPcTelemetryExpandedChanged(bool value)
    {
        _settingsService.Current.ThisPcTelemetryExpanded = value;
        _settingsService.Save();
        UpdateHardwareTelemetryPolling();
    }

    partial void OnIsThisPcFoldersExpandedChanged(bool value)
    {
        _settingsService.Current.ThisPcFoldersExpanded = value;
        _settingsService.Save();
    }

    [RelayCommand]
    private void ToggleThisPcTelemetry() => IsThisPcTelemetryExpanded = !IsThisPcTelemetryExpanded;

    [RelayCommand]
    private void ToggleThisPcFolders() => IsThisPcFoldersExpanded = !IsThisPcFoldersExpanded;

    [RelayCommand]
    private void OpenTaskManager()
    {
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
        }
        catch { }
    }

    private void UpdateHardwareTelemetryPolling()
    {
        if (IsThisPcView && IsThisPcTelemetryExpanded)
        {
            StartHardwareTelemetryLoop();
        }
        else
        {
            StopHardwareTelemetryLoop();
        }
    }

    private void StartHardwareTelemetryLoop()
    {
        if (_telemetryLoopCts is not null) return;

        var cts = new CancellationTokenSource();
        _telemetryLoopCts = cts;
        var ct = cts.Token;

        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    var snap = _telemetryService.Sample();
                    if (ct.IsCancellationRequested) break;

                    var dispatcher = Application.Current?.Dispatcher;
                    if (dispatcher is not null)
                    {
                        await dispatcher.InvokeAsync(() => HardwareTelemetry = snap, System.Windows.Threading.DispatcherPriority.Background);
                    }
                }
                catch { }

                try
                {
                    await Task.Delay(1500, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }, ct);
    }

    public void StopHardwareTelemetryForDemo() => StopHardwareTelemetryLoop();

    private void StopHardwareTelemetryLoop()
    {
        _telemetryLoopCts?.Cancel();
        _telemetryLoopCts?.Dispose();
        _telemetryLoopCts = null;
    }

    private void OnPersonalizationChanged(object? sender, EventArgs e)
    {
        foreach (var item in _allItems)
        {
            if (item.IsDirectory)
            {
                item.RefreshFolderPersonalization();
            }
        }
    }

    partial void OnSearchQueryChanged(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            CancelSearch();
            IsDeepSearchMode = false;
            SearchEngineBadge = string.Empty;
            if (string.Equals(CurrentPath, ThisPcPath, StringComparison.OrdinalIgnoreCase))
            {
                IsThisPcView = true;
                NotifyEmptyState();
            }
            else
            {
                ApplyFilterAndSort();
            }
            return;
        }

        if (!IsDeepSearchMode && !IsThisPcView)
        {
            ApplyFilterAndSort();
        }
    }

    partial void OnViewModeChanged(FileViewMode value)
    {
        _settingsService.Current.DefaultViewMode = value;
        _settingsService.Save();
    }

    partial void OnSortFieldChanged(SortField value)
    {
        _settingsService.Current.SortField = value;
        _settingsService.Save();
        ApplyFilterAndSort();
    }

    partial void OnSortDirectionChanged(SortDirection value)
    {
        _settingsService.Current.SortDirection = value;
        _settingsService.Save();
        ApplyFilterAndSort();
    }

    public async Task NavigateToAsync(string path, bool recordHistory = true, bool bypassCache = false)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var normalized = Environment.ExpandEnvironmentVariables(path.Trim());

        // Built-in Nothing OS "This PC" Bento Dashboard
        if (string.Equals(normalized, ThisPcPath, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, "thispc://", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(normalized, "My Computer", StringComparison.OrdinalIgnoreCase))
        {
            await LoadThisPcViewAsync(recordHistory);
            return;
        }

        if (_shellService.IsVirtualOrUnsupportedNamespace(normalized))
        {
            _shellService.TryOpenInNativeExplorer(normalized);
            StatusTelemetry = "HANDED OFF TO WINDOWS EXPLORER";
            return;
        }

        if (File.Exists(normalized))
        {
            _shellService.OpenItem(normalized);
            return;
        }

        if (!Directory.Exists(normalized))
        {
            ErrorMessage = $"Path not found: {normalized}";
            StatusTelemetry = "PATH NOT FOUND";
            return;
        }

        if (normalized.Length == 2 && normalized[1] == ':')
        {
            normalized += "\\";
        }

        if (recordHistory &&
            !string.IsNullOrWhiteSpace(CurrentPath) &&
            !string.Equals(CurrentPath, normalized, StringComparison.OrdinalIgnoreCase))
        {
            _backStack.Push(CurrentPath);
            _forwardStack.Clear();
        }

        CancelSearch();
        CancelCurrentNavigation();
        _navigationCts = new CancellationTokenSource();
        var ct = _navigationCts.Token;

        CurrentPath = normalized;
        EditablePath = normalized;
        BreadcrumbIcon = _iconProvider.GetBreadcrumbIcon(normalized);
        IsThisPcView = false;
        AttachDirectoryWatcher(normalized);
        IsEditingPath = false;
        IsDeepSearchMode = false;
        SearchEngineBadge = string.Empty;
        ErrorMessage = null;
        SearchQuery = string.Empty;
        UpdateBreadcrumbs(normalized);
        NotifyNavigationCanExecute();
        PathChanged?.Invoke(this, normalized);

        var sw = Stopwatch.StartNew();
        var cacheKey = $"{normalized}|{_settingsService.Current.ShowHiddenFiles}";
        var viewCacheKey = $"{cacheKey}|{SortField}|{SortDirection}";

        // Ultra-fast <5ms VM-level LRU cache hit: zero VM allocations, zero re-sorting, single Reset event!
        if (!bypassCache && _viewCache.TryGet(viewCacheKey, out var cachedView))
        {
            _allItems = cachedView.SortedItems;
            Items.ReplaceAll(_allItems);
            NotifyEmptyState();
            ScheduleBackgroundFolderSizes(ct);
            sw.Stop();
            LoadTimeTelemetry = $"{sw.Elapsed.TotalMilliseconds:0.0} ms · INSTANT";
            UpdateTelemetry(cachedView.FolderCount, cachedView.FileCount, cachedView.TotalFileBytes);
            return;
        }

        if (!bypassCache && _snapshotCache.TryGet(cacheKey, out var cachedSnapshot))
        {
            _allItems = cachedSnapshot.Items.Select(m => new FileItemViewModel(m, _iconService, _iconProvider, _themeService)).ToList();
            ApplyFilterAndSort();
            _viewCache.Set(viewCacheKey, new CachedPaneView(Items.ToList(), cachedSnapshot.FolderCount, cachedSnapshot.FileCount, cachedSnapshot.TotalFileBytes));
            ScheduleBackgroundFolderSizes(ct);
            sw.Stop();
            LoadTimeTelemetry = $"{sw.Elapsed.TotalMilliseconds:0.0} ms · CACHED";
            UpdateTelemetry(cachedSnapshot.FolderCount, cachedSnapshot.FileCount, cachedSnapshot.TotalFileBytes);
            return;
        }

        IsLoading = true;
        Items.Clear();
        _allItems = [];
        SelectedItems.Clear();
        SelectedCount = 0;

        try
        {
            var reader = _enumerator.EnumerateDirectoryAsync(
                normalized,
                _settingsService.Current.ShowHiddenFiles,
                ct);

            var rawModels = new List<FileSystemItem>(256);
            int folderCount = 0;
            int fileCount = 0;
            long totalBytes = 0;

            await foreach (var item in reader.ReadAllAsync(ct))
            {
                rawModels.Add(item);
                if (item.IsDirectory)
                {
                    folderCount++;
                }
                else
                {
                    fileCount++;
                    totalBytes += Math.Max(0, item.SizeBytes);
                }
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }

            var snapshot = new DirectorySnapshot
            {
                Path = normalized,
                Items = rawModels,
                CapturedAtUtc = DateTime.UtcNow,
                FolderCount = folderCount,
                FileCount = fileCount,
                TotalFileBytes = totalBytes
            };
            _snapshotCache.Set(cacheKey, snapshot);

            _allItems = rawModels.Select(m => new FileItemViewModel(m, _iconService, _iconProvider, _themeService)).ToList();
            ApplyFilterAndSort();
            _viewCache.Set(viewCacheKey, new CachedPaneView(Items.ToList(), folderCount, fileCount, totalBytes));
            ScheduleBackgroundFolderSizes(ct);

            sw.Stop();
            LoadTimeTelemetry = $"{sw.Elapsed.TotalMilliseconds:0.0} ms";
            UpdateTelemetry(folderCount, fileCount, totalBytes);
        }
        catch (OperationCanceledException)
        {
            // Navigation superseded.
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            StatusTelemetry = "ACCESS ERROR";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    public async Task ExecuteDeepSearchAsync()
    {
        if (string.IsNullOrWhiteSpace(SearchQuery) || string.IsNullOrWhiteSpace(CurrentPath))
        {
            return;
        }

        CancelSearch();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        IsThisPcView = false;
        IsDeepSearchMode = true;
        IsSearching = true;
        ErrorMessage = null;
        Items.Clear();

        var sw = Stopwatch.StartNew();

        try
        {
            var reader = _searchService.SearchAsync(
                CurrentPath,
                SearchQuery,
                _settingsService.Current.ShowHiddenFiles,
                out var engine,
                ct);

            SearchEngineBadge = engine == SearchEngineKind.NtfsMft ? "NTFS MFT" : "PARALLEL";
            StatusTelemetry = $"SEARCHING ({SearchEngineBadge})...";

            var batch = new List<FileItemViewModel>(32);
            int totalFound = 0;

            await foreach (var item in reader.ReadAllAsync(ct))
            {
                batch.Add(new FileItemViewModel(item, _iconService, _iconProvider, _themeService));
                totalFound++;

                int flushThreshold = totalFound <= 20 ? 1 : 25;
                if (batch.Count >= flushThreshold)
                {
                    Items.AddRange(batch);
                    batch.Clear();
                    StatusTelemetry = $"SEARCHING ({SearchEngineBadge}) · {totalFound} MATCHES";
                }
            }

            if (batch.Count > 0 && !ct.IsCancellationRequested)
            {
                Items.AddRange(batch);
            }

            sw.Stop();
            LoadTimeTelemetry = $"{sw.Elapsed.TotalMilliseconds:0.0} ms · {SearchEngineBadge}";
            StatusTelemetry = $"SEARCH COMPLETE · {totalFound} MATCHES IN {LeafTitle}";
            NotifyEmptyState();
        }
        catch (OperationCanceledException)
        {
            // Superseded by new search or navigation.
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Search error: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsSearching = false;
            }
        }
    }

    public async Task ShowNativeContextMenuAsync(Point screenPoint, IntPtr ownerHwnd)
    {
        var targets = SelectedItems.Count > 0
            ? SelectedItems.Select(i => i.FullPath).ToList()
            : !string.IsNullOrWhiteSpace(CurrentPath)
                ? new List<string> { CurrentPath }
                : new List<string>();

        if (targets.Count == 0)
        {
            return;
        }

        var invoked = await _contextMenuService.ShowContextMenuAsync(targets, screenPoint, ownerHwnd);
        if (invoked)
        {
            // Refresh after shell extension action (e.g., Extract Here, Delete, Rename) completes.
            await Task.Delay(180);
            await RefreshAsync();
        }
    }

    public async Task DropItemsAsync(IReadOnlyList<string> sourcePaths, string? targetSubDirectory, bool forceCopy)
    {
        var destination = !string.IsNullOrWhiteSpace(targetSubDirectory) && Directory.Exists(targetSubDirectory)
            ? targetSubDirectory
            : CurrentPath;

        if (string.IsNullOrWhiteSpace(destination) || sourcePaths.Count == 0)
        {
            return;
        }

        var firstRoot = Path.GetPathRoot(sourcePaths[0]);
        var destRoot = Path.GetPathRoot(destination);
        bool sameDrive = string.Equals(firstRoot, destRoot, StringComparison.OrdinalIgnoreCase);
        bool isMove = !forceCopy && sameDrive;

        _transferQueue.EnqueueTransfer(
            sourcePaths,
            destination,
            isMove,
            onCompletedCallback: async () =>
            {
                await Application.Current.Dispatcher.InvokeAsync(() => _ = RefreshAsync());
            });

        StatusTelemetry = isMove
            ? $"QUEUED MOVE OF {sourcePaths.Count} ITEM(S)"
            : $"QUEUED COPY OF {sourcePaths.Count} ITEM(S)";
        await Task.CompletedTask;
    }

    public void ScheduleBackgroundFolderSizes(CancellationToken ct)
    {
        if (!_settingsService.Current.CalculateFolderSizes)
        {
            return;
        }

        foreach (var dirItem in _allItems.Where(i => i.IsDirectory && !i.CalculatedFolderSizeBytes.HasValue))
        {
            var captured = dirItem;
            _folderSizeCalculator.EnqueueFolder(captured.FullPath, size =>
            {
                Application.Current?.Dispatcher.InvokeAsync(
                    () => captured.CalculatedFolderSizeBytes = size,
                    System.Windows.Threading.DispatcherPriority.Background);
            }, ct);
        }
    }

    public void UpdateSelection(IReadOnlyList<FileItemViewModel> selected)
    {
        SelectedItems.Clear();
        SelectedItems.AddRange(selected);
        SelectedCount = SelectedItems.Count;
        PrimarySelectedItem = SelectedItems.FirstOrDefault();

        if (IsDeepSearchMode)
        {
            return;
        }

        if (SelectedCount == 0)
        {
            var folders = _allItems.Count(i => i.IsDirectory);
            var files = _allItems.Count - folders;
            var totalBytes = _allItems.Where(i => !i.IsDirectory).Sum(i => Math.Max(0, i.SizeBytes));
            UpdateTelemetry(folders, files, totalBytes);
        }
        else
        {
            long selectedBytes = SelectedItems.Where(i => !i.IsDirectory).Sum(i => Math.Max(0, i.SizeBytes));
            StatusTelemetry = selectedBytes > 0
                ? $"{Items.Count} ITEMS  ·  {SelectedCount} SELECTED ({FormattingHelper.FormatBytes(selectedBytes)})"
                : $"{Items.Count} ITEMS  ·  {SelectedCount} SELECTED";
        }
    }

    private void ApplyFilterAndSort()
    {
        IEnumerable<FileItemViewModel> query = _allItems;

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var term = SearchQuery.Trim();
            query = query.Where(i => i.Name.Contains(term, StringComparison.OrdinalIgnoreCase));
        }

        var sorted = SortItems(query);
        Items.ReplaceAll(sorted);
        NotifyEmptyState();
    }

    private IEnumerable<FileItemViewModel> SortItems(IEnumerable<FileItemViewModel> source)
    {
        var foldersFirst = source.OrderByDescending(i => i.IsDirectory);

        return (SortField, SortDirection) switch
        {
            (SortField.Name, SortDirection.Ascending) =>
                foldersFirst.ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.Name, SortDirection.Descending) =>
                foldersFirst.ThenByDescending(i => i.Name, NaturalStringComparer.Instance),
            (SortField.DateModified, SortDirection.Ascending) =>
                foldersFirst.ThenBy(i => i.LastWriteTime).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.DateModified, SortDirection.Descending) =>
                foldersFirst.ThenByDescending(i => i.LastWriteTime).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.Type, SortDirection.Ascending) =>
                foldersFirst.ThenBy(i => i.TypeDescription, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.Type, SortDirection.Descending) =>
                foldersFirst.ThenByDescending(i => i.TypeDescription, StringComparer.OrdinalIgnoreCase).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.Size, SortDirection.Ascending) =>
                foldersFirst.ThenBy(i => i.SizeBytes).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            (SortField.Size, SortDirection.Descending) =>
                foldersFirst.ThenByDescending(i => i.SizeBytes).ThenBy(i => i.Name, NaturalStringComparer.Instance),
            _ => foldersFirst.ThenBy(i => i.Name, NaturalStringComparer.Instance)
        };
    }

    private void UpdateBreadcrumbs(string path)
    {
        var segments = new List<BreadcrumbSegmentViewModel>(8);
        var root = Path.GetPathRoot(path);
        if (string.IsNullOrEmpty(root))
        {
            segments.Add(new BreadcrumbSegmentViewModel(path, path, IsLast: true));
            Breadcrumbs.ReplaceAll(segments);
            return;
        }

        var parts = path[root.Length..]
            .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);

        segments.Add(new BreadcrumbSegmentViewModel(root.TrimEnd('\\'), root, IsLast: parts.Length == 0));

        var running = root;
        for (int i = 0; i < parts.Length; i++)
        {
            running = Path.Combine(running, parts[i]);
            segments.Add(new BreadcrumbSegmentViewModel(parts[i], running, IsLast: i == parts.Length - 1));
        }

        Breadcrumbs.ReplaceAll(segments);
    }

    private void UpdateTelemetry(int folders, int files, long totalBytes)
    {
        StatusTelemetry = $"{folders + files} ITEMS  ·  {folders} DIR  ·  {files} FILE  ·  {FormattingHelper.FormatBytes(totalBytes)}";
    }

    private void NotifyNavigationCanExecute()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(LeafTitle));
        GoBackCommand.NotifyCanExecuteChanged();
        GoForwardCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
    }

    private void CancelCurrentNavigation()
    {
        if (_navigationCts is not null)
        {
            _navigationCts.Cancel();
            _navigationCts.Dispose();
            _navigationCts = null;
        }
    }

    private void CancelSearch()
    {
        if (_searchCts is not null)
        {
            _searchCts.Cancel();
            _searchCts.Dispose();
            _searchCts = null;
        }

        IsSearching = false;
    }

    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private async Task GoBackAsync()
    {
        if (_backStack.Count == 0) return;
        var target = _backStack.Pop();
        if (!string.IsNullOrWhiteSpace(CurrentPath)) _forwardStack.Push(CurrentPath);
        await NavigateToAsync(target, recordHistory: false, bypassCache: false);
    }

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private async Task GoForwardAsync()
    {
        if (_forwardStack.Count == 0) return;
        var target = _forwardStack.Pop();
        if (!string.IsNullOrWhiteSpace(CurrentPath)) _backStack.Push(CurrentPath);
        await NavigateToAsync(target, recordHistory: false, bypassCache: false);
    }

    [RelayCommand(CanExecute = nameof(CanGoUp))]
    private async Task GoUpAsync()
    {
        if (IsThisPcView) return;
        var parent = Directory.GetParent(CurrentPath);
        if (parent is not null)
        {
            await NavigateToAsync(parent.FullName);
        }
        else
        {
            await NavigateToAsync(ThisPcPath);
        }
    }

    [RelayCommand]
    public Task NavigateToPathAsync(string? path)
        => string.IsNullOrWhiteSpace(path) ? Task.CompletedTask : NavigateToAsync(path);

    public async Task ShowDriveContextMenuAsync(string driveRootPath, Point screenPoint, IntPtr ownerHwnd)
    {
        if (string.IsNullOrWhiteSpace(driveRootPath)) return;
        await _contextMenuService.ShowContextMenuAsync([driveRootPath], screenPoint, ownerHwnd);
    }

    private async Task LoadThisPcViewAsync(bool recordHistory)
    {
        if (recordHistory &&
            !string.IsNullOrWhiteSpace(CurrentPath) &&
            !string.Equals(CurrentPath, ThisPcPath, StringComparison.OrdinalIgnoreCase))
        {
            _backStack.Push(CurrentPath);
            _forwardStack.Clear();
        }

        CancelSearch();
        CancelCurrentNavigation();
        _navigationCts = new CancellationTokenSource();
        var ct = _navigationCts.Token;

        CurrentPath = ThisPcPath;
        EditablePath = ThisPcPath;
        BreadcrumbIcon = _iconProvider.GetBreadcrumbIcon(ThisPcPath);
        IsThisPcView = true;
        DetachDirectoryWatcher();
        IsEditingPath = false;
        IsDeepSearchMode = false;
        SearchEngineBadge = string.Empty;
        ErrorMessage = null;
        SearchQuery = string.Empty;

        Items.Clear();
        _allItems = [];
        SelectedItems.Clear();
        SelectedCount = 0;

        Breadcrumbs.ReplaceAll([new BreadcrumbSegmentViewModel("THIS PC", ThisPcPath, IsLast: true)]);
        NotifyNavigationCanExecute();
        PathChanged?.Invoke(this, ThisPcPath);

        var sw = Stopwatch.StartNew();

        // Populate User Folders
        ThisPcFolders.Clear();
        var folders = new (string Name, string Path, string Glyph)[]
        {
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "\uE8FC"),
            ("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "\uE896"),
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "\uE8A5"),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "\uEB9F"),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "\uE8D6"),
            ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "\uE714"),
            ("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "\uE80F")
        };

        foreach (var (name, folderPath, glyph) in folders)
        {
            if (!string.IsNullOrWhiteSpace(folderPath) && Directory.Exists(folderPath))
            {
                ThisPcFolders.Add(new QuickAccessPin
                {
                    Name = name,
                    Path = folderPath,
                    IconGlyph = glyph,
                    IconImage = _iconProvider.GetSpecialFolderIcon(folderPath)
                });
            }
        }

        var (rbCount, rbIcon) = await _iconProvider.QueryRecycleBinAsync();
        ThisPcFolders.Add(new QuickAccessPin
        {
            Name = rbCount > 0 ? $"Recycle Bin ({rbCount})" : "Recycle Bin",
            Path = "shell:RecycleBinFolder",
            IconGlyph = "\uE74D",
            IconImage = rbIcon
        });

        // Load Drives asynchronously
        IsLoading = true;
        try
        {
            var drives = await _enumerator.GetDrivesAsync(ct);
            if (ct.IsCancellationRequested) return;

            ThisPcDrives.Clear();
            long totalAll = 0;
            long freeAll = 0;

            foreach (var d in drives)
            {
                ThisPcDrives.Add(new DriveCardViewModel(d, _iconProvider.GetDriveIcon(d)));
                if (d.IsReady)
                {
                    totalAll += d.TotalBytes;
                    freeAll += d.FreeBytes;
                }
            }

            long usedAll = Math.Max(0, totalAll - freeAll);
            SystemStorageRatio = totalAll > 0 ? Math.Clamp((double)usedAll / totalAll, 0, 1) : 0;
            SystemStorageLow = SystemStorageRatio >= 0.85;
            MachineTelemetry = $"{Environment.MachineName.ToUpperInvariant()}  //  {drives.Count} DRIVE(S)  ·  {(Environment.Is64BitOperatingSystem ? "X64" : "X86")}";
            SystemStorageSummary = $"{FormattingHelper.FormatBytes(usedAll)} USED  /  {FormattingHelper.FormatBytes(totalAll)} TOTAL  ·  {FormattingHelper.FormatBytes(freeAll)} FREE";

            sw.Stop();
            LoadTimeTelemetry = $"{sw.Elapsed.TotalMilliseconds:0.0} ms";
            StatusTelemetry = $"THIS PC  ·  {drives.Count} DRIVE(S)  ·  {FormattingHelper.FormatBytes(freeAll)} AVAILABLE";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand]
    public Task RefreshAsync()
    {
        _viewCache.Clear();
        return NavigateToAsync(CurrentPath, recordHistory: false, bypassCache: true);
    }

    [RelayCommand]
    public async Task OpenItemAsync(FileItemViewModel? item)
    {
        item ??= PrimarySelectedItem;
        if (item is null) return;

        if (item.IsDirectory)
        {
            await NavigateToAsync(item.FullPath);
        }
        else
        {
            _shellService.OpenItem(item.FullPath);
        }
    }

    [RelayCommand]
    private void SetViewMode(FileViewMode mode) => ViewMode = mode;

    [RelayCommand]
    private void ToggleSort(SortField field)
    {
        if (SortField == field)
        {
            SortDirection = SortDirection == SortDirection.Ascending
                ? SortDirection.Descending
                : SortDirection.Ascending;
        }
        else
        {
            SortField = field;
            SortDirection = SortDirection.Ascending;
        }
    }

    [RelayCommand]
    public void CopySelected()
    {
        if (SelectedItems.Count == 0) return;
        foreach (var item in _allItems) item.IsCut = false;
        _fileOps.CopyToClipboard(SelectedItems.Select(i => i.FullPath).ToList(), isCut: false);
        StatusTelemetry = $"COPIED {SelectedItems.Count} ITEM(S)";
    }

    [RelayCommand]
    public void CutSelected()
    {
        if (SelectedItems.Count == 0) return;
        foreach (var item in _allItems) item.IsCut = false;
        foreach (var item in SelectedItems) item.IsCut = true;
        _fileOps.CopyToClipboard(SelectedItems.Select(i => i.FullPath).ToList(), isCut: true);
        StatusTelemetry = $"CUT {SelectedItems.Count} ITEM(S)";
    }

    [RelayCommand]
    public Task PasteAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentPath) || !_fileOps.CanPasteFromClipboard())
        {
            return Task.CompletedTask;
        }

        var sources = new List<string>();
        bool isMove = false;

        Application.Current.Dispatcher.Invoke(() =>
        {
            if (!Clipboard.ContainsFileDropList()) return;
            var dropList = Clipboard.GetFileDropList();
            foreach (string? item in dropList)
            {
                if (!string.IsNullOrWhiteSpace(item)) sources.Add(item);
            }

            var data = Clipboard.GetDataObject();
            if (data?.GetData("Preferred DropEffect") is MemoryStream ms && ms.Length >= 1)
            {
                isMove = (ms.ToArray()[0] & 2) != 0;
            }
        });

        if (sources.Count == 0)
        {
            return Task.CompletedTask;
        }

        _transferQueue.EnqueueTransfer(
            sources,
            CurrentPath,
            isMove,
            onCompletedCallback: async () =>
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (isMove) Clipboard.Clear();
                    _ = RefreshAsync();
                });
            });

        StatusTelemetry = isMove
            ? $"QUEUED MOVE OF {sources.Count} ITEM(S)"
            : $"QUEUED COPY OF {sources.Count} ITEM(S)";
        return Task.CompletedTask;
    }

    [RelayCommand]
    public async Task CreateNewFolderAsync()
    {
        if (string.IsNullOrWhiteSpace(CurrentPath)) return;

        try
        {
            var createdPath = await _fileOps.CreateNewFolderAsync(CurrentPath);
            await RefreshAsync();

            var createdVm = Items.FirstOrDefault(i =>
                string.Equals(i.FullPath, createdPath, StringComparison.OrdinalIgnoreCase));
            if (createdVm is not null)
            {
                BeginRename(createdVm);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Unable to create folder: {ex.Message}";
        }
    }

    [RelayCommand]
    public void BeginRename(FileItemViewModel? item = null)
    {
        var target = item ?? PrimarySelectedItem;
        if (target is null) return;

        foreach (var existing in Items.Where(i => i.IsRenaming))
        {
            existing.IsRenaming = false;
        }

        target.EditName = target.Name;
        target.IsRenaming = true;
    }

    public async Task CommitRenameAsync(FileItemViewModel item)
    {
        if (!item.IsRenaming) return;
        item.IsRenaming = false;

        if (string.IsNullOrWhiteSpace(item.EditName) ||
            string.Equals(item.EditName.Trim(), item.Name, StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            await _fileOps.RenameItemAsync(item.FullPath, item.EditName);
            await RefreshAsync();
        }
        catch (Exception ex)
        {
            ErrorMessage = $"Rename failed: {ex.Message}";
        }
    }

    public void CancelRename(FileItemViewModel item)
    {
        item.EditName = item.Name;
        item.IsRenaming = false;
    }

    public async Task DeleteSelectedAsync(bool permanentDelete, IntPtr ownerHwnd)
    {
        if (SelectedItems.Count == 0) return;

        var paths = SelectedItems.Select(i => i.FullPath).ToList();
        var deleted = await _shellService.DeleteItemsAsync(paths, permanentDelete, ownerHwnd);
        if (deleted)
        {
            await RefreshAsync();
        }
    }

    public void ShowProperties(IntPtr ownerHwnd)
    {
        var targetPath = PrimarySelectedItem?.FullPath ?? CurrentPath;
        if (!string.IsNullOrWhiteSpace(targetPath))
        {
            _shellService.ShowPropertiesDialog(targetPath, ownerHwnd);
        }
    }

    private void AttachDirectoryWatcher(string directoryPath)
    {
        DetachDirectoryWatcher();
        try
        {
            var watcher = new FileSystemWatcher(directoryPath)
            {
                IncludeSubdirectories = false,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true
            };

            watcher.Created += OnDirectoryChanged;
            watcher.Deleted += OnDirectoryChanged;
            watcher.Renamed += OnDirectoryChanged;
            watcher.Changed += OnDirectoryChanged;
            _directoryWatcher = watcher;
        }
        catch
        {
            // Ignore restricted/virtual directories that cannot be watched.
        }
    }

    private void DetachDirectoryWatcher()
    {
        if (_directoryWatcher is not null)
        {
            _directoryWatcher.EnableRaisingEvents = false;
            _directoryWatcher.Created -= OnDirectoryChanged;
            _directoryWatcher.Deleted -= OnDirectoryChanged;
            _directoryWatcher.Renamed -= OnDirectoryChanged;
            _directoryWatcher.Changed -= OnDirectoryChanged;
            _directoryWatcher.Dispose();
            _directoryWatcher = null;
        }

        _watcherDebounceCts?.Cancel();
        _watcherDebounceCts?.Dispose();
        _watcherDebounceCts = null;
    }

    private void OnDirectoryChanged(object sender, FileSystemEventArgs e)
    {
        if (IsDeepSearchMode || IsThisPcView)
        {
            return;
        }

        _watcherDebounceCts?.Cancel();
        _watcherDebounceCts?.Dispose();
        var debounceCts = new CancellationTokenSource();
        _watcherDebounceCts = debounceCts;
        var token = debounceCts.Token;

        // 280ms debounce coalesces bursts (e.g., browser downloads or multi-file extractions) into 1 smooth refresh.
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(280, token).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;

                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is not null)
                {
                    await dispatcher.InvokeAsync(() =>
                    {
                        if (!token.IsCancellationRequested && !IsDeepSearchMode && !IsThisPcView)
                        {
                            _ = RefreshAsync();
                        }
                    });
                }
            }
            catch (OperationCanceledException)
            {
                // Coalesced by a newer filesystem event.
            }
        }, token);
    }

    public void Dispose()
    {
        _themeService.PersonalizationChanged -= OnPersonalizationChanged;
        StopHardwareTelemetryLoop();
        DetachDirectoryWatcher();
        CancelSearch();
        CancelCurrentNavigation();
    }
}
