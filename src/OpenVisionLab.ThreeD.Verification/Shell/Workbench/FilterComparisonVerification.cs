using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Headless content rendering and real report I/O on one dispatcher. Never displays a window or sends input.</summary>
internal static class FilterComparisonVerification
{
    public static bool Verify(string fixture, string reportPath, out string summary)
    {
        var root = Path.GetDirectoryName(Path.GetFullPath(reportPath))!;
        Directory.CreateDirectory(root);
        var checks = new List<string>();
        void Check(string name, bool passed, string evidence) => checks.Add($"{(passed ? "PASS" : "FAIL")} | {name} | {evidence}");
        try
        {
            var lifetime = VerificationStaOperation.Run(CreateDialog,
                (window, token) => Exercise(window, Path.GetFullPath(fixture), root, Check, token),
                window => window.Close(), CancellationToken.None, TimeSpan.FromSeconds(90), TimeSpan.FromSeconds(10));
            Check("STA cleanup", lifetime.ThreadExited && lifetime.CleanupCompleted && lifetime.PendingBodyTasks == 0, lifetime.ToString());
        }
        catch (Exception error)
        {
            Check("headless workflow", false, error.ToString());
        }
        var passed = checks.Count(line => line.StartsWith("PASS", StringComparison.Ordinal));
        summary = $"FilterComparison | {passed}/{checks.Count} passed";
        File.WriteAllLines(reportPath, checks.Append(summary).Append(
            "Scope: WPF content at 96 DPI, logical focus, synthetic records. No native keyboard, pointer, picker, popup placement or desktop capture."));
        return passed == checks.Count && passed > 1;
    }

    private static FilterComparisonWindow CreateDialog()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml")
        });
        app.Resources["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter();
        return new FilterComparisonWindow();
    }

    private static async Task Exercise(FilterComparisonWindow window, string fixture, string root,
        Action<string, bool, string> check, CancellationToken token)
    {
        string Input(string file) => Path.Combine(fixture, file);
        string Output(string file) => Path.Combine(root, file);
        var records = Input("records");
        var originals = new[] { "raw.json", "median.json", "outlier.json", "expected-size.json", "template.json", "size.html" }
            .Select(Input).Concat(Directory.EnumerateFiles(records, "*.json")).ToDictionary(path => path, Hash);
        using var shell = new ShellMainWindowViewModel(recentRunRecordsPath: Output("recent-runs.json"),
            recentRecipesPath: Output("recent-recipes.json"), orderedRunRecordRoot: Output("runs"),
            integrationSettingsPath: Output("integration.json"));
        var executions = 0;
        shell.Workbench.OrderedRunCompleted += (_, _) => executions++;
        var before = shell.Workbench.CurrentOrderedRunResult;
        var header = new StudioHeaderView { DataContext = shell, VerticalAlignment = VerticalAlignment.Top };
        if (header.FindName("TitleBar") is not StudioTitleBarView { MenuContent: Menu menu })
            throw new InvalidOperationException("The studio title bar has no menu.");
        var validate = menu.Items.OfType<MenuItem>().Single(m => m.Items.OfType<MenuItem>()
            .Any(child => AutomationProperties.GetAutomationId(child) == "FilterComparisonMenu"));
        var entry = validate.Items.OfType<MenuItem>().Single(m => AutomationProperties.GetAutomationId(m) == "FilterComparisonMenu");
        check("Validate menu", validate.Header?.ToString()?.Replace("_", "") is "검증" or "Validate"
            && !string.IsNullOrWhiteSpace(entry.Header?.ToString()) && entry.IsEnabled, $"{validate.Header} > {entry.Header}");
        var requests = 0;
        object? requestSender = null;
        void OnRequested(object? sender, EventArgs args)
        {
            requests++;
            requestSender = sender;
        }
        if (Window.GetWindow(header) is not null || Window.GetWindow(entry) is not null)
            throw new InvalidOperationException("The menu probe requires an unattached header.");
        header.FilterComparisonRequested += OnRequested;
        try { entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry)); }
        finally { header.FilterComparisonRequested -= OnRequested; }
        check("detached menu requests once", requests == 1 && ReferenceEquals(requestSender, header)
            && !window.IsVisible, $"requests={requests}, no attached main window");

        var vm = (FilterComparisonViewModel)window.DataContext;
        var content = (FrameworkElement)window.Content;
        window.Content = null;
        var panel = new Border
        {
            Child = content, DataContext = vm, Background = window.Background,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        FocusManager.SetIsFocusScope(panel, true);
        var surface = new Grid { Background = (Brush)Application.Current.Resources["ThreeD.AppBackgroundBrush"] };
        surface.Children.Add(header);
        surface.Children.Add(panel);
        // Keep Window as the logical ancestor for inherited fonts, brushes and relative bindings.
        window.Content = surface;
        void Arrange(int width, int height)
        {
            panel.Width = width == 1920 ? window.Width : window.MinWidth;
            panel.Height = width == 1920 ? window.Height : window.MinHeight;
            surface.Measure(new Size(width, height));
            surface.Arrange(new Rect(0, 0, width, height));
            surface.UpdateLayout();
        }
        Arrange(1920, 1040);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        var controls = Children(panel).Where(c => AutomationProperties.GetAutomationId(c).StartsWith("Filter", StringComparison.Ordinal))
            .ToDictionary(c => AutomationProperties.GetAutomationId(c));
        var create = (ButtonBase)controls["FilterCreate"];
        var compare = (ButtonBase)controls["FilterCompare"];
        var open = (ButtonBase)controls["FilterOpen"];
        var step = (ComboBox)controls["FilterStep"];
        var status = (TextBlock)controls["FilterStatus"];
        var title = (TextBlock)controls["FilterTitle"];
        var toggle = (ToggleButton)controls["FilterShowPaths"];
        var outputText = (TextBlock)controls["FilterOutput"];
        var paths = new[] { "FilterRaw", "FilterMedian", "FilterOutlier", "FilterRecords", "FilterLabels" }
            .Select(id => (TextBox)controls[id]).ToArray();
        // Field captions are direct children of the form grid. Nested control templates also contain
        // TextBlocks for glyphs (e.g. the dark check on the accent fill), which are not field captions.
        var fields = (Grid)paths[0].Parent;
        var fieldLabels = fields.Children.OfType<TextBlock>().Where(t => Grid.GetColumn(t) == 0).ToArray();
        check("initial disabled", !vm.IsBusy && !vm.CanCreate && !vm.CanCompare && !vm.CanOpenOutput
            && !create.IsEnabled && !compare.IsEnabled && !open.IsEnabled && !window.IsVisible,
            $"create={create.IsEnabled}, compare={compare.IsEnabled}, open={open.IsEnabled}");
        check("read-only inputs and keyboard tab stops", paths.All(p => p.IsReadOnly)
            && new Control[] { step, create, compare, open }.All(c => c.Focusable && c.IsTabStop),
            string.Join(", ", paths.Select(p => $"{AutomationProperties.GetAutomationId(p)}={p.IsReadOnly}")));
        await Capture("empty");

        await vm.LoadRecipeAsync(Input("raw.json"));
        vm.FilterRecipe = Input("median.json");
        vm.OutlierRecipe = Input("outlier.json");
        vm.RecordsFolder = records;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("step selection and form availability", vm.Steps.Count == 1 && vm.SelectedStepId == "step.warpage"
            && step.SelectedValue?.ToString() == vm.SelectedStepId && create.IsEnabled && !compare.IsEnabled,
            $"steps={vm.Steps.Count}, id={vm.SelectedStepId}, selection={step.SelectedValue}");
        FocusManager.SetFocusedElement(panel, step);
        check("logical step focus", ReferenceEquals(step, FocusManager.GetFocusedElement(panel)) && step.IsFocused,
            $"logical={step.IsFocused}, keyboard={step.IsKeyboardFocused}, connected={PresentationSource.FromVisual(step) is not null}");
        var labels = Input("expected-size.json");
        vm.Labels = labels;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("ready", vm.CanCreate && vm.CanCompare && create.IsEnabled && compare.IsEnabled, vm.Status);
        var form = Output("label-form.html");
        var busy = false;
        vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(vm.IsBusy) && vm.IsBusy && !vm.CanCompare && !vm.CanCreate && !vm.CanOpenOutput)
                busy = true;
        };
        var pending = vm.SaveAsync(form, false);
        var duplicate = Output("duplicate.html");
        var duplicateBlocked = vm.IsBusy && !await vm.SaveAsync(duplicate, false);
        var created = await pending;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("busy and duplicate save", busy && duplicateBlocked && !File.Exists(duplicate) && !vm.IsBusy, vm.Status);
        check("blind form", created && ValidForm(form, Input("template.json"), labels) && vm.OutputPath == form
            && vm.CanOpenOutput && open.IsEnabled, $"{vm.Status}, {form}");
        var formHash = Hash(form);
        check("no overwrite", !await vm.SaveAsync(form, false) && Hash(form) == formHash
            && !vm.CanOpenOutput && vm.OutputPath is null, vm.Status);

        vm.Labels = Input("template.json");
        var refused = Output("unverified.html");
        var retained = (vm.RawRecipe, vm.FilterRecipe, vm.OutlierRecipe, vm.RecordsFolder, vm.Labels, vm.SelectedStepId);
        var rejected = !await vm.SaveAsync(refused, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("unverified labels preserve inputs", rejected && !File.Exists(refused) && !open.IsEnabled
            && retained == (vm.RawRecipe, vm.FilterRecipe, vm.OutlierRecipe, vm.RecordsFolder, vm.Labels, vm.SelectedStepId)
            && !string.IsNullOrWhiteSpace(vm.Status), vm.Status);
        await Capture("invalid");
        vm.Labels = labels;
        var comparison = Output("size-review.html");
        var compared = await vm.SaveAsync(comparison, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("recovery matches Runner bytes", compared && File.ReadAllBytes(comparison).AsSpan().SequenceEqual(File.ReadAllBytes(Input("size.html")))
            && vm.OutputPath == comparison && vm.CanOpenOutput && open.IsEnabled, $"{vm.Status}, {comparison}");
        var full = new[] { vm.RawRecipe, vm.FilterRecipe, vm.OutlierRecipe, vm.RecordsFolder, vm.Labels };
        var names = full.Select(p => Path.GetFileNameWithoutExtension(p)).ToArray();
        check("concise paths by default", toggle.IsChecked != true && outputText.Visibility == Visibility.Visible
            && paths.Select(p => p.Text).SequenceEqual(names), string.Join(", ", paths.Select(p => p.Text)));
        await Capture("saved");
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("full paths retain output", paths.Select(p => p.Text).SequenceEqual(full)
            && vm.CanOpenOutput && open.IsEnabled && vm.OutputPath == comparison, $"output={outputText.Text}");
        await Capture("paths");
        vm.FilterRecipe = Input(new string('M', 120) + "-median.json");
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("changed path clears output", !open.IsEnabled && !vm.CanOpenOutput && vm.OutputPath is null
            && paths[1].Text == vm.FilterRecipe, $"path characters={vm.FilterRecipe.Length}");
        await Capture("long");
        toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, false);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("hide paths without changing source", paths[1].Text == Path.GetFileNameWithoutExtension(vm.FilterRecipe)
            && vm.FilterRecipe == Input(new string('M', 120) + "-median.json"), $"characters={paths[1].Text.Length}");
        vm.FilterRecipe = vm.RawRecipe;
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("duplicate input refused", !create.IsEnabled && !compare.IsEnabled && !vm.CanCompare, vm.Status);
        vm.FilterRecipe = Input("median.json");
        check("save cancellation", !await vm.SaveAsync("", true) && !vm.CanOpenOutput && vm.CanCompare, vm.Status);

        var invalidLabel = JsonNode.Parse(File.ReadAllText(labels))!;
        invalidLabel["stepId"] = "step.unrelated";
        var wrongStep = Output("wrong-step.json");
        using (var file = File.Open(wrongStep, FileMode.CreateNew, FileAccess.Write))
            JsonSerializer.Serialize(file, invalidLabel);
        vm.Labels = wrongStep;
        var wrongReport = Output("wrong-step.html");
        var wrongRefused = !await vm.SaveAsync(wrongReport, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("foreign label step", wrongRefused && !File.Exists(wrongReport) && vm.Labels == wrongStep
            && vm.SelectedStepId == "step.warpage" && vm.OutputPath is null && !vm.CanOpenOutput && !open.IsEnabled, vm.Status);
        vm.Labels = labels;

        // The raw file saved by the fixture remains untouched. Replace only the copy created by this probe.
        var owned = Output($"raw-copy-{Guid.NewGuid():N}.json");
        File.Copy(Input("raw.json"), owned);
        await vm.LoadRecipeAsync(owned);
        var selectedCopy = vm.RawRecipe == owned && vm.SelectedStepId == "step.warpage" && vm.CanCompare;
        var replacement = JsonNode.Parse(File.ReadAllText(owned))!;
        replacement["name"] = "Replaced synthetic recipe";
        File.WriteAllText(owned, replacement.ToJsonString());
        var staleReport = Output("stale.html");
        var staleRefused = !await vm.SaveAsync(staleReport, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("changed raw recipe requires reselect", selectedCopy && staleRefused && !File.Exists(staleReport)
            && vm.RawRecipe == owned && vm.Steps.Count == 0 && string.IsNullOrEmpty(vm.SelectedStepId)
            && !create.IsEnabled && !compare.IsEnabled && !open.IsEnabled && vm.OutputPath is null
            && vm.FilterRecipe == full[1] && vm.OutlierRecipe == full[2] && vm.RecordsFolder == records && vm.Labels == labels, vm.Status);
        await vm.LoadRecipeAsync(Input("raw.json"));
        var recovery = Output("reselected.html");
        var restored = await vm.SaveAsync(recovery, true);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("reselect original recipe", restored && vm.RawRecipe == full[0] && vm.SelectedStepId == "step.warpage"
            && vm.OutputPath == recovery && vm.CanOpenOutput && open.IsEnabled && Hash(recovery) == Hash(Input("size.html")), vm.Status);
        vm.OutlierRecipe = "";
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("optional outlier removal clears saved result", vm.CanCreate && create.IsEnabled && !open.IsEnabled
            && vm.OutputPath is null && !vm.CanOpenOutput && string.IsNullOrEmpty(outputText.Text), vm.Status);
        var twoRoutes = Output("two-recipes.html");
        var reduced = await vm.SaveAsync(twoRoutes, false);
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("two-recipe form", reduced && vm.CanOpenOutput && open.IsEnabled
            && ValidForm(twoRoutes, Input("template.json"), labels, includeOutlier: false), vm.Status);
        vm.OutlierRecipe = full[2];
        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
        check("optional recipe restored, stale output unavailable", !vm.CanOpenOutput && !open.IsEnabled
            && vm.OutputPath is null && vm.CanCreate && vm.CanCompare && string.IsNullOrEmpty(outputText.Text), vm.Status);
        // Legacy form fixtures have no C3D copies. Never follow paths embedded in saved records.
        var sourceDirectory = Input("originals");
        var sources = Directory.Exists(sourceDirectory)
            ? new[] { "A01", "A02", "A03", "B01", "B02", "B03" }.Select(id => Path.Combine(sourceDirectory, id + ".C3D")).ToArray()
            : Array.Empty<string>();
        var sourceHashes = sources.ToDictionary(path => path, Hash);
        if (sources.Length > 0)
        {
            var summary = (TextBox)controls["FilterSources"];
            vm.SetSources(sources);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            check("C3D multi-selection is passive", vm.Sources.SequenceEqual(sources) && vm.CanCompare && !open.IsEnabled
                && summary.IsReadOnly && Light(summary.Foreground) && !string.IsNullOrWhiteSpace(summary.Text), summary.Text);
            check("compact C3D count", summary.Text.Contains('6') && !summary.Text.Contains(sources[0], StringComparison.Ordinal), summary.Text);
            await Capture("sources");
            var priorLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var alternate = priorLanguage == OpenVisionLanguage.English ? OpenVisionLanguage.Korean : OpenVisionLanguage.English;
                OpenVisionLanguageService.SetLanguage(alternate, save: false);
                vm.SetSources(sources);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                check("alternate C3D count", summary.Text == (alternate == OpenVisionLanguage.English ? "6 files selected" : "6개 선택"), summary.Text);
                await Capture("sources-alternate");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(priorLanguage, save: false);
                vm.SetSources(sources);
            }
            toggle.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            check("expanded C3D paths", sources.All(path => summary.Text.Contains(path, StringComparison.Ordinal))
                && vm.Sources.SequenceEqual(sources), $"selected={vm.Sources.Count}");
            await Capture("source-paths");
            vm.RecordsFolder = "";
            check("record change clears source links", vm.Sources.Count == 0 && !vm.CanCompare, vm.Status);
            vm.RecordsFolder = records;
            vm.SetSources(sources);
            vm.OutlierRecipe = "";
            check("recipe change clears source links", vm.Sources.Count == 0 && vm.OutputPath is null, vm.Status);
        }
        await ExerciseButtons(fixture, Directory.CreateDirectory(Output($"controls-{Guid.NewGuid():N}")).FullName, sources, check, token);
        if (sources.Length > 0)
            check("original C3D files unchanged", sourceHashes.All(pair => Hash(pair.Key) == pair.Value), $"files={sourceHashes.Count}");
        check("no inspection or input mutation", executions == 0 && ReferenceEquals(before, shell.Workbench.CurrentOrderedRunResult)
            && originals.All(item => Hash(item.Key) == item.Value) && Directory.GetFiles(records, "*.json").Length == originals.Count - 6,
            $"executions={executions}, files={originals.Count}");

        async Task Capture(string state)
        {
            foreach (var (width, height) in new[] { (1920, 1040), (1280, 760) })
            {
                token.ThrowIfCancellationRequested();
                Arrange(width, height);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                surface.UpdateLayout();
                var name = $"{state}-{width}x{height}";
                var image = WpfScreenshotCapture.Capture(surface);
                WpfScreenshotCapture.Save(image.Bitmap, Output(name + ".png"));
                Crop(image.Bitmap, name + "-dialog.png");
                var visible = controls.Values.Where(c => c.Visibility == Visibility.Visible && c.ActualHeight > 0).ToArray();
                var clipped = visible.Where(c =>
                {
                    var x = c.TranslatePoint(new Point(), panel).X;
                    return x < -1 || x + c.ActualWidth > panel.ActualWidth + 1;
                }).Select(AutomationProperties.GetAutomationId).ToArray();
                var scroll = Children(panel).OfType<ScrollViewer>().FirstOrDefault();
                var dark = fieldLabels.Append(title).Append(status).Where(t => !Light(t.Foreground)).ToArray();
                check(name + " graphite text", title.Text == window.Title && !string.IsNullOrWhiteSpace(title.Text)
                    && fieldLabels.Length == 7 && fieldLabels.All(t => !string.IsNullOrWhiteSpace(t.Text) && t.ActualHeight > 0)
                    && dark.Length == 0 && paths.All(p => Light(p.Foreground)) && Light(toggle.Foreground),
                    $"title={title.Text}, labels={fieldLabels.Length}, dark={string.Join(",", dark.Select(t => t.Text))}, toggle={toggle.Foreground}");
                check(name, image.Quality.IsAcceptable && clipped.Length == 0 && status.Text == vm.Status
                    && (scroll is null || scroll.ScrollableWidth < 1) && create.ActualHeight > 0 && compare.ActualWidth > 0,
                    $"dialog={panel.ActualWidth}x{panel.ActualHeight}, overflow={string.Join(",", clipped)}, vertical={scroll?.ScrollableHeight}, {image.Quality.Summary}");
                if (scroll is { ScrollableHeight: > 1 })
                {
                    scroll.ScrollToBottom();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    surface.UpdateLayout();
                    var bottom = WpfScreenshotCapture.Capture(surface);
                    Crop(bottom.Bitmap, name + "-bottom.png");
                    check(name + " scroll", scroll.VerticalOffset > 0, $"offset={scroll.VerticalOffset}");
                    scroll.ScrollToTop();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                }
                if (state == "empty" && validate.Template.FindName("PART_Popup", validate) is Popup { Child: FrameworkElement child })
                {
                    child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    child.Arrange(new Rect(new Point(), child.DesiredSize));
                    child.UpdateLayout();
                    if (child.ActualWidth > 0 && child.ActualHeight > 0)
                        SaveContent(child, Output(name + "-menu.png"));
                }
            }
        }

        void Crop(BitmapSource bitmap, string file)
        {
            var offset = panel.TranslatePoint(new Point(), surface);
            var bounds = new Int32Rect((int)Math.Round(offset.X), (int)Math.Round(offset.Y),
                (int)panel.ActualWidth, (int)panel.ActualHeight);
            var crop = new CroppedBitmap(bitmap, bounds);
            WpfScreenshotCapture.Save(crop, Output(file));
            var stride = crop.PixelWidth * 4;
            var pixels = new byte[crop.PixelHeight * stride];
            crop.CopyPixels(pixels, stride, 0);
            var caption = 0;
            var footer = 0;
            var labels = 0;
            byte minimumAlpha = 255;
            for (var y = 0; y < crop.PixelHeight; y++)
            for (var x = 0; x < crop.PixelWidth; x++)
            {
                var i = y * stride + x * 4;
                minimumAlpha = Math.Min(minimumAlpha, pixels[i + 3]);
                if (pixels[i] < 140 || pixels[i + 1] < 140 || pixels[i + 2] < 140) continue;
                if (y < 44 && x < 180) caption++;
                if (y > 45 && y < crop.PixelHeight - 75 && x < 116) labels++;
                if (y >= crop.PixelHeight - 75) footer++;
            }
            // WPF's Pbgra32 compositing rounds some antialiased edges on an opaque backdrop to alpha 254.
            check(file, bitmap.Format == PixelFormats.Pbgra32 && minimumAlpha >= 254
                && caption > 64 && labels > 12 && footer > 64 && bounds.Width == panel.Width && bounds.Height == panel.Height,
                $"bounds={bounds}, format={bitmap.Format}, minAlpha={minimumAlpha}, titlePixels={caption}, labelPixels={labels}, footerPixels={footer}");
        }

        static bool Light(Brush brush) => brush is SolidColorBrush { Color: { R: >= 140, G: >= 140, B: >= 140, A: >= 200 } };
    }

    private static async Task ExerciseButtons(string fixture, string folder, string[] sources, Action<string, bool, string> check, CancellationToken token)
    {
        string Input(string file) => Path.Combine(fixture, file);
        string Output(string file) => Path.Combine(folder, file);
        var picks = new List<CommonDialog>();
        var launches = new List<string>();
        string? nextSelection = null;
        var throwOnLaunch = false;
        string[]? sourceSelection = null;
        OpenFileDialog? sourcePicker = null;
        var dialog = new FilterComparisonWindow(picker =>
        {
            picks.Add(picker);
            return nextSelection;
        }, path =>
        {
            launches.Add(path);
            if (throwOnLaunch) throw new IOException("Synthetic launcher unavailable.");
        }, picker =>
        {
            sourcePicker = picker;
            return sourceSelection;
        });
        try
        {
            var vm = (FilterComparisonViewModel)dialog.DataContext;
            var view = (FrameworkElement)dialog.Content;
            dialog.Content = null;
            var host = new Border { Child = view, DataContext = vm, Background = dialog.Background };
            dialog.Content = host;
            void Arrange(double width, double height)
            {
                host.Measure(new Size(width, height));
                host.Arrange(new Rect(0, 0, width, height));
                host.UpdateLayout();
            }
            Arrange(dialog.Width, dialog.Height);
            await Dispatcher.Yield(DispatcherPriority.ContextIdle);
            var buttons = Children(view).OfType<ButtonBase>().ToArray();
            ButtonBase ActionButton(string id) => buttons.Single(b => AutomationProperties.GetAutomationId(b) == id);
            var create = ActionButton("FilterCreate");
            var compare = ActionButton("FilterCompare");
            var open = ActionButton("FilterOpen");
            var browse = new[] { "Raw", "Median", "Outlier", "Records", "Labels" }
                .ToDictionary(key => key, key => buttons.Single(b => Equals(b.Tag, key)));
            var step = Children(view).OfType<ComboBox>().Single(b => AutomationProperties.GetAutomationId(b) == "FilterStep");
            var status = Children(view).OfType<TextBlock>().Single(b => AutomationProperties.GetAutomationId(b) == "FilterStatus");
            var output = Children(view).OfType<TextBlock>().Single(b => AutomationProperties.GetAutomationId(b) == "FilterOutput");
            var labels = Input("expected-size.json");
            var expectedHash = Hash(Input("size.html"));
            check("controls initially unavailable", !create.IsEnabled && !compare.IsEnabled && !open.IsEnabled
                && browse.Values.All(b => b.IsEnabled) && !dialog.IsVisible && PresentationSource.FromVisual(view) is null,
                $"unshown content, output folder={folder}");

            void Click(ButtonBase button)
            {
                if (!button.IsEnabled) throw new InvalidOperationException($"Button disabled: {button.Tag ?? button.Content}");
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent, button));
            }

            async Task Settle(Func<bool> completed)
            {
                var deadline = System.Diagnostics.Stopwatch.StartNew();
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                while (vm.IsBusy || !completed())
                {
                    if (deadline.Elapsed > TimeSpan.FromSeconds(10))
                        throw new TimeoutException($"Button operation did not settle: {vm.Status}");
                    await Task.Delay(10, token);
                }
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                view.UpdateLayout();
            }

            async Task Pick(ButtonBase button, string? selection, string name, bool expectBusy = false)
            {
                var previous = picks.Count;
                nextSelection = selection;
                Click(button);
                nextSelection = null;
                if (expectBusy)
                    check($"controls disabled during {name}", vm.IsBusy && !step.IsEnabled && !create.IsEnabled
                        && !compare.IsEnabled && !open.IsEnabled && browse.Values.All(b => !b.IsEnabled),
                        $"busy={vm.IsBusy}, step={step.IsEnabled}, browse={browse.Values.Count(b => b.IsEnabled)}");
                await Settle(() => picks.Count > previous);
                var picker = picks[previous];
                var correct = button == browse["Records"] ? picker is OpenFolderDialog
                    : button == create || button == compare
                    ? picker is SaveFileDialog save && save.DefaultExt?.TrimStart('.') == "html"
                            && save.Filter.Contains("*.html", StringComparison.OrdinalIgnoreCase)
                            && save.FileName == (button == create ? "filter-labels.html" : "filter-comparison.html")
                        : picker is OpenFileDialog file && file.CheckFileExists
                            && file.Filter.Contains("*.json", StringComparison.OrdinalIgnoreCase);
                check($"picker {name}", picks.Count == previous + 1 && correct,
                    $"{picker.GetType().Name}, selection={Path.GetFileName(selection) ?? "(cancel)"}");
            }

            await Pick(browse["Raw"], null, "cancel raw");
            check("cancelled browse", vm.RawRecipe.Length == 0 && !create.IsEnabled && !compare.IsEnabled
                && !open.IsEnabled && launches.Count == 0, vm.Status);
            await Pick(browse["Raw"], Input("raw.json"), "raw", true);
            await Pick(browse["Median"], Input("median.json"), "median");
            await Pick(browse["Outlier"], Input("outlier.json"), "outlier");
            await Pick(browse["Records"], Input("records"), "records");
            check("browse sets the selected recipe and folder", vm.RawRecipe == Input("raw.json")
                && vm.FilterRecipe == Input("median.json") && vm.OutlierRecipe == Input("outlier.json")
                && vm.RecordsFolder == Input("records") && step.SelectedValue?.ToString() == "step.warpage"
                && create.IsEnabled && !compare.IsEnabled && !open.IsEnabled, vm.Status);
            await Pick(browse["Records"], null, "cancel folder");
            await Pick(create, null, "cancel save");
            check("cancel keeps inputs, writes nothing", vm.RecordsFolder == Input("records") && create.IsEnabled
                && !open.IsEnabled && !Directory.EnumerateFileSystemEntries(folder).Any(), vm.Status);
            var form = Output("label-form.html");
            await Pick(create, form, "create form", true);
            check("button saves blind form", open.IsEnabled && vm.OutputPath == form && launches.Count == 0
                && ValidForm(form, Input("template.json"), labels), vm.Status);
            Click(open);
            await Settle(() => launches.Count != 0);
            check("open form callback once", launches.SequenceEqual([form]) && vm.OutputPath == form, vm.Status);
            await Pick(browse["Labels"], labels, "completed labels");
            check("label selection invalidates form link", vm.Labels == labels && compare.IsEnabled
                && vm.OutputPath is null && !open.IsEnabled && string.IsNullOrEmpty(output.Text), vm.Status);

            async Task<string> SaveComparison(string name)
            {
                var path = Output(name + ".html");
                await Pick(compare, path, name, true);
                if (!File.Exists(path) || Hash(path) != expectedHash)
                    throw new InvalidDataException($"Unexpected comparison output: {name}, {vm.Status}");
                check($"comparison {name}", open.IsEnabled && vm.CanOpenOutput && vm.OutputPath == path
                    && output.Text == Path.GetFileName(path) && status.Text == vm.Status, $"sha256={expectedHash}");
                return path;
            }

            async Task RejectOpen(string name, int expectedLaunches)
            {
                var retained = (vm.RawRecipe, vm.FilterRecipe, vm.OutlierRecipe, vm.RecordsFolder, vm.Labels, vm.SelectedStepId);
                Click(open);
                await Settle(() => !vm.CanOpenOutput || launches.Count > expectedLaunches);
                check($"refuse open {name}", launches.Count == expectedLaunches && !vm.CanOpenOutput
                    && !open.IsEnabled && vm.OutputPath is null && string.IsNullOrEmpty(output.Text)
                    && retained == (vm.RawRecipe, vm.FilterRecipe, vm.OutlierRecipe, vm.RecordsFolder, vm.Labels, vm.SelectedStepId)
                    && compare.IsEnabled && !string.IsNullOrWhiteSpace(vm.Status) && status.Text == vm.Status, vm.Status);
            }

            var comparison = await SaveComparison("size");
            // Change one byte of our own saved HTML, retaining both its length and its timestamp.
            var timestamp = File.GetLastWriteTimeUtc(comparison);
            var bytes = File.ReadAllBytes(comparison);
            bytes[^1] ^= 1;
            File.WriteAllBytes(comparison, bytes);
            File.SetLastWriteTimeUtc(comparison, timestamp);
            await RejectOpen("changed bytes", 1);
            check("same-length substitution detected", Hash(comparison) != expectedHash
                && new FileInfo(comparison).Length == new FileInfo(Input("size.html")).Length
                && File.GetLastWriteTimeUtc(comparison) == timestamp
                && vm.Status is "저장 파일 변경 · 다시 저장" or "Saved file changed. Save again.", vm.Status);
            foreach (var (width, height) in new[] { (dialog.Width, dialog.Height), (dialog.MinWidth, dialog.MinHeight) })
            {
                Arrange(width, height);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var image = WpfScreenshotCapture.Capture(host);
                var path = Output($"changed-{width}x{height}.png");
                WpfScreenshotCapture.Save(image.Bitmap, path);
                var position = status.TranslatePoint(new Point(), host);
                check($"changed file feedback {width}x{height}", image.Quality.IsAcceptable
                    && image.Bitmap.PixelWidth == width && image.Bitmap.PixelHeight == height
                    && status.Text == vm.Status && status.ActualHeight > 0 && position.Y >= 0
                    && position.Y + status.ActualHeight <= height && !open.IsEnabled && compare.IsEnabled, path);
            }
            var removed = await SaveComparison("after-change");
            File.Delete(removed);
            await RejectOpen("deleted report", 1);
            var unavailable = await SaveComparison("after-delete");
            throwOnLaunch = true;
            await RejectOpen("launcher IOException", 2);
            throwOnLaunch = false;
            var restored = await SaveComparison("after-launch-failure");
            Click(open);
            await Settle(() => launches.Count >= 3);
            check("open comparison recovers without extra launches", launches.SequenceEqual([form, unavailable, restored])
                && open.IsEnabled && vm.OutputPath == restored && !dialog.IsVisible, $"callbacks={launches.Count}");
            if (sources.Length == 0) return;

            var choose = ActionButton("FilterSourcesBrowse");
            var clear = ActionButton("FilterSourcesClear");
            async Task ChooseSources(string[]? selection)
            {
                sourcePicker = null;
                sourceSelection = selection;
                Click(choose);
                await Settle(() => sourcePicker is not null);
                check("C3D picker", sourcePicker is { Multiselect: true, CheckFileExists: true }
                    && sourcePicker.Filter.Contains("*.c3d", StringComparison.OrdinalIgnoreCase), sourcePicker?.Filter ?? "");
            }

            check("no C3D by default", !clear.IsEnabled && vm.Sources.Count == 0, vm.Status);
            await ChooseSources([sources[0]]);
            check("choosing a source retires the old output", clear.IsEnabled && !open.IsEnabled
                && vm.OutputPath is null && vm.Labels == labels && vm.CanCompare, vm.Status);
            var one = Output("one.html");
            await Pick(compare, one, "one source", true);
            check("one source matches Runner", open.IsEnabled && vm.OutputPath == one
                && Hash(one) == Hash(Input("originals/one.html")), vm.Status);
            await ChooseSources(null);
            check("cancel keeps selection and output", vm.Sources.SequenceEqual([sources[0]])
                && vm.OutputPath == one && open.IsEnabled && launches.Count == 3, vm.Status);
            Click(clear);
            await Settle(() => vm.Sources.Count == 0);
            check("clear keeps labels and retires output", vm.Labels == labels && !clear.IsEnabled
                && !open.IsEnabled && vm.OutputPath is null && compare.IsEnabled, vm.Status);
            await SaveComparison("after-clear");

            var duplicate = Output("copy.C3D");
            File.Copy(sources[0], duplicate);
            foreach (var other in new[] { duplicate, Input("originals/teaching.C3D") })
            {
                await ChooseSources([sources[0], other]);
                var rejected = Output(Path.GetFileNameWithoutExtension(other) + ".html");
                await Pick(compare, rejected, "reject " + Path.GetFileName(other));
                check("reject invalid source without partial output", !File.Exists(rejected) && vm.OutputPath is null
                    && vm.Labels == labels && !open.IsEnabled && compare.IsEnabled && !string.IsNullOrWhiteSpace(vm.Status), vm.Status);
            }
            await ChooseSources(sources.Reverse().ToArray());
            var six = Output("six.html");
            await Pick(compare, six, "six sources", true);
            check("reselection matches Runner independent of input order", vm.OutputPath == six && open.IsEnabled
                && Hash(six) == Hash(Input("originals/six.html")) && launches.Count == 3, vm.Status);

            // A removed neighbor does not imply that the labeled center was removed.
            var center = JsonNode.Parse(File.ReadAllBytes(labels))!;
            var size = center["samples"]!.AsArray().Single(s => s!["specimen"]!.GetValue<string>() == "A01")!["size"]!;
            size["column"] = 8;
            size["row"] = 8;
            var centerLabels = Output("center.json");
            using (var file = File.Open(centerLabels, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, center);
            await Pick(browse["Labels"], centerLabels, "center labels");
            await ChooseSources([sources[0]]);
            var centerOutput = Output("center.html");
            await Pick(compare, centerOutput, "center", true);
            var html = File.ReadAllText(centerOutput);
            check("center Z retained", html.Split("Z 140", StringSplitOptions.None).Length == 4
                && html.Contains("제외 4셀", StringComparison.Ordinal) && !html.Contains("라벨 셀 제외", StringComparison.Ordinal), vm.Status);

            // A two-route Median report is valid without coordinates until a specific source is requested.
            var noCell = JsonNode.Parse(File.ReadAllBytes(labels))!.AsObject();
            noCell["schemaVersion"] = 1;
            noCell.Remove("detectionStudy");
            noCell["recipeSha256"]!.AsArray().RemoveAt(2);
            foreach (var sample in noCell["samples"]!.AsArray())
            {
                sample!["recordSha256"]!.AsArray().RemoveAt(2);
                sample["size"] = null;
                sample.AsObject().Remove("referenceValue");
            }
            var noCellPath = Output("no-cell.json");
            using (var file = File.Open(noCellPath, FileMode.CreateNew, FileAccess.Write))
                JsonSerializer.Serialize(file, noCell);
            await Pick(browse["Labels"], noCellPath, "new labels");
            check("label change clears source links", vm.Sources.Count == 0 && !open.IsEnabled, vm.Status);
            vm.OutlierRecipe = "";
            var ordinary = Output("no-cell-baseline.html");
            check("unlocated Median comparison", await vm.SaveAsync(ordinary, true) && File.Exists(ordinary), vm.Status);
            await ChooseSources([sources[0]]);
            var missing = Output("no-cell-located.html");
            check("Median location requires a labeled cell", !await vm.SaveAsync(missing, true) && !File.Exists(missing)
                && vm.OutputPath is null && vm.Labels == noCellPath && vm.CanCompare, vm.Status);
        }
        finally { dialog.Close(); }
    }

    private static bool ValidForm(string path, string template, string expected, bool includeOutlier = true)
    {
        var html = File.ReadAllText(path);
        const string start = "<script type=\"application/json\" id=\"payload\">";
        var index = html.IndexOf(start, StringComparison.Ordinal);
        if (index < 0) return false;
        var end = html.IndexOf("</script>", index, StringComparison.Ordinal);
        using var payload = JsonDocument.Parse(html[(index + start.Length)..end]);
        var blank = JsonNode.Parse(File.ReadAllText(template))!;
        if (!includeOutlier)
        {
            blank["recipeSha256"]!.AsArray().RemoveAt(2);
            foreach (var row in blank["samples"]!.AsArray())
                row!["recordSha256"]!.AsArray().RemoveAt(2);
        }
        using var labels = JsonDocument.Parse(File.ReadAllBytes(expected));
        var root = payload.RootElement;
        var manifest = root.GetProperty("manifest");
        var samples = manifest.GetProperty("samples");
        var filled = labels.RootElement.GetProperty("samples");
        return JsonElement.DeepEquals(manifest, JsonSerializer.SerializeToElement(blank)) && samples.GetArrayLength() == 6
            && root.GetProperty("metric").GetString() == "PeakToValley" && root.GetProperty("unit").GetString() == "raw-height"
            && root.GetProperty("files").EnumerateArray().All(f => Path.GetFileName(f.GetString()) == f.GetString())
            && samples.EnumerateArray().Select((s, i) => !s.GetProperty("verified").GetBoolean()
                && s.GetProperty("expected").GetString() == "Unset"
                && s.GetProperty("recordSha256").EnumerateArray().Select(h => h.GetString())
                    .SequenceEqual(filled[i].GetProperty("recordSha256").EnumerateArray().Take(includeOutlier ? 3 : 2).Select(h => h.GetString()))
                && JsonElement.DeepEquals(s.GetProperty("sourceSha256"), filled[i].GetProperty("sourceSha256"))).All(v => v);
    }

    private static void SaveContent(FrameworkElement element, string path)
    {
        var rect = new Rect(element.RenderSize);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
            context.DrawRectangle(new VisualBrush(element) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = rect }, null, rect);
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(rect.Width), (int)Math.Ceiling(rect.Height), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        WpfScreenshotCapture.Save(bitmap, path);
    }

    private static IEnumerable<FrameworkElement> Children(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is FrameworkElement element) yield return element;
            foreach (var descendant in Children(child)) yield return descendant;
        }
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
