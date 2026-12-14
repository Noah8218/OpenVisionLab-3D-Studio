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
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Routed WPF actions on a disconnected STA. Only the picker responses are substituted.</summary>
internal static class PackageReviewVerification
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
        summary = $"PackageReview | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Synthetic package fixture, unshown window, no native input, desktop or file dialog claim."));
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
        string Input(string file) => Path.Combine(fixture, file);
        string Local(string file) => Path.Combine(output, $"{lang}-{file}");
        var names = new[] { "grid.json", "recipe.json", "observations.json", "height.json", "contour.json", "components.json", "delta.sdelta.json" };
        var inputs = names.Select(Input).ToArray();
        var original = inputs.ToDictionary(p => p, Hash);
        void Check(string name, bool passed, string detail) => check($"{lang} {name}", passed, detail);
        using var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Local("recent-runs.json"),
            recentRecipesPath: Local("recipes.json"), orderedRunRecordRoot: Local("runs"), integrationSettingsPath: Local("integration.json"));
        var runs = 0;
        shell.Workbench.OrderedRunCompleted += (_, _) => runs++;
        var before = shell.Workbench.CurrentOrderedRunResult;
        var header = new StudioHeaderView { DataContext = shell };
        if (header.FindName("TitleBar") is not StudioTitleBarView { MenuContent: Menu menu })
            throw new InvalidOperationException("Missing Studio menu.");
        var parent = menu.Items.OfType<MenuItem>().Single(m => m.Items.OfType<MenuItem>()
            .Any(item => AutomationProperties.GetAutomationId(item) == "PackageReviewMenu"));
        var entry = parent.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "PackageReviewMenu");
        var requested = 0;
        header.PackageReviewRequested += (_, _) => requested++;
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry));
        Check("menu", requested == 1 && entry.IsEnabled, $"{parent.Header} > {entry.Header}, requests={requested}");
        var package = Local("review.ovpkg");
        var selected = inputs;
        var picks = new List<string>();
        var window = new PackageReviewWindow(field =>
        {
            picks.Add(field);
            return field switch
            {
                "Inputs" => selected,
                "Source" => selected,
                "delta" => [Input("delta.sdelta.json")],
                "Save" or "Open" => [package],
                _ => throw new InvalidOperationException($"Unexpected picker {field}")
            };
        });
        try
        {
            var vm = (PackageReviewViewModel)window.DataContext;
            var content = (FrameworkElement)window.Content;
            content.DataContext = vm;
            window.Content = null;
            var panel = new Border
            {
                Child = content, DataContext = vm, Background = window.Background,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            var surface = new Grid { Background = (Brush)Application.Current.Resources["ThreeD.AppBackgroundBrush"] };
            surface.Children.Add(panel);
            window.Content = surface;
            T Find<T>(string key) where T : FrameworkElement => window.FindName(key) as T ?? throw new InvalidOperationException(key);
            ButtonBase Button(string key) => Find<ButtonBase>(key);
            string Text(string key) => Find<TextBlock>(key).Text;
            var sites = Find<ListBox>("Sites");
            var query = Find<TextBox>("Query");
            var map = Find<FrameworkElement>("Map");
            var slot = Find<ContentControl>("ViewerSlot");
            var buttons = new[] { "AddInputs", "RunReview", "SaveReview", "OpenReview", "Show3D", "ShowMap", "FitRegion" }
                .Select(Button).ToArray();
            var messages = new[] { "StatusText", "DetailName", "DetailState", "HeightValue", "DiameterValue", "PitchValue" }
                .Select(Find<TextBlock>).ToArray();
            string Details() => string.Join(" | ", messages.Select(t => t.Text));
            async Task Settle()
            {
                token.ThrowIfCancellationRequested();
                if (window.Pending is Task pending) await pending.WaitAsync(token);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                surface.UpdateLayout();
            }
            async Task Click(string key)
            {
                var button = Button(key);
                if (!button.IsEnabled) throw new InvalidOperationException($"{key} disabled: {Details()}");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                await Settle();
            }
            string Snapshot() => System.Text.Json.JsonSerializer.Serialize(vm.Rows.Select(e => new { e.Id, e.Row }));
            async Task Capture(string state)
            {
                foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
                {
                    panel.Width = width == 1920 ? window.Width : window.MinWidth;
                    panel.Height = width == 1920 ? window.Height : window.MinHeight;
                    surface.Measure(new Size(width, height));
                    surface.Arrange(new Rect(0, 0, width, height));
                    await Settle();
                    var name = $"{state}-{width}x{height}";
                    var shot = WpfScreenshotCapture.Capture(surface);
                    var origin = panel.TranslatePoint(new Point(), surface);
                    var area = new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y),
                        (int)panel.ActualWidth, (int)panel.ActualHeight);
                    WpfScreenshotCapture.Save(shot.Bitmap, Local(name + ".png"));
                    WpfScreenshotCapture.Save(new CroppedBitmap(shot.Bitmap, area), Local(name + "-dialog.png"));
                    var viewport = new Rect(new Size(panel.ActualWidth, panel.ActualHeight));
                    var controls = buttons.Cast<FrameworkElement>().Concat(messages.Where(t => t.Text.Length > 0)).Append(map).Append(sites).Append(query);
                    var outside = controls.Where(c => Painted(c) && (c.ActualWidth <= 0 || c.ActualHeight <= 0
                        || !viewport.Contains(new Rect(c.TranslatePoint(new Point(), panel), c.RenderSize)))).Select(c => c.Name);
                    var clipped = messages.Where(c => Painted(c) && !string.IsNullOrWhiteSpace(c.Text) && Clipped(c)).Select(c => c.Name);
                    var wrong = string.Join(",", outside.Concat(clipped).Distinct());
                    Check(name, wrong.Length == 0 && shot.Quality.IsAcceptable && !window.IsVisible,
                        $"dialog={area}, clipped={wrong}, {shot.Quality.Summary}");
                }
                var visible = string.Join(" | ", messages.Where(Painted).Select(t => t.Text));
                string[] technical = ["PackageReviewSnapshot", "RingRmsExceeded", "System.", "Exception",
                    "raw-height", ".json", fixture, "유효", "결측", "교정"];
                Check(state + " display", (state is "empty" or "inputs" || !string.IsNullOrWhiteSpace(Text("StatusText")))
                    && technical.All(t => !visible.Contains(t, StringComparison.OrdinalIgnoreCase)), visible);
            }
            await Capture("empty");
            Check("idle", vm.ExecutionCount == 0 && sites.Items.Count == 0 && !Button("RunReview").IsEnabled
                && !Button("SaveReview").IsEnabled && Button("OpenReview").IsEnabled && picks.Count == 0, Details());
            await Click("AddInputs");
            Check("input is passive", picks.SequenceEqual(["Inputs"]) && vm.ExecutionCount == 0
                && sites.Items.Count == 0 && Button("RunReview").IsEnabled, Details());
            await Capture("inputs");
            await Click("RunReview");
            Check("explicit execution", vm.ExecutionCount == 1 && sites.Items.Count == vm.Rows.Count && vm.Rows.Count == 7
                && Button("SaveReview").IsEnabled, $"{vm.Rows.Count} rows | {Details()}");
            var initial = Snapshot();
            var allCount = vm.Rows.Count;
            var measured = vm.Rows.Single(e => e.Id == "P1");
            Check("fixture values", measured.Row is { Height: 12, Pitch: 48, MajorDiameter: > 11.97 and < 11.98 }
                && vm.Rows.Single(e => e.Id == "P2").Row.Height == 16
                && vm.Rows.Single(e => e.Id == "P3").Row.Status == "Missing"
                && vm.Rows.Count(e => e.Id == "P6" && e.Row.Status == "Ambiguous") == 2, Details());
            sites.SelectedItem = vm.Rows.Single(e => e.Id == "P4");
            await Settle();
            await Capture("bridge");
            await Click("LinkSite");
            Check("bridge navigation", vm.Selected?.Id == "P5" && vm.ExecutionCount == 1, Details());
            var id = measured.Id;
            sites.SelectedItem = measured;
            await Settle();
            Check("stable ID selection", vm.Selected?.Id == id && Text("DetailName").Contains(id, StringComparison.Ordinal)
                && Text("HeightValue").Any(char.IsDigit) && Text("DiameterValue").Any(char.IsDigit), Details());
            await Capture("measured");
            await Click("LinkSite");
            Check("nearest pitch navigation", vm.Selected?.Id == "P2" && vm.Link == measured && vm.ExecutionCount == 1, Details());
            await Click("LinkSite");
            Check("nearest pitch return", vm.Selected == measured, Details());
            query.Text = "unmatched-package-ID-99887766";
            await Settle();
            Check("empty search", sites.Items.Count == 0 && vm.Selected is null && !Text("DetailName").Contains(id, StringComparison.Ordinal), Details());
            query.Text = id;
            await Settle();
            Check("ID search", sites.Items.Count > 0 && sites.Items.Count < allCount && vm.Rows.Any(row => row.Id == id),
                $"{id}, visible={sites.Items.Count}");
            query.Clear();
            await Settle();
            sites.SelectedItem = vm.Rows.Single(e => e.Id == id);
            await Settle();
            Check("filter recovery", sites.Items.Count == allCount && Snapshot() == initial && vm.ExecutionCount == 1, Details());
            await Click("Show3D");
            if (slot.Content is not OpenVisionThreeDViewerControl viewer)
                throw new InvalidOperationException("Missing package 3D viewer: " + Details());
            var roi = viewer.ViewModel.AppliedTeachingSelections.SingleOrDefault(x => x.Id == "package.measurement-roi");
            Check("selected 3D overlay", vm.In3D && vm.Selected?.Id == id && Painted(slot) && roi?.Name == id
                && roi.SourceBinding.ContentSha256.Equals(Hash(Input("current.C3D")), StringComparison.OrdinalIgnoreCase), $"{id}, roi={roi?.Id}, kind={roi?.Kind}");
            Check("3D contains measured support", roi?.GridRectangle is { } rectangle && measured.Row.Indices.Count > 0
                && measured.Row.Indices.All(index => index % vm.Snapshot!.Width >= rectangle.Column
                    && index % vm.Snapshot.Width < rectangle.Column + rectangle.ColumnCount
                    && index / vm.Snapshot.Width >= rectangle.Row && index / vm.Snapshot.Width < rectangle.Row + rectangle.RowCount), Details());
            await Click("FitRegion");
            var camera = viewer.CaptureCameraState();
            Check("ROI camera", camera.OrthographicHeight > 0 && vm.Selected?.Id == id && vm.ExecutionCount == 1, camera.ToString());
            await Click("ShowMap");
            Check("map return", !vm.In3D && Painted(map) && vm.Selected?.Id == id && vm.ExecutionCount == 1, Details());
            await Click("SaveReview");
            Check("new package", File.Exists(package) && new FileInfo(package).Length > 0 && vm.ExecutionCount == 1, Details());
            var digest = Hash(package);
            selected = inputs[..^1];
            await Click("AddInputs");
            Check("incomplete set invalidates stale results", !Button("RunReview").IsEnabled && !Button("SaveReview").IsEnabled
                && sites.Items.Count == 0 && vm.Selected is null && vm.ExecutionCount == 1 && !vm.In3D, Details());
            await Capture("invalid");
            await Click("OpenReview");
            Check("restore without execution", picks.SequenceEqual(["Inputs", "Save", "Inputs", "Open"])
                && vm.ExecutionCount == 1 && Snapshot() == initial && sites.Items.Count == allCount && digest == Hash(package), Details());
            await Capture("reopened");
            await Click("SaveReview");
            Check("existing record protected", digest == Hash(package) && vm.ExecutionCount == 1, Details());
            sites.SelectedItem = vm.Rows.Single(e => e.Id == "P4");
            await Settle();
            await Click("Show3D");
            await Click("LinkSite");
            Check("3D Bridge switches members", vm.Selected?.Id == "P5" && slot.Content is OpenVisionThreeDViewerControl bridge
                && bridge.ViewModel.AppliedTeachingSelections.Any(s => s.Name == "P5" && s.Id == "package.measurement-roi")
                && bridge.ViewModel.AppliedTeachingSelections.Any(s => s.Name == "P4" && s.Id == "package.reference-roi"), Details());
            await Click("LinkSite");
            Check("3D Bridge returns to first member", vm.Selected?.Id == "P4" && slot.Content is OpenVisionThreeDViewerControl returned
                && returned.ViewModel.AppliedTeachingSelections.Single(s => s.Id == "package.measurement-roi").Name == "P4"
                && returned.ViewModel.AppliedTeachingSelections.Single(s => s.Id == "package.reference-roi").Name == "P5", Details());
            await Click("LinkSite");
            selected = [Input("background.C3D")];
            await Click("Locate");
            Check("wrong source refused", slot.Content is null && vm.Selected?.Id == "P5" && vm.ExecutionCount == 1, Details());
            selected = [Input("current.C3D")];
            await Click("Locate");
            Check("source recovered", slot.Content is OpenVisionThreeDViewerControl && vm.ExecutionCount == 1, Details());
            await Click("ShowMap");
            sites.SelectedItem = vm.Rows.First(e => e.Id == "P6");
            await Settle();
            Check("duplicate never assigned metrics", vm.Selected?.Row.Status == "Ambiguous" && vm.Rows
                .Where(e => e.Id == "P6").All(e => e.Row.Height is null && e.Row.MajorDiameter is null && e.Row.Pitch is null), Details());
            await Capture("duplicate");
            var restored = vm.Snapshot;
            var restoredStatus = Text("StatusText");
            package = Local("broken.ovpkg");
            File.WriteAllText(package, "{");
            await Click("OpenReview");
            Check("malformed record preserves review", ReferenceEquals(restored, vm.Snapshot) && Snapshot() == initial
                && Text("StatusText") != restoredStatus && vm.ExecutionCount == 1, Details());
            selected = inputs[..^1];
            await Click("AddInputs");
            await vm.ChooseAsync([inputs[^1]], "delta");
            await Settle();
            Check("single missing input restored", vm.CanRun && vm.Files.All(f => f.Path is not null) && vm.ExecutionCount == 1, Details());
            await vm.ChooseAsync([], "delta");
            await Settle();
            Check("single missing input blocks execution", !vm.CanRun && vm.ExecutionCount == 1, Details());
            selected = inputs[..3];
            await Click("AddInputs");
            await Click("RunReview");
            Check("grid only no invented measurements", vm.Rows.Count == 7 && vm.Rows.All(r => r.Row.Height is null
                && r.Row.MajorDiameter is null && r.Row.Volume is null) && vm.Summary.Contains('—') && vm.ExecutionCount == 2, Details());
            Check("no inspection", runs == 0 && ReferenceEquals(before, shell.Workbench.CurrentOrderedRunResult), $"runs={runs}");
            Check("source files unchanged", original.All(pair => Hash(pair.Key) == pair.Value), $"files={original.Count}");
        }
        finally { window.Close(); }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static bool Painted(FrameworkElement element)
    {
        for (DependencyObject? v = element; v != null; v = VisualTreeHelper.GetParent(v))
            if (v is UIElement { Visibility: not Visibility.Visible }) return false;
        return true;
    }

    private static bool Clipped(TextBlock block)
    {
        var probe = new TextBlock
        {
            Text = block.Text, FontFamily = block.FontFamily, FontSize = block.FontSize,
            FontWeight = block.FontWeight, FontStyle = block.FontStyle, TextWrapping = block.TextWrapping,
            Padding = block.Padding
        };
        probe.Measure(new Size(block.TextWrapping == TextWrapping.NoWrap ? double.PositiveInfinity : block.ActualWidth, double.PositiveInfinity));
        return probe.DesiredSize.Width > block.ActualWidth + 1 || probe.DesiredSize.Height > block.ActualHeight + 1;
    }
}
