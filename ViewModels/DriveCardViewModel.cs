using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using NothingExplorer.Core.Helpers;
using NothingExplorer.Core.Models;

namespace NothingExplorer.ViewModels;

public sealed partial class DriveCardViewModel : ObservableObject
{
    public DriveMetrics Metrics { get; }
    public ImageSource? DriveIcon { get; }

    public string RootPath => Metrics.RootPath;
    public string DriveLetter => Metrics.DriveLetter;
    public string DisplayName => Metrics.DisplayName;
    public string DriveFormat => Metrics.DriveFormat;
    public double UsedRatio => Metrics.UsedRatio;
    public bool IsLowSpace => Metrics.IsLowSpace;
    public bool IsReady => Metrics.IsReady;

    public string DriveTypeBadge => Metrics.DriveType switch
    {
        DriveType.Fixed => "LOCAL",
        DriveType.Removable => "USB",
        DriveType.Network => "NET",
        DriveType.CDRom => "OPTICAL",
        DriveType.Ram => "RAM",
        _ => "DISK"
    };

    public string DriveIconGlyph => Metrics.DriveType switch
    {
        DriveType.Removable => "\uE88E",
        DriveType.Network => "\uE968",
        DriveType.CDRom => "\uE958",
        _ => "\uEDA2"
    };

    public string CapacityTelemetry => Metrics.IsReady
        ? $"{FormattingHelper.FormatBytes(Metrics.UsedBytes)} / {FormattingHelper.FormatBytes(Metrics.TotalBytes)}"
        : "OFFLINE";

    public string FreeSpaceTelemetry => Metrics.IsReady
        ? $"{FormattingHelper.FormatBytes(Metrics.FreeBytes)} FREE"
        : "NOT READY";

    public string UsedPercentTelemetry => Metrics.IsReady
        ? $"{Math.Round(Metrics.UsedRatio * 100):0}%"
        : "—";

    public DriveCardViewModel(DriveMetrics metrics, ImageSource? driveIcon = null)
    {
        Metrics = metrics;
        DriveIcon = driveIcon;
    }
}

public sealed record BreadcrumbSegmentViewModel(string DisplayName, string FullPath, bool IsLast);
