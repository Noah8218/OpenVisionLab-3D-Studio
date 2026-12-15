using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Exercises the global history cards on the disconnected WPF surface, using the two saved pad failures.</summary>
internal static class HistoryFailureVerification
{
    public static bool Verify(string fixture, string output, out string summary)
    {
        var root = Path.GetFullPath(output);
        Directory.CreateDirectory(root);
        var log = new List<string>();
        void Check(string name, bool pass) => log.Add($"{(pass ? "PASS" : "FAIL")} | {name}");
        try
        {
            var lifetime = VerificationStaOperation.Run(CreateApp, async (app, token) =>
            {
                var previous = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        using var parent = new ResultsWorkspaceView();
                        app.Resources.MergedDictionaries.Add(parent.Resources);
                        try { await Exercise(app, Path.GetFullPath(fixture), root, language.ToString(), Check, token); }
                        finally { app.Resources.MergedDictionaries.Remove(parent.Resources); }
                    }
                }
                finally { OpenVisionLanguageService.SetLanguage(previous, save: false); }
            }, app => app.Shutdown(), CancellationToken.None, TimeSpan.FromSeconds(70), TimeSpan.FromSeconds(10));
            Check("STA cleanup", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0);
        }
        catch (Exception error)
        {
            log.Add($"FAIL | {error}");
        }
        var passed = log.Count(line => line.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"HistoryFailure | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Disconnected surface. No desktop, pointer, keyboard or file picker claim."));
        return passed > 1 && passed == log.Count;
    }

    private static Application CreateApp()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
        });
        return app;
    }

    private static async Task Exercise(Application app, string fixture, string root, string language,
        Action<string, bool> check, CancellationToken token)
    {
        string Local(string file) => Path.Combine(root, $"{language}-{file}");
        using var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Local("runs.json"),
            recentRecipesPath: Local("recipes.json"), orderedRunRecordRoot: Local("runs"), integrationSettingsPath: Local("integration.json"));
        int runs = 0;
        shell.Workbench.OrderedRunCompleted += (_, _) => runs++;
        var path = Path.Combine(fixture, "records", "A.json");
        var record = InspectionRunRecordJson.ReadEvidence(path);
        if (!shell.LoadRunRecord(path, out var error)) throw new InvalidDataException(error);
        var view = new ResultsHistoryView { DataContext = shell, Foreground = (Brush)app.FindResource("ThreeD.TextBrush") };
        var vm = shell.ResultsWorkspace;
        vm.SelectHistorySectionCommand.Execute("Failures");
        var failures = vm.OpenedRecord!.Failures;
        if (failures.Count != 2 || failures[0].ToolName != failures[1].ToolName)
            throw new InvalidDataException("Expected two failed measurements of the same tool.");
        var cards = (ItemsControl)view.FindName("FailureCards");
        var map = (FrameworkElement)view.FindName("FailureMap");
        void Check(string name, bool pass) => check($"{language} {view.Width} {name}", pass);
        async Task Settle()
        {
            do
            {
                token.ThrowIfCancellationRequested();
                var size = new Size(view.Width, view.Height);
                view.Measure(size);
                view.Arrange(new Rect(size));
                view.UpdateLayout();
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                if (!vm.InputPreview.IsLoading) break;
                await Task.Delay(10, token);
            } while (true);
            view.UpdateLayout();
        }
        async Task Click(ButtonBase button)
        {
            if (!button.IsEnabled || button.Visibility != Visibility.Visible)
                throw new InvalidOperationException($"Unavailable button {button.Name}");
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            await Settle();
        }
        bool OnScreen(FrameworkElement element) => element.ActualWidth > 0 && element.ActualHeight > 0
            && new Rect(view.RenderSize).Contains(new Rect(element.TranslatePoint(new Point(), view), element.RenderSize));
        void Capture(string state)
        {
            var shot = WpfScreenshotCapture.Capture(view);
            WpfScreenshotCapture.Save(shot.Bitmap, Local($"{view.Width}-{state}.png"));
            Check(state + " capture", shot.Quality.IsAcceptable && shot.Bitmap.PixelWidth == view.Width && shot.Bitmap.PixelHeight == view.Height);
        }
        bool Shows(int index, int column, int mean) => ReferenceEquals(vm.SelectedFailure, failures[index])
            && failures[index].StepId.EndsWith(index == 0 ? ".07" : ".08", StringComparison.Ordinal)
            && failures[index].Roi?.Rectangle is { Row: 8, ColumnCount: 8, RowCount: 8 } roi && roi.Column == column
            && failures[index].Summary.Contains($"{mean} raw-height", StringComparison.Ordinal)
            && failures[index].Summary.Contains("7 ~ 9", StringComparison.Ordinal)
            && vm.FailureFrame is { Width: 64, Height: 16 } && !vm.FailureSourceUnavailable && OnScreen(map);

        foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
        {
            view.Width = width;
            view.Height = height;
            await Settle();
            Check("passive list", cards.Items.Count == 2 && vm.SelectedFailure is null && vm.FailureFrame is null && vm.InputPreview.Frame is null);
            Capture("list");
            var first = FindCard(cards.ItemContainerGenerator.ContainerFromIndex(0)) ?? throw new InvalidOperationException("Missing first NG button.");
            await Click(first);
            Check("07", Shows(0, 48, 6));
            Capture("07");
            var overview = (CheckBox)view.FindName("Overview");
            overview.IsChecked = true;
            await Settle();
            Check("overview preserves selection", Shows(0, 48, 6));
            Capture("overview");
            await Click((ButtonBase)view.FindName("FailureNext"));
            Check("08", Shows(1, 56, 12) && overview.IsChecked == false && vm.NextFailure is null);
            Capture("08");
            var details = (ToggleButton)view.FindName("FailureMetrics");
            details.IsChecked = true;
            await Settle();
            var values = (ItemsControl)view.FindName("FailureValues");
            var message = (TextBlock)view.FindName("FailureMessage");
            Check("expanded details leave ROI visible", OnScreen(map) && OnScreen(details)
                && OnScreen(message) && message.Text == failures[1].Message && values.Items.Count == failures[1].Metrics.Count
                && values.ItemContainerGenerator.ContainerFromIndex(0) is FrameworkElement metric && OnScreen(metric));
            Check("readable limit labels and counts", failures[1].Metrics.Any(m => m.Label == (language == "Korean" ? "상한" : "Upper limit"))
                && failures[1].Metrics.Any(m => m.Metric.Name == "AboveUpperLimitCount" && m.DisplayValue == "64"));
            Capture("details");
            await Click((ButtonBase)view.FindName("FailurePrevious"));
            Check("back to 07", Shows(0, 48, 6) && details.IsChecked == false && vm.PreviousFailure is null);
            await Click((ButtonBase)view.FindName("FailureBack"));
            Check("return to list", vm.SelectedFailure is null && vm.FailureFrame is null && OnScreen(cards));
        }

        var oldLoad = vm.ShowFailureAsync(failures[1], Path.Combine(fixture, "B.C3D"));
        await Task.WhenAll(oldLoad, vm.ShowFailureAsync(failures[0]));
        await Settle();
        Check("latest selection wins", Shows(0, 48, 6));
        await vm.ShowFailureAsync(failures[0], Path.Combine(fixture, "B.C3D"));
        await Settle();
        Check("foreign source clears image but keeps readings", vm.FailureFrame is null && vm.FailureSourceUnavailable
            && vm.SelectedFailure == failures[0] && OnScreen((FrameworkElement)view.FindName("LocateFailureSource")));
        Capture("mismatch");
        await vm.ShowFailureAsync(failures[0], Path.Combine(fixture, "A.C3D"));
        await Settle();
        Check("recovered", Shows(0, 48, 6));

        vm.SetOpenedRecord(record with { Steps = record.Steps!.Select(step => step with { AppliedMeasurementRoi = null }).ToArray() });
        await vm.ShowFailureAsync(failures[1]);
        Check("old card ignored", vm.SelectedFailure is null && vm.FailureFrame is null);
        var legacy = vm.OpenedRecord!.Failures[0];
        await vm.ShowFailureAsync(legacy);
        await Settle();
        Check("no inferred ROI", vm.SelectedFailure == legacy && legacy.Roi is null && legacy.Location.Length == 0
            && vm.FailureFrame is null && vm.InputPreview.Frame is null && !vm.FailureSourceUnavailable);
        Capture("legacy");
        vm.CloseFailure();
        var step = record.Steps!.Single(s => s.Id == failures[0].StepId);
        // Isolate display mapping, without manufacturing a new inspection or rerunning the recipe.
        var mean = step.Metrics.Single(m => m.Name == "Mean");
        var warp = step with
        {
            ToolId = "warpage", ToolName = "Warpage",
            InputEntityIds = [step.InputEntityIds[0], step.InputEntityIds[^1]],
            Metrics = [
                mean with { Name = "PeakToValley", Value = 4 },
                mean with { Name = "MaximumPeakToValley", Value = 5 },
                mean with { Name = "Rms", Value = 2.0000004 },
                mean with { Name = "MaximumRms", Value = 2 }
            ]
        };
        vm.SetOpenedRecord(record with { Steps = [warp] });
        Check("foreign step digest rejected", vm.OpenedRecord!.Failures.Single().Roi is null);
        var saved = step.AppliedMeasurementRoi!;
        warp = warp with { AppliedMeasurementRoi = saved with
        {
            EvidenceSha256 = saved.ComputeDigest(warp.Id, warp.ToolId, warp.OutputEntityId, warp.SemanticFingerprint!)
        } };
        vm.SetOpenedRecord(record with { Steps = [warp] });
        var failure = vm.OpenedRecord!.Failures.Single();
        await vm.ShowFailureAsync(failure);
        await Settle();
        Check("warpage ROI and independent limits", vm.FailureFrame is not null && failure.Roi == warp.AppliedMeasurementRoi
            && failure.Summary.Contains("PV 4 raw-height  (≤ 5)", StringComparison.Ordinal)
            && failure.Summary.Contains($"RMS {2.0000004:G} raw-height  (≤ 2)", StringComparison.Ordinal));
        var invalidUnit = warp with { Metrics = warp.Metrics.Select(metric =>
            metric.Name == "MaximumRms" ? metric with { Unit = "µm" } : metric).ToArray() };
        vm.SetOpenedRecord(record with { Steps = [invalidUnit] });
        Check("foreign unit not used for limit", !vm.OpenedRecord!.Failures.Single().Summary.Contains("≤ 2", StringComparison.Ordinal));
        var below = step with { Metrics = step.Metrics.Select(metric => metric.Name == "Mean"
            ? metric with { Value = 8, Status = OpenVisionLab.ThreeD.Core.ResultStatus.Pass } : metric).ToArray() };
        vm.SetOpenedRecord(record with { Steps = [below] });
        Check("failing minimum takes precedence over passing mean",
            vm.OpenedRecord!.Failures.Single().Summary.StartsWith("Min 6 ", StringComparison.Ordinal));
        var boundary = step with
        {
            Metrics = step.Metrics.Select(m => m.Name == "Mean" ? m with { Value = 6.9999 } : m).ToArray()
        };
        vm.SetOpenedRecord(record with { Steps = [boundary] });
        var exact = vm.OpenedRecord!.Failures.Single();
        Check("near limit preserves recorded precision", exact.Summary.Contains(6.9999.ToString(System.Globalization.CultureInfo.CurrentCulture), StringComparison.Ordinal)
            && !exact.Title.Contains(exact.StepId, StringComparison.Ordinal));
        var pending = vm.ShowFailureAsync(exact);
        vm.SelectHistorySectionCommand.Execute("Trend");
        await pending;
        Check("tab change discards late frame", vm.SelectedFailure is null && vm.FailureFrame is null && vm.InputPreview.Frame is null);
        Check("no inspection", runs == 0);
    }

    private static ButtonBase? FindCard(DependencyObject item)
    {
        if (item is ButtonBase button) return button;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(item); i++)
            if (FindCard(VisualTreeHelper.GetChild(item, i)) is { } child) return child;
        return null;
    }
}
