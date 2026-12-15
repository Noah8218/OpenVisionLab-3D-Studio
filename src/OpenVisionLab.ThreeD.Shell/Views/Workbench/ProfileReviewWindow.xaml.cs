using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class ProfileReviewWindow : Window
{
    private readonly ProfileReviewViewModel session = new();
    private readonly Func<string, string?> pick;
    private readonly ProfileViewerHost viewer;
    private bool syncing;
    private int generation;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public ProfileReviewWindow() : this(null) { }

    internal ProfileReviewWindow(Func<string, string?>? pick)
    {
        this.pick = pick ?? Choose;
        InitializeComponent();
        viewer = new ProfileViewerHost(ViewerSlot, ViewerMenu);
        DataContext = session;
        session.PropertyChanged += Changed;
        viewer.EndpointsChanged += state =>
        {
            if (syncing || session.Busy || !session.In3D) return;
            session.Picking = state.IsPicking;
            if (state.IsPicking || !state.HasEndpoints) return;
            syncing = true;
            try
            {
                session.SetEnds(state.FirstColumn.ToString()!, state.FirstRow.ToString()!,
                    state.SecondColumn.ToString()!, state.SecondRow.ToString()!);
            }
            finally { syncing = false; }
        };
        viewer.CursorChanged += progress =>
        {
            if (syncing || !session.In3D || session.Primary is not { Samples.Count: > 1 } trace) return;
            syncing = true;
            try { session.SampleIndex = (int)Math.Round(progress * (trace.Samples.Count - 1)); }
            finally { syncing = false; }
        };
    }

    private static bool English => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;

    private string? Choose(string field)
    {
        var title = field switch
        {
            "Recipe" => RecipeBrowse.Content,
            "Plan" => PlanBrowse.Content,
            "Path" => PathBrowse.Content,
            "Feature" => FeatureBrowse.Content,
            "SaveStep" => SaveStep.Content,
            "Compare" => CompareBrowse.Content,
            _ => SavePlan.Content
        };
        FileDialog dialog = field is "Save" or "SaveStep" ? new SaveFileDialog { DefaultExt = ".json", OverwritePrompt = false } : new OpenFileDialog();
        dialog.Title = title.ToString();
        dialog.Filter = field == "Compare" ? "C3D|*.c3d" : $"{title}|*.json";
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (session.Busy || sender is not FrameworkElement { Tag: string field } || pick(field) is not { } path) return;
        if (field == "SaveStep") Pending = session.SaveStepAsync(path);
        else if (field == "Save") Pending = session.SaveAsync(path);
        else
        {
            if (field is "Recipe" or "Plan" or "Path") HeightView();
            Pending = session.ChooseAsync(field, path);
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string field }) Pending = session.ChooseAsync(field, "");
    }

    private void EditStep_Click(object sender, RoutedEventArgs e)
    {
        if (!session.CanEditStep) return;
        if (session.In3D) HeightView();
        session.BeginStep();
        StepRange.SelectedIndex = 0;
        StepRange.Focus();
    }

    private void CancelStep_Click(object sender, RoutedEventArgs e) => session.CancelStep();

    private void RangeFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string range } && int.TryParse(range, out var index))
            StepRange.SelectedIndex = index;
    }

    private void StepRange_Changed(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (Chart is not null) Chart.SelectedRange = StepRange.SelectedIndex;
    }

    private void Run_Click(object sender, RoutedEventArgs e) => Pending = session.RunAsync();
    private void Reverse_Click(object sender, RoutedEventArgs e) => session.SetEnds(session.BX, session.BY, session.AX, session.AY);
    private void Peak_Click(object sender, RoutedEventArgs e) => session.GoToPeak();
    private void Jump_Click(object sender, RoutedEventArgs e) => session.Jump(sender == JumpGap);
    private void Line_Click(object sender, RoutedEventArgs e) => session.ReturnToLine();
    private void Step_Click(object sender, RoutedEventArgs e) => session.SampleIndex += sender == NextSample ? 1 : -1;
    private void Section_Click(object sender, RoutedEventArgs e) => session.SectionIndex += sender == NextSection ? 1 : -1;
    private void Pick_Click(object sender, RoutedEventArgs e) => viewer.Begin();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private void View_Click(object sender, RoutedEventArgs e)
    {
        if (sender == ShowHeight) HeightView();
        else if (!session.In3D) Pending = ShowAsync();
    }

    private async Task ShowAsync()
    {
        if (session.Source is not { } source || !session.IsLine) return;
        var ticket = ++generation;
        session.In3D = true;
        var shown = await viewer.ShowAsync(source);
        if (generation != ticket) return;
        if (!shown)
        {
            HeightView();
            ViewerError.Text = English ? "Cannot verify source" : "원본 확인 실패";
            return;
        }
        ApplyEndpoints();
        ApplyCursor();
    }

    private void ApplyEndpoints()
    {
        if (!session.In3D || syncing) return;
        syncing = true;
        try
        {
            if (session.TryLine(out var line))
            {
                session.Picking = false;
                if (!viewer.SetLine(line.FirstRow, line.FirstColumn, line.SecondRow, line.SecondColumn))
                {
                    HeightView();
                    ViewerError.Text = English ? "Cannot display A–B" : "A–B 표시 실패";
                }
            }
            else session.Picking = viewer.Begin();
        }
        finally { syncing = false; }
    }

    private void ApplyCursor()
    {
        if (session.In3D && !syncing && session.Primary is { Samples.Count: > 1 } trace)
            viewer.SetCursor((double)session.SampleIndex / (trace.Samples.Count - 1));
    }

    private void HeightView()
    {
        generation++;
        session.In3D = false;
        session.Picking = false;
        viewer.Clear();
        ViewerError.Text = "";
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(session.EditingStep) && !session.EditingStep) Chart.CancelInterval();
        Map.InvalidateVisual();
        Chart.InvalidateVisual();
        if (!session.In3D) return;
        if (e.PropertyName is nameof(session.AX) or nameof(session.AY) or nameof(session.BX) or nameof(session.BY))
            ApplyEndpoints();
        if (e.PropertyName == nameof(session.SampleIndex)) ApplyCursor();
    }

    protected override void OnClosed(EventArgs e)
    {
        generation++;
        session.PropertyChanged -= Changed;
        viewer.Dispose();
        base.OnClosed(e);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        // A range editor can retain keyboard focus while the plot owns the drag.
        if (!e.Handled && Chart.HandleIntervalKey(e.Key)) e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        if (Chart.IsMouseCaptured) Chart.CancelInterval();
        else if (session.EditingStep) session.CancelStep();
        else if (session.In3D) HeightView();
        else Close();
        e.Handled = true;
    }
}
