using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

public partial class MeasurementReviewWindow : Window
{
    private readonly MeasurementReviewViewModel session = new();
    private readonly Func<string, string[]?> pick;
    internal Task Pending { get; private set; } = Task.CompletedTask;

    public MeasurementReviewWindow() : this(null) { }

    internal MeasurementReviewWindow(Func<string, string[]?>? pick)
    {
        this.pick = pick ?? Choose;
        InitializeComponent();
        DataContext = session;
    }

    private string[]? Choose(string key)
    {
        var english = OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English;
        var field = session.Fields.SingleOrDefault(f => f.Key == key);
        if (field is { DirectoryKey: true })
        {
            var folder = new OpenFolderDialog { Title = field.Label };
            return folder.ShowDialog(this) == true ? [folder.FolderName] : null;
        }
        FileDialog file = key == "Save"
            ? new SaveFileDialog { DefaultExt = ".ovmeasure", OverwritePrompt = false }
            : new OpenFileDialog { Multiselect = key == "records" };
        var caption = field?.Label ?? (english ? "Measurement setup" : "측정 설정");
        file.Title = caption;
        var suffix = key switch { "Save" or "Open" => "ovmeasure", "order" => "csv", _ => "json" };
        file.Filter = $"{caption}|*.{suffix}";
        return file.ShowDialog(this) == true ? file.FileNames : null;
    }

    private void Select_Click(object sender, RoutedEventArgs e)
    {
        if (session.IsBusy || sender is not FrameworkElement { DataContext: MeasurementReviewViewModel.Field field }) return;
        if (pick(field.Key) is not { Length: > 0 } paths) return;
        session.SetInput(field.Key, field.Key == "records"
            ? field.Paths.Concat(paths).Distinct(StringComparer.OrdinalIgnoreCase).ToArray() : paths);
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MeasurementReviewViewModel.Field field })
            session.SetInput(field.Key, []);
    }

    private void RemoveOne_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MeasurementReviewViewModel.Selection file })
            session.SetInput(file.Key, session.Fields.Single(f => f.Key == file.Key).Paths.Where(p => p != file.Path).ToArray());
    }

    private void Setup_Click(object sender, RoutedEventArgs e)
    {
        var save = sender == SaveSetup;
        if (session.IsBusy || pick(save ? "Save" : "Open") is not [var path]) return;
        Pending = save ? session.SaveAsync(path) : session.OpenAsync(path);
    }

    private void Review_Click(object sender, RoutedEventArgs e) => Pending = session.ReviewAsync();
    private void Clear_Click(object sender, RoutedEventArgs e) => session.Clear();
    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (!e.Handled && e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
    }
}
