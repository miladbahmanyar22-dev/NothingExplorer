using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace NothingExplorer.Controls;

/// <summary>
/// True UI-virtualized WrapPanel (VirtualizingPanel + IScrollInfo) for Grid/Thumbnails and Tiles views.
/// Instantiates only visible containers plus a small recycle buffer so huge directories stay silky smooth.
/// </summary>
public sealed class VirtualizingWrapPanel : VirtualizingPanel, IScrollInfo
{
    public static readonly DependencyProperty ItemWidthProperty = DependencyProperty.Register(
        nameof(ItemWidth),
        typeof(double),
        typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(124.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public static readonly DependencyProperty ItemHeightProperty = DependencyProperty.Register(
        nameof(ItemHeight),
        typeof(double),
        typeof(VirtualizingWrapPanel),
        new FrameworkPropertyMetadata(126.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    public double ItemWidth
    {
        get => (double)GetValue(ItemWidthProperty);
        set => SetValue(ItemWidthProperty, value);
    }

    public double ItemHeight
    {
        get => (double)GetValue(ItemHeightProperty);
        set => SetValue(ItemHeightProperty, value);
    }

    private Size _extent = new(0, 0);
    private Size _viewport = new(0, 0);
    private Point _offset = new(0, 0);
    private int _itemsPerRow = 1;

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    protected override Size MeasureOverride(Size availableSize)
    {
        var itemsControl = ItemsControl.GetItemsOwner(this);
        var itemCount = itemsControl?.Items.Count ?? 0;

        var width = double.IsInfinity(availableSize.Width) ? 800 : Math.Max(1, availableSize.Width);
        var height = double.IsInfinity(availableSize.Height) ? 600 : Math.Max(1, availableSize.Height);

        _itemsPerRow = Math.Max(1, (int)Math.Floor(width / Math.Max(1, ItemWidth)));
        var totalRows = itemCount == 0 ? 0 : (int)Math.Ceiling((double)itemCount / _itemsPerRow);

        UpdateScrollInfo(new Size(width, height), new Size(width, totalRows * ItemHeight));

        if (itemCount == 0)
        {
            CleanUpItems(0, -1);
            return new Size(width, 0);
        }

        var firstVisibleRow = Math.Max(0, (int)Math.Floor(_offset.Y / ItemHeight) - 1);
        var lastVisibleRow = Math.Min(totalRows - 1, (int)Math.Floor((_offset.Y + _viewport.Height) / ItemHeight) + 1);

        var firstIndex = firstVisibleRow * _itemsPerRow;
        var lastIndex = Math.Min(itemCount - 1, ((lastVisibleRow + 1) * _itemsPerRow) - 1);

        // Touch InternalChildren first so ItemContainerGenerator is initialized properly.
        _ = InternalChildren;

        var generator = ItemContainerGenerator;
        var startPos = generator.GeneratorPositionFromIndex(firstIndex);
        int childIndex = startPos.Offset == 0 ? startPos.Index : startPos.Index + 1;

        using (generator.StartAt(startPos, GeneratorDirection.Forward, allowStartAtRealizedItem: true))
        {
            for (int itemIndex = firstIndex; itemIndex <= lastIndex; itemIndex++, childIndex++)
            {
                var child = generator.GenerateNext(out var newlyRealized) as UIElement;
                if (child is null) continue;

                if (newlyRealized)
                {
                    if (childIndex >= InternalChildren.Count)
                    {
                        AddInternalChild(child);
                    }
                    else
                    {
                        InsertInternalChild(childIndex, child);
                    }

                    generator.PrepareItemContainer(child);
                }

                child.Measure(new Size(ItemWidth, ItemHeight));
            }
        }

        CleanUpItems(firstIndex, lastIndex);

        return new Size(width, double.IsInfinity(availableSize.Height) ? _extent.Height : height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var generator = ItemContainerGenerator;
        for (int i = 0; i < InternalChildren.Count; i++)
        {
            var child = InternalChildren[i];
            var itemIndex = generator.IndexFromGeneratorPosition(new GeneratorPosition(i, 0));
            if (itemIndex < 0) continue;

            var row = itemIndex / _itemsPerRow;
            var col = itemIndex % _itemsPerRow;

            var x = col * ItemWidth - _offset.X;
            var y = row * ItemHeight - _offset.Y;
            child.Arrange(new Rect(x, y, ItemWidth, ItemHeight));
        }

        return finalSize;
    }

    protected override void OnItemsChanged(object sender, ItemsChangedEventArgs args)
    {
        base.OnItemsChanged(sender, args);
        if (args.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Remove)
        {
            SetVerticalOffset(0);
        }
    }

    private void CleanUpItems(int minDesiredGenerated, int maxDesiredGenerated)
    {
        var children = InternalChildren;
        var generator = ItemContainerGenerator;

        for (int i = children.Count - 1; i >= 0; i--)
        {
            var pos = new GeneratorPosition(i, 0);
            var itemIndex = generator.IndexFromGeneratorPosition(pos);
            if (itemIndex < minDesiredGenerated || itemIndex > maxDesiredGenerated)
            {
                generator.Remove(pos, 1);
                RemoveInternalChildRange(i, 1);
            }
        }
    }

    private void UpdateScrollInfo(Size viewport, Size extent)
    {
        bool changed = false;
        if (viewport != _viewport)
        {
            _viewport = viewport;
            changed = true;
        }

        if (extent != _extent)
        {
            _extent = extent;
            changed = true;
        }

        var maxY = Math.Max(0, _extent.Height - _viewport.Height);
        if (_offset.Y > maxY)
        {
            _offset.Y = maxY;
            changed = true;
        }

        if (changed)
        {
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    public void LineUp() => SetVerticalOffset(_offset.Y - ItemHeight / 2);
    public void LineDown() => SetVerticalOffset(_offset.Y + ItemHeight / 2);
    public void LineLeft() => SetHorizontalOffset(_offset.X - 20);
    public void LineRight() => SetHorizontalOffset(_offset.X + 20);
    public void PageUp() => SetVerticalOffset(_offset.Y - _viewport.Height);
    public void PageDown() => SetVerticalOffset(_offset.Y + _viewport.Height);
    public void PageLeft() => SetHorizontalOffset(_offset.X - _viewport.Width);
    public void PageRight() => SetHorizontalOffset(_offset.X + _viewport.Width);
    public void MouseWheelUp() => SetVerticalOffset(_offset.Y - 64);
    public void MouseWheelDown() => SetVerticalOffset(_offset.Y + 64);
    public void MouseWheelLeft() => SetHorizontalOffset(_offset.X - 48);
    public void MouseWheelRight() => SetHorizontalOffset(_offset.X + 48);

    public void SetHorizontalOffset(double offset)
    {
        var clamped = Math.Clamp(offset, 0, Math.Max(0, _extent.Width - _viewport.Width));
        if (Math.Abs(clamped - _offset.X) < 0.01) return;
        _offset.X = clamped;
        InvalidateArrange();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public void SetVerticalOffset(double offset)
    {
        var clamped = Math.Clamp(offset, 0, Math.Max(0, _extent.Height - _viewport.Height));
        if (Math.Abs(clamped - _offset.Y) < 0.01) return;
        _offset.Y = clamped;
        InvalidateMeasure();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}
