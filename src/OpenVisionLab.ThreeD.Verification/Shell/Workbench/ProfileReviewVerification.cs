using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Shell;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Routed WPF actions on a disconnected STA. Only the picker responses are substituted.</summary>
internal static class ProfileReviewVerification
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
        summary = $"ProfileReview | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Synthetic profile fixture, unshown window, no native input, desktop or file dialog claim."));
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
        var names = new[] { "recipe.json", "reference.C3D", "comparison.C3D", "plan.json", "feature.json", "path.json", "other-size.C3D" };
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
            .Any(item => AutomationProperties.GetAutomationId(item) == "ProfileReviewMenu"));
        var entry = parent.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "ProfileReviewMenu");
        var requested = 0;
        header.ProfileReviewRequested += (_, _) => requested++;
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry));
        Check("menu", requested == 1 && entry.IsEnabled, $"{parent.Header} > {entry.Header}, requests={requested}");
        var saved = Local("band.json");
        var plan = Input("plan.json");
        var other = Input("comparison.C3D");
        var feature = Input("feature.json");
        string? stepFile = null;
        var picks = new List<string>();
        var window = new ProfileReviewWindow(field =>
        {
            picks.Add(field);
            return field switch
            {
                "Recipe" => Input("recipe.json"),
                "Plan" => plan,
                "Compare" => other,
                "Feature" => feature,
                "SaveStep" => stepFile,
                "Path" => Input("path.json"),
                "Save" => saved,
                _ => throw new InvalidOperationException($"Unexpected picker {field}")
            };
        });
        try
        {
            var vm = (ProfileReviewViewModel)window.DataContext;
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
            var map = Find<FrameworkElement>("Map");
            var chart = Find<FrameworkElement>("Chart");
            var slot = Find<ContentControl>("ViewerSlot");
            var buttons = new[] { "RecipeBrowse", "PlanBrowse", "CompareBrowse", "SavePlan", "RunProfile",
                "ReverseLine", "Show3D", "ShowHeight", "NextSample", "PreviousSample",
                "FeatureBrowse", "PathBrowse", "NextSection", "PreviousSection" }.Select(Button).ToArray();
            var messages = new[] { "StatusText", "SampleReadout" }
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
                    var controls = buttons.Cast<FrameworkElement>().Concat(messages.Where(t => t.Text.Length > 0)).Append(map).Append(chart);
                    var outside = controls.Where(c => Painted(c) && (c.ActualWidth <= 0 || c.ActualHeight <= 0
                        || !viewport.Contains(new Rect(c.TranslatePoint(new Point(), panel), c.RenderSize)))).Select(c => c.Name);
                    var clipped = messages.Where(c => Painted(c) && !string.IsNullOrWhiteSpace(c.Text) && Clipped(c)).Select(c => c.Name);
                    var wrong = string.Join(",", outside.Concat(clipped).Distinct());
                    if (vm.EditingStep)
                    {
                        var fields = new[] { "LeftStart", "LeftEnd", "SearchStart", "SearchEnd", "RightStart", "RightEnd",
                            "StepMinimumSupport", "StepMaximumFitRms", "StepMaximumExtension" }.Select(Find<TextBox>).ToArray();
                        Check(name + " step inputs", fields.All(field => Painted(field) && field.ActualWidth > 0
                            && field.ExtentWidth <= field.ViewportWidth + 1
                            && viewport.Contains(new Rect(field.TranslatePoint(new Point(), panel), field.RenderSize)))
                            && Painted(Button("SaveStep")) && Painted(Button("CancelStep")) && !Painted(Button("RunProfile")), Details());
                    }
                    Check(name, wrong.Length == 0 && shot.Quality.IsAcceptable && !window.IsVisible,
                        $"dialog={area}, clipped={wrong}, {shot.Quality.Summary}");
                }
                var visible = string.Join(" | ", messages.Where(Painted).Select(t => t.Text));
                string[] technical = ["ProfileReviewResult", "MissingHeight", "System.", "Exception",
                    "raw-height", ".json", fixture, "유효", "결측", "교정"];
                Check(state + " display", (state is "empty" or "inputs" || !string.IsNullOrWhiteSpace(Text("StatusText")))
                    && technical.All(t => !visible.Contains(t, StringComparison.OrdinalIgnoreCase)), visible);
            }
            await Capture("empty");
            Check("idle", vm.ExecutionCount == 0 && vm.Result is null && picks.Count == 0, Details());
            await Click("RecipeBrowse");
            await Click("PlanBrowse");
            bool Forward() => vm.AX == "132" && vm.AY == "78" && vm.BX == "12" && vm.BY == "18";
            Check("directed plan", Forward() && vm.ExecutionCount == 0 && vm.Result is null
                && vm.CountText == "121" && vm.LevelText == "100", Details());
            await Click("CompareBrowse");
            Check("passive inputs", picks.SequenceEqual(["Recipe", "Plan", "Compare"]) && vm.Result is null
                && vm.ExecutionCount == 0 && Button("RunProfile").IsEnabled, Details());
            await Click("RunProfile");
            var result = vm.Result ?? throw new InvalidOperationException(Details());
            var primary = result.Primary.Samples;
            var comparison = result.Comparison?.Samples ?? throw new InvalidOperationException("Missing comparison: " + Details());
            Check("directed profile", vm.ExecutionCount == 1 && primary.Count == 121
                && primary[0] is { Index: 0, X: 132, Y: 78, Distance: 0, Z: 109.59017181396484 }
                && primary[120] is { X: 12, Y: 18, Z: 106.59017181396484 }
                && primary[1] is { X: 131, Y: 77.5, Z: 108.90644836425781 }
                && result.Primary.Candidates.Count == 4, Details());
            Check("gap", primary.Where(s => s.Z is null).Select(s => s.Index).SequenceEqual([58, 59, 60, 61, 62])
                && primary.Count(s => s.FromPreviousSupported == true) == 114
                && primary[63] is { Z: not null, FromPreviousSupported: false }, Details());
            Check("comparison", comparison.Count == 121 && comparison[0].Z == 112.59017181396484
                && comparison[32].Z is null && primary[32].Z == 94.00869750976562
                && comparison.Count(s => s.FromPreviousSupported == true) == 112
                && comparison.Zip(primary).All(p => p.First.X == p.Second.X && p.First.Y == p.Second.Y
                    && p.First.Distance == p.Second.Distance), Details());
            await Click("JumpGap");
            Check("comparison gap navigation", vm.SampleIndex == 32 && vm.ExecutionCount == 1, Details());
            await Click("JumpGap");
            Check("shared gap navigation", vm.SampleIndex == 58 && vm.ExecutionCount == 1, Details());
            await Click("JumpGap");
            Check("gap wrap", vm.SampleIndex == 32, Details());
            vm.SampleIndex = 31;
            await Settle();
            var readout = Text("SampleReadout");
            await Click("NextSample");
            Check("cursor +1", vm.SampleIndex == 32 && Text("SampleReadout") != readout, Details());
            await Capture("comparison");
            await Click("PreviousSample");
            Check("cursor -1", vm.SampleIndex == 31 && Text("SampleReadout") == readout, Details());
            vm.SampleIndex = 60;
            await Settle();
            Check("empty height readout", vm.SampleIndex == 60 && Text("SampleReadout").Count(c => c == '—') == 2, Details());
            await Capture("gap");
            vm.SampleIndex = 20;
            await Settle();
            await Click("Show3D");
            if (slot.Content is not OpenVisionThreeDViewerControl viewer)
                throw new InvalidOperationException("Viewer missing: " + Details());
            Check("3D source", Painted(slot) && viewer.TryGetCurrentC3DSourceBinding(Input("reference.C3D"), out var binding)
                && binding.ContentSha256.Equals(original[Input("reference.C3D")], StringComparison.OrdinalIgnoreCase), Details());
            vm.SampleIndex = 100;
            await Settle();
            Check("chart to viewer", viewer.LinkedHeightCursor is { Row: 28, Column: 32, IsValid: true },
                $"{viewer.LinkedHeightCursor} | {Details()}");
            var published = viewer.TryPublishC3DGridHoverForSmoke(68, 112);
            await Settle();
            Check("viewer to chart", published && vm.SampleIndex == 20 && Text("SampleReadout").Contains("21/121", StringComparison.Ordinal)
                && viewer.LinkedHeightCursor is { Row: 68, Column: 112 }, $"index={vm.SampleIndex} | {Details()}");
            var unrelated = viewer.TryPublishC3DGridHoverForSmoke(4, 4);
            await Settle();
            Check("ignore off-line hover", unrelated && vm.SampleIndex == 20, Details());
            await Click("ShowHeight");
            Check("restore chart", Painted(map) && Painted(chart) && vm.SampleIndex == 20
                && ReferenceEquals(vm.Result, result) && vm.ExecutionCount == 1, Details());
            await Capture("measured");
            await Click("ReverseLine");
            Check("reverse draft", vm.AX == "12" && vm.AY == "18" && vm.BX == "132" && vm.BY == "78"
                && vm.Result is null && vm.ExecutionCount == 1, Details());
            await Click("RunProfile");
            Check("reversed samples", vm.ExecutionCount == 2 && vm.Result?.Primary.Samples[0].Z == primary[120].Z
                && vm.Result?.Primary.Samples[120].Z == primary[0].Z, Details());
            vm.Pick(132, 78);
            Check("pick A clears B", vm.AX == "132" && vm.BX.Length == 0 && vm.BY.Length == 0 && vm.Result is null, Details());
            vm.Pick(12, 18);
            vm.WidthText = "2";
            vm.OffsetsText = "3";
            vm.SupportText = "2";
            await Settle();
            await Click("SavePlan");
            Check("save band", Forward() && File.Exists(saved) && vm.ExecutionCount == 2, Details());
            plan = saved;
            vm.Pick(10, 10);
            vm.WidthText = "0";
            await Settle();
            await Click("PlanBrowse");
            Check("restore band", Forward() && vm.WidthText == "2" && vm.OffsetsText == "3" && vm.SupportText == "2"
                && vm.ExecutionCount == 2 && vm.Result is null, Details());
            await Click("RunProfile");
            Check("band profile", vm.ExecutionCount == 3 && vm.Result?.Primary.Samples is { Count: 121 } band
                && band[0].SupportCount == 3 && band[0].Z is > 109.57695 and < 109.57696
                && band.Count(s => s.FromPreviousSupported == true) == 112, Details());
            await Capture("band");
            plan = Input("plan.json");
            await Click("PlanBrowse");
            await Click("FeatureBrowse");
            Check("passive feature", vm.HasFeature && vm.ExecutionCount == 3 && vm.Result is null, Details());
            await Click("RunProfile");
            Check("crossing pair", vm.ExecutionCount == 4 && vm.Primary?.Feature?.Width is > 31.63152 and < 31.63154
                && vm.FeatureText.Length > 0, vm.FeatureText);
            await Click("JumpCrossing");
            Check("candidate navigation", vm.SampleIndex == 10 && vm.ExecutionCount == 4, Details());
            await Capture("feature");
            await Click("PathBrowse");
            Check("passive path", vm.HasPath && !vm.HasFeature && !vm.HasCompare && vm.Result is null
                && vm.ExecutionCount == 4, Details());
            await Click("RunProfile");
            var path = vm.Result;
            Check("path", path?.Sections is { Count: 20 } sections && sections.All(s => s.Trace?.Samples.Count == 17)
                && vm.SectionIndex == 0 && vm.ExecutionCount == 5, Details());
            vm.SampleIndex = 8;
            await Click("NextSection");
            Check("next section", vm.SectionIndex == 1 && vm.SampleIndex == 0 && vm.Primary == path?.Sections?[1].Trace
                && ReferenceEquals(vm.Result, path) && vm.ExecutionCount == 5, Details());
            await Capture("path");
            await Click("PreviousSection");
            Check("previous section", vm.SectionIndex == 0 && vm.Primary == path?.Sections?[0].Trace
                && ReferenceEquals(vm.Result, path) && vm.ExecutionCount == 5, Details());
            await Click("PeakSection");
            Check("path peak", vm.SectionIndex == 11 && vm.SampleIndex == 16 && vm.ExecutionCount == 5
                && vm.Primary?.Samples[16].Z is > 110.5833 and < 110.5834, Details());
            await Capture("peak");
            await Click("ReturnLine");
            Check("line return", !vm.HasPath && vm.Result is null && vm.ExecutionCount == 5 && Forward(), Details());
            await Click("PlanBrowse");
            other = Input("other-size.C3D");
            await Click("CompareBrowse");
            await Click("RunProfile");
            Check("reject mismatched grid", vm.Result is null && vm.ExecutionCount == 6
                && !string.IsNullOrWhiteSpace(Text("StatusText")) && Text("StatusText") != vm.SourceName, Details());
            await Capture("invalid");
            other = Input("comparison.C3D");
            await Click("CompareBrowse");
            await Click("RunProfile");
            Check("recover", vm.ExecutionCount == 7 && vm.Result?.Comparison?.Samples[0].Z == comparison[0].Z, Details());
            await Click("Show3D");
            var native = (OpenVisionThreeDViewerControl)slot.Content;
            await Click("PickLine");
            var hash = original[Input("reference.C3D")];
            var firstPick = native.TryPickHeightProfileCell(new(hash, 18, 12));
            await Settle();
            Check("half pick does not run", firstPick && !Button("RunProfile").IsEnabled && vm.ExecutionCount == 7, Details());
            var secondPick = native.TryPickHeightProfileCell(new(hash, 78, 132));
            await Settle();
            Check("native endpoints update draft", secondPick && vm.AX == "12" && vm.AY == "18" && vm.BX == "132"
                && vm.BY == "78" && vm.Result is null && Button("RunProfile").IsEnabled && vm.ExecutionCount == 7, Details());
            await Click("ShowHeight");
            // Author the same directed feature used by the CLI, without replacing the line or re-running it on edit.
            await Click("PlanBrowse");
            await Click("RunProfile");
            var changes = vm.ExecutionCount;
            await Click("EditStep");
            var ranges = Find<ComboBox>("StepRange");
            Check("Profile terminology", window.Title == "Profile" && Button("EditStep").Content?.ToString() == "Step Height"
                && Button("PlanBrowse").Content?.ToString() == (lang == "ko" ? "Profile 열기" : "Open Profile")
                && Button("SavePlan").Content?.ToString() == (lang == "ko" ? "Profile 저장" : "Save Profile"), window.Title);
            var graph = (ProfilePlot)chart;
            var direction = Find<ComboBox>("StepDirection");
            direction.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            ranges.SetCurrentValue(Selector.SelectedIndexProperty, 1);
            await Settle();
            Check("Falling and left fit bindings", !vm.Step.Rising && graph.SelectInterval(.04, .06)
                && vm.Step.TryGetRange(1, out var leftStart, out var leftEnd) && leftStart < leftEnd, Details());
            ranges.SetCurrentValue(Selector.SelectedIndexProperty, 2);
            await Settle();
            Check("right fit binding", graph.SelectInterval(.3, .4)
                && vm.Step.TryGetRange(2, out var rightStartValue, out var rightEndValue) && rightStartValue < rightEndValue
                && !graph.SelectInterval(1, 1) && !graph.SelectInterval(double.NaN, .4), Details());
            ranges.SetCurrentValue(Selector.SelectedIndexProperty, 0);
            await Settle();
            Check("reversed graph drag", ((ProfilePlot)chart).SelectInterval(.2, .1)
                && vm.Step.TryGetRange(0, out var start, out var end) && start >= 0 && end > start
                && vm.EditingStep && !vm.CanRun && vm.Primary is not null && vm.ExecutionCount == changes, Details());

            void Configure(int searchEnd, int rightStart, int rightEnd, string support, string extension)
            {
                vm.Step.SetRange(0, 10, searchEnd);
                vm.Step.SetRange(1, 1, 9);
                vm.Step.SetRange(2, rightStart, rightEnd);
                vm.Step.Rising = false;
                vm.Step.MinimumSupport = support;
                vm.Step.MaximumFitRms = "5";
                vm.Step.MaximumExtension = extension;
            }

            Configure(13, 14, 22, "3", "10");
            Find<TextBox>("RightEnd").SetCurrentValue(TextBox.TextProperty, "150");
            await Settle();
            Check("beyond end blocked", !vm.CanSaveStep && !Button("SaveStep").IsEnabled
                && vm.FeatureText.Length == 0 && vm.ExecutionCount == changes, Details());
            Find<TextBox>("RightEnd").SetCurrentValue(TextBox.TextProperty, "22");
            await Settle();
            await Click("SaveStep");
            Check("picker cancellation preserves draft", picks.Last() == "SaveStep" && vm.EditingStep
                && vm.CanSaveStep && vm.ExecutionCount == changes && !vm.HasFeature, Details());
            Check("numeric fields reflect all ranges", Find<TextBox>("SearchStart").Text == "10"
                && Find<TextBox>("LeftEnd").Text == "9" && Find<TextBox>("RightEnd").Text == "22"
                && direction.SelectedIndex == 1 && vm.EditingStep && vm.CanSaveStep, Details());
            await Capture("step-edit");

            // Disconnected WPF has no desktop capture. Start at the same point as a successful capture.
            foreach (var lostCapture in new[] { false, true })
            {
                graph.BeginInterval(.4);
                var handled = !graph.HandleIntervalKey(Key.Left);
                if (lostCapture)
                    graph.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, Environment.TickCount) { RoutedEvent = Mouse.LostMouseCaptureEvent });
                else
                    handled &= graph.HandleIntervalKey(Key.Escape);
                var canceled = !graph.HandleIntervalKey(Key.Escape);
                graph.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, Environment.TickCount, MouseButton.Left)
                    { RoutedEvent = Mouse.MouseUpEvent });
                await Settle();
                var hasRange = vm.Step.TryGetRange(0, out var searchStart, out var searchEnd);
                Check(lostCapture ? "Step capture loss preserves draft" : "Step Esc cancels only drag",
                    handled && canceled && vm.EditingStep && vm.CanSaveStep && vm.ExecutionCount == changes
                    && hasRange && searchStart == 10 && searchEnd == 13, Details());
            }

            async Task SaveAndMeasure(string name, string expected)
            {
                var prior = vm.ExecutionCount;
                stepFile = Local(name + ".json");
                await Click("SaveStep");
                Check(name + " saved without calculation", File.Exists(stepFile) && vm.HasFeature && !vm.EditingStep
                    && vm.FeatureText.Length == 0 && vm.ExecutionCount == prior, Details());
                await Click("RunProfile");
                var replay = ProfileReview.Load(Input("recipe.json"), plan, feature: stepFile);
                var actual = vm.Primary?.Feature;
                Check(name + " exact saved replay", vm.ExecutionCount == prior + 1 && actual is not null
                    && actual.Status.ToString() == expected && replay.Primary.Feature is { } reloaded && reloaded.Status == actual.Status
                    && vm.HasStepResult && reloaded.StepHeight.Equals(actual.StepHeight) && vm.Result is { } shown && shown.HeightUnit == replay.HeightUnit
                    && shown.PlanarUnit == replay.PlanarUnit && shown.PlanHash == Hash(plan)
                    && (expected == "Measured" ? actual.StepHeight is > -1.272 and < -1.271
                        && vm.FeatureText.Contains(vm.ZUnit, StringComparison.Ordinal) : !double.IsFinite(actual.StepHeight)
                        && vm.FeatureText.Length > 0 && !vm.FeatureText.Contains("1.27", StringComparison.Ordinal)),
                    $"status={actual?.Status} height={actual?.StepHeight:R} unit={vm.Result?.HeightUnit} | {vm.FeatureText}");
                await Capture(name);
            }

            await SaveAndMeasure("step", "Measured");
            feature = stepFile!;
            var preserved = Hash(feature);
            await Click("EditStep");
            vm.Step.MinimumSupport = "999";
            await Click("CancelStep");
            Check("cancel restores settings without run", !vm.EditingStep && vm.Step.MinimumSupport == "3"
                && vm.FeatureText.Length == 0 && vm.ExecutionCount == changes + 1, Details());
            var changed = Local("changed-step.json");
            File.Copy(feature, changed);
            feature = changed;
            await Click("FeatureBrowse");
            File.AppendAllText(changed, " ");
            await Click("RunProfile");
            Check("changed settings refused", vm.Result is null && vm.FeatureText.Length == 0 && !vm.CanEditStep, Details());
            feature = stepFile!;
            await Click("FeatureBrowse");
            await Click("RunProfile");
            Check("unchanged settings recover", vm.Primary?.Feature?.Status.ToString() == "Measured", Details());
            await Click("EditStep");
            await Click("SaveStep");
            Check("existing file protected", vm.EditingStep && Hash(feature) == preserved && vm.FeatureText.Length == 0, Details());
            Configure(13, 14, 22, "20", "10");
            await Settle();
            Check("editing hides stale height", vm.FeatureText.Length == 0 && !vm.CanRun, Details());
            await SaveAndMeasure("step-support", "InsufficientSupport");
            await Click("EditStep");
            Configure(80, 81, 89, "3", "100");
            await Settle();
            await SaveAndMeasure("step-gap", "UnsupportedSegment");

            changes = vm.ExecutionCount;
            await Click("ReverseLine");
            Check("reverse detaches feature", vm.Result is null && !vm.HasFeature && !vm.HasStepResult && !vm.CanEditStep
                && vm.ExecutionCount == changes && vm.FeatureText.Length == 0, Details());
            await Click("PlanBrowse");
            await Click("FeatureBrowse");
            Check("restore Step without execution", vm.HasFeature && !vm.Step.Rising && vm.ExecutionCount == changes
                && vm.Result is null && vm.Step.TryGetRange(2, out var rightA, out var rightB) && rightA == 14 && rightB == 22
                && vm.Step.MinimumSupport == "3", Details());
            await Click("RunProfile");
            Check("Step recovery", vm.Primary?.Feature?.StepHeight is > -1.272 and < -1.271, vm.FeatureText);
            vm.SetEnds("132", "24", "12", "24");
            await Settle();
            Check("redrawing clears prior measurement", vm.Result is null && !vm.HasFeature && vm.FeatureText.Length == 0, Details());
            saved = Local("step-horizontal.json");
            await Click("SavePlan");
            plan = saved;
            await Click("FeatureBrowse");
            Check("prior Step refused on new line", !vm.HasFeature && vm.Result is null
                && vm.ExecutionCount == changes + 1, Details());
            await Click("RunProfile");
            await Click("EditStep");
            Configure(107, 108, 119, "3", "120");
            await Settle();
            await SaveAndMeasure("step-ambiguous", "AmbiguousCrossing");
            await Click("PathBrowse");
            Check("path clears Step", !vm.CanEditStep && !vm.HasFeature && vm.HasPath && vm.FeatureText.Length == 0
                && Hash(feature) == preserved, Details());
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
