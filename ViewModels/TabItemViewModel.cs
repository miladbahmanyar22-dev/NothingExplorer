using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Cache;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using NothingExplorer.IO;
using NothingExplorer.Native;

namespace NothingExplorer.ViewModels;

/// <summary>
/// Browser-style tab hosting a Primary FilePaneViewModel and an optional F3 Dual-Pane Secondary FilePaneViewModel.
/// </summary>
public sealed partial class TabItemViewModel : ObservableObject, IDisposable
{
    private readonly Func<FilePaneViewModel> _paneFactory;

    public FilePaneViewModel PrimaryPane { get; }

    [ObservableProperty]
    private FilePaneViewModel? _secondaryPane;

    [ObservableProperty]
    private FilePaneViewModel _activePane;

    [ObservableProperty]
    private bool _isSplitViewEnabled;

    [ObservableProperty]
    private string _tabTitle = "New Tab";

    [ObservableProperty]
    private bool _isActive;

    public TabItemViewModel(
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
        _paneFactory = () => new FilePaneViewModel(
            enumerator,
            searchService,
            iconService,
            iconProvider,
            shellService,
            contextMenuService,
            fileOps,
            transferQueue,
            telemetryService,
            folderSizeCalculator,
            settingsService,
            themeService,
            snapshotCache);

        PrimaryPane = _paneFactory();
        PrimaryPane.IsFocusedPane = true;
        PrimaryPane.PathChanged += (_, _) => UpdateTabTitle();
        _activePane = PrimaryPane;
    }

    partial void OnIsSplitViewEnabledChanged(bool value)
    {
        PrimaryPane.IsSplitMode = value;
        if (SecondaryPane is not null)
        {
            SecondaryPane.IsSplitMode = value;
        }
    }

    public void FocusPane(FilePaneViewModel pane)
    {
        if (ReferenceEquals(ActivePane, pane))
        {
            return;
        }

        PrimaryPane.IsFocusedPane = ReferenceEquals(pane, PrimaryPane);
        if (SecondaryPane is not null)
        {
            SecondaryPane.IsFocusedPane = ReferenceEquals(pane, SecondaryPane);
        }

        ActivePane = pane;
        UpdateTabTitle();
    }

    [RelayCommand]
    public async Task ToggleSplitViewAsync()
    {
        if (IsSplitViewEnabled)
        {
            IsSplitViewEnabled = false;
            FocusPane(PrimaryPane);
            UpdateTabTitle();
            return;
        }

        if (SecondaryPane is null)
        {
            SecondaryPane = _paneFactory();
            SecondaryPane.PathChanged += (_, _) => UpdateTabTitle();
        }

        IsSplitViewEnabled = true;

        if (string.IsNullOrWhiteSpace(SecondaryPane.CurrentPath))
        {
            var startPath = !string.IsNullOrWhiteSpace(PrimaryPane.CurrentPath)
                ? PrimaryPane.CurrentPath
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            await SecondaryPane.NavigateToAsync(startPath, recordHistory: false);
        }

        FocusPane(SecondaryPane);
        UpdateTabTitle();
    }

    public Task NavigateActivePaneAsync(string path) => ActivePane.NavigateToAsync(path);

    public async Task RefreshAllPanesAsync()
    {
        await PrimaryPane.RefreshAsync();
        if (IsSplitViewEnabled && SecondaryPane is not null)
        {
            await SecondaryPane.RefreshAsync();
        }
    }

    private void UpdateTabTitle()
    {
        TabTitle = IsSplitViewEnabled && SecondaryPane is not null
            ? $"{PrimaryPane.LeafTitle} | {SecondaryPane.LeafTitle}"
            : PrimaryPane.LeafTitle;
    }

    public void Dispose()
    {
        PrimaryPane.Dispose();
        SecondaryPane?.Dispose();
    }
}
