using System.Windows;
using System.Windows.Media;

namespace NothingExplorer.Controls;

/// <summary>
/// Nothing OS hardware-style segmented dotted/dashed progress bar for drive storage telemetry.
/// Switches active fill segments to Nothing Red (#D71921) when IsAlert is true (low disk space).
/// </summary>
public sealed class SegmentedDriveBar : FrameworkElement
{
    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio),
        typeof(double),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty SegmentCountProperty = DependencyProperty.Register(
        nameof(SegmentCount),
        typeof(int),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(22, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty IsAlertProperty = DependencyProperty.Register(
        nameof(IsAlert),
        typeof(bool),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty FillBrushProperty = DependencyProperty.Register(
        nameof(FillBrush),
        typeof(Brush),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty AlertBrushProperty = DependencyProperty.Register(
        nameof(AlertBrush),
        typeof(Brush),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xD7, 0x19, 0x21)), FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty TrackBrushProperty = DependencyProperty.Register(
        nameof(TrackBrush),
        typeof(Brush),
        typeof(SegmentedDriveBar),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x26, 0x26, 0x26)), FrameworkPropertyMetadataOptions.AffectsRender));

    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    public int SegmentCount
    {
        get => (int)GetValue(SegmentCountProperty);
        set => SetValue(SegmentCountProperty, value);
    }

    public bool IsAlert
    {
        get => (bool)GetValue(IsAlertProperty);
        set => SetValue(IsAlertProperty, value);
    }

    public Brush FillBrush
    {
        get => (Brush)GetValue(FillBrushProperty);
        set => SetValue(FillBrushProperty, value);
    }

    public Brush AlertBrush
    {
        get => (Brush)GetValue(AlertBrushProperty);
        set => SetValue(AlertBrushProperty, value);
    }

    public Brush TrackBrush
    {
        get => (Brush)GetValue(TrackBrushProperty);
        set => SetValue(TrackBrushProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var width = double.IsInfinity(availableSize.Width) ? 180 : availableSize.Width;
        return new Size(width, 6);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var count = Math.Max(4, SegmentCount);
        var width = ActualWidth;
        var height = Math.Max(4, ActualHeight);
        if (width <= 0) return;

        const double gap = 2.5;
        var totalGaps = gap * (count - 1);
        var segmentWidth = Math.Max(2.0, (width - totalGaps) / count);
        var filledCount = (int)Math.Round(Math.Clamp(Ratio, 0.0, 1.0) * count);
        var activeBrush = IsAlert ? AlertBrush : FillBrush;
        var radius = Math.Min(1.5, segmentWidth / 2.0);

        for (int i = 0; i < count; i++)
        {
            var x = i * (segmentWidth + gap);
            if (x + segmentWidth > width + 0.5)
            {
                break;
            }

            var rect = new Rect(x, 0, segmentWidth, height);
            dc.DrawRoundedRectangle(i < filledCount ? activeBrush : TrackBrush, null, rect, radius, radius);
        }
    }
}
