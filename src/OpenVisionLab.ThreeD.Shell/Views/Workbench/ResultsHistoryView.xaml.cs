using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

/// <summary>Global saved-results presentation; DataContext is inherited from the Shell ResultsWorkspaceView.</summary>
public partial class ResultsHistoryView : UserControl
{
    public ResultsHistoryView()
    {
        InitializeComponent();
        Loaded += (_, _) => ApplyLayout();
        SizeChanged += (_, _) => ApplyLayout();
    }

    private async void OpenFailure(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellMainWindowViewModel shell ||
            sender is not FrameworkElement { Tag: ResultsStoredFailure failure }) return;

        Overview.IsChecked = false;
        FailureMetrics.IsChecked = false;
        var load = shell.ResultsWorkspace.ShowFailureAsync(failure);
        if (sender is not FrameworkElement { IsEnabled: true, IsKeyboardFocused: true } || (sender != FailureNext && sender != FailurePrevious))
            FailureBack.Focus();
        await load;
    }

    private void FailureKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        BackToFailures(sender, e);
    }

    private void BackToFailures(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellMainWindowViewModel shell) return;
        var selected = shell.ResultsWorkspace.SelectedFailure;
        shell.ResultsWorkspace.CloseFailure();
        if (selected is null || FailureCards.ItemContainerGenerator.ContainerFromItem(selected) is not ContentPresenter item) return;
        item.UpdateLayout();
        if (VisualTreeHelper.GetChildrenCount(item) > 0 && VisualTreeHelper.GetChild(item, 0) is FrameworkElement button)
        {
            button.Focus();
            button.BringIntoView();
        }
    }

    private async void LocateFailure(object sender, RoutedEventArgs e)
    {
        if (DataContext is not ShellMainWindowViewModel shell || shell.ResultsWorkspace.SelectedFailure is not { } failure) return;
        var picker = new Microsoft.Win32.OpenFileDialog { Title = LocateFailureSource.Content.ToString(), Filter = "C3D|*.c3d" };
        if (picker.ShowDialog(Window.GetWindow(this)) == true && ReferenceEquals(shell.ResultsWorkspace.SelectedFailure, failure))
        {
            // Keep Esc in the detail pane when the source picker button disappears.
            FailureBack.Focus();
            await shell.ResultsWorkspace.ShowFailureAsync(failure, picker.FileName);
        }
    }

    private void ApplyLayout() =>
        HistoryColumn.Width = new GridLength((Window.GetWindow(this)?.ActualWidth ?? ActualWidth) > 1500 ? 320 : 270);

    internal bool HasOperatorSummaryAndCorrectionRoute => !string.IsNullOrWhiteSpace(ResultsSavedDecision.Text)
        && ResultsFixInTeachButton.IsTabStop && ResultsFixInTeachButton.Focusable
        && !string.IsNullOrWhiteSpace(ResultsFixInTeachButton.Content?.ToString());
}
