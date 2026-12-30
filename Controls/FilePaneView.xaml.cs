using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using NothingExplorer.Core.Models;
using NothingExplorer.ViewModels;

namespace NothingExplorer.Controls;

public partial class FilePaneView : UserControl
{
    private bool _isMarqueeSelecting;
    private Point _marqueeOrigin;
    private Point _dragStartPoint;
    private bool _isPotentialDrag;

    public event EventHandler<FilePaneViewModel>? PaneFocused;
    public event EventHandler<FileItemViewModel?>? PrimarySelectionChanged;

    private FilePaneViewModel? _boundPane;

    public FilePaneView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
    }

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (_boundPane is not null)
        {
            _boundPane.PropertyChanged -= BoundPane_PropertyChanged;
        }

        _boundPane = e.NewValue as FilePaneViewModel;
        if (_boundPane is not null)
        {
            _boundPane.PropertyChanged += BoundPane_PropertyChanged;
            AnimateTelemetrySection(_boundPane.IsThisPcTelemetryExpanded, instant: true);
            AnimateFoldersSection(_boundPane.IsThisPcFoldersExpanded, instant: true);
        }
    }

    private void BoundPane_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundPane is null) return;

        if (e.PropertyName == nameof(FilePaneViewModel.IsThisPcTelemetryExpanded))
        {
            AnimateTelemetrySection(_boundPane.IsThisPcTelemetryExpanded, instant: false);
        }
        else if (e.PropertyName == nameof(FilePaneViewModel.IsThisPcFoldersExpanded))
        {
            AnimateFoldersSection(_boundPane.IsThisPcFoldersExpanded, instant: false);
        }
    }

    private void AnimateTelemetrySection(bool expand, bool instant)
    {
        const double expandedHeight = 116;
        if (instant)
        {
            ThisPcTelemetryBody.BeginAnimation(HeightProperty, null);
            ThisPcTelemetryBody.BeginAnimation(OpacityProperty, null);
            ThisPcTelemetryBody.Height = expand ? double.NaN : 0;
            ThisPcTelemetryBody.Opacity = expand ? 1 : 0;
            TelemetryBodySlide.Y = expand ? 0 : -10;
            TelemetryChevronRotate.Angle = expand ? 90 : 0;
            TelemetryRightChevronRotate.Angle = expand ? 180 : 0;
            return;
        }

        var ease = new CubicEase { EasingMode = expand ? EasingMode.EaseOut : EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(expand ? 240 : 180);

        if (expand)
        {
            ThisPcTelemetryGrid.Measure(new Size(Math.Max(400, ActualWidth), double.PositiveInfinity));
            var targetH = Math.Max(expandedHeight, ThisPcTelemetryGrid.DesiredSize.Height + 12);
            var hAnim = new DoubleAnimation(ThisPcTelemetryBody.ActualHeight, targetH, dur) { EasingFunction = ease };
            hAnim.Completed += (_, _) =>
            {
                if (_boundPane?.IsThisPcTelemetryExpanded == true)
                {
                    ThisPcTelemetryBody.BeginAnimation(HeightProperty, null);
                    ThisPcTelemetryBody.Height = double.NaN;
                }
            };
            ThisPcTelemetryBody.BeginAnimation(HeightProperty, hAnim);
        }
        else
        {
            ThisPcTelemetryBody.BeginAnimation(HeightProperty, new DoubleAnimation(ThisPcTelemetryBody.ActualHeight, 0, dur) { EasingFunction = ease });
        }

        ThisPcTelemetryBody.BeginAnimation(OpacityProperty, new DoubleAnimation(ThisPcTelemetryBody.Opacity, expand ? 1 : 0, dur) { EasingFunction = ease });
        TelemetryBodySlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(expand ? -10 : 0, expand ? 0 : -10, dur) { EasingFunction = ease });
        TelemetryChevronRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(expand ? 90 : 0, dur) { EasingFunction = ease });
        TelemetryRightChevronRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(expand ? 180 : 0, dur) { EasingFunction = ease });
    }

    private void AnimateFoldersSection(bool expand, bool instant)
    {
        ThisPcFoldersItems.Measure(new Size(Math.Max(400, ActualWidth), double.PositiveInfinity));
        var targetHeight = Math.Max(128, ThisPcFoldersItems.DesiredSize.Height);

        if (instant)
        {
            ThisPcFoldersBody.BeginAnimation(HeightProperty, null);
            ThisPcFoldersBody.BeginAnimation(OpacityProperty, null);
            ThisPcFoldersBody.Height = expand ? double.NaN : 0;
            ThisPcFoldersBody.Opacity = expand ? 1 : 0;
            ThisPcFoldersBody.Margin = expand ? new Thickness(0, 0, 0, 14) : new Thickness(0, 0, 0, 6);
            FoldersBodySlide.Y = expand ? 0 : -10;
            FoldersChevronRotate.Angle = expand ? 90 : 0;
            return;
        }

        var ease = new CubicEase { EasingMode = expand ? EasingMode.EaseOut : EasingMode.EaseIn };
        var dur = TimeSpan.FromMilliseconds(expand ? 250 : 190);

        if (expand)
        {
            ThisPcFoldersBody.Margin = new Thickness(0, 0, 0, 14);
            var hAnim = new DoubleAnimation(ThisPcFoldersBody.ActualHeight, targetHeight, dur) { EasingFunction = ease };
            hAnim.Completed += (_, _) =>
            {
                if (_boundPane?.IsThisPcFoldersExpanded == true)
                {
                    ThisPcFoldersBody.BeginAnimation(HeightProperty, null);
                    ThisPcFoldersBody.Height = double.NaN;
                }
            };
            ThisPcFoldersBody.BeginAnimation(HeightProperty, hAnim);
        }
        else
        {
            var hAnim = new DoubleAnimation(ThisPcFoldersBody.ActualHeight, 0, dur) { EasingFunction = ease };
            hAnim.Completed += (_, _) =>
            {
                if (_boundPane?.IsThisPcFoldersExpanded == false)
                {
                    ThisPcFoldersBody.Margin = new Thickness(0, 0, 0, 6);
                }
            };
            ThisPcFoldersBody.BeginAnimation(HeightProperty, hAnim);
        }

        ThisPcFoldersBody.BeginAnimation(OpacityProperty, new DoubleAnimation(ThisPcFoldersBody.Opacity, expand ? 1 : 0, dur) { EasingFunction = ease });
        FoldersBodySlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(expand ? -10 : 0, expand ? 0 : -10, dur) { EasingFunction = ease });
        FoldersChevronRotate.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(expand ? 90 : 0, dur) { EasingFunction = ease });
    }

    private FilePaneViewModel? Pane => DataContext as FilePaneViewModel;

    public ListBox ActiveListBox => Pane?.ViewMode switch
    {
        FileViewMode.Grid => GridListBox,
        FileViewMode.Tiles => TilesListBox,
        _ => DetailsListBox
    };

    public void SelectAll() => ActiveListBox.SelectAll();

    private void Pane_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (Pane is not null)
        {
            PaneFocused?.Invoke(this, Pane);
        }
    }

    private void FileItemContainer_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileItemViewModel item } && Pane is not null)
        {
            item.EnsureIconLoaded(Pane.ActiveNavigationToken);
        }
    }

    private void FileItemThumbnail_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: FileItemViewModel item } && Pane is not null)
        {
            item.EnsureThumbnailLoaded(Pane.ActiveNavigationToken);
        }
    }

    private void FileList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is ListBox lb && Pane is not null)
        {
            var selected = lb.SelectedItems.OfType<FileItemViewModel>().ToList();
            Pane.UpdateSelection(selected);
            PrimarySelectionChanged?.Invoke(this, Pane.PrimarySelectedItem);
        }
    }

    private void FileList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (Pane is null) return;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: FileItemViewModel item })
        {
            _ = Pane.OpenItemAsync(item);
        }
    }

    // ==================== STA-ISOLATED NATIVE SHELL CONTEXT MENU ====================
    private void ThisPcDriveCard_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Pane is null || sender is not FrameworkElement { DataContext: DriveCardViewModel drive })
        {
            return;
        }

        var screenPoint = PointToScreen(e.GetPosition(this));
        var ownerHwnd = Window.GetWindow(this) is { } win
            ? new WindowInteropHelper(win).Handle
            : IntPtr.Zero;

        e.Handled = true;
        _ = Pane.ShowDriveContextMenuAsync(drive.RootPath, screenPoint, ownerHwnd);
    }

    private void ViewportHost_MouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Pane is null || Pane.IsThisPcView) return;

        var clickedItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (clickedItem is not null && !clickedItem.IsSelected)
        {
            ActiveListBox.SelectedItems.Clear();
            clickedItem.IsSelected = true;
        }
        else if (clickedItem is null)
        {
            ActiveListBox.SelectedItems.Clear();
        }

        var screenPoint = PointToScreen(e.GetPosition(this));
        var ownerHwnd = Window.GetWindow(this) is { } win
            ? new WindowInteropHelper(win).Handle
            : IntPtr.Zero;

        e.Handled = true;
        _ = Pane.ShowNativeContextMenuAsync(screenPoint, ownerHwnd);
    }

    // ==================== INLINE RENAME (F2) ====================
    private void RenameTextBox_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (sender is TextBox tb && tb.IsVisible)
        {
            Dispatcher.BeginInvoke(() =>
            {
                tb.Focus();
                var dotIndex = tb.Text.LastIndexOf('.');
                if (tb.DataContext is FileItemViewModel { IsDirectory: false } && dotIndex > 0)
                {
                    tb.Select(0, dotIndex);
                }
                else
                {
                    tb.SelectAll();
                }
            });
        }
    }

    private void RenameTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (sender is TextBox { DataContext: FileItemViewModel item } && Pane is not null)
        {
            if (e.Key == Key.Enter)
            {
                _ = Pane.CommitRenameAsync(item);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape)
            {
                Pane.CancelRename(item);
                e.Handled = true;
            }
        }
    }

    private void RenameTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is TextBox { DataContext: FileItemViewModel { IsRenaming: true } item } && Pane is not null)
        {
            _ = Pane.CommitRenameAsync(item);
        }
    }

    // ==================== MARQUEE SELECTION + OS DRAG-OUT ====================
    private void ViewportHost_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (Pane is { IsThisPcView: true })
        {
            return;
        }

        if (FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) is not null ||
            e.OriginalSource is TextBox)
        {
            return;
        }

        var clickedItem = FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject);
        if (clickedItem is not null)
        {
            _isPotentialDrag = true;
            _dragStartPoint = e.GetPosition(this);
            return;
        }

        _isPotentialDrag = false;
        _isMarqueeSelecting = true;
        _marqueeOrigin = e.GetPosition(ViewportHost);
        ActiveListBox.SelectedItems.Clear();

        Canvas.SetLeft(MarqueeRect, _marqueeOrigin.X);
        Canvas.SetTop(MarqueeRect, _marqueeOrigin.Y);
        MarqueeRect.Width = 0;
        MarqueeRect.Height = 0;
        MarqueeRect.Visibility = Visibility.Visible;
        ViewportHost.CaptureMouse();
    }

    private void ViewportHost_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_isPotentialDrag && e.LeftButton == MouseButtonState.Pressed && Pane is not null)
        {
            var pos = e.GetPosition(this);
            if (Math.Abs(pos.X - _dragStartPoint.X) > SystemParameters.MinimumHorizontalDragDistance ||
                Math.Abs(pos.Y - _dragStartPoint.Y) > SystemParameters.MinimumVerticalDragDistance)
            {
                _isPotentialDrag = false;
                var paths = Pane.SelectedItems.Select(i => i.FullPath).ToArray();
                if (paths.Length > 0)
                {
                    var data = new DataObject(DataFormats.FileDrop, paths);
                    DragDrop.DoDragDrop(ActiveListBox, data, DragDropEffects.Copy | DragDropEffects.Move);
                }
            }

            return;
        }

        if (!_isMarqueeSelecting) return;

        var current = e.GetPosition(ViewportHost);
        var x = Math.Min(_marqueeOrigin.X, current.X);
        var y = Math.Min(_marqueeOrigin.Y, current.Y);
        var w = Math.Abs(current.X - _marqueeOrigin.X);
        var h = Math.Abs(current.Y - _marqueeOrigin.Y);

        Canvas.SetLeft(MarqueeRect, x);
        Canvas.SetTop(MarqueeRect, y);
        MarqueeRect.Width = w;
        MarqueeRect.Height = h;

        var selectionBox = new Rect(x, y, w, h);
        var lb = ActiveListBox;

        for (int i = 0; i < lb.Items.Count; i++)
        {
            if (lb.ItemContainerGenerator.ContainerFromIndex(i) is ListBoxItem container)
            {
                var topLeft = container.TranslatePoint(new Point(0, 0), ViewportHost);
                var bounds = new Rect(topLeft, new Size(container.ActualWidth, container.ActualHeight));
                container.IsSelected = selectionBox.IntersectsWith(bounds);
            }
        }
    }

    private void ViewportHost_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _isPotentialDrag = false;
        if (!_isMarqueeSelecting) return;

        _isMarqueeSelecting = false;
        MarqueeRect.Visibility = Visibility.Collapsed;
        ViewportHost.ReleaseMouseCapture();
    }

    // ==================== OS-WIDE DRAG-IN & DROP ====================
    private void Pane_DragOver(object sender, DragEventArgs e)
    {
        if (e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            e.Effects = (e.KeyStates & DragDropKeyStates.ControlKey) != 0
                ? DragDropEffects.Copy
                : DragDropEffects.Move;
            e.Handled = true;
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
    }

    private void Pane_Drop(object sender, DragEventArgs e)
    {
        if (Pane is null || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        if (e.Data.GetData(DataFormats.FileDrop) is not string[] droppedPaths || droppedPaths.Length == 0)
        {
            return;
        }

        string? targetSubFolder = null;
        if (FindAncestor<ListBoxItem>(e.OriginalSource as DependencyObject) is { DataContext: FileItemViewModel { IsDirectory: true } dirItem })
        {
            targetSubFolder = dirItem.FullPath;
        }

        bool forceCopy = (e.KeyStates & DragDropKeyStates.ControlKey) != 0;
        e.Handled = true;
        _ = Pane.DropItemsAsync(droppedPaths, targetSubFolder, forceCopy);
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
            {
                return match;
            }

            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }
}
