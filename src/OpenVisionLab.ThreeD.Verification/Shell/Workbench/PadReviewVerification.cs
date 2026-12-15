using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Routed WPF actions on a disconnected STA. Only the picker responses are substituted.</summary>
internal static class PadReviewVerification
{
    public static bool Verify(string fixture, string output, out string summary)
    {
        var root = Path.GetFullPath(output);
        Directory.CreateDirectory(root);
        var log = new List<string>();
        void Check(string name, bool pass, string detail) => log.Add($"{(pass ? "PASS" : "FAIL")} | {name} | {detail}");
        try
        {
            var lifetime = VerificationStaOperation.Run(CreateApp, async (_, token) =>
            {
                var prior = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        await Exercise(Path.GetFullPath(fixture), root, language == OpenVisionLanguage.Korean ? "ko" : "en", Check, token);
                    }
                }
                finally { OpenVisionLanguageService.SetLanguage(prior, save: false); }
            }, app => app.Shutdown(), CancellationToken.None, TimeSpan.FromSeconds(70), TimeSpan.FromSeconds(10));
            Check("STA cleanup", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0, lifetime.ToString());
        }
        catch (Exception error)
        {
            Check("workflow", false, error.ToString());
        }
        var passed = log.Count(x => x.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"PadReview | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Synthetic records, unshown window, no native input, desktop, GPU output or file dialog claim."));
        return passed == log.Count && passed > 1;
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
        app.Resources["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter();
        return app;
    }

    private static async Task Exercise(string fixture, string output, string lang, Action<string, bool, string> check, CancellationToken token)
    {
        string Input(string path) => Path.Combine(fixture, path);
        var records = new[] { "Tuning", "A", "B" }.Select(id => Input($"records/{id}.json")).ToArray();
        var labels = Input("labels.json");
        string? sourcePick = null;
        var original = records.Append(Input("recipe.json")).Append(labels).Append(Input("long-labels.json"))
            .ToDictionary(x => x, Hash);
        var picks = new List<string>();
        string Local(string name) => Path.Combine(output, lang + "-" + name);
        using var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Local("recent-runs.json"),
            recentRecipesPath: Local("recipes.json"), orderedRunRecordRoot: Local("runs"), integrationSettingsPath: Local("integration.json"));
        var executions = 0;
        shell.Workbench.OrderedRunCompleted += (_, _) => executions++;
        var before = shell.Workbench.CurrentOrderedRunResult;
        var header = new StudioHeaderView { DataContext = shell };
        if (header.FindName("TitleBar") is not StudioTitleBarView { MenuContent: Menu menu })
            throw new InvalidOperationException("Missing Studio menu.");
        var validate = menu.Items.OfType<MenuItem>().Single(m => m.Header?.ToString()?.Replace("_", "") is "검증" or "Validate");
        var command = validate.Items.OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == "PadReviewMenu");
        int requests = 0;
        header.PadReviewRequested += (_, _) => requests++;
        command.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, command));
        check(lang + " menu", command.IsEnabled && requests == 1, $"{validate.Header} > {command.Header} requests={requests}");
        string? finished = null;
        var editorOpened = 0;
        var window = new PadReviewWindow(field =>
        {
            picks.Add(field);
            return field switch
            {
                "Recipe" => [Input("recipe.json")],
                "Labels" => [labels],
                "Records" => records,
                "Source" => sourcePick is null ? null : [sourcePick],
                _ => throw new InvalidOperationException($"Unexpected picker {field}")
            };
        }, owner =>
        {
            editorOpened++;
            check(lang + " review hidden during labeling", owner.Content is UIElement { Visibility: Visibility.Hidden }, "owner content");
            return finished;
        });
        try
        {
            var content = (FrameworkElement)window.Content;
            content.DataContext = window.DataContext;
            window.Content = null;
            var panel = new Border
            {
                Child = content, Width = window.Width, Height = window.Height, DataContext = window.DataContext,
                Background = window.Background, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center
            };
            var surface = new Grid { Background = (Brush)Application.Current.Resources["ThreeD.AppBackgroundBrush"] };
            surface.Children.Add(panel);
            window.Content = surface;
            T Find<T>(string key) where T : FrameworkElement => window.FindName(key) as T ?? throw new InvalidOperationException(key);
            var pads = Find<ListBox>("Pads");
            var scope = Find<ComboBox>("Scope");
            var query = Find<TextBox>("Query");
            var load = Find<ButtonBase>("LoadReview");
            var session = (PadReviewViewModel)window.DataContext;
            var slot = Find<ContentControl>("ViewerSlot");
            var viewerPanel = Find<FrameworkElement>("ViewerPanel");
            var list = Find<FrameworkElement>("ListPanel");
            var open = Find<ButtonBase>("Open3D");
            string Text(string key) => Find<TextBlock>(key).Text;
            string Details() => string.Join(" | ", new[] { "DetailName", "DetailValue", "DetailRange", "DetailLocation" }.Select(Text));
            void AssertState(string key, bool ok, string details) => check(lang + " " + key, ok, details);
            void Click(string key)
            {
                var button = Find<ButtonBase>(key);
                if (!button.IsEnabled) throw new InvalidOperationException($"{key} disabled: {Text("StatusText")}");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            }
            async Task Settle(Func<bool>? ready = null)
            {
                var watch = Stopwatch.StartNew();
                do
                {
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    surface.UpdateLayout();
                    if (ready is null || ready()) return;
                    await Task.Delay(10, token);
                } while (watch.Elapsed < TimeSpan.FromSeconds(6));
                throw new InvalidOperationException($"Timed out: {Text("StatusText")}, items={pads.Items.Count}, scope={scope.SelectedIndex}");
            }
            async Task Capture(string state)
            {
                foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
                {
                    panel.Width = width == 1920 ? window.Width : window.MinWidth;
                    panel.Height = width == 1920 ? window.Height : window.MinHeight;
                    surface.Measure(new Size(width, height));
                    surface.Arrange(new Rect(0, 0, width, height));
                    await Settle();
                    var shot = WpfScreenshotCapture.Capture(surface);
                    var origin = panel.TranslatePoint(new Point(), surface);
                    var bounds = new Int32Rect((int)origin.X, (int)origin.Y, (int)panel.ActualWidth, (int)panel.ActualHeight);
                    var name = $"{lang}-{state}-{width}x{height}";
                    WpfScreenshotCapture.Save(shot.Bitmap, Path.Combine(output, name + ".png"));
                    WpfScreenshotCapture.Save(new CroppedBitmap(shot.Bitmap, bounds), Path.Combine(output, name + "-dialog.png"));
                    var viewport = new Rect(new Size(panel.ActualWidth, panel.ActualHeight));
                    bool Painted(FrameworkElement e)
                    {
                        for (DependencyObject? v = e; v != null; v = VisualTreeHelper.GetParent(v))
                            if (v is UIElement { Visibility: not Visibility.Visible }) return false;
                        return true;
                    }
                    Rect Bounds(FrameworkElement e) => new(e.TranslatePoint(new Point(), panel), e.RenderSize);
                    FrameworkElement[] targets = state == "viewer"
                        ? [slot, Find<ButtonBase>("BackToList"), Find<ButtonBase>("PreviousPad"), Find<ButtonBase>("NextPad"),
                            Find<ButtonBase>("FitPad"), Find<ButtonBase>("FitAllPads"), Find<ContentControl>("ViewerMenu"), Find<ButtonBase>("LocateSource")]
                        : [pads, query, scope, load, Find<ButtonBase>("EditLabels")];
                    var outside = targets.Where(Painted).Where(e => e.ActualWidth <= 0 || e.ActualHeight <= 0
                        || !viewport.Contains(Bounds(e))).Select(e => e.Name).ToArray();
                    if (state == "viewer")
                    {
                        AssertState(name + " viewer controls", !Painted(list) && Painted(viewerPanel) && targets.All(Painted)
                            && slot.Content is OpenVisionThreeDViewerControl, $"slot={Bounds(slot)}, disconnected WPF only");
                    }
                    else if (state is "empty" or "authoring")
                    {
                        bool collapsed = false;
                        for (DependencyObject? v = pads; v != null; v = VisualTreeHelper.GetParent(v))
                            if (v is UIElement { Visibility: Visibility.Collapsed }) collapsed = true;
                        AssertState(name + " hidden results", collapsed && !Painted(pads) && !Painted(scope)
                            && !Painted(query) && Painted(load) && pads.Items.Count == 0, $"collapsed={collapsed}");
                    }
                    else
                    {
                        AssertState(name + " active controls", targets.All(Painted), "review and label controls");
                        var item = (FrameworkElement)pads.ItemContainerGenerator.ContainerFromIndex(0);
                        foreach (var column in new[] { "Expected", "Actual", "Category" })
                        {
                            var header = Find<TextBlock>(column + "Header");
                            var cell = Descendants(item).OfType<TextBlock>().Single(e => e.Name == column + "Cell");
                            double Center(FrameworkElement e) => Bounds(e).Left + e.ActualWidth / 2;
                            var delta = Math.Abs(Center(header) - Center(cell));
                            AssertState(name + " " + column, Painted(cell) && Painted(header) && delta < 0.1,
                                $"header={Center(header)}, cell={Center(cell)}, delta={delta}");
                        }
                        if (state is "issues" or "detail" or "long")
                        {
                            var range = Find<TextBlock>("DetailRange");
                            var scroll = Ancestors(range).OfType<ScrollContentPresenter>().First();
                            AssertState(name + " limits", Painted(range) && viewport.Contains(Bounds(range))
                                && Bounds(scroll).Bottom >= Bounds(range).Bottom - 1, $"limits={Bounds(range)}, viewport={Bounds(scroll)}");
                        }
                    }
                    AssertState(name, shot.Quality.IsAcceptable && outside.Length == 0 && !window.IsVisible,
                        $"bounds={bounds}, outside={string.Join(",", outside)}, {shot.Quality.Summary}");
                }
            }

            var editLabels = Find<ButtonBase>("EditLabels");
            await Capture("empty");
            AssertState("no labeling without records", !editLabels.IsEnabled, Details());
            Click("RecipeBrowse");
            await Settle();
            Click("RecordsBrowse");
            await Settle();
            AssertState("labeling before results", editLabels.IsEnabled && !load.IsEnabled && pads.Items.Count == 0, Details());
            await Capture("authoring");
            Click("LabelsBrowse");
            await Settle(() => load.IsEnabled);
            AssertState("selection idle", picks.SequenceEqual(["Recipe", "Records", "Labels"]) && pads.Items.Count == 0, string.Join(",", picks));
            Click("LoadReview");
            await Settle(() => pads.Items.Count > 0);
            var summary = Text("PadSummary");
            var files = Text("FileSummary");
            var compact = summary.Replace(" ", "");
            AssertState("Test issues", scope.SelectedIndex == 0 && pads.Items.Count == 7, $"count={pads.Items.Count}");
            AssertState("pad rates", compact.Contains("2/8") && compact.Contains("1/4"), summary);
            AssertState("file counts separate", !string.IsNullOrWhiteSpace(files) && files != summary, files);
            await Capture("issues");
            Click("EditLabels");
            await Settle();
            AssertState("cancel editor retains original review", editorOpened == 1 && session.Loaded && summary == Text("PadSummary")
                && surface.Visibility == Visibility.Visible, Details());
            finished = labels;
            Click("EditLabels");
            await Settle();
            AssertState("completed labels selected but not reviewed", editorOpened == 2 && !session.Loaded
                && session.LabelPath == labels && load.IsEnabled && pads.Items.Count == 0 && executions == 0, Details());
            Click("LoadReview");
            await Settle(() => pads.Items.Count > 0);
            AssertState("explicit review after authoring", session.Loaded && summary == Text("PadSummary"), Details());
            async Task ViewerClick(string name)
            {
                Click(name);
                await window.ViewerLoad.WaitAsync(TimeSpan.FromSeconds(10), token);
                await Settle();
            }
            bool ActivePad(string id, string path)
            {
                if (Text("SourceName") != Path.GetFileName(path) || slot.Content is not OpenVisionThreeDViewerControl viewer
                    || viewer.DataContext is not OpenVisionLab.ThreeD.Viewer.ViewModels.MainWindowViewModel scene
                    || session.Selected?.Pad is not { Source: { } source } row || row.Name != id
                    || !viewer.TryGetCurrentC3DSourceBinding(path, out var binding)
                    || !string.Equals(binding.ContentSha256, source.Sha256, StringComparison.OrdinalIgnoreCase))
                    return false;
                var selection = scene.AppliedTeachingSelections.SingleOrDefault(s => s.Id == "pad.measurement-roi");
                return scene.SelectedTeachingSelectionId == "pad.measurement-roi"
                    && selection?.GridRectangle is { } box && box.Row == row.Y && box.Column == row.X
                    && box.RowCount == row.Height && box.ColumnCount == row.Width
                    && selection.SourceBinding.ContentSha256 == source.Sha256;
            }
            var selectedA = session.Selected?.Pad.Source?.Path ?? throw new InvalidDataException("No A path.");
            AssertState("3D entry", session.Selected.Pad.Name == "P7" && open.IsEnabled && slot.Content is null, Details());
            await ViewerClick("Open3D");
            AssertState("P7 source and overlay", ActivePad("P7", selectedA), Details());
            await Capture("viewer");
            var control = slot.Content as OpenVisionThreeDViewerControl ?? throw new InvalidDataException("Missing pad viewer.");
            AssertState("pad legend starts collapsed", control.HostState.Presentation.HeightDisplayOptions.IsCollapsed, Details());
            var first = control.CaptureCameraState();

            AssertState("toolbar outside viewport", ((FrameworkElement)control.FindName("ViewerToolbarActions")).Visibility == Visibility.Collapsed && Find<ContentControl>("ViewerMenu").Content is not null, Details());
            await ViewerClick("FitAllPads");
            await Settle();
            var full = control.CaptureCameraState();
            await ViewerClick("FitPad");
            var fitted = control.CaptureCameraState();
            AssertState("ROI fit tighter than full and stable", first.OrthographicHeight < full.OrthographicHeight
                && fitted.OrthographicHeight < full.OrthographicHeight && first.TargetX == fitted.TargetX
                && first.TargetZ == fitted.TargetZ, $"first={first}, full={full}, fitted={fitted}");
            AssertState("view controls preserve P7", ActivePad("P7", selectedA), Details());
            await ViewerClick("NextPad");
            AssertState("P8 selects next ROI", ActivePad("P8", selectedA)
                && ReferenceEquals(control, slot.Content) && control.CaptureCameraState().TargetX != fitted.TargetX,
                $"{Details()} target={control.CaptureCameraState().TargetX}");
            var prior = slot.Content;
            await ViewerClick("NextPad");
            var selectedB = session.Selected?.Pad.Source?.Path ?? throw new InvalidDataException("No B path.");
            AssertState("P1 switches source", selectedA != selectedB && !ReferenceEquals(prior, slot.Content)
                && ActivePad("P1", selectedB), Details());
            await ViewerClick("PreviousPad");
            AssertState("previous restores P8", ActivePad("P8", selectedA), Details());
            await ViewerClick("NextPad");
            sourcePick = selectedA;
            await ViewerClick("LocateSource");
            AssertState("wrong bytes clear viewer", picks.Last() == "Source" && slot.Content is null
                && !string.IsNullOrWhiteSpace(Text("ViewerMessage")) && session.Selected?.Pad.Name == "P1", Text("ViewerMessage"));
            sourcePick = Local("moved-" + Guid.NewGuid().ToString("N") + ".C3D");
            File.Copy(selectedB, sourcePick);
            await ViewerClick("LocateSource");
            AssertState("relocated exact bytes restore P1", ActivePad("P1", sourcePick), Details());
            await ViewerClick("NextPad"); // P5 has an unset reference label.
            await ViewerClick("NextPad"); // P6 has a failed measurement.
            AssertState("no stale viewer on absent ROI", session.Selected?.Pad.Name == "P6" && !session.HasMap
                && slot.Content is null, Details());
            AssertState("one missing position message", Find<TextBlock>("DetailLocation").Visibility == Visibility.Collapsed
                && Text("ViewerMessage").Length > 0, Details());
            var rowBeforeBack = session.Selected;
            await ViewerClick("BackToList");
            AssertState("back retains selection and totals", list.Visibility == Visibility.Visible
                && viewerPanel.Visibility != Visibility.Visible && ReferenceEquals(pads.SelectedItem, rowBeforeBack)
                && pads.Items.Count == 7 && Text("PadSummary") == summary && Text("FileSummary") == files
                && !open.IsEnabled && slot.Content is null && Find<TextBlock>("DetailLocation").Visibility == Visibility.Visible, Details());
            query.Text = "P1";
            await Settle();
            pads.SelectedIndex = 0;
            await Settle();
            AssertState("escape details", pads.Items.Count == 1 && Text("DetailName").Contains("P1")
                && Text("DetailValue").Contains('8') && Text("DetailRange").Contains('7') && Text("DetailRange").Contains('9')
                && Text("DetailLocation").Contains('8'), Details());
            await Capture("detail");
            var filtered = session.Selected;
            await ViewerClick("Open3D");
            AssertState("filtered P1 opens", slot.Content is OpenVisionThreeDViewerControl && session.Selected == filtered, Details());
            await ViewerClick("BackToList");
            AssertState("back retains search", query.Text == "P1" && pads.Items.Count == 1 && ReferenceEquals(pads.SelectedItem, filtered)
                && Text("PadSummary") == summary && Text("FileSummary") == files && slot.Content is null, Details());
            Click("Open3D");
            var pending = window.ViewerLoad;
            Click("BackToList");
            await pending.WaitAsync(TimeSpan.FromSeconds(10), token);
            await Settle();
            AssertState("late load cannot reopen viewer", slot.Content is null && !session.InViewer
                && query.Text == "P1" && session.Selected == filtered, Details());
            query.Text = "no-match-999";
            await Settle();
            AssertState("empty search", pads.Items.Count == 0 && !Details().Contains("P1"), Details());
            query.Clear();
            scope.SelectedIndex = 1;
            await Settle();
            AssertState("Test all", pads.Items.Count == 16 && Text("PadSummary") == summary && Text("FileSummary") == files, Text("PadSummary"));
            scope.SelectedIndex = 2;
            await Settle();
            AssertState("Tuning", pads.Items.Count == 8, Text("PadSummary"));
            scope.SelectedIndex = 0;
            await Settle();
            AssertState("Test return", pads.Items.Count == 7 && Text("PadSummary") == summary, Text("PadSummary"));
            labels = Input("long-labels.json");
            Click("LabelsBrowse");
            await Settle();
            AssertState("changed input invalidates prior rows", pads.Items.Count == 0 && !Details().Contains("P1"), Text("StatusText"));
            Click("LoadReview");
            await Settle(() => pads.Items.Count > 0);
            pads.SelectedIndex = 0;
            await Settle();
            AssertState("long labels reload", pads.Items.Count == 7, Details());
            await Capture("long");
            AssertState("long identity", Text("DetailName").Contains("-07") && Text("FullName").Length > 90, Text("DetailName"));
            Click("ClearRecords");
            await Settle();
            AssertState("clear selection", pads.Items.Count == 0 && !load.IsEnabled, Details());
            Click("RecordsBrowse");
            Click("RecordsBrowse");
            await Settle();
            Click("LoadReview");
            await Settle(() => pads.Items.Count > 0);
            AssertState("duplicate pick recovery", pads.Items.Count == 7, Text("StatusText"));
            labels = Input("recipe.json");
            Click("LabelsBrowse");
            await Settle();
            Click("LoadReview");
            await Settle(() => load.IsEnabled);
            AssertState("wrong label file", pads.Items.Count == 0 && Text("StatusText").Length > 0, Text("StatusText"));
            AssertState("no execution", executions == 0 && ReferenceEquals(before, shell.Workbench.CurrentOrderedRunResult), $"runs={executions}");
            AssertState("unchanged sources", original.All(p => Hash(p.Key) == p.Value), $"files={original.Count}");
        }
        finally { window.Close(); }
    }

    private static IEnumerable<DependencyObject> Ancestors(DependencyObject element)
    {
        for (var parent = VisualTreeHelper.GetParent(element); parent is not null; parent = VisualTreeHelper.GetParent(parent))
            yield return parent;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject element)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
