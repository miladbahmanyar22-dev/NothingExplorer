using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Cache;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using NothingExplorer.IO;
using NothingExplorer.Native;

namespace NothingExplorer.ViewModels;

public sealed partial class MainWindowViewModel : ObservableObject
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
    private readonly IDefaultFileManagerService _defaultFileManager;
    private readonly ISettingsService _settingsService;
    private readonly IThemeService _themeService;
    private readonly LruCache<string, DirectorySnapshot> _snapshotCache;

    public ObservableCollection<TabItemViewModel> Tabs { get; } = [];
    public SidebarViewModel Sidebar { get; }
    public QuickLookViewModel QuickLook { get; }
    public BatchRenameViewModel BatchRename { get; }
    public FolderCustomizeViewModel FolderCustomize { get; }
    public TransferQueueService TransferQueue { get; }

    public IReadOnlyList<string> AccentSwatches { get; } =
    [
        "#D71921", "#F59E0B", "#22C55E", "#3B82F6", "#8B5CF6", "#06B6D4", "#F4F4F4"
    ];

    public IReadOnlyList<ColorSwatchOption> DefaultFolderSwatches { get; } =
    [
        new("Alabaster", "#F4F4F4", "#46464C"),
        new("Carbon", "#2C2C30", "#18181B"),
        new("Nothing Red", "#D71921", "#7F0D12"),
        new("Cobalt", "#3B82F6", "#1D4ED8"),
        new("Signal Green", "#22C55E", "#15803D"),
        new("Amber", "#F59E0B", "#B45309")
    ];

    [ObservableProperty]
    private string _accentColorHex = "#D71921";

    [ObservableProperty]
    private double _cardCornerRadius = 12.0;

    [ObservableProperty]
    private double _fileFontSize = 13.0;

    [ObservableProperty]
    private UiDensity _density = UiDensity.Standard;

    [ObservableProperty]
    private WindowBackdropMode _backdropMode = WindowBackdropMode.SolidMatte;

    [ObservableProperty]
    private bool _showFolderAccentDot = true;

    [ObservableProperty]
    private bool _showDirectoryTree = true;

    [ObservableProperty]
    private TabItemViewModel? _activeTab;

    [ObservableProperty]
    private AppTheme _currentTheme;

    [ObservableProperty]
    private bool _proToolsExpanded;

    [ObservableProperty]
    private bool _showHiddenFiles;

    [ObservableProperty]
    private bool _calculateFolderSizes;

    [ObservableProperty]
    private bool _isSettingsOpen;

    [ObservableProperty]
    private bool _isDefaultFileManager;

    [ObservableProperty]
    private bool _isStartWithWindowsEnabled;

    [ObservableProperty]
    private string _defaultManagerStatus = "WINDOWS EXPLORER IS DEFAULT";

    public MainWindowViewModel(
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
        IDefaultFileManagerService defaultFileManager,
        ISettingsService settingsService,
        IThemeService themeService,
        QuickLookViewModel quickLook,
        BatchRenameViewModel batchRename,
        FolderCustomizeViewModel folderCustomize)
    {
        _enumerator = enumerator;
        _searchService = searchService;
        _iconService = iconService;
        _iconProvider = iconProvider;
        _shellService = shellService;
        _contextMenuService = contextMenuService;
        _fileOps = fileOps;
        TransferQueue = transferQueue;
        _transferQueue = transferQueue;
        _telemetryService = telemetryService;
        _folderSizeCalculator = folderSizeCalculator;
        _defaultFileManager = defaultFileManager;
        _settingsService = settingsService;
        _themeService = themeService;
        QuickLook = quickLook;
        BatchRename = batchRename;
        FolderCustomize = folderCustomize;
        _snapshotCache = new LruCache<string, DirectorySnapshot>(capacity: 64, comparer: StringComparer.OrdinalIgnoreCase);

        _currentTheme = themeService.CurrentTheme;
        _proToolsExpanded = settingsService.Current.ProToolsExpanded;
        _showHiddenFiles = settingsService.Current.ShowHiddenFiles;
        _calculateFolderSizes = settingsService.Current.CalculateFolderSizes;
        _accentColorHex = settingsService.Current.AccentColorHex;
        _cardCornerRadius = settingsService.Current.CardCornerRadius;
        _fileFontSize = settingsService.Current.FileFontSize;
        _density = settingsService.Current.Density;
        _backdropMode = settingsService.Current.BackdropMode;
        _showFolderAccentDot = settingsService.Current.ShowFolderAccentDot;
        _showDirectoryTree = settingsService.Current.ShowDirectoryTree;
        _isDefaultFileManager = defaultFileManager.IsRegisteredAsDefault;
        _isStartWithWindowsEnabled = defaultFileManager.IsStartWithWindowsEnabled;
        UpdateDefaultManagerStatus();

        Sidebar = new SidebarViewModel(
            enumerator,
            iconProvider,
            settingsService,
            path => _ = ActiveTab?.NavigateActivePaneAsync(path));

        _themeService.ThemeChanged += (_, theme) => CurrentTheme = theme;
    }

    public async Task InitializeAsync(string? initialPath = null)
    {
        var startPath = !string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath)
            ? initialPath
            : FilePaneViewModel.ThisPcPath;

        // Open initial tab immediately while sidebar drives & Recycle Bin scan in parallel!
        var sidebarTask = Sidebar.RefreshDrivesAsync();
        await OpenNewTabAsync(startPath);
        await sidebarTask;
    }

    partial void OnActiveTabChanged(TabItemViewModel? oldValue, TabItemViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsActive = false;
        if (newValue is not null) newValue.IsActive = true;
    }

    partial void OnProToolsExpandedChanged(bool value)
    {
        _settingsService.Current.ProToolsExpanded = value;
        _settingsService.Save();
    }

    partial void OnShowHiddenFilesChanged(bool value)
    {
        _settingsService.Current.ShowHiddenFiles = value;
        _settingsService.Save();
        _snapshotCache.Clear();
        _ = ActiveTab?.RefreshAllPanesAsync();
    }

    partial void OnCalculateFolderSizesChanged(bool value)
    {
        _settingsService.Current.CalculateFolderSizes = value;
        _settingsService.Save();
        if (value && ActiveTab is not null)
        {
            ActiveTab.PrimaryPane.ScheduleBackgroundFolderSizes(ActiveTab.PrimaryPane.ActiveNavigationToken);
            if (ActiveTab.IsSplitViewEnabled && ActiveTab.SecondaryPane is not null)
            {
                ActiveTab.SecondaryPane.ScheduleBackgroundFolderSizes(ActiveTab.SecondaryPane.ActiveNavigationToken);
            }
        }
    }

    partial void OnIsStartWithWindowsEnabledChanged(bool value)
    {
        _defaultFileManager.SetStartWithWindows(value);
    }

    private bool _suppressDefaultToggle;

    partial void OnIsDefaultFileManagerChanged(bool value)
    {
        if (_suppressDefaultToggle) return;

        if (value)
        {
            if (!_defaultFileManager.EnableAsDefaultFileManager())
            {
                _suppressDefaultToggle = true;
                IsDefaultFileManager = false;
                _suppressDefaultToggle = false;
            }
        }
        else
        {
            _defaultFileManager.RestoreWindowsDefault();
        }

        UpdateDefaultManagerStatus();
    }

    private void UpdateDefaultManagerStatus()
    {
        DefaultManagerStatus = _defaultFileManager.IsRegisteredAsDefault
            ? "ACTIVE // HKCU + WIN+E HOOK"
            : "WINDOWS EXPLORER IS DEFAULT";
    }

    [RelayCommand]
    private void RestoreWindowsDefault()
    {
        _defaultFileManager.RestoreWindowsDefault();
        _suppressDefaultToggle = true;
        IsDefaultFileManager = false;
        _suppressDefaultToggle = false;
        UpdateDefaultManagerStatus();
    }

    partial void OnAccentColorHexChanged(string value)
    {
        _settingsService.Current.AccentColorHex = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnCardCornerRadiusChanged(double value)
    {
        _settingsService.Current.CardCornerRadius = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnFileFontSizeChanged(double value)
    {
        _settingsService.Current.FileFontSize = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnDensityChanged(UiDensity value)
    {
        _settingsService.Current.Density = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnBackdropModeChanged(WindowBackdropMode value)
    {
        _settingsService.Current.BackdropMode = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnShowFolderAccentDotChanged(bool value)
    {
        _settingsService.Current.ShowFolderAccentDot = value;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    partial void OnShowDirectoryTreeChanged(bool value)
    {
        _settingsService.Current.ShowDirectoryTree = value;
        _settingsService.Save();
    }

    [RelayCommand]
    private void SelectAccentColor(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            AccentColorHex = hex;
        }
    }

    [RelayCommand]
    private void SelectDefaultFolderSwatch(ColorSwatchOption? swatch)
    {
        if (swatch is null) return;
        _settingsService.Current.DefaultFolderBodyHex = swatch.BodyHex;
        _settingsService.Current.DefaultFolderTabHex = swatch.TabHex;
        _settingsService.Save();
        _themeService.ApplyPersonalization();
    }

    [RelayCommand]
    private void SetDensity(UiDensity density) => Density = density;

    [RelayCommand]
    private void SetBackdropMode(WindowBackdropMode mode) => BackdropMode = mode;

    [RelayCommand]
    public void CustomizeSelectedFolder()
    {
        var pane = ActiveTab?.ActivePane;
        if (pane is null) return;

        string? targetFolder = null;
        if (pane.PrimarySelectedItem is { IsDirectory: true } selectedDir)
        {
            targetFolder = selectedDir.FullPath;
        }
        else if (!pane.IsThisPcView && Directory.Exists(pane.CurrentPath))
        {
            targetFolder = pane.CurrentPath;
        }

        if (!string.IsNullOrWhiteSpace(targetFolder))
        {
            FolderCustomize.OpenForFolder(targetFolder);
        }
    }

    [RelayCommand]
    public void OpenBatchRename()
    {
        var pane = ActiveTab?.ActivePane;
        if (pane is null) return;

        IReadOnlyList<FileItemViewModel> targets = pane.SelectedItems.Count > 1
            ? pane.SelectedItems.ToList()
            : pane.Items.ToList();

        if (targets.Count == 0) return;

        BatchRename.Open(targets, () => pane.RefreshAsync());
    }

    [RelayCommand]
    public async Task OpenNewTabAsync(string? path = null)
    {
        var target = !string.IsNullOrWhiteSpace(path)
            ? path
            : FilePaneViewModel.ThisPcPath;

        var tab = new TabItemViewModel(
            _enumerator,
            _searchService,
            _iconService,
            _iconProvider,
            _shellService,
            _contextMenuService,
            _fileOps,
            _transferQueue,
            _telemetryService,
            _folderSizeCalculator,
            _settingsService,
            _themeService,
            _snapshotCache);

        Tabs.Add(tab);
        ActiveTab = tab;
        await tab.PrimaryPane.NavigateToAsync(target, recordHistory: false);
    }

    [RelayCommand]
    public void CloseTab(TabItemViewModel? tab = null)
    {
        var target = tab ?? ActiveTab;
        if (target is null) return;

        if (Tabs.Count == 1)
        {
            _ = target.PrimaryPane.NavigateToAsync(FilePaneViewModel.ThisPcPath);
            return;
        }

        var index = Tabs.IndexOf(target);
        Tabs.Remove(target);
        target.Dispose();

        if (ReferenceEquals(ActiveTab, target))
        {
            ActiveTab = Tabs[Math.Clamp(index - 1, 0, Tabs.Count - 1)];
        }
    }

    [RelayCommand]
    public void SelectTab(TabItemViewModel? tab)
    {
        if (tab is not null) ActiveTab = tab;
    }

    [RelayCommand]
    public void NextTab()
    {
        if (Tabs.Count <= 1 || ActiveTab is null) return;
        ActiveTab = Tabs[(Tabs.IndexOf(ActiveTab) + 1) % Tabs.Count];
    }

    [RelayCommand]
    public void PreviousTab()
    {
        if (Tabs.Count <= 1 || ActiveTab is null) return;
        ActiveTab = Tabs[(Tabs.IndexOf(ActiveTab) - 1 + Tabs.Count) % Tabs.Count];
    }

    [RelayCommand]
    public Task ToggleSplitViewAsync()
        => ActiveTab is not null ? ActiveTab.ToggleSplitViewAsync() : Task.CompletedTask;

    [RelayCommand]
    public Task ToggleQuickLookAsync()
        => QuickLook.ToggleAsync(ActiveTab?.ActivePane.PrimarySelectedItem);

    [RelayCommand]
    private void ToggleTheme() => _themeService.ToggleTheme();

    [RelayCommand]
    private void ToggleProTools() => ProToolsExpanded = !ProToolsExpanded;

    [RelayCommand]
    private void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;

    [RelayCommand]
    private void ToggleHiddenFiles() => ShowHiddenFiles = !ShowHiddenFiles;

    [RelayCommand]
    private Task RefreshSidebarAsync() => Sidebar.RefreshDrivesAsync();
}
