using System.Windows;
using System.Windows.Media;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Core.Models;
using NothingExplorer.Native;

namespace NothingExplorer.Core.Services;

public sealed class ThemeService : IThemeService
{
    private const string DarkThemeUri = "Themes/NothingDark.xaml";
    private const string LightThemeUri = "Themes/NothingLight.xaml";

    private readonly ISettingsService _settingsService;

    public AppTheme CurrentTheme { get; private set; } = AppTheme.Dark;
    public event EventHandler<AppTheme>? ThemeChanged;
    public event EventHandler? PersonalizationChanged;

    public ThemeService(ISettingsService settingsService)
    {
        _settingsService = settingsService;
        CurrentTheme = settingsService.Current.Theme;

        // Ensure case-insensitive dictionary after JSON deserialization.
        if (_settingsService.Current.FolderOverrides.Comparer != StringComparer.OrdinalIgnoreCase)
        {
            _settingsService.Current.FolderOverrides = new Dictionary<string, FolderCustomization>(
                _settingsService.Current.FolderOverrides,
                StringComparer.OrdinalIgnoreCase);
        }
    }

    public void ApplyTheme(AppTheme theme)
    {
        CurrentTheme = theme;
        _settingsService.Current.Theme = theme;
        _settingsService.Save();

        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var merged = app.Resources.MergedDictionaries;
        ResourceDictionary? existingTheme = null;

        foreach (var dict in merged)
        {
            if (dict.Source?.OriginalString is { } src &&
                (src.EndsWith(DarkThemeUri, StringComparison.OrdinalIgnoreCase) ||
                 src.EndsWith(LightThemeUri, StringComparison.OrdinalIgnoreCase)))
            {
                existingTheme = dict;
                break;
            }
        }

        var targetUri = new Uri(theme == AppTheme.Dark ? DarkThemeUri : LightThemeUri, UriKind.Relative);
        var newDict = new ResourceDictionary { Source = targetUri };

        if (existingTheme is not null)
        {
            var index = merged.IndexOf(existingTheme);
            merged.RemoveAt(index);
            merged.Insert(index, newDict);
        }
        else
        {
            merged.Insert(0, newDict);
        }

        ApplyPersonalization();

        ThemeChanged?.Invoke(this, theme);
    }

    public void ApplyPersonalization()
    {
        var app = Application.Current;
        if (app is null)
        {
            return;
        }

        var s = _settingsService.Current;

        // Dynamic Accent Color
        var accent = FolderIconFactory.ParseHex(s.AccentColorHex, Color.FromRgb(0xD7, 0x19, 0x21));
        var accentBrush = new SolidColorBrush(accent);
        accentBrush.Freeze();

        var accentSoft = new SolidColorBrush(Color.FromArgb(0x26, accent.R, accent.G, accent.B));
        accentSoft.Freeze();

        var marqueeSoft = new SolidColorBrush(Color.FromArgb(0x20, accent.R, accent.G, accent.B));
        marqueeSoft.Freeze();

        app.Resources["NothingRedBrush"] = accentBrush;
        app.Resources["NothingRedSoftBrush"] = accentSoft;
        app.Resources["SelectionMarqueeFillBrush"] = marqueeSoft;

        // Dynamic Default Folder Vector Icon
        var defaultFolderIcon = FolderIconFactory.GetOrCreate(
            s.DefaultFolderBodyHex,
            s.DefaultFolderTabHex,
            s.AccentColorHex,
            s.ShowFolderAccentDot);
        app.Resources["NothingFolderIcon"] = defaultFolderIcon;

        // Dynamic Bento Geometry & Typography Density
        app.Resources["NothingCardCornerRadius"] = new CornerRadius(Math.Clamp(s.CardCornerRadius, 4, 20));
        app.Resources["FileItemFontSize"] = Math.Clamp(s.FileFontSize, 11, 16);
        app.Resources["DetailsRowHeight"] = s.Density switch
        {
            UiDensity.Compact => 28.0,
            UiDensity.Relaxed => 44.0,
            _ => 36.0
        };

        foreach (Window window in app.Windows)
        {
            ApplyWindowTheme(window);
        }

        PersonalizationChanged?.Invoke(this, EventArgs.Empty);
    }

    public DrawingImage GetFolderIcon(string? folderPath)
    {
        var s = _settingsService.Current;
        var custom = GetFolderOverride(folderPath);
        if (custom is not null)
        {
            return FolderIconFactory.GetOrCreate(
                custom.BodyColorHex,
                custom.TabColorHex,
                custom.DotColorHex,
                custom.ShowDot);
        }

        return FolderIconFactory.GetOrCreate(
            s.DefaultFolderBodyHex,
            s.DefaultFolderTabHex,
            s.AccentColorHex,
            s.ShowFolderAccentDot);
    }

    public FolderCustomization? GetFolderOverride(string? folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return null;
        }

        var key = NormalizeFolderKey(folderPath);
        return _settingsService.Current.FolderOverrides.TryGetValue(key, out var custom) ? custom : null;
    }

    public void SetFolderOverride(string folderPath, FolderCustomization? customization)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
        {
            return;
        }

        var key = NormalizeFolderKey(folderPath);
        if (customization is null)
        {
            _settingsService.Current.FolderOverrides.Remove(key);
        }
        else
        {
            _settingsService.Current.FolderOverrides[key] = customization;
        }

        _settingsService.Save();
        PersonalizationChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ToggleTheme()
    {
        ApplyTheme(CurrentTheme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark);
    }

    public void ApplyWindowTheme(Window window)
    {
        DwmWindowHelper.ApplyNothingWindowChrome(window, CurrentTheme == AppTheme.Dark, _settingsService.Current.BackdropMode);
    }

    private static string NormalizeFolderKey(string path) => path.Trim().TrimEnd('\\', '/');
}
