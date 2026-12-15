using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class FilterComparisonWindow : Window
{
    private readonly FilterComparisonViewModel session = new();

    private readonly Func<CommonDialog, string?> pick;
    private readonly Action<string> launch;
    private readonly Func<OpenFileDialog, string[]?> pickSources;

    public FilterComparisonWindow() : this(null, null) { }

    internal FilterComparisonWindow(Func<CommonDialog, string?>? pick, Action<string>? launch,
        Func<OpenFileDialog, string[]?>? pickSources = null)
    {
        this.pick = pick ?? SelectPath;
        this.pickSources = pickSources ?? (dialog => dialog.ShowDialog(this) == true ? dialog.FileNames : null);
        this.launch = launch ?? (path => Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }));
        InitializeComponent();
        DataContext = session;
    }

    private static bool English => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;

    private string? SelectPath(CommonDialog dialog)
    {
        if (dialog.ShowDialog(this) != true) return null;
        return dialog switch
        {
            OpenFolderDialog folder => folder.FolderName,
            FileDialog file => file.FileName,
            _ => null
        };
    }

    private async void Browse_Click(object sender, RoutedEventArgs e)
    {
        if (session.IsBusy || sender is not FrameworkElement { Tag: string field }) return;
        if (field == "Records")
        {
            var folder = new OpenFolderDialog
            {
                Title = English ? "Record folder" : "검사 기록 폴더",
                InitialDirectory = Path.GetDirectoryName(session.RawRecipe) ?? ""
            };
            if (pick(folder) is { } directory) session.RecordsFolder = directory;
            return;
        }

        var file = new OpenFileDialog
        {
            Title = System.Windows.Automation.AutomationProperties.GetName((DependencyObject)sender),
            Filter = field == "Labels" ? (English ? "Labels|*.json" : "라벨|*.json")
                : (English ? "Recipes|*.json" : "레시피|*.json"),
            InitialDirectory = field == "Labels" ? "" : Path.GetDirectoryName(session.RawRecipe) ?? "",
            CheckFileExists = true
        };
        if (pick(file) is not { } selected) return;
        switch (field)
        {
            case "Raw": await session.LoadRecipeAsync(selected); break;
            case "Median": session.FilterRecipe = selected; break;
            case "Outlier": session.OutlierRecipe = selected; break;
            case "Labels": session.Labels = selected; break;
        }
    }

    private void BrowseSources_Click(object sender, RoutedEventArgs e)
    {
        if (session.IsBusy) return;
        var dialog = new OpenFileDialog
        {
            Title = System.Windows.Automation.AutomationProperties.GetName(BrowseSources),
            Filter = "C3D|*.c3d",
            Multiselect = true,
            CheckFileExists = true,
            InitialDirectory = Path.GetDirectoryName(session.Sources.FirstOrDefault() ?? session.RawRecipe) ?? ""
        };
        if (pickSources(dialog) is { Length: > 0 } paths) session.SetSources(paths);
    }

    private void ClearSources_Click(object sender, RoutedEventArgs e) => session.SetSources([]);

    private void ClearOutlier_Click(object sender, RoutedEventArgs e) => session.OutlierRecipe = "";
    private void ClearLabels_Click(object sender, RoutedEventArgs e) => session.Labels = "";

    private async void SaveForm_Click(object sender, RoutedEventArgs e) => await SaveAsync(false);
    private async void Compare_Click(object sender, RoutedEventArgs e) => await SaveAsync(true);

    private async Task SaveAsync(bool compare)
    {
        if (!(compare ? session.CanCompare : session.CanCreate)) return;
        var file = new SaveFileDialog
        {
            Title = compare ? (English ? "Save comparison" : "비교 보고서 저장") : (English ? "Save label form" : "라벨 입력표 저장"),
            Filter = English ? "Web page|*.html" : "웹 문서|*.html",
            FileName = compare ? "filter-comparison.html" : "filter-labels.html",
            DefaultExt = ".html",
            OverwritePrompt = false
        };
        if (pick(file) is { } destination) await session.SaveAsync(destination, compare);
    }

    private async void Open_Click(object sender, RoutedEventArgs e) => await session.OpenOutputAsync(launch);

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && !e.Handled) Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (session.IsBusy) e.Cancel = true;
    }
}
