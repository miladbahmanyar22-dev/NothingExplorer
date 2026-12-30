using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;

namespace NothingExplorer.ViewModels;

public sealed record ColorSwatchOption(string Name, string BodyHex, string TabHex);

public sealed partial class FolderCustomizeViewModel : ObservableObject
{
    private readonly IThemeService _themeService;
    private readonly ISettingsService _settingsService;

    public IReadOnlyList<ColorSwatchOption> FolderSwatches { get; } =
    [
        new("Alabaster", "#F4F4F4", "#46464C"),
        new("Carbon", "#2C2C30", "#18181B"),
        new("Nothing Red", "#D71921", "#7F0D12"),
        new("Cobalt", "#3B82F6", "#1D4ED8"),
        new("Signal Green", "#22C55E", "#15803D"),
        new("Amber", "#F59E0B", "#B45309"),
        new("Violet", "#8B5CF6", "#5B21B6"),
        new("Cyan", "#06B6D4", "#0E7490")
    ];

    public IReadOnlyList<string> DotSwatches { get; } =
    [
        "#D71921", "#F4F4F4", "#0A0A0A", "#22C55E", "#3B82F6", "#F59E0B", "#A855F7"
    ];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _targetFolderPath = string.Empty;

    [ObservableProperty]
    private string _targetFolderName = string.Empty;

    [ObservableProperty]
    private string _bodyColorHex = "#F4F4F4";

    [ObservableProperty]
    private string _tabColorHex = "#46464C";

    [ObservableProperty]
    private string _dotColorHex = "#D71921";

    [ObservableProperty]
    private bool _showDot = true;

    [ObservableProperty]
    private string _tagLabel = string.Empty;

    [ObservableProperty]
    private DrawingImage? _previewIcon;

    [ObservableProperty]
    private bool _hasExistingOverride;

    public FolderCustomizeViewModel(IThemeService themeService, ISettingsService settingsService)
    {
        _themeService = themeService;
        _settingsService = settingsService;
    }

    partial void OnBodyColorHexChanged(string value) => UpdatePreview();
    partial void OnTabColorHexChanged(string value) => UpdatePreview();
    partial void OnDotColorHexChanged(string value) => UpdatePreview();
    partial void OnShowDotChanged(bool value) => UpdatePreview();

    public void OpenForFolder(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        TargetFolderPath = folderPath;
        TargetFolderName = Path.GetFileName(folderPath.TrimEnd('\\')) is { Length: > 0 } leaf ? leaf : folderPath;

        var existing = _themeService.GetFolderOverride(folderPath);
        HasExistingOverride = existing is not null;

        if (existing is not null)
        {
            BodyColorHex = existing.BodyColorHex;
            TabColorHex = existing.TabColorHex;
            DotColorHex = existing.DotColorHex;
            ShowDot = existing.ShowDot;
            TagLabel = existing.TagLabel ?? string.Empty;
        }
        else
        {
            var s = _settingsService.Current;
            BodyColorHex = s.DefaultFolderBodyHex;
            TabColorHex = s.DefaultFolderTabHex;
            DotColorHex = s.AccentColorHex;
            ShowDot = s.ShowFolderAccentDot;
            TagLabel = string.Empty;
        }

        UpdatePreview();
        IsOpen = true;
    }

    [RelayCommand]
    private void SelectFolderSwatch(ColorSwatchOption? swatch)
    {
        if (swatch is null) return;
        BodyColorHex = swatch.BodyHex;
        TabColorHex = swatch.TabHex;
    }

    [RelayCommand]
    private void SelectDotSwatch(string? hex)
    {
        if (!string.IsNullOrWhiteSpace(hex))
        {
            DotColorHex = hex;
            ShowDot = true;
        }
    }

    [RelayCommand]
    private void Apply()
    {
        if (string.IsNullOrWhiteSpace(TargetFolderPath)) return;

        var trimmedTag = string.IsNullOrWhiteSpace(TagLabel) ? null : TagLabel.Trim().ToUpperInvariant();
        _themeService.SetFolderOverride(TargetFolderPath, new FolderCustomization
        {
            BodyColorHex = BodyColorHex,
            TabColorHex = TabColorHex,
            DotColorHex = DotColorHex,
            ShowDot = ShowDot,
            TagLabel = trimmedTag
        });

        IsOpen = false;
    }

    [RelayCommand]
    private void ResetToDefault()
    {
        if (!string.IsNullOrWhiteSpace(TargetFolderPath))
        {
            _themeService.SetFolderOverride(TargetFolderPath, null);
        }

        IsOpen = false;
    }

    [RelayCommand]
    public void Close() => IsOpen = false;

    private void UpdatePreview()
    {
        PreviewIcon = FolderIconFactory.GetOrCreate(BodyColorHex, TabColorHex, DotColorHex, ShowDot);
    }
}
