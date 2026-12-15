using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualBasic.FileIO;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.Services;
using OpenVisionLab.ThreeD.Shell.Verification.Smoke;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class HistoryRevisionVerification
{
    internal static async Task<(bool Passed, string Summary)> VerifyAsync(string reportPath)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        Directory.CreateDirectory(root);
        var lines = new List<string>();
        var passed = 0;
        void Check(string name, bool ok, string detail)
        {
            if (ok) passed++;
            lines.Add($"{(ok ? "PASS" : "FAIL")} | {name} | {detail}");
        }

        var before = OpenVisionLanguageService.CurrentLanguage;
        try
        {
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
            app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml") });
            if (!ShellWindowNativeInterop.TryGetLeftmostWorkArea(out var area)) throw new InvalidOperationException("No work area.");

            var source = Path.Combine(root, "coupon.C3D");
            C3DHeightFieldSnapshot.CreateForVerification("source.c3d.height-map", 4, 4,
                [10, 10, 10, 10, 10, 10, 10, 10, 10.4, 10.4, 10.4, 10.4, 10.4, 10.4, 10.4, 10.4]).SaveC3D(source);
            var recipe = Path.Combine(root, "coupon.ov3d-recipe.json");
            var document = ToolRecipeOrderedRunVerification.CreateThicknessDocument(source, 0, 0.30) with
            {
                SchemaVersion = ToolRecipeDocument.OutputPolicySchemaVersion
            };
            ToolRecipeDocumentStore.Save(recipe, document);
            var runs = 0;
            var recent = Path.Combine(root, "recent.json");
            var store = new ShellRunRecordPersistence(recent);
            ShellMainWindowViewModel OpenShell() => new(recentRunRecordsPath: recent,
                recentRecipesPath: Path.Combine(root, "recipes.json"), orderedRunRecordRoot: Path.Combine(root, "runs"),
                integrationSettingsPath: Path.Combine(root, "integration.json"));
            static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
            var preserved = new Dictionary<string, string> { [source] = Hash(source) };
            async Task OpenRecipe(ToolWorkbenchViewModel model)
            {
                if (!model.TryOpenTeachingRecipe(recipe, out var message)
                    || await ShellOrderedRunHistoryVerification.WaitForSourceQualityAsync(model.SourceQuality) is null)
                    throw new InvalidDataException(message);
            }
            async Task<string> Run(ToolWorkbenchViewModel model)
            {
                if (!await model.RunTeachingRecipeAsync() || model.CurrentOrderedRunRecordPath is not { } path)
                    throw new InvalidOperationException(model.OrderedRunEvidenceSummary);
                preserved.Add(path, Hash(path));
                return path;
            }

            string old, repeat, updated;
            using (var first = OpenShell())
            {
                var model = first.Workbench;
                model.OrderedRunCompleted += (_, _) => runs++;
                await OpenRecipe(model);
                old = await Run(model);
                repeat = await Run(model);
                var oldHash = Hash(recipe);
                var draft = (ThicknessStepProperties)model.SelectedStepPropertyDraft!;
                draft.MaximumThickness = .50;
                model.MarkSelectedStepParameterDraftDirtyCommand.Execute(null);
                if (!model.TryApplySelectedStepParameterDraft(out var message) || !model.TrySaveTeachingRecipe(recipe, out message))
                    throw new InvalidOperationException(message);
                var edited = ToolRecipeDocumentStore.Load(recipe);
                ToolRecipeDocumentStore.Save(recipe, edited with
                {
                    SchemaVersion = ToolRecipeDocument.GroupSchemaVersion,
                    Steps = [edited.Steps.Single() with { Group = new("current-group", "rev8-only") }]
                });
                Check("rev7 to rev8 edit and save without Run", oldHash != Hash(recipe) && runs == 2
                    && first.LoadRunRecord(old, out message) && first.ResultsWorkspace.OpenedRecord?.Status == ResultStatus.Fail,
                    $"before={oldHash};after={Hash(recipe)};runs={runs}");
                await OpenRecipe(model);
                updated = await Run(model);
                preserved.Add(recipe, Hash(recipe));
            }

            using var shell = OpenShell();
            shell.Workbench.OrderedRunCompleted += (_, _) => runs++;
            await OpenRecipe(shell.Workbench);
            var workspace = shell.ResultsWorkspace;
            foreach (var path in new[] { updated, repeat, old })
                if (!shell.LoadRunRecord(path, out var error)) throw new InvalidDataException(error);
            var rev7 = store.Read(old)!;
            var rev8 = store.Read(updated)!;
            var step = rev7.Steps!.Single();
            var mean = step.Metrics.Single(m => m.Name == "Mean");
            var missing = rev7 with
            {
                RunId = "missing-limits", Metrics = [mean],
                // Legacy rows predate both the fingerprint and the ROI digest that depends on it.
                Steps = [step with { Metrics = [mean], SemanticFingerprint = null, AlgorithmEvidence = null, AppliedMeasurementRoi = null }],
                Recipe = rev7.Recipe with { Sha256 = string.Empty }
            };
            var missingPath = Path.Combine(root, "legacy.json");
            InspectionRunRecordJson.Write(missingPath, missing);
            preserved.Add(missingPath, Hash(missingPath));
            var current = ToolRecipeDocumentStore.Load(recipe);
            var wrongReport = Path.Combine(root, "mismatched.html");
            var rejected = false;
            try { InspectionRunRecordReports.WriteInspectionEvidence(wrongReport, rev7, current, Hash(recipe)); }
            catch (InvalidDataException) { rejected = true; }
            Check("reject a live rev8 recipe for rev7 evidence", rejected && !File.Exists(wrongReport), "no mixed HTML");
            Check("same measurement, distinct saved conditions and decisions",
                Math.Abs(mean.Value - .4) < 1e-6 && rev8.Steps!.Single().Metrics.Single(m => m.Name == "Mean").Value == mean.Value
                && rev7.Status == ResultStatus.Fail && rev8.Status == ResultStatus.Pass && rev7.Recipe.Sha256 != rev8.Recipe.Sha256
                && current.Steps.Single().Group?.Name == "rev8-only"
                && ((ThicknessStepProperties)shell.Workbench.SelectedStepPropertyDraft!).MaximumThickness == .5,
                $"value={mean.Value:R};old={rev7.Status};new={rev8.Status};liveGroup={current.Steps.Single().Group?.Name};runs={runs}");

            using var results = new ResultsWorkspaceView { DataContext = shell };
            var history = (ResultsHistoryView)results.FindName("HistoryDashboard");
            var window = new Window { Content = results, Left = area.Left, Top = area.Top, WindowStartupLocation = WindowStartupLocation.Manual,
                Width = 1280, Height = 760, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false };
            void Settle()
            {
                window.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
                window.UpdateLayout();
            }
            void Capture(string name)
            {
                var dpi = VisualTreeHelper.GetDpi(window);
                var bitmap = new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth * dpi.DpiScaleX),
                    (int)Math.Ceiling(window.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                bitmap.Render((FrameworkElement)window.Content);
                var png = new PngBitmapEncoder();
                png.Frames.Add(BitmapFrame.Create(bitmap));
                using var output = File.Create(Path.Combine(root, name + ".png"));
                png.Save(output);
            }
            void Select(string name)
            {
                var tab = (RadioButton)history.FindName($"History{name}Tab");
                var peer = new RadioButtonAutomationPeer(tab);
                ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
                Settle();
                if (tab.IsChecked != true || workspace.HistorySection.ToString() != name)
                    throw new InvalidOperationException($"Failed to switch to {name}.");
            }
            static string Cell(DataGrid grid, object item, int index) =>
                (grid.Columns[index].GetCellContent(item) as TextBlock)?.Text ?? string.Empty;
            try
            {
                shell.SelectWorkspaceCommand.Execute(ShellWorkspaceMode.Review);
                window.Show();
                foreach (var (width, height) in new[] { (1280, 760), (1920, 1040) })
                {
                    window.Width = width;
                    window.Height = height;
                    Settle();
                    ShellWindowNativeInterop.AppendWindowMonitorEvidence(window, Path.Combine(root, "monitor.txt"));
                    Check($"leftmost {width}x{height}", window.ActualWidth == width && window.ActualHeight == height
                        && ShellWindowNativeInterop.TryGetWindowWorkArea(new WindowInteropHelper(window).Handle, out var actual)
                        && actual == area && area.IntersectsWith(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight)),
                        $"x={window.Left};y={window.Top};area={area}");
                    foreach (var (path, upper, verdict) in new[] { (old, .3, ResultStatus.Fail), (updated, .5, ResultStatus.Pass),
                                 (missingPath, (double?)null, ResultStatus.Fail), (old, .3, ResultStatus.Fail) })
                    {
                        if (!shell.LoadRunRecord(path, out var message)) throw new InvalidDataException(message);
                        Settle();
                        Select("Failures");
                        Select("Report");
                        var report = (DataGrid)history.FindName("StoredReportTable");
                        var opened = workspace.OpenedRecord!;
                        var value = opened.Metrics.Single(m => m.Name == "Mean");
                        var limit = opened.Metrics.SingleOrDefault(m => m.Name == "UpperLimit");
                        var label = upper switch { .3 => "rev7", .5 => "rev8", _ => "absent" };
                        Check($"stored {label} Report {width}", report.IsVisible && report.Items.Count == opened.Metrics.Count
                            && value.Value == mean.Value && value.Status == verdict && opened.Status == verdict && limit?.Value == upper
                            && Cell(report, value, 2) == value.ValueText && Cell(report, value, 4) == verdict.ToString()
                            && (limit is null || Cell(report, limit, 2) == limit.ValueText)
                            && !opened.Metrics.Any(m => m.Name is "Cpk" or "FormulaVersion" or "GroupId"),
                            $"value={Cell(report, value, 2)};limit={(limit is null ? "absent" : Cell(report, limit, 2))};verdict={Cell(report, value, 4)};n={report.Items.Count}");
                        Capture($"{width}-{label}");
                        Select("Trend");
                        workspace.SelectedMeasurement = workspace.Measurements.Single(option => option.Key == value.Key);
                        Settle();
                        var stats = Descendants<DataGrid>(history).Single(grid => AutomationProperties.GetAutomationId(grid) == "ResultsSnapshotStatistics");
                        var group7 = workspace.MeasurementStatistics.SingleOrDefault(x => x.SettingsIdentity == step.SemanticFingerprint);
                        var group8 = workspace.MeasurementStatistics.SingleOrDefault(x => x.SettingsIdentity == rev8.Steps!.Single().SemanticFingerprint);
                        Check($"stored trend after {label} {width}", stats.IsVisible && stats.Items.Count == workspace.MeasurementStatistics.Count
                            && workspace.MeasurementStatistics.All(x => !x.GroupLabel.Contains("rev8-only", StringComparison.Ordinal))
                            && group7 is { ValueCount: 2, FailCount: 2, SampleStandardDeviation: 0 } && group7.Mean == mean.Value
                            && group8 is { ValueCount: 1, FailCount: 0, SampleStandardDeviation: null } && group8.Mean == mean.Value
                            && Cell(stats, group7, 1) == "2" && Cell(stats, group7, 2) == group7.MeanText
                            && Cell(stats, group8, 5) == "—" && (upper is not null || workspace.MeasurementStatistics.Any(x =>
                                string.IsNullOrEmpty(x.SettingsIdentity) && x.ValueCount == 1 && x.SampleStandardDeviation is null)),
                            string.Join(" / ", workspace.MeasurementStatistics.Select(x => $"n={x.ValueCount},mean={x.Mean:R},ng={x.FailCount},sigma={x.SigmaText}")));
                    }
                    Capture($"{width}-statistics");
                }
                shell.SelectWorkspaceCommand.Execute(ShellWorkspaceMode.Inspect);
                var queue = shell.Workbench.InspectionQueue;
                queue.AddSources([source]);
                var sample = queue.Samples.Single();
                foreach (var (path, label, limit) in new[] { (old, "rev7", "0.3"), (updated, "rev8", "0.5"), (missingPath, "absent", "") })
                {
                    var stored = store.Read(path)!;
                    sample.SetRecord(stored, path, current);
                    var csvPath = Path.Combine(root, label + ".csv");
                    var htmlPath = Path.Combine(root, label + ".html");
                    store.ExportInspectionQueueCsv(queue.CreateExportRows(), csvPath);
                    InspectionRunRecordReports.WriteInspectionEvidence(htmlPath, stored);
                    var html = File.ReadAllText(htmlPath);
                    var csvText = File.ReadAllText(csvPath);
                    using var csv = new TextFieldParser(csvPath);
                    csv.SetDelimiters(",");
                    var columns = csv.ReadFields()!;
                    var row = csv.ReadFields()!;
                    string CellValue(string name) => row[Array.IndexOf(columns, name)];
                    var hasLimit = limit.Length > 0
                        ? html.Contains($"상한 {limit}", StringComparison.Ordinal)
                        : !html.Contains("상한 0.", StringComparison.Ordinal);
                    Check($"saved {label} CSV and HTML without live limits or derived capability",
                        CellValue("Metric") == "Mean" && CellValue("StepStatus") == stored.Status.ToString()
                        && CellValue("UpperLimit") == limit && hasLimit
                        && !new[] { "Cpk", "FormulaVersion", "GroupId", "rev8-only", "current-group" }.Any(field =>
                            csvText.Contains(field, StringComparison.OrdinalIgnoreCase)
                            || html.Contains(field, StringComparison.OrdinalIgnoreCase)),
                        $"stored={stored.Status};upper={CellValue("UpperLimit")};html={hasLimit};missing group, formula, Cpk not substituted");
                }
                queue.SelectedSample = sample;
                foreach (var (width, height) in new[] { (1280, 760), (1920, 1040) })
                {
                    window.Width = width;
                    window.Height = height;
                    Settle();
                    var grid = Descendants<DataGrid>(results).Single(item => AutomationProperties.GetAutomationId(item) == "InspectionStepResults");
                    var output = sample.Steps.Single().Outputs.Single();
                    Check($"missing recorded limits stay absent in queue {width}", grid.IsVisible && output.DisplayLimits == "—"
                        && Cell(grid, output, 4) == "—", $"display={output.DisplayLimits};cell={Cell(grid, output, 4)}");
                    ShellWindowNativeInterop.AppendWindowMonitorEvidence(window, Path.Combine(root, "monitor.txt"));
                    Capture($"{width}-queue");
                }
            }
            finally { window.Close(); }

            Check("Save, restore, tab changes and review never execute or rewrite",
                runs == 3 && preserved.All(item => Hash(item.Key) == item.Value),
                $"runs={runs};sourceSha256={preserved[source]};files={preserved.Count}");
        }
        catch (Exception ex) { Check("fixture", false, ex.ToString()); }
        finally { OpenVisionLanguageService.SetLanguage(before, save: false); }
        var summary = $"History revisions: {passed}/{lines.Count}";
        File.WriteAllLines(reportPath, lines.Append(summary));
        return (passed == lines.Count, summary);
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T item) yield return item;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }
}
