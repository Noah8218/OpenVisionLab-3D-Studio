using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class TrackingReviewWindow : Window
{
    private readonly TrackingReviewViewModel session = new();
    private readonly Func<string, string?> pick;
    private readonly TrackingViewerHost viewer;
    private bool closed;
    private int generation;
    private bool loadingViewer;

    public TrackingReviewWindow() : this(null) { }

    internal TrackingReviewWindow(Func<string, string?>? pick)
    {
        this.pick = pick ?? Choose;
        InitializeComponent();
        viewer = new TrackingViewerHost(ViewerSlot);
        DataContext = session;
    }

    private static bool English => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;

    private string? Choose(string field)
    {
        var title = field switch { "Record" => RecordBrowse.Content, "Report" => ReportBrowse.Content, _ => SpecBrowse.Content };
        var dialog = new OpenFileDialog
        {
            Title = title.ToString(),
            Filter = field == "Report" ? $"{title}|*.txt" : $"{title}|*.json",
            InitialDirectory = Path.GetDirectoryName(field == "Report" && session.Record.Length > 0 ? session.Record : session.Spec) ?? ""
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || sender is not FrameworkElement { Tag: string field } || pick(field) is not { } path) return;
        HeightMode();
        session.Choose(field, path);
        Map.Fit();
    }

    private async void Run_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy) return;
        HeightMode();
        Map.Fit();
        await session.LoadAsync(sender == History);
        if (!closed) Map.Fit();
    }

    private async void Source_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy) return;
        if (session.ShowReference == (sender == ReferenceView)) return;
        session.ShowReference = sender == ReferenceView;
        Map.InvalidateVisual();
        if (ViewerSlot.Visibility == Visibility.Visible || loadingViewer)
            await ShowViewerAsync();
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        Map.Fit();
        viewer.FitAll();
    }

    private void Focus_Click(object sender, RoutedEventArgs e)
    {
        HeightMode();
        Map.FocusRegion();
    }

    private async void ThreeD_Click(object sender, RoutedEventArgs e)
    {
        if (loadingViewer) return;
        if (ViewerSlot.Visibility == Visibility.Visible) HeightMode();
        else await ShowViewerAsync();
    }

    private async Task ShowViewerAsync()
    {
        if (session.Result is not { Accepted: true } result) return;
        loadingViewer = true;
        var ticket = ++generation;
        var reference = session.ShowReference;
        var loaded = await viewer.ShowAsync(result, reference);
        if (closed || ticket != generation) return;
        loadingViewer = false;
        if (!loaded)
        {
            HeightMode();
            ViewError.Text = result.Radius is not null
                ? (English ? "Circle shown in height view" : "원형 ROI · 높이 화면")
                : (English ? "Cannot verify 3D source" : "3D 원본 확인 실패");
            return;
        }
        ViewError.Text = "";
        ViewerSlot.Visibility = Visibility.Visible;
        ThreeDView.Content = English ? "Height" : "높이";
    }

    private void HeightMode()
    {
        generation++;
        loadingViewer = false;
        viewer.Clear();
        ViewError.Text = "";
        ViewerSlot.Visibility = Visibility.Collapsed;
        ThreeDView.Content = "3D";
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        viewer.Dispose();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        if (loadingViewer || ViewerSlot.Visibility == Visibility.Visible) HeightMode();
        else Close();
        e.Handled = true;
    }
}
