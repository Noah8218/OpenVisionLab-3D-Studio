using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.Dialogs;
using OpenVisionLab.ThreeD.Shell.Verification.Smoke;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class InspectionReportExportVerification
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
        var original = OpenVisionLanguageService.CurrentLanguage;
        try
        {
            RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
            app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
            app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml") });
            if (!ShellWindowNativeInterop.TryGetLeftmostWorkArea(out var area)) throw new InvalidOperationException("No work area.");
            var source = Path.Combine(root, "coupon-A.C3D");
            var next = Path.Combine(root, "coupon-B.C3D");
            var recipe = Path.Combine(root, "pads.ov3d-recipe.json");
            C3DHeightFieldSnapshot.CreateForVerification("source.c3d.height-map", 4, 4,
                [10, 10, 10, 10, 10, 10, 10, 10, 15, 15, 17, 17, 15, 15, 17, 17]).SaveC3D(source);
            File.Copy(source, next);
            var template = ToolRecipeOrderedRunVerification.CreateThicknessDocument(source, 4, 6);
            var group = new ToolRecipeStepGroup("g.pad", "Pads");
            var left = template.Selections![1] with { GridRectangle = new(2, 0, 2, 2) };
            var right = left with { Id = "selection.right", GridRectangle = new(2, 2, 2, 2) };
            var first = template.Steps.Single() with { Group = group, ToolName = "Pad A" };
            var second = first with { Id = "step.other", ToolName = "Pad B", OutputEntityId = "result.right",
                InputEntityIds = [template.Source.Id, template.Selections[0].Id, right.Id] };
            ToolRecipeDocumentStore.Save(recipe, template with { Steps = [first, second], Selections = [template.Selections[0], left, right] });
            using var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Path.Combine(root, "recent.json"),
                recentRecipesPath: Path.Combine(root, "recipes.json"), orderedRunRecordRoot: Path.Combine(root, "runs"),
                integrationSettingsPath: Path.Combine(root, "integration.json"));
            var model = shell.Workbench;
            var queue = model.InspectionQueue;
            if (!model.TryOpenTeachingRecipe(recipe, out var message)
                || await ShellOrderedRunHistoryVerification.WaitForSourceQualityAsync(model.SourceQuality) is null)
                throw new InvalidDataException(message);
            shell.SelectWorkspaceCommand.Execute(ShellWorkspaceMode.Inspect);
            queue.AddSources([source, next]);
            bool Disabled() => !queue.ExportReportCommand.CanExecute("History") && !queue.ExportReportCommand.CanExecute("Group");
            Check("unmeasured selection", Disabled(), "neither report has a saved output");
            queue.RunAllCommand.Execute(null);
            Check("busy", queue.IsRunning && Disabled(), $"running={queue.IsRunning}");
            var deadline = DateTimeOffset.UtcNow.AddSeconds(20);
            while (queue.IsRunning && DateTimeOffset.UtcNow < deadline) await Task.Delay(10);
            var hashes = new[] { source, next, recipe }.Concat(queue.Samples.Select(item => item.RunRecordPath!))
                .ToDictionary(path => path, Hash);
            Check("explicit queue execution", !queue.IsRunning && queue.Samples.Count == 2
                && queue.Samples.All(item => item.CanOpenCurrentRunRecord && item.Steps.Count == 2), $"sha256={hashes[source]}");
            string? target = null;
            var requests = new List<InspectionReportPathEventArgs>();
            queue.ReportPathRequested += (_, request) =>
            {
                requests.Add(request);
                request.Path = target;
            };
            async Task Export(string mode, string file)
            {
                target = Path.Combine(root, file);
                queue.ExportReportCommand.Execute(mode);
                var timeout = DateTimeOffset.UtcNow.AddSeconds(10);
                while (!queue.ExportReportCommand.CanExecute(mode) && DateTimeOffset.UtcNow < timeout) await Task.Delay(10);
                if (!queue.ExportReportCommand.CanExecute(mode)) throw new TimeoutException("Report command did not recover.");
            }
            foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
            {
                OpenVisionLanguageService.SetLanguage(language, save: false);
                using var view = new ToolRecipeWorkbenchView { DataContext = shell, ViewerContent = new Border() };
                var window = new Window { Content = view, Left = area.Left, Top = area.Top, WindowStartupLocation = WindowStartupLocation.Manual,
                    Width = 1280, Height = 760, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowActivated = false, ShowInTaskbar = false };
                try
                {
                    window.Show();
                    foreach (var (width, height) in new[] { (1280, 760), (1920, 1040) })
                    {
                        window.Width = width;
                        window.Height = height;
                        queue.SelectedSample = queue.Samples[0];
                        Settle(view);
                        var grid = Find<DataGrid>(view, "InspectionStepResults");
                        grid.SelectedItem = null;
                        Settle(view);
                        Check($"cleared selection {language}-{width}", Disabled(), $"selected={queue.SelectedOutputResult?.ToolName}");
                        var active = queue.SelectedSample.Steps[1].Outputs.Single(output => output.OutputName == "Mean");
                        grid.SelectedItem = active;
                        grid.ScrollIntoView(active);
                        Settle(view);
                        var menu = Find<MenuItem>(view, "InspectionAdditionalMenu");
                        menu.IsSubmenuOpen = true;
                        Settle(view);
                        var popup = (FrameworkElement)Descendants<Popup>(menu).Single(x => x.IsOpen).Child;
                        var items = menu.Items.OfType<MenuItem>().ToArray();
                        var name = $"{language}-{width}";
                        var csv = items.Single(x => AutomationProperties.GetAutomationId(x) == "InspectionExportCsv");
                        var history = items.Single(x => AutomationProperties.GetAutomationId(x) == "InspectionExportHistory");
                        var groupItem = items.Single(x => AutomationProperties.GetAutomationId(x) == "InspectionExportGroup");
                        var position = popup.PointToScreen(default);
                        var english = language == OpenVisionLanguage.English;
                        Check($"report options {name}", items.Length == 17 && items.All(x => x.Command is not null)
                            && history.IsEnabled && groupItem.IsEnabled && history.Focusable && groupItem.Focusable
                            && ReferenceEquals(history.Command, queue.ExportReportCommand) && Equals(history.CommandParameter, "History")
                            && ReferenceEquals(groupItem.Command, queue.ExportReportCommand) && Equals(groupItem.CommandParameter, "Group")
                            && Equals(history.Header, english ? "Export measurement history" : "측정 이력 내보내기")
                            && Equals(groupItem.Header, english ? "Export group min/max" : "묶음 최소·최대 내보내기")
                            && area.Contains(new Rect(position, popup.RenderSize)),
                            $"history={history.Header}/{history.IsEnabled};group={groupItem.Header}/{groupItem.IsEnabled};origin={position}");
                        Check($"selection and menu {name}", ReferenceEquals(queue.SelectedOutputResult, active) && popup.IsVisible
                            && csv.Command == queue.ExportCsvCommand && csv.IsEnabled && window.ActualWidth == width
                            && window.ActualHeight == height && ShellWindowNativeInterop.TryGetWindowWorkArea(new WindowInteropHelper(window).Handle, out var actual)
                            && actual == area && area.IntersectsWith(new Rect(window.Left, window.Top, width, height)),
                            $"items={items.Length};selected={queue.SelectedOutputResult?.ToolName};menu={popup.ActualWidth}x{popup.ActualHeight}");
                        ShellWindowNativeInterop.AppendWindowMonitorEvidence(window, Path.Combine(root, name + ".monitor.txt"));
                        WpfScreenshotCapture.Save(WpfScreenshotCapture.Capture(view).Bitmap, Path.Combine(root, name + ".png"));
                        var visual = new DrawingVisual();
                        using (var context = visual.RenderOpen()) context.DrawRectangle(new VisualBrush(popup), null, new Rect(popup.RenderSize));
                        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(popup.ActualWidth), (int)Math.Ceiling(popup.ActualHeight), 96, 96, PixelFormats.Pbgra32);
                        bitmap.Render(visual);
                        WpfScreenshotCapture.Save(bitmap, Path.Combine(root, name + "-menu.png"));
                        var previous = queue.SummaryText;
                        var start = requests.Count;
                        target = null;
                        ((IInvokeProvider)new MenuItemAutomationPeer(history).GetPattern(PatternInterface.Invoke)).Invoke();
                        Settle(view);
                        Check($"cancel {name}", requests.Count == start + 1 && requests.Last() is
                            { Grouped: false, Count: 2, StepNumber: 2, Metric: "Mean", Path: null }
                            && queue.SummaryText == previous && ReferenceEquals(queue.SelectedOutputResult, active), $"requests={requests.Count}");
                        var dialog = ShellSourceFileDialogService.CreateInspectionReportDialog(requests.Last());
                        Check($"save dialog {name}", dialog.Title.Contains("#2 Mean", StringComparison.Ordinal)
                            && dialog.Title.Contains(english ? "All saved queue records (2)" : "목록 전체 저장 기록 2건", StringComparison.Ordinal)
                            && dialog.DefaultExt == "html" && dialog.FileName == "measurement-history.html"
                            && !dialog.OverwritePrompt && dialog.AddExtension, $"{dialog.Title};extension={dialog.DefaultExt}");
                        menu.IsSubmenuOpen = false;
                        Settle(view);
                        if (width == 1280)
                        {
                            var output = Path.Combine(root, name + "-group.html");
                            target = output;
                            menu.IsSubmenuOpen = true;
                            Settle(view);
                            ((IInvokeProvider)new MenuItemAutomationPeer(groupItem).GetPattern(PatternInterface.Invoke)).Invoke();
                            Settle(view);
                            var timeout = DateTimeOffset.UtcNow.AddSeconds(10);
                            while (!queue.ExportReportCommand.CanExecute("Group") && DateTimeOffset.UtcNow < timeout) await Task.Delay(10);
                            var html = File.Exists(output) ? File.ReadAllText(output) : string.Empty;
                            Check($"real group menu {name}", requests.Last().Grouped && html.Contains("최소 <strong>5</strong> · 최대 <strong>7</strong>", StringComparison.Ordinal)
                                && html.Contains("기록 2건", StringComparison.Ordinal) && !html.Contains(root, StringComparison.Ordinal),
                                $"length={html.Length};summary={queue.SummaryText}");
                        }
                    }
                }
                finally { window.Close(); }
            }
            queue.SearchText = "coupon-A";
            queue.Samples[1].IsChecked = false;
            await Export("History", "selected.html");
            var page = File.ReadAllText(target!);
            Check("selected Pad B history", queue.VisibleSamples.Count == 1 && requests.Last().Count == 2 && page.Contains("측정값\">7<", StringComparison.Ordinal)
                && !page.Contains("측정값\">5<", StringComparison.Ordinal) && page.Contains("href=\"#row-2\"", StringComparison.Ordinal)
                && !page.Contains("step.other", StringComparison.Ordinal) && !page.Contains(root, StringComparison.Ordinal),
                $"selected={queue.SelectedOutputResult?.ToolName};summary={queue.SummaryText}");
            queue.SearchText = string.Empty;
            await Export("Group", "selected.html");
            Check("existing report preserved", File.ReadAllText(target!) == page && queue.SummaryText.Contains("new file name", StringComparison.Ordinal), queue.SummaryText);
            var path = queue.Samples[1].RunRecordPath!;
            var originalBytes = File.ReadAllBytes(path);
            var saved = ToolRecipeDocumentStore.Load(recipe);
            try
            {
                InspectionRunRecordJson.Write(path, queue.Samples[0].Record!);
                await Export("History", "replaced.html");
                Check("changed file rejected", !File.Exists(target), queue.SummaryText);
                var current = queue.Samples[1].Record!;
                var different = current with { Recipe = current.Recipe with { Sha256 = new string('D', 64) } };
                InspectionRunRecordJson.Write(path, different);
                queue.Samples[1].SetRecord(different, path, saved);
                await Export("Group", "mixed.html");
                Check("mixed saved recipe hashes rejected", !File.Exists(target), queue.SummaryText);
            }
            finally
            {
                File.WriteAllBytes(path, originalBytes);
                queue.Samples[1].SetRecord(InspectionRunRecordJson.Read(path), path, saved);
            }
            var originalRecipe = File.ReadAllBytes(recipe);
            try
            {
                File.AppendAllText(recipe, " ");
                await Export("Group", "wrong-recipe.html");
                Check("changed recipe rejected", !File.Exists(target), queue.SummaryText);
            }
            finally { File.WriteAllBytes(recipe, originalRecipe); }
            foreach (var item in queue.Samples)
                item.SetRecord(InspectionRunRecordJson.Read(item.RunRecordPath!), item.RunRecordPath!, saved);
            queue.SelectedSample = queue.Samples[1];
            queue.SelectedOutputResult = queue.SelectedSample.Steps[0].Outputs.Single(x => x.OutputName == "Mean");
            await Export("Group", "restored.html");
            Check("restored group recovers after failure", File.Exists(target) && File.ReadAllText(target!).Contains("최대 <strong>7</strong>", StringComparison.Ordinal), queue.SummaryText);
            await Export("History", "restored-history.html");
            Check("restored Pad A only", File.Exists(target) && File.ReadAllText(target!).Contains("측정값\">5<", StringComparison.Ordinal)
                && !File.ReadAllText(target!).Contains("측정값\">7<", StringComparison.Ordinal), queue.SummaryText);
            var stale = queue.SelectedOutputResult;
            queue.ShowOnlyFailedSteps = true;
            Check("filtered-out output cannot be exported", Disabled(), stale.ToolName);
            queue.ShowOnlyFailedSteps = false;
            void SwitchSample(object? sender, InspectionReportPathEventArgs args) => queue.SelectedSample = queue.Samples[0];
            queue.ReportPathRequested += SwitchSample;
            target = Path.Combine(root, "stale.html");
            queue.ExportReportCommand.Execute("History");
            queue.ReportPathRequested -= SwitchSample;
            Check("changed selection during save rejected", !File.Exists(target) && Disabled(), "no replacement selection exported");
            Check("saved data unchanged", !queue.IsRunning && hashes.All(pair => Hash(pair.Key) == pair.Value)
                && queue.Samples.All(item => hashes.ContainsKey(item.RunRecordPath!)), $"files={hashes.Count}");
        }
        catch (Exception error) { Check("fixture", false, error.ToString()); }
        finally { OpenVisionLanguageService.SetLanguage(original, save: false); }
        var summary = $"Inspection report export: {passed}/{lines.Count}";
        File.WriteAllLines(reportPath, lines.Append(summary));
        return (passed == lines.Count, summary);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static void Settle(FrameworkElement view)
    {
        view.Dispatcher.Invoke(DispatcherPriority.ContextIdle, new Action(() => { }));
        view.UpdateLayout();
    }

    private static T Find<T>(DependencyObject root, string id) where T : FrameworkElement =>
        Descendants<T>(root).Single(x => x.IsVisible && AutomationProperties.GetAutomationId(x) == id);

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
