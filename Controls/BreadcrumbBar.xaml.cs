using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NothingExplorer.ViewModels;

namespace NothingExplorer.Controls;

public partial class BreadcrumbBar : UserControl
{
    public BreadcrumbBar()
    {
        InitializeComponent();
    }

    public void FocusAddressBar()
    {
        if (DataContext is not FilePaneViewModel pane) return;

        pane.EditablePath = pane.CurrentPath;
        pane.IsEditingPath = true;

        Dispatcher.BeginInvoke(() =>
        {
            PathTextBox.Focus();
            PathTextBox.SelectAll();
        });
    }

    private void RootBorder_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is FrameworkElement fe && fe.DataContext is BreadcrumbSegmentViewModel)
        {
            return;
        }

        FocusAddressBar();
        e.Handled = true;
    }

    private void SegmentButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && DataContext is FilePaneViewModel pane)
        {
            _ = pane.NavigateToAsync(path);
        }
    }

    private void PathTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (DataContext is not FilePaneViewModel pane) return;

        if (e.Key == Key.Enter)
        {
            pane.IsEditingPath = false;
            Keyboard.ClearFocus();
            _ = pane.NavigateToAsync(pane.EditablePath);
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            pane.EditablePath = pane.CurrentPath;
            pane.IsEditingPath = false;
            Keyboard.ClearFocus();
            e.Handled = true;
        }
    }

    private void PathTextBox_LostFocus(object sender, RoutedEventArgs e)
    {
        if (DataContext is FilePaneViewModel pane && pane.IsEditingPath)
        {
            pane.EditablePath = pane.CurrentPath;
            pane.IsEditingPath = false;
        }
    }
}
