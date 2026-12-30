using System.Collections.Concurrent;
using System.Windows;
using System.Windows.Media;

namespace NothingExplorer.Core.Helpers;

/// <summary>
/// Dynamically builds and caches frozen Nothing OS layered 64x64 vector folder icons
/// for both the global default folder theme and per-folder custom overrides.
/// </summary>
public static class FolderIconFactory
{
    private static readonly ConcurrentDictionary<string, DrawingImage> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static DrawingImage GetOrCreate(string bodyHex, string tabHex, string dotHex, bool showDot)
    {
        var key = $"{bodyHex}|{tabHex}|{dotHex}|{showDot}";
        return Cache.GetOrAdd(key, _ => BuildDrawingImage(bodyHex, tabHex, dotHex, showDot));
    }

    public static Color ParseHex(string? hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            return fallback;
        }

        try
        {
            var normalized = hex.Trim();
            if (!normalized.StartsWith('#'))
            {
                normalized = "#" + normalized;
            }

            if (ColorConverter.ConvertFromString(normalized) is Color parsed)
            {
                return parsed;
            }
        }
        catch
        {
            // Fallback to default color on malformed hex.
        }

        return fallback;
    }

    private static DrawingImage BuildDrawingImage(string bodyHex, string tabHex, string dotHex, bool showDot)
    {
        var bodyTop = ParseHex(bodyHex, Color.FromRgb(0xF4, 0xF4, 0xF4));
        var bodyBottom = Darken(bodyTop, 0.87);
        var borderColor = Darken(bodyTop, 0.74);
        var tabColor = ParseHex(tabHex, Darken(bodyTop, 0.35));
        var dotColor = ParseHex(dotHex, Color.FromRgb(0xD7, 0x19, 0x21));

        var group = new DrawingGroup();

        // Invisible 64x64 alignment frame
        group.Children.Add(new GeometryDrawing(
            Brushes.Transparent,
            null,
            new RectangleGeometry(new Rect(0, 0, 64, 64))));

        // Back layer (folder tab)
        var tabBrush = new SolidColorBrush(tabColor);
        tabBrush.Freeze();
        group.Children.Add(new GeometryDrawing(
            tabBrush,
            null,
            new RectangleGeometry(new Rect(6, 12, 32, 22), 6, 6)));

        // Front layer (main folder body with subtle industrial gradient)
        var bodyBrush = new LinearGradientBrush(bodyTop, bodyBottom, new Point(0, 0), new Point(1, 1));
        bodyBrush.Freeze();
        var borderBrush = new SolidColorBrush(borderColor);
        borderBrush.Freeze();
        var borderPen = new Pen(borderBrush, 1.2);
        borderPen.Freeze();

        group.Children.Add(new GeometryDrawing(
            bodyBrush,
            borderPen,
            new RectangleGeometry(new Rect(6, 20, 52, 32), 8, 8)));

        // Signature Nothing OS focus dot
        if (showDot)
        {
            var dotBrush = new SolidColorBrush(dotColor);
            dotBrush.Freeze();
            group.Children.Add(new GeometryDrawing(
                dotBrush,
                null,
                new EllipseGeometry(new Point(48, 29), 3.5, 3.5)));
        }

        group.Freeze();
        var image = new DrawingImage(group);
        image.Freeze();
        return image;
    }

    private static Color Darken(Color c, double factor)
    {
        return Color.FromRgb(
            (byte)Math.Clamp(c.R * factor, 0, 255),
            (byte)Math.Clamp(c.G * factor, 0, 255),
            (byte)Math.Clamp(c.B * factor, 0, 255));
    }
}
