using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Shell.Behaviors;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class ToolLineFitInputPresentationVerification
{
    public delegate bool VerifyGeometry(
        string reportPath,
        out string summary,
        Action<ToolWorkbenchViewModel, ToolWorkbenchPipelineStepItem, string, string, Action<string, bool, string>>? inspectInputPicker);

    public static bool Verify(string reportPath, out string summary, VerifyGeometry verifyGeometry)
    {
        var passed = false;
        var report = string.Empty;
        var thread = new Thread(() => passed = verifyGeometry(reportPath, out report, VerifyMountedInputPicker));
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        summary = report;
        return passed;
    }

    private static void VerifyMountedInputPicker(
        ToolWorkbenchViewModel workbench, ToolWorkbenchPipelineStepItem line, string edgeId,
        string output, Action<string, bool, string> check)
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary
        {
            Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark
        });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
        });
        var previousLanguage = OpenVisionLanguageService.CurrentLanguage;
        try
        {
            foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
            foreach (var (layout, width, height, paneWidth) in new[] { ("Wide", 1920, 1040, 400), ("Compact", 1280, 760, 320) })
            {
                OpenVisionLanguageService.SetLanguage(language, save: false);
                line.InputEntityIdsText = "missing.edge.fixture";
                var view = new SelectedToolWorkspaceView
                {
                    DataContext = workbench, Width = paneWidth, HorizontalAlignment = HorizontalAlignment.Left
                };
                var host = new Grid();
                host.Children.Add(view);
                Layout();
                var picker = FindPicker(view);
                var compatible = picker.Items.OfType<SelectedToolInputChoice>()
                    .SingleOrDefault(choice => choice.EntityId == edgeId);
                var boundCommand = ComboBoxSelectionCommandBehavior.GetCommand(picker);
                var sizeValid = host.ActualWidth == width && host.ActualHeight == height
                    && picker.ActualWidth > 0 && picker.ActualHeight >= 28
                    && picker.TranslatePoint(new Point(picker.ActualWidth, picker.ActualHeight), view).X <= paneWidth;
                var enabled = compatible is { IsAvailable: true } && boundCommand?.CanExecute(compatible) == true;
                var caption = AutomationProperties.GetHelpText(picker);
                var pendingCapture = Path.Combine(output, $"line-input-{language}-{layout}-missing.png");
                SaveView(pendingCapture);
                if (enabled)
                {
                    boundCommand!.Execute(compatible);
                    Layout();
                }
                var selected = FindPicker(view).SelectedValue as string;
                if (enabled) SaveView(Path.Combine(output, $"line-input-{language}-{layout}-connected.png"));
                check($"W06 {language} {layout} production ComboBox binds and restores the typed Edge choice",
                    sizeValid && enabled && selected == edgeId && line.InputEntityIds.SequenceEqual([edgeId])
                    && !string.IsNullOrWhiteSpace(caption) && app.Windows.Count == 0,
                    $"host={width}x{height};pane={paneWidth};caption={caption};choice={compatible?.DisplayName};bound={enabled};selected={selected};capture={pendingCapture}");
                view.DataContext = null;

                void Layout()
                {
                    host.Measure(new Size(width, height));
                    host.Arrange(new Rect(0, 0, width, height));
                    host.UpdateLayout();
                }

                void SaveView(string path)
                {
                    var bitmap = new RenderTargetBitmap(paneWidth, height, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(view);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(bitmap));
                    using var file = File.Create(path);
                    png.Save(file);
                }
            }
        }
        finally
        {
            OpenVisionLanguageService.SetLanguage(previousLanguage, save: false);
        }

        static ComboBox FindPicker(DependencyObject root) =>
            Descendants(root).OfType<ComboBox>().Single(box => AutomationProperties.GetAutomationId(box) == "SelectedToolInputRoute");

        static IEnumerable<DependencyObject> Descendants(DependencyObject root)
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
            {
                var child = VisualTreeHelper.GetChild(root, index);
                yield return child;
                foreach (var item in Descendants(child)) yield return item;
            }
        }
    }
}
