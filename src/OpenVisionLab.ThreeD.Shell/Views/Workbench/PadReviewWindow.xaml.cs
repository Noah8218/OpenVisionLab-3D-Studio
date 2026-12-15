using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class PadReviewWindow : Window
{
    private readonly PadReviewViewModel session = new();
    private readonly TrackingViewerHost viewer;
    private int request;
    internal Task ViewerLoad { get; private set; } = Task.CompletedTask;
    private readonly Func<string, string[]?> pick;
    private readonly Func<PadReviewWindow, string?> editLabels;

    public PadReviewWindow() : this(null) { }

    internal PadReviewWindow(Func<string, string[]?>? pick, Func<PadReviewWindow, string?>? editLabels = null)
    {
        this.pick = pick ?? Choose;
        this.editLabels = editLabels ?? (owner => owner.ShowLabelEditor());
        InitializeComponent();
        viewer = new TrackingViewerHost(ViewerSlot, ViewerMenu, padReview: true);
        DataContext = session;
    }

    private string[]? Choose(string field)
    {
        if (field == "Source")
        {
            var choose = new OpenFileDialog { Title = LocateSource.Content.ToString(), Filter = "C3D|*.c3d" };
            return choose.ShowDialog(this) == true ? choose.FileNames : null;
        }
        var title = field switch { "Recipe" => RecipeBrowse.Content, "Labels" => LabelsBrowse.Content, _ => RecordsBrowse.Content };
        var dialog = new OpenFileDialog
        {
            Title = title.ToString(),
            DefaultExt = ".json",
            Filter = $"{title}|*.json",
            Multiselect = field == "Records",
            InitialDirectory = Path.GetDirectoryName(session.Recipe) ?? ""
        };
        return dialog.ShowDialog(this) == true ? dialog.FileNames : null;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (!session.Busy && sender is FrameworkElement { Tag: string field } && pick(field) is { Length: > 0 } paths)
            session.SetInput(field, paths);
    }

    private void EditLabels_Click(object sender, RoutedEventArgs e)
    {
        if (!session.CanEditLabels || session.InViewer) return;
        var content = (UIElement)Content;
        content.Visibility = Visibility.Hidden;
        try
        {
            if (editLabels(this) is { Length: > 0 } path) session.SetInput("Labels", [path]);
        }
        finally
        {
            content.Visibility = Visibility.Visible;
            EditLabels.Focus();
        }
    }

    private string ShowLabelEditor()
    {
        var editor = new PadLabelEditorWindow { Owner = this };
        editor.Loaded += Initialize;
        editor.ShowDialog();
        return editor.Session.FinalPath;

        async void Initialize(object sender, RoutedEventArgs args)
        {
            editor.Loaded -= Initialize;
            await editor.Session.InitializeAsync(session.Recipe, session.Paths);
        }
    }

    private void Clear_Click(object sender, RoutedEventArgs e) => session.SetInput("Records", []);

    private void Pads_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        DetailScroll?.ScrollToTop();
        if (Pads.SelectedItem is { } item) Pads.ScrollIntoView(item);
    }

    private void Open3D_Click(object sender, RoutedEventArgs e)
    {
        if (!session.CanView || session.InViewer) return;
        session.InViewer = true;
        ViewerLoad = ShowPadAsync();
        BackToList.Focus();
    }

    private void Move_Click(object sender, RoutedEventArgs e)
    {
        session.Move(sender == NextPad ? 1 : -1);
        ViewerLoad = ShowPadAsync();
    }

    private void Locate_Click(object sender, RoutedEventArgs e)
    {
        if (pick("Source") is not [var path]) return;
        viewer.Clear();
        ViewerLoad = ShowPadAsync(path);
    }

    private async Task ShowPadAsync(string? replacement = null)
    {
        var ticket = ++request;
        SourceName.Text = "";
        SourceName.ToolTip = null;
        FitPad.IsEnabled = FitAllPads.IsEnabled = false;
        var english = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        if (session.Selected?.Pad is not { Source: { } source } row)
        {
            viewer.Clear();
            ViewerMessage.Text = english ? "No recorded position" : "위치 기록 없음";
            return;
        }
        var path = replacement ?? session.ResolveSource(source);
        if (path is null || !File.Exists(path))
        {
            viewer.Clear();
            ViewerMessage.Text = english ? "Select the original C3D file" : "원본 C3D 선택";
            return;
        }
        ViewerMessage.Text = english ? "Loading" : "불러오는 중";
        var shown = await viewer.ShowPadAsync(row, path);
        if (request != ticket) return;
        if (!shown)
        {
            ViewerMessage.Text = english ? "Cannot verify the original file" : "원본 파일 확인 실패";
            return;
        }
        if (replacement is not null) session.RememberSource(source, path);
        ViewerMessage.Text = "";
        SourceName.Text = Path.GetFileName(path);
        SourceName.ToolTip = path;
        FitPad.IsEnabled = FitAllPads.IsEnabled = true;
    }

    private void Fit_Click(object sender, RoutedEventArgs e)
    {
        if (sender == FitPad) viewer.FitRoi();
        else viewer.FitAll();
    }

    private void Back_Click(object sender, RoutedEventArgs e) => ReturnToList();

    private void ReturnToList()
    {
        request++;
        viewer.Clear();
        session.InViewer = false;
        Pads.Focus();
        if (session.Selected is { } entry) Pads.ScrollIntoView(entry);
    }

    protected override void OnClosed(EventArgs e)
    {
        request++;
        viewer.Dispose();
        base.OnClosed(e);
    }

    private async void Load_Click(object sender, RoutedEventArgs e) => await session.LoadAsync();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            if (session.InViewer) ReturnToList();
            else if (session.Query.Length > 0) session.Query = "";
            else Close();
            e.Handled = true;
        }
    }
}
