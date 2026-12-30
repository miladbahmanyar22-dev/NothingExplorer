using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using NothingExplorer.Controls;
using NothingExplorer.Core.Interfaces;
using NothingExplorer.Native;
using NothingExplorer.ViewModels;

namespace NothingExplorer;

public partial class MainWindow : Window
{
    private readonly IThemeService _themeService;
    private readonly IShellService _shellService;

    public MainWindow(IThemeService themeService, IShellService shellService)
    {
        _themeService = themeService;
        _shellService = shellService;
        InitializeComponent();
        DataContextChanged += MainWindow_DataContextChanged;
    }

    private void MainWindow_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is MainWindowViewModel oldVm)
        {
            oldVm.QuickLook.NavigateRelativeRequested -= QuickLook_NavigateRelativeRequested;
            oldVm.PropertyChanged -= ViewModel_PropertyChanged;
        }

        if (e.NewValue is MainWindowViewModel newVm)
        {
            newVm.QuickLook.NavigateRelativeRequested += QuickLook_NavigateRelativeRequested;
            newVm.PropertyChanged += ViewModel_PropertyChanged;
            AnimateProToolsDrawer(newVm.ProToolsExpanded, instant: true);
        }
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.ProToolsExpanded) && ViewModel is not null)
        {
            AnimateProToolsDrawer(ViewModel.ProToolsExpanded, instant: false);
        }
    }

    private void AnimateProToolsDrawer(bool expand, bool instant)
    {
        if (instant)
        {
            ProToolsDrawer.BeginAnimation(HeightProperty, null);
            ProToolsDrawer.BeginAnimation(OpacityProperty, null);
            ProToolsSlide.BeginAnimation(TranslateTransform.YProperty, null);

            ProToolsDrawer.Height = expand ? 38 : 0;
            ProToolsDrawer.Opacity = expand ? 1 : 0;
            ProToolsDrawer.Margin = expand ? new Thickness(0, 6, 0, 0) : new Thickness(0);
            ProToolsDrawer.BorderThickness = expand ? new Thickness(1) : new Thickness(0);
            ProToolsSlide.Y = expand ? 0 : -8;
            return;
        }

        if (expand)
        {
            ProToolsDrawer.Margin = new Thickness(0, 6, 0, 0);
            ProToolsDrawer.BorderThickness = new Thickness(1);
            var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
            var dur = TimeSpan.FromMilliseconds(220);

            ProToolsDrawer.BeginAnimation(HeightProperty, new DoubleAnimation(ProToolsDrawer.ActualHeight, 38, dur) { EasingFunction = easeOut });
            ProToolsDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(ProToolsDrawer.Opacity, 1, TimeSpan.FromMilliseconds(200)) { EasingFunction = easeOut });
            ProToolsSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(-8, 0, dur) { EasingFunction = easeOut });
        }
        else
        {
            var easeIn = new CubicEase { EasingMode = EasingMode.EaseIn };
            var dur = TimeSpan.FromMilliseconds(170);

            var heightAnim = new DoubleAnimation(ProToolsDrawer.ActualHeight, 0, dur) { EasingFunction = easeIn };
            heightAnim.Completed += (_, _) =>
            {
                if (ViewModel?.ProToolsExpanded == false)
                {
                    ProToolsDrawer.Margin = new Thickness(0);
                    ProToolsDrawer.BorderThickness = new Thickness(0);
                }
            };

            ProToolsDrawer.BeginAnimation(HeightProperty, heightAnim);
            ProToolsDrawer.BeginAnimation(OpacityProperty, new DoubleAnimation(ProToolsDrawer.Opacity, 0, TimeSpan.FromMilliseconds(140)) { EasingFunction = easeIn });
            ProToolsSlide.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(0, -8, dur) { EasingFunction = easeIn });
        }
    }

    private void QuickLook_NavigateRelativeRequested(object? sender, int delta)
    {
        NavigateQuickLookRelative(delta);
    }

    private void NavigateQuickLookRelative(int delta)
    {
        if (ViewModel is null || ActivePane is null || ActivePane.Items.Count == 0)
        {
            return;
        }

        var lb = ActivePaneView.ActiveListBox;
        var currentIndex = ActivePane.PrimarySelectedItem is { } current
            ? ActivePane.Items.IndexOf(current)
            : lb.SelectedIndex;

        if (currentIndex < 0)
        {
            currentIndex = 0;
        }

        var nextIndex = (currentIndex + delta + ActivePane.Items.Count) % ActivePane.Items.Count;
        var nextItem = ActivePane.Items[nextIndex];

        lb.SelectedItems.Clear();
        lb.SelectedItem = nextItem;
        lb.ScrollIntoView(nextItem);

        ViewModel.QuickLook.PositionTelemetry = $"{nextIndex + 1} / {ActivePane.Items.Count}";
        _ = ViewModel.QuickLook.PreviewItemAsync(nextItem);
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (ActivePane is null) return;

        // Native Mouse Side Buttons (Back / Forward)
        if (e.ChangedButton == MouseButton.XButton1)
        {
            if (ViewModel?.QuickLook.IsOpen == true)
            {
                NavigateQuickLookRelative(-1);
            }
            else if (ActivePane.GoBackCommand.CanExecute(null))
            {
                ActivePane.GoBackCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.ChangedButton == MouseButton.XButton2)
        {
            if (ViewModel?.QuickLook.IsOpen == true)
            {
                NavigateQuickLookRelative(+1);
            }
            else if (ActivePane.GoForwardCommand.CanExecute(null))
            {
                ActivePane.GoForwardCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private MainWindowViewModel? ViewModel => DataContext as MainWindowViewModel;
    private TabItemViewModel? ActiveTab => ViewModel?.ActiveTab;
    private FilePaneViewModel? ActivePane => ActiveTab?.ActivePane;
    private IntPtr WindowHandle => new WindowInteropHelper(this).Handle;

    private FilePaneView ActivePaneView =>
        ActiveTab is { IsSplitViewEnabled: true } && ReferenceEquals(ActivePane, ActiveTab.SecondaryPane)
            ? SecondaryPaneView
            : PrimaryPaneView;

    private void Window_SourceInitialized(object? sender, EventArgs e)
    {
        DwmWindowHelper.AttachMaximizeWorkAreaFix(this);
        _themeService.ApplyWindowTheme(this);
    }

    public void DismissStartupSplash(bool instant = false)
    {
        if (StartupOverlay.Visibility == Visibility.Collapsed)
        {
            return;
        }

        if (instant)
        {
            RootLayout.Effect = null;
            StartupOverlay.Visibility = Visibility.Collapsed;
            return;
        }

        var easeOut = new CubicEase { EasingMode = EasingMode.EaseOut };
        var blurDur = TimeSpan.FromMilliseconds(340);
        var fadeDur = TimeSpan.FromMilliseconds(290);

        var blurAnim = new DoubleAnimation(14, 0, blurDur) { EasingFunction = easeOut };
        blurAnim.Completed += (_, _) => RootLayout.Effect = null;
        RootBlurEffect.BeginAnimation(BlurEffect.RadiusProperty, blurAnim);

        var fadeAnim = new DoubleAnimation(1, 0, fadeDur) { EasingFunction = easeOut };
        fadeAnim.Completed += (_, _) => StartupOverlay.Visibility = Visibility.Collapsed;
        StartupOverlay.BeginAnimation(OpacityProperty, fadeAnim);

        var scaleAnim = new DoubleAnimation(1.0, 1.06, fadeDur) { EasingFunction = easeOut };
        StartupCardScale.BeginAnimation(ScaleTransform.ScaleXProperty, scaleAnim);
        StartupCardScale.BeginAnimation(ScaleTransform.ScaleYProperty, scaleAnim);
    }

    private void Window_StateChanged(object? sender, EventArgs e)
    {
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        RootLayout.Margin = WindowState == WindowState.Maximized
            ? new Thickness(8, 6, 8, 8)
            : new Thickness(10, 6, 10, 10);
    }

    private void MinimizeButton_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void MaximizeButton_Click(object sender, RoutedEventArgs e)
        => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void TabItem_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: TabItemViewModel tab } && ViewModel is not null)
        {
            if (e.ChangedButton == MouseButton.Middle)
            {
                ViewModel.CloseTab(tab);
            }
            else
            {
                ViewModel.SelectTab(tab);
            }
        }
    }

    private void FilePane_PaneFocused(object? sender, FilePaneViewModel pane)
    {
        ActiveTab?.FocusPane(pane);
    }

    private void FilePane_PrimarySelectionChanged(object? sender, FileItemViewModel? item)
    {
        if (ViewModel?.QuickLook.IsOpen == true && item is not null)
        {
            _ = ViewModel.QuickLook.PreviewItemAsync(item);
        }
    }

    private void DirectoryTree_SelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        if (e.NewValue is DirectoryTreeNodeViewModel { IsPlaceholder: false } node &&
            !string.IsNullOrWhiteSpace(node.FullPath))
        {
            _ = ActivePane?.NavigateToAsync(node.FullPath);
        }
    }

    private void SearchTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ActivePane is not null)
        {
            _ = ActivePane.ExecuteDeepSearchAsync();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape && ActivePane is not null)
        {
            ActivePane.SearchQuery = string.Empty;
            ActivePaneView.ActiveListBox.Focus();
            e.Handled = true;
        }
    }

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePane is not null)
        {
            ActivePane.SearchQuery = string.Empty;
        }
    }

    private void DeleteButton_Click(object sender, RoutedEventArgs e)
    {
        if (ActivePane is null) return;
        bool permanent = (Keyboard.Modifiers & ModifierKeys.Shift) != 0;
        _ = ActivePane.DeleteSelectedAsync(permanent, WindowHandle);
    }

    private void PropertiesButton_Click(object sender, RoutedEventArgs e)
    {
        ActivePane?.ShowProperties(WindowHandle);
    }

    private void CopyPathButton_Click(object sender, RoutedEventArgs e)
    {
        var path = ActivePane?.PrimarySelectedItem?.FullPath ?? ActivePane?.CurrentPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            Clipboard.SetText(path);
            if (ActivePane is not null) ActivePane.StatusTelemetry = "PATH COPIED TO CLIPBOARD";
        }
    }

    private void OpenInExplorerButton_Click(object sender, RoutedEventArgs e)
    {
        var path = ActivePane?.CurrentPath;
        if (!string.IsNullOrWhiteSpace(path))
        {
            _shellService.TryOpenInNativeExplorer(path);
        }
    }

    // ==================== WINDOWS MUSCLE-MEMORY + PHASE 2 SHORTCUTS ====================
    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (ViewModel is null || ActiveTab is null || ActivePane is null) return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        bool isTypingInTextBox = Keyboard.FocusedElement is TextBox;

        // Quick Look keyboard navigation (Prev/Next/Space/Esc/Enter)
        if (ViewModel.QuickLook.IsOpen)
        {
            if (key is Key.Escape or Key.Space)
            {
                ViewModel.QuickLook.Close();
                e.Handled = true;
                return;
            }

            if (key is Key.Left or Key.Up or Key.PageUp or Key.Back or Key.BrowserBack)
            {
                NavigateQuickLookRelative(-1);
                e.Handled = true;
                return;
            }

            if (key is Key.Right or Key.Down or Key.PageDown or Key.BrowserForward)
            {
                NavigateQuickLookRelative(+1);
                e.Handled = true;
                return;
            }

            if (key == Key.Enter)
            {
                ViewModel.QuickLook.OpenExternallyCommand.Execute(null);
                e.Handled = true;
                return;
            }
        }

        if (ViewModel.FolderCustomize.IsOpen && key == Key.Escape)
        {
            ViewModel.FolderCustomize.Close();
            e.Handled = true;
            return;
        }

        if (ViewModel.BatchRename.IsOpen && key == Key.Escape)
        {
            ViewModel.BatchRename.Close();
            e.Handled = true;
            return;
        }

        // Global Tab & Address/Search/Split shortcuts
        if (mods == ModifierKeys.Control && key == Key.T)
        {
            _ = ViewModel.OpenNewTabAsync();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && key == Key.W)
        {
            ViewModel.CloseTab();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && key == Key.Tab)
        {
            ViewModel.NextTab();
            e.Handled = true;
            return;
        }

        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.Tab)
        {
            ViewModel.PreviousTab();
            e.Handled = true;
            return;
        }

        if ((mods == ModifierKeys.Alt && key == Key.D) || (mods == ModifierKeys.Control && key == Key.L))
        {
            MainBreadcrumbBar.FocusAddressBar();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && key == Key.F)
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            e.Handled = true;
            return;
        }

        if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.C)
        {
            ViewModel.CustomizeSelectedFolder();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Control && key == Key.M)
        {
            ViewModel.OpenBatchRename();
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.None && key == Key.F3)
        {
            _ = ViewModel.ToggleSplitViewAsync();
            e.Handled = true;
            return;
        }

        // Alt+Left / Alt+Right / Alt+Up / F5 work globally even right after Address Bar or Search entry
        if ((mods == ModifierKeys.Alt && key == Key.Left) || key == Key.BrowserBack)
        {
            if (ActivePane.GoBackCommand.CanExecute(null))
                ActivePane.GoBackCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if ((mods == ModifierKeys.Alt && key == Key.Right) || key == Key.BrowserForward)
        {
            if (ActivePane.GoForwardCommand.CanExecute(null))
                ActivePane.GoForwardCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.Alt && key == Key.Up)
        {
            if (ActivePane.GoUpCommand.CanExecute(null))
                ActivePane.GoUpCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (mods == ModifierKeys.None && key == Key.F5)
        {
            _ = ActivePane.RefreshAsync();
            e.Handled = true;
            return;
        }

        if (isTypingInTextBox)
        {
            return;
        }

        // Spacebar Quick Look
        if (mods == ModifierKeys.None && key == Key.Space)
        {
            if (ActivePane.PrimarySelectedItem is { } selected)
            {
                var idx = ActivePane.Items.IndexOf(selected);
                ViewModel.QuickLook.PositionTelemetry = idx >= 0 ? $"{idx + 1} / {ActivePane.Items.Count}" : string.Empty;
            }

            _ = ViewModel.ToggleQuickLookAsync();
            e.Handled = true;
            return;
        }

        // Viewport File Shortcuts
        if (mods == ModifierKeys.None && key == Key.F2)
        {
            ActivePane.BeginRename();
            e.Handled = true;
        }
        else if (mods == (ModifierKeys.Control | ModifierKeys.Shift) && key == Key.N)
        {
            _ = ActivePane.CreateNewFolderAsync();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Alt && key == Key.Enter)
        {
            ActivePane.ShowProperties(WindowHandle);
            e.Handled = true;
        }
        else if (key == Key.Delete && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
        {
            _ = ActivePane.DeleteSelectedAsync(permanentDelete: mods == ModifierKeys.Shift, WindowHandle);
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None && key == Key.Back)
        {
            if (ActivePane.GoUpCommand.CanExecute(null))
                ActivePane.GoUpCommand.Execute(null);
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.A)
        {
            ActivePaneView.SelectAll();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.C)
        {
            ActivePane.CopySelected();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.X)
        {
            ActivePane.CutSelected();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.Control && key == Key.V)
        {
            _ = ActivePane.PasteAsync();
            e.Handled = true;
        }
        else if (mods == ModifierKeys.None && key == Key.Enter)
        {
            _ = ActivePane.OpenItemAsync(null);
            e.Handled = true;
        }
    }
}
