using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class PackageReviewWindow : Window
{
    private readonly PackageReviewViewModel session = new();
    private readonly Func<string, string[]?> pick;
    private readonly TrackingViewerHost viewer;
    private int generation;
    private bool closed;
    private string? locatedPath;

    internal Task Pending { get; private set; } = Task.CompletedTask;

    public PackageReviewWindow() : this(null) { }

    internal PackageReviewWindow(Func<string, string[]?>? pick)
    {
        this.pick = pick ?? Choose;
        InitializeComponent();
        viewer = new TrackingViewerHost(ViewerSlot, ViewerMenu);
        DataContext = session;
        session.PropertyChanged += Changed;
    }

    private static bool English => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;

    private string[]? Choose(string field)
    {
        var review = English ? "Package results|*.ovpkg" : "패키지 결과|*.ovpkg";
        if (field == "Save")
        {
            var save = new SaveFileDialog { Filter = review, DefaultExt = ".ovpkg", OverwritePrompt = false };
            return save.ShowDialog(this) == true ? save.FileNames : null;
        }
        var open = new OpenFileDialog
        {
            Multiselect = field == "Inputs",
            Filter = field switch
            {
                "Open" => review,
                "Source" => "C3D|*.c3d",
                _ => English ? "Inspection inputs|*.json" : "검사 파일|*.json"
            }
        };
        return open.ShowDialog(this) == true ? open.FileNames : null;
    }

    private void File_Click(object sender, RoutedEventArgs e)
    {
        if (!session.Idle || sender is not FrameworkElement { Tag: string field } || pick(field) is not { Length: > 0 } paths) return;
        if (field == "Save") Pending = session.SaveAsync(paths[0]);
        else if (field == "Source") Pending = LoadViewerAsync(paths[0]);
        else
        {
            UseMap();
            Pending = field == "Inputs" ? session.ChooseAsync(paths) : session.OpenAsync(paths[0]);
        }
    }

    private void Input_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || sender is not FrameworkElement { Tag: string key } control) return;
        string[]? paths = control.Uid == "Remove" ? [] : pick(key);
        if (paths is not null) Pending = session.ChooseAsync(paths, key);
    }

    private void Run_Click(object sender, RoutedEventArgs e)
    {
        if (!session.CanRun) return;
        UseMap();
        Pending = session.RunAsync();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (closed) return;
        if (e.PropertyName == nameof(session.Snapshot))
        {
            locatedPath = null;
            Map.Fit();
        }
        if (e.PropertyName != nameof(session.Selected)) return;
        Map.InvalidateVisual();
        if (session.Selected is { } entry) Sites.ScrollIntoView(entry);
        if (session.In3D) Pending = LoadViewerAsync();
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (session.Link is not { } entry) return;
        if (!session.Rows.Contains(entry)) session.Query = "";
        session.Selected = entry;
    }

    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender == ShowMap) UseMap();
        else
        {
            session.In3D = true;
            Pending = LoadViewerAsync();
        }
    }

    private void UseMap()
    {
        generation++;
        viewer.Clear();
        session.In3D = false;
        ViewerMessage.Text = "";
        Map.InvalidateVisual();
    }

    private async Task LoadViewerAsync(string? alternate = null)
    {
        var ticket = ++generation;
        var path = alternate ?? locatedPath ?? session.Snapshot?.SourcePath;
        if (alternate is not null) viewer.Clear();
        if (session.Selected is not { } entry || session.Snapshot is not { } snapshot || path is null)
        {
            viewer.Clear();
            ViewerMessage.Text = "";
            return;
        }
        ViewerMessage.Text = English ? "Loading" : "불러오는 중";
        if (alternate is null && locatedPath is null && (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal)))
        {
            viewer.Clear();
            ViewerMessage.Text = English ? "Select the original C3D file" : "원본 C3D 선택";
            return;
        }
        var shown = await viewer.ShowSiteAsync(snapshot, entry.Row, session.Link?.Row, path);
        if (closed || ticket != generation) return;
        if (shown && alternate is not null) locatedPath = alternate;
        ViewerMessage.Text = shown ? "" : English ? "Cannot verify source" : "원본 확인 실패";
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        if (!session.In3D) Map.Fit();
        else if (sender == FitRegion) viewer.FitRoi();
        else viewer.FitAll();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnClosed(EventArgs e)
    {
        closed = true;
        session.PropertyChanged -= Changed;
        viewer.Dispose();
        base.OnClosed(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        if (session.In3D) UseMap();
        else if (session.Query.Length > 0) session.Query = "";
        else Close();
        e.Handled = true;
    }
}
