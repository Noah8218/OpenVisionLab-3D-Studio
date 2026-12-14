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
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Routed WPF actions on a disconnected STA. Only the picker responses are substituted.</summary>
internal static class MeasurementReviewVerification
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
        summary = $"MeasurementReview | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Synthetic measurement fixture, unshown window, no native input, desktop or file dialog claim."));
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
        var sets = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string[]>>>(
            File.ReadAllText(Input("index.json"))) ?? throw new InvalidDataException("Missing measurement fixture.");
        var original = sets.Values.SelectMany(fields => fields.Where(field => field.Key != "digest"))
            .SelectMany(field => field.Value)
            .SelectMany(path => Directory.Exists(path) ? Directory.EnumerateFiles(path, "*.json") : [path])
            .Distinct().ToDictionary(path => path, Hash);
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
            .Any(item => AutomationProperties.GetAutomationId(item) == "MeasurementReviewMenu"));
        var entry = parent.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "MeasurementReviewMenu");
        var requested = 0;
        header.MeasurementReviewRequested += (_, _) => requested++;
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry));
        Check("menu", requested == 1 && entry.IsEnabled, $"{parent.Header} > {entry.Header}, requests={requested}");
        var setup = Local($"review-{Guid.NewGuid():N}.ovmeasure");
        var picks = new List<string>();
        var window = new MeasurementReviewWindow(field =>
        {
            picks.Add(field);
            return field is "Open" or "Save" ? [setup] : throw new InvalidOperationException($"Unexpected picker {field}");
        });
        try
        {
            var vm = (MeasurementReviewViewModel)window.DataContext;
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
            var results = Find<ListBox>("Results");
            var buttons = new[] { "Review", "SaveSetup", "OpenSetup" }.Select(Button).ToArray();
            var messages = new[] { "Headline", "Summary", "StatusText" }.Select(Find<TextBlock>).ToArray();
            string Details() => string.Join(" | ", messages.Select(t => t.Text));
            bool SameInputs(string key) => vm.Fields.All(f => f.Paths.SequenceEqual(sets[key].GetValueOrDefault(f.Key) ?? []));
            string Values() => string.Join(" | ", vm.Pages.SelectMany(p => p.Rows).SelectMany(row => row));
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
                    var controls = buttons.Cast<FrameworkElement>().Concat(messages.Where(t => t.Text.Length > 0)).Append(results);
                    var outside = controls.Where(c => Painted(c) && (c.ActualWidth <= 0 || c.ActualHeight <= 0
                        || !viewport.Contains(new Rect(c.TranslatePoint(new Point(), panel), c.RenderSize)))).Select(c => c.Name);
                    var fieldNames = vm.Fields.Select(f => f.Label).ToHashSet();
                    var labels = FieldLabels(content).Where(Painted).ToArray();
                    if (vm.Current is { Rows.Count: > 0 } page)
                    {
                        var header = FieldLabels(Find<ItemsControl>("Headers")).Where(Painted).ToArray();
                        // Only realized data rows participate. The scroll bar also has text glyphs.
                        var cells = Enumerable.Range(0, results.Items.Count)
                            .Select(i => results.ItemContainerGenerator.ContainerFromIndex(i)).OfType<ListBoxItem>()
                            .SelectMany(FieldLabels).Where(Painted).ToArray();
                        double Center(FrameworkElement c) => c.TranslatePoint(new Point(c.ActualWidth / 2, 0), panel).X;
                        var pairs = cells.Select((c, i) => (Cell: c, Column: i % page.Headers.Length)).ToArray();
                        var delta = header.Length == page.Headers.Length && cells.Length > 0
                            ? pairs.Max(pair => Math.Abs(Center(header[pair.Column]) - Center(pair.Cell))) : double.PositiveInfinity;
                        Check(name + " cell alignment", delta <= 1.1 && cells.Length % page.Headers.Length == 0,
                            $"headers={header.Length}, cells={cells.Length}, max delta={delta}");
                        Check(name + " selected tab", ReferenceEquals(Find<ListBox>("Pages").SelectedItem, page), page.Title);
                    }
                    var clipped = messages.Concat(labels.Where(c => c.TextTrimming == TextTrimming.None || fieldNames.Contains(c.Text)))
                        .Where(c => Painted(c) && !string.IsNullOrWhiteSpace(c.Text) && Clipped(c)).Select(c => c.Text);
                    var missing = fieldNames.Except(labels.Select(label => label.Text));
                    var wrong = string.Join(",", outside.Concat(clipped).Concat(missing).Distinct());
                    Check(name, wrong.Length == 0 && shot.Quality.IsAcceptable && !window.IsVisible,
                        $"dialog={area}, clipped={wrong}, {shot.Quality.Summary}");
                }
                string[] technical = ["System.", "Exception", ".json", fixture, "StabilityNotEstablished", "NormalityNotEstablished"];
                var text = Details() + " | " + vm.Notice + " | " + Values();
                Check(state + " display", technical.All(t => !text.Contains(t, StringComparison.OrdinalIgnoreCase)), Details());
            }

            async Task Prepare(int mode, string key)
            {
                vm.ModeIndex = mode;
                foreach (var field in sets[key].Where(field => field.Key != "digest"))
                    vm.SetInput(field.Key, field.Value);
                if (sets[key].TryGetValue("digest", out var hash)) vm.Digest = hash.Single();
                await Settle();
                Check(key + " waits for review", vm.CanReview && Button("Review").IsEnabled && !vm.IsBusy
                    && SameInputs(key) && !vm.Pages.Any() && results.Items.Count == 0, Details());
            }

            async Task ShowPage(int index, int expected, string state)
            {
                vm.PageIndex = index;
                await Settle();
                var page = vm.Pages[index];
                Check(state + " rows", page.Rows.Count == expected && results.Items.Count == expected
                    && page.Rows.All(row => row.Length == page.Headers.Length),
                    $"{page.Title}: {results.Items.Count}/{expected} | {Details()}");
                await Capture(state);
            }

            async Task SaveFixture(string key)
            {
                var path = Local(key + ".ovmeasure");
                await vm.SaveAsync(path);
                await Settle();
                var text = File.ReadAllText(path);
                Check(key + " file links", File.Exists(path) && vm.Pages.Count > 0 && (!sets[key].TryGetValue("digest", out var values)
                    || !text.Contains(values[0], StringComparison.OrdinalIgnoreCase)), Details());
            }

            await Capture("empty");
            Check("idle", !vm.IsBusy && !vm.CanReview && !Button("Review").IsEnabled
                && !vm.Pages.Any() && results.Items.Count == 0 && picks.Count == 0, Details());
            await Prepare(0, "calibration");
            await Click("Review");
            await ShowPage(0, 4, "periods");
            await SaveFixture("calibration");
            var expiry = lang == "ko" ? "만료" : "Expired";
            Check("expiry", vm.Pages[0].Rows.All(row => row.Any(cell => cell.Contains(expiry, StringComparison.OrdinalIgnoreCase))), Details());
            await ShowPage(2, 1, "certified-point");
            await ShowPage(3, 10, "sensor");
            Check("certificate bounds and origin", vm.Current!.Rows.Any(r => r.Contains("0 ~ 20"))
                && vm.Current.Rows.Any(r => r.Contains("-1 / 2 / 0"))
                && vm.Current.Rows.Any(r => r.Contains("0.02 / 0.04"))
                && vm.Current.Rows.Any(r => r.Contains("+1 / -1 / -1")), Details());
            Check("axes and scale", Values().Contains("q02sensor") && Values().Contains("frame.c3d-grid-index")
                && Values().Contains("Pitch X / Y") && Values().Contains("Scale Z"), Details());
            await ShowPage(1, 1, "record");
            var row = vm.Pages[1].Rows.Single();
            Check("preserve recorded 12 NG", row.Any(cell => cell == "12" || cell.StartsWith("12 ", StringComparison.Ordinal))
                && row.Any(cell => cell.Contains("NG", StringComparison.Ordinal)), string.Join(" | ", row));
            await Click("SaveSetup");
            Check("save setup", File.Exists(setup) && picks.SequenceEqual(["Save"]), Details());

            await Prepare(1, "reference");
            await Click("Review");
            await ShowPage(0, 4, "reference");
            await SaveFixture("reference");
            Check("incomplete reference evidence", vm.Pages[0].Rows.Count(r => r.Any(v =>
                v.Contains(lang == "ko" ? "불확도 초과" : "Uncertainty too high"))) == 2, Details());
            await ShowPage(1, 8, "reference-runs");
            await Click("OpenSetup");
            Check("restore inputs only", vm.ModeIndex == 0 && SameInputs("calibration") && vm.CanReview && !vm.IsBusy && !vm.Pages.Any()
                && results.Items.Count == 0 && picks.SequenceEqual(["Save", "Open"]), Details());
            await Click("Review");
            Check("restored review", vm.Pages[1].Rows.Single().SequenceEqual(row), Details());

            await Prepare(2, "grr");
            await Click("Review");
            await ShowPage(0, 9, "components");
            await SaveFixture("grr");
            Check("retain negative variance", vm.Pages[0].Rows.Any(r => r.Contains("-8")), Details());
            await ShowPage(1, 32, "readings");

            await Prepare(3, "process");
            await Click("Review");
            bool HasIndices() => vm.Pages.Any() && vm.Pages[0].Rows.Any(r => r.Contains("Cp") && r.Any(c => c.StartsWith("2.6884", StringComparison.Ordinal)))
                && vm.Pages[0].Rows.Any(r => r.Contains("Cpk") && r.Any(c => c.StartsWith("2.30434", StringComparison.Ordinal)));
            Check("Cp and Cpk", HasIndices(), Details());
            await Capture("indices");
            await SaveFixture("process");
            await ShowPage(1, 81, "timeline");
            await ShowPage(3, 5, "evidence");
            setup = Local($"process-{Guid.NewGuid():N}.ovmeasure");
            await Click("SaveSetup");
            var digest = sets["process"]["digest"].Single();
            Check("digest not saved", !File.ReadAllText(setup).Contains(digest, StringComparison.OrdinalIgnoreCase), Details());
            await Click("OpenSetup");
            Check("digest must be supplied again", string.IsNullOrWhiteSpace(vm.Digest) && !vm.CanReview && SameInputs("process")
                && !vm.Pages.Any() && results.Items.Count == 0, Details());
            vm.Digest = new string('0', 64);
            await Settle();
            await Click("Review");
            Check("wrong digest", !vm.IsBusy && !vm.Pages.Any() && results.Items.Count == 0
                && vm.Status.Contains(lang == "ko" ? "불일치" : "mismatch", StringComparison.OrdinalIgnoreCase), Details());
            await Capture("rejected");
            vm.Digest = digest;
            await Settle();
            await Click("Review");
            Check("recovery", HasIndices(), Details());
            await Prepare(3, "held");
            await Click("Review");
            Check("no stale indices", vm.Pages.Any(p => p.Rows.Count == 81) && !HasIndices()
                && !Values().Contains("2.6884", StringComparison.Ordinal) && !Values().Contains("2.30434", StringComparison.Ordinal)
                && !Details().Contains("2.6884", StringComparison.Ordinal), Details());
            await Capture("held");
            await SaveFixture("held");
            vm.SetInput("study", [Input("V09/no-normality.study.json")]);
            using var comparison = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Input("V09/no-normality.json")));
            vm.Digest = comparison.RootElement.GetProperty("studySha256").GetString()!;
            await Settle();
            await Click("Review");
            Check("normality gate", vm.Pages.Count > 0 && !HasIndices()
                && Values().Contains(lang == "ko" ? "정규성" : "Normality", StringComparison.OrdinalIgnoreCase), Details());
            if (lang == "ko")
            {
                var selected = sets["calibration"];
                var page = new MeasurementReviewWindow(key => selected[key]);
                try
                {
                    var model = (MeasurementReviewViewModel)page.DataContext;
                    var root = (FrameworkElement)page.Content;
                    root.DataContext = model;
                    root.Measure(new Size(1100, 660));
                    root.Arrange(new Rect(0, 0, 1100, 660));
                    foreach (var role in selected.Keys)
                    {
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        root.UpdateLayout();
                        var label = FieldLabels(root).First(t => t.DataContext is MeasurementReviewViewModel.Field f
                            && f.Key == role && t.Text == f.Label);
                        DependencyObject? parentButton = label;
                        while (parentButton is not null and not ButtonBase) parentButton = VisualTreeHelper.GetParent(parentButton);
                        var button = (ButtonBase)(parentButton ?? throw new InvalidOperationException(role));
                        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
                    }
                    Check("field buttons", model.CanReview && model.Fields.All(f =>
                        f.Paths.SequenceEqual(selected.GetValueOrDefault(f.Key) ?? [])) && !model.HasResult, "explicit action required");
                    var submit = (ButtonBase)page.FindName("Review");
                    submit.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, submit));
                    await page.Pending.WaitAsync(token);
                    Check("review from picked files", model.Pages.Count > 1 && model.Pages[1].Rows.Single().Contains("NG"), model.Status);
                }
                finally { page.Close(); }
            }
            Check("no inspection", runs == 0 && ReferenceEquals(before, shell.Workbench.CurrentOrderedRunResult), $"runs={runs}");
            Check("source files unchanged", original.All(pair => Hash(pair.Key) == pair.Value), $"files={original.Count}");
        }
        finally { window.Close(); }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static IEnumerable<TextBlock> FieldLabels(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is TextBlock label && label.ActualWidth > 0)
                yield return label;
            else if (child is not TextBlock && child is not TextBox)
                foreach (var block in FieldLabels(child)) yield return block;
        }
    }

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
