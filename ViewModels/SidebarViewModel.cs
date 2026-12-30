using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;

namespace NothingExplorer.ViewModels;

public sealed partial class SidebarViewModel : ObservableObject
{
    private readonly IFileSystemEnumerator _enumerator;
    private readonly IIconProviderService _iconProvider;
    private readonly ISettingsService _settingsService;
    private readonly Action<string> _navigateCallback;

    public ObservableCollection<QuickAccessPin> QuickAccessPins { get; } = [];
    public ObservableCollection<DriveCardViewModel> Drives { get; } = [];
    public ObservableCollection<DirectoryTreeNodeViewModel> TreeRoots { get; } = [];

    [ObservableProperty]
    private bool _isQuickAccessExpanded = true;

    [ObservableProperty]
    private bool _isThisPcExpanded = true;

    [ObservableProperty]
    private bool _isTreeExpanded = true;

    [ObservableProperty]
    private ImageSource? _recycleBinIcon;

    [ObservableProperty]
    private string _recycleBinLabel = "Recycle Bin";

    public SidebarViewModel(
        IFileSystemEnumerator enumerator,
        IIconProviderService iconProvider,
        ISettingsService settingsService,
        Action<string> navigateCallback)
    {
        _enumerator = enumerator;
        _iconProvider = iconProvider;
        _settingsService = settingsService;
        _navigateCallback = navigateCallback;

        LoadDefaultQuickAccess();
    }

    private void LoadDefaultQuickAccess()
    {
        QuickAccessPins.Clear();

        var candidates = new (string Name, string Path, string Glyph)[]
        {
            ("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "\uE8FC"),
            ("Downloads", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"), "\uE896"),
            ("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "\uE8A5"),
            ("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "\uEB9F"),
            ("Music", Environment.GetFolderPath(Environment.SpecialFolder.MyMusic), "\uE8D6"),
            ("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "\uE714"),
            ("Home", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "\uE80F")
        };

        foreach (var (name, path, glyph) in candidates)
        {
            if (!string.IsNullOrWhiteSpace(path) && Directory.Exists(path))
            {
                QuickAccessPins.Add(new QuickAccessPin
                {
                    Name = name,
                    Path = path,
                    IconGlyph = glyph,
                    IconImage = _iconProvider.GetSpecialFolderIcon(path)
                });
            }
        }

        RecycleBinIcon = _iconProvider.GetRecycleBinIcon(isFull: false);
    }

    public async Task RefreshDrivesAsync(CancellationToken ct = default)
    {
        var drives = await _enumerator.GetDrivesAsync(ct);

        Drives.Clear();
        TreeRoots.Clear();

        foreach (var drive in drives)
        {
            Drives.Add(new DriveCardViewModel(drive, _iconProvider.GetDriveIcon(drive)));
            if (drive.IsReady)
            {
                TreeRoots.Add(new DirectoryTreeNodeViewModel(
                    drive.DisplayName,
                    drive.RootPath,
                    _enumerator,
                    () => _settingsService.Current.ShowHiddenFiles));
            }
        }

        await RefreshRecycleBinAsync();
    }

    public async Task RefreshRecycleBinAsync()
    {
        var (count, icon) = await _iconProvider.QueryRecycleBinAsync();
        RecycleBinIcon = icon;
        RecycleBinLabel = count > 0 ? $"Recycle Bin ({count})" : "Recycle Bin";
    }

    [RelayCommand]
    private void NavigateTo(string? path)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            _navigateCallback(path);
        }
    }
}
