using System.Windows;
using System.Windows.Controls;

namespace OpenVisionLab.ThreeD.Shell.Views.Shell;

/// <summary>
/// Global recipe context and menus. Window requests are forwarded to the shell's existing owners.
/// </summary>
public partial class StudioHeaderView : UserControl
{
    public StudioHeaderView()
    {
        InitializeComponent();
    }

    public event EventHandler? RecipeChainExportRequested;
    public event EventHandler? RecipeChainImportRequested;
    public event EventHandler? RecipeManagerRequested;
    public event EventHandler? MeasurementReviewRequested;
    public event EventHandler? ProfileReviewRequested;

    private void ExportSteps_Click(object sender, RoutedEventArgs args) =>
        RecipeChainExportRequested?.Invoke(this, EventArgs.Empty);

    private void ImportSteps_Click(object sender, RoutedEventArgs args) =>
        RecipeChainImportRequested?.Invoke(this, EventArgs.Empty);

    private void OpenMeasurementReview_Click(object sender, RoutedEventArgs args) =>
        MeasurementReviewRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? PackageReviewRequested;

    private void OpenProfileReview_Click(object sender, RoutedEventArgs args) =>
        ProfileReviewRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? TrackingReviewRequested;

    private void OpenPackageReview_Click(object sender, RoutedEventArgs args) =>
        PackageReviewRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? PadReviewRequested;

    private void OpenTrackingReview_Click(object sender, RoutedEventArgs args) =>
        TrackingReviewRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? FilterComparisonRequested;

    private void OpenPadReview_Click(object sender, RoutedEventArgs args) =>
        PadReviewRequested?.Invoke(this, EventArgs.Empty);

    private void OpenFilterComparison_Click(object sender, RoutedEventArgs args) =>
        FilterComparisonRequested?.Invoke(this, EventArgs.Empty);
    public event EventHandler? LayoutResetRequested;

    private void OpenRecipeManager_Click(object? sender, EventArgs args) =>
        RecipeManagerRequested?.Invoke(this, EventArgs.Empty);

    private void ResetLayout_Click(object sender, RoutedEventArgs args) =>
        LayoutResetRequested?.Invoke(this, EventArgs.Empty);
}
