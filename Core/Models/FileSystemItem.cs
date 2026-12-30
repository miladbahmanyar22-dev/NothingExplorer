using System.IO;
using System.Text.Json.Serialization;
using System.Windows.Media;

namespace NothingExplorer.Core.Models;

public enum FileViewMode
{
    Details,
    Grid,
    Tiles
}

public enum SortField
{
    Name,
    DateModified,
    Type,
    Size
}

public enum SortDirection
{
    Ascending,
    Descending
}

public enum AppTheme
{
    Dark,
    Light
}

public enum UiDensity
{
    Compact,
    Standard,
    Relaxed
}

public enum WindowBackdropMode
{
    SolidMatte,
    Mica,
    Acrylic
}

public sealed record FolderCustomization
{
    public string BodyColorHex { get; init; } = "#F4F4F4";
    public string TabColorHex { get; init; } = "#46464C";
    public string DotColorHex { get; init; } = "#D71921";
    public bool ShowDot { get; init; } = true;
    public string? TagLabel { get; init; }
}

public sealed record FileSystemItem
{
    public required string FullPath { get; init; }
    public required string Name { get; init; }
    public required string Extension { get; init; }
    public required string TypeDescription { get; init; }
    public required bool IsDirectory { get; init; }
    public required bool IsHidden { get; init; }
    public required bool IsSystem { get; init; }
    public required long SizeBytes { get; init; }
    public required DateTime LastWriteTime { get; init; }
    public required DateTime CreationTime { get; init; }
    public required FileAttributes Attributes { get; init; }

    public string DisplayExtension => IsDirectory
        ? "DIR"
        : string.IsNullOrEmpty(Extension)
            ? "FILE"
            : Extension.TrimStart('.').ToUpperInvariant();
}

public sealed record DirectorySnapshot
{
    public required string Path { get; init; }
    public required IReadOnlyList<FileSystemItem> Items { get; init; }
    public required DateTime CapturedAtUtc { get; init; }
    public required int FolderCount { get; init; }
    public required int FileCount { get; init; }
    public required long TotalFileBytes { get; init; }
}

public sealed record DriveMetrics
{
    public required string RootPath { get; init; }
    public required string VolumeLabel { get; init; }
    public required string DriveFormat { get; init; }
    public required DriveType DriveType { get; init; }
    public required long TotalBytes { get; init; }
    public required long FreeBytes { get; init; }
    public required bool IsReady { get; init; }

    public long UsedBytes => Math.Max(0, TotalBytes - FreeBytes);
    public double UsedRatio => TotalBytes > 0 ? Math.Clamp((double)UsedBytes / TotalBytes, 0.0, 1.0) : 0.0;
    public bool IsLowSpace => UsedRatio >= 0.85;
    public string DriveLetter => RootPath.TrimEnd('\\');
    public string DisplayName => string.IsNullOrWhiteSpace(VolumeLabel)
        ? $"Local Disk ({DriveLetter})"
        : $"{VolumeLabel} ({DriveLetter})";
}

public sealed record QuickAccessPin
{
    public required string Name { get; init; }
    public required string Path { get; init; }
    public required string IconGlyph { get; init; }

    [JsonIgnore]
    public ImageSource? IconImage { get; init; }
}

public sealed class AppSettings
{
    public AppTheme Theme { get; set; } = AppTheme.Dark;
    public FileViewMode DefaultViewMode { get; set; } = FileViewMode.Details;
    public SortField SortField { get; set; } = SortField.Name;
    public SortDirection SortDirection { get; set; } = SortDirection.Ascending;
    public bool ShowHiddenFiles { get; set; } = false;
    public bool ShowFileExtensions { get; set; } = true;
    public bool ShowDirectoryTree { get; set; } = true;
    public bool ThisPcTelemetryExpanded { get; set; } = true;
    public bool ThisPcFoldersExpanded { get; set; } = true;
    public bool ProToolsExpanded { get; set; } = false;
    public bool CalculateFolderSizes { get; set; } = false;
    public bool VerifyTransferSha256 { get; set; } = false;
    public bool InterceptWinE { get; set; } = false;
    public string AccentColorHex { get; set; } = "#D71921";
    public string DefaultFolderBodyHex { get; set; } = "#F4F4F4";
    public string DefaultFolderTabHex { get; set; } = "#46464C";
    public bool ShowFolderAccentDot { get; set; } = true;
    public UiDensity Density { get; set; } = UiDensity.Standard;
    public double CardCornerRadius { get; set; } = 12.0;
    public double FileFontSize { get; set; } = 13.0;
    public WindowBackdropMode BackdropMode { get; set; } = WindowBackdropMode.SolidMatte;
    public double SidebarWidth { get; set; } = 264;
    public List<QuickAccessPin> CustomPins { get; set; } = [];
    public Dictionary<string, FolderCustomization> FolderOverrides { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
