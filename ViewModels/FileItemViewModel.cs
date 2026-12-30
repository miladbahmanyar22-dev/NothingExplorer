using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using CommunityToolkit.Mvvm.ComponentModel;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;

namespace NothingExplorer.ViewModels;

public sealed partial class FileItemViewModel : ObservableObject
{
    private readonly IIconService _iconService;
    private readonly IIconProviderService _iconProvider;
    private readonly IThemeService _themeService;
    private int _iconRequested;
    private int _thumbnailRequested;
    private int _emptyCheckRequested;
    private bool? _isDirectoryEmpty;

    public FileSystemItem Model { get; }

    public string FullPath => Model.FullPath;
    public string Name => Model.Name;
    public override string ToString() => Name;
    public string Extension => Model.Extension;
    public string DisplayExtension => Model.DisplayExtension;
    public string TypeDescription => Model.TypeDescription;
    public bool IsDirectory => Model.IsDirectory;
    public bool IsHidden => Model.IsHidden;
    public long SizeBytes => IsDirectory ? (CalculatedFolderSizeBytes ?? -1) : Model.SizeBytes;
    public DateTime LastWriteTime => Model.LastWriteTime;

    [ObservableProperty]
    private long? _calculatedFolderSizeBytes;

    public string FormattedSize => IsDirectory
        ? (CalculatedFolderSizeBytes.HasValue ? FormattingHelper.FormatBytes(CalculatedFolderSizeBytes.Value) : "—")
        : FormattingHelper.FormatBytes(Model.SizeBytes);

    public string FormattedDate => FormattingHelper.FormatTimestamp(LastWriteTime);

    [ObservableProperty]
    private BitmapSource? _icon;

    [ObservableProperty]
    private BitmapSource? _thumbnail;

    [ObservableProperty]
    private ImageSource? _folderVectorIcon;

    [ObservableProperty]
    private string? _customTagLabel;

    [ObservableProperty]
    private bool _isCut;

    [ObservableProperty]
    private bool _isRenaming;

    [ObservableProperty]
    private string _editName;

    public ImageSource? DisplayIcon => IsDirectory
        ? FolderVectorIcon
        : (ImageSource?)Icon ?? _iconProvider.GetGenericFileIcon();

    public ImageSource? DisplayThumbnail => IsDirectory
        ? FolderVectorIcon
        : (ImageSource?)Thumbnail ?? (ImageSource?)Icon ?? _iconProvider.GetGenericFileIcon();

    public FileItemViewModel(
        FileSystemItem model,
        IIconService iconService,
        IIconProviderService iconProvider,
        IThemeService themeService)
    {
        Model = model;
        _iconService = iconService;
        _iconProvider = iconProvider;
        _themeService = themeService;
        _editName = model.Name;

        if (IsDirectory)
        {
            RefreshFolderPersonalization();
        }
    }

    partial void OnCalculatedFolderSizeBytesChanged(long? value)
    {
        OnPropertyChanged(nameof(FormattedSize));
        OnPropertyChanged(nameof(SizeBytes));
    }

    partial void OnIconChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(DisplayIcon));
        OnPropertyChanged(nameof(DisplayThumbnail));
    }

    partial void OnThumbnailChanged(BitmapSource? value)
    {
        OnPropertyChanged(nameof(DisplayThumbnail));
    }

    partial void OnFolderVectorIconChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(DisplayIcon));
        OnPropertyChanged(nameof(DisplayThumbnail));
    }

    public void RefreshFolderPersonalization()
    {
        if (!IsDirectory) return;

        FolderVectorIcon = _iconProvider.GetFolderIcon(FullPath, _isDirectoryEmpty);
        CustomTagLabel = _themeService.GetFolderOverride(FullPath)?.TagLabel;
    }

    public void EnsureIconLoaded(CancellationToken cancellationToken)
    {
        if (IsDirectory)
        {
            EnsureFolderEmptyStateChecked(cancellationToken);
            return;
        }

        if (Icon is not null || Interlocked.CompareExchange(ref _iconRequested, 1, 0) != 0)
        {
            return;
        }

        _ = LoadBitmapAsync(pixelSize: 24, preferThumbnail: false, isThumbnailSlot: false, cancellationToken);
    }

    public void EnsureThumbnailLoaded(CancellationToken cancellationToken)
    {
        if (IsDirectory)
        {
            EnsureFolderEmptyStateChecked(cancellationToken);
            return;
        }

        if (Thumbnail is not null || Interlocked.CompareExchange(ref _thumbnailRequested, 1, 0) != 0)
        {
            return;
        }

        _ = LoadBitmapAsync(pixelSize: 96, preferThumbnail: true, isThumbnailSlot: true, cancellationToken);
    }

    private void EnsureFolderEmptyStateChecked(CancellationToken cancellationToken)
    {
        if (_isDirectoryEmpty.HasValue || Interlocked.CompareExchange(ref _emptyCheckRequested, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            var isEmpty = await _iconProvider.IsDirectoryEmptyAsync(FullPath, cancellationToken).ConfigureAwait(false);
            if (cancellationToken.IsCancellationRequested) return;

            _isDirectoryEmpty = isEmpty;
            if (isEmpty)
            {
                var dispatcher = Application.Current?.Dispatcher;
                if (dispatcher is not null)
                {
                    await dispatcher.InvokeAsync(
                        RefreshFolderPersonalization,
                        System.Windows.Threading.DispatcherPriority.Background);
                }
            }
        }, cancellationToken);
    }

    private async Task LoadBitmapAsync(int pixelSize, bool preferThumbnail, bool isThumbnailSlot, CancellationToken ct)
    {
        try
        {
            var bmp = await _iconService.GetThumbnailOrIconAsync(
                FullPath,
                IsDirectory,
                pixelSize,
                preferThumbnail,
                ct).ConfigureAwait(false);

            if (bmp is null || ct.IsCancellationRequested)
            {
                return;
            }

            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return;
            }

            await dispatcher.InvokeAsync(() =>
            {
                if (isThumbnailSlot)
                {
                    Thumbnail = bmp;
                    Icon ??= bmp;
                }
                else
                {
                    Icon = bmp;
                }
            }, System.Windows.Threading.DispatcherPriority.Background);
        }
        catch
        {
            // Swallow icon load cancellation or transient IO errors; NothingGenericFileIcon remains visible.
        }
    }
}
