using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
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
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>Routed WPF actions on a disconnected STA. Only the picker responses are substituted.</summary>
internal static class TrackingReviewVerification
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
        summary = $"TrackingReview | {passed}/{log.Count} passed";
        File.WriteAllLines(Path.Combine(root, "report.txt"), log.Append(summary).Append(
            "Graphite WPF 96 DPI. Synthetic two-mark sources, unshown window, no native input, desktop or file dialog claim."));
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
        var original = new[] { "reference.c3d", "moving.c3d", "pitch.c3d", "rotated.json", "pitch.json", "evidence.json", "saved.txt", "pitch.txt" }
            .Select(Input).ToDictionary(p => p, p => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p))));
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
            .Any(item => AutomationProperties.GetAutomationId(item) == "TrackingReviewMenu"));
        var entry = parent.Items.OfType<MenuItem>().Single(item => AutomationProperties.GetAutomationId(item) == "TrackingReviewMenu");
        var requested = 0;
        header.TrackingReviewRequested += (_, _) => requested++;
        entry.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, entry));
        Check("menu", requested == 1 && entry.IsEnabled, $"{parent.Header} > {entry.Header}, requests={requested}");

        string spec = "rotated.json", receipt = "saved.txt";
        var cancelPick = false;
        var picks = new List<string>();
        var window = new TrackingReviewWindow(field =>
        {
            if (cancelPick) return null;
            picks.Add(field);
            return Input(field switch
            {
                "Spec" => spec,
                "Record" => "evidence.json",
                "Report" => receipt,
                _ => throw new InvalidOperationException($"Unexpected picker {field}")
            });
        });
        try
        {
            var vm = (TrackingReviewViewModel)window.DataContext;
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
            var preview = Button("Preview");
            var history = Button("History");
            var buttons = new[] { "SpecBrowse", "RecordBrowse", "ReportBrowse", "Preview", "History", "ReferenceView", "MovingView", "FitView", "FocusView", "ThreeDView" }
                .Select(Button).ToArray();
            var messages = new[] { "StatusText", "Motion", "PrimaryScore", "SecondaryScore", "RegionName", "SavedMean", "LimitA", "LimitB" }
                .Select(Find<TextBlock>).ToArray();
            string Details() => string.Join(" | ", messages.Select(t => t.Text));
            bool HasMean() => Text("SavedMean").Replace(',', '.').Contains("12.7", StringComparison.Ordinal);
            async Task Settle()
            {
                var watch = Stopwatch.StartNew();
                do
                {
                    token.ThrowIfCancellationRequested();
                    await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                    surface.UpdateLayout();
                    if (!vm.Busy) return;
                    await Task.Delay(10, token);
                } while (watch.Elapsed < TimeSpan.FromSeconds(10));
                throw new TimeoutException(Details());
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
                    var controls = buttons.Cast<FrameworkElement>().Concat(messages).Append(map);
                    var outside = controls.Where(c => Painted(c) && (c.ActualWidth <= 0 || c.ActualHeight <= 0
                        || !viewport.Contains(new Rect(c.TranslatePoint(new Point(), panel), c.RenderSize)))).Select(c => c.Name);
                    var clipped = messages.Where(c => Painted(c) && !string.IsNullOrWhiteSpace(c.Text) && Clipped(c)).Select(c => c.Name);
                    var wrong = string.Join(",", outside.Concat(clipped).Distinct());
                    Check(name, wrong.Length == 0 && shot.Quality.IsAcceptable && !window.IsVisible,
                        $"dialog={area}, clipped={wrong}, {shot.Quality.Summary}");
                }
                var visible = string.Join(" | ", messages.Where(Painted).Select(t => t.Text));
                string[] technical = ["Alignment translation", "outside the inclusive limits", "PoseAgreement", "System.", "Exception",
                    "inspectionExecuted", "raw-height", "TrackingRecord", ".json", fixture, "유효", "결측", "교정"];
                Check(state + " display", (state is "empty" or "selected" || !string.IsNullOrWhiteSpace(Text("StatusText")))
                    && technical.All(t => !visible.Contains(t, StringComparison.OrdinalIgnoreCase)), visible);
            }

            await Capture("empty");
            var prompt = Find<TextBlock>("EmptyText");
            Check("setup prompt initially visible", Painted(prompt), prompt.Visibility.ToString());
            Check("idle", !preview.IsEnabled && !history.IsEnabled && !vm.Accepted && vm.Result is null && picks.Count == 0, Details());
            await Click("SpecBrowse");
            await Capture("selected");
            Check("setup prompt hidden before preview", !Painted(prompt), prompt.Visibility.ToString());
            var selectedSpec = vm.Spec;
            cancelPick = true;
            await Click("SpecBrowse");
            cancelPick = false;
            Check("cancel preserves the selection without a preview",
                vm.Spec == selectedSpec && !Painted(prompt) && vm.Result is null && preview.IsEnabled, Details());
            Check("spec selection is passive", picks.SequenceEqual(["Spec"]) && preview.IsEnabled && !history.IsEnabled
                && !vm.Accepted && vm.Result is null, Details());
            await Click("Preview");
            var result = vm.Result ?? throw new InvalidOperationException("No preview: " + Details());
            Check("approved two marks", vm.Accepted && !vm.FromRecord && !HasMean()
                && Text("RegionName").Contains("pad-141", StringComparison.Ordinal)
                && new[] { "Motion", "PrimaryScore", "SecondaryScore" }.All(key => Text(key).Any(char.IsDigit)), Details());
            Check("reference and rotated positions", result.ReferencePoints.Count == 4 && result.MovingPoints.Count == 4
                && result.ReferencePoints[0].X == 70 && result.ReferencePoints[0].Y == 35
                && Math.Abs(result.MovingPoints[0].X - 77.72834601534257) < 1e-8
                && Math.Abs(result.MovingPoints[0].Y - 31.14289902704794) < 1e-8, Details());
            var overlays = TrackingViewerHost.Overlays(result, false);
            var fixedPolygon = overlays.Single(o => o.Id == "tracking.reference-roi").GridPolygon;
            var mappedPolygon = overlays.Single(o => o.Id == "tracking.measurement-roi").GridPolygon;
            Check("viewer grids retain subpixel vertices", fixedPolygon?.Vertices.Count == 4 && mappedPolygon?.Vertices.Count == 4
                && fixedPolygon.Vertices[0].Column == 70 && fixedPolygon.Vertices[0].Row == 35
                && Math.Abs(mappedPolygon.Vertices[0].Column - 77.72834601534257) < 1e-8
                && Math.Abs(mappedPolygon.Vertices[0].Row - 31.14289902704794) < 1e-8
                && overlays.All(o => o.SourceBinding.ContentSha256 == original[Input("moving.c3d")]), $"overlays={overlays.Count}");
            Check("preview pose", result.Primary?.Pose is { TranslationX: 7, TranslationY: -5, RotationDegrees: -4 }
                && vm.Image is { PixelWidth: 224, PixelHeight: 96 }, Details());
            await Capture("preview");
            string MapHash(string label)
            {
                var origin = map.TranslatePoint(new Point(), surface);
                var area = new Int32Rect((int)Math.Round(origin.X), (int)Math.Round(origin.Y), (int)map.ActualWidth, (int)map.ActualHeight);
                var image = new CroppedBitmap(WpfScreenshotCapture.Capture(surface).Bitmap, area);
                WpfScreenshotCapture.Save(image, Local(label + "-map.png"));
                var stride = image.PixelWidth * 4;
                var pixels = new byte[image.PixelHeight * stride];
                image.CopyPixels(pixels, stride, 0);
                return Convert.ToHexString(SHA256.HashData(pixels));
            }
            var fitted = MapHash("before-focus");
            await Click("FocusView");
            var focused = MapHash("focused");
            await Click("FitView");
            var restored = MapHash("restored");
            Check("ROI zoom changes the plot and fit restores it", fitted != focused && restored == fitted
                && vm.Accepted && ReferenceEquals(result, vm.Result), $"{fitted} > {focused} > {restored}");

            // The viewer may access source bytes later than the original preview. Only mutate an isolated copy.
            var probe = Directory.CreateDirectory(Local("viewer-" + Guid.NewGuid().ToString("N"))).FullName;
            var movingPath = Path.Combine(probe, "moving.c3d");
            var specPath = Path.Combine(probe, "spec.json");
            File.Copy(Input("moving.c3d"), movingPath);
            var modified = JsonNode.Parse(File.ReadAllBytes(Input("rotated.json")))!;
            modified["Moving"]!["Path"] = movingPath;
            File.WriteAllText(specPath, modified.ToJsonString());
            var previewCopy = await Task.Run(() => TrackingPreview.Load(specPath), token);
            if (!previewCopy.Accepted || previewCopy.Moving?.SourcePath != movingPath)
                throw new InvalidDataException("Isolated tracking preview failed.");
            var slot = new ContentControl();
            using (var detached = new TrackingViewerHost(slot))
            {
                var attached = await detached.ShowAsync(previewCopy, false);
                Check("detached viewer attaches", attached && slot.Content is OpenVisionThreeDViewerControl,
                    $"attached={attached}, type={slot.Content?.GetType().Name}");
                detached.Clear();
                Check("detached viewer clears", slot.Content is null, "No HWND or GPU presentation claim.");
                var timestamp = File.GetLastWriteTimeUtc(movingPath);
                File.Copy(Input("pitch.c3d"), movingPath, true);
                File.SetLastWriteTimeUtc(movingPath, timestamp);
                var stale = await detached.ShowAsync(previewCopy, false);
                Check("viewer rejects changed source", !stale && slot.Content is null, $"stale={stale}");
                File.Copy(Input("moving.c3d"), movingPath, true);
                var recovered = await detached.ShowAsync(previewCopy, false);
                Check("viewer recovers after restoring exact bytes", recovered && slot.Content is OpenVisionThreeDViewerControl,
                    $"attached={recovered}");
            }
            Check("detached viewer disposed", slot.Content is null, "Content released");
            if (lang == "ko")
            {
                foreach (var change in new (string Name, Action<JsonNode> Set)[]
                {
                    ("role", n => n["roles"]!["anchor"] = "other"),
                    ("center", n => n["secondary"]!["Pose"]!["CenterX"] = 224),
                    ("shift", n => n["primary"]!["Pose"]!["TranslationX"] = 47),
                    ("coverage", n => n["agreement"]!["firstCoverage"] = 0.2),
                    ("height", n => n["height"]!["Mean"] = 1000),
                    ("corner", n => n["movingCorners"]![0]!["X"] = -1)
                })
                {
                    var record = JsonNode.Parse(File.ReadAllBytes(Input("evidence.json")))!;
                    change.Set(record);
                    var changed = Path.Combine(probe, change.Name + ".json");
                    File.WriteAllText(changed, record.ToJsonString());
                    var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(changed)));
                    var denied = await Task.Run(() => TrackingPreview.Load(specPath, changed, hash), token);
                    Check("invalid history " + change.Name, !denied.Accepted && denied.RecordedMean is null
                        && denied.MovingPoints.Count == 0, denied.Failure);
                }
            }
            var inactive = Find<ContentControl>("ViewerSlot");
            await Click("ThreeDView");
            var timer = Stopwatch.StartNew();
            // Attaching the control precedes the window continuation that makes it visible.
            while ((inactive.Content is null || inactive.Visibility != Visibility.Visible)
                && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(10, token);
            Check("3D button opens verified input", inactive.Visibility == Visibility.Visible
                && inactive.Content is OpenVisionThreeDViewerControl && ReferenceEquals(vm.Result, result),
                $"{inactive.Visibility}, {inactive.Content?.GetType().Name}, {Text("ViewError")}");
            await Click("ReferenceView");
            timer.Restart();
            while (inactive.Content is null && timer.Elapsed < TimeSpan.FromSeconds(8)) await Task.Delay(10, token);
            Check("3D source switch", vm.ShowReference && inactive.Content is OpenVisionThreeDViewerControl shown
                && shown.TryGetCurrentC3DSourceBinding(Input("reference.c3d"), out var bound)
                && bound.ContentSha256 == original[Input("reference.c3d")], Details());
            await Click("MovingView");
            await Click("FocusView");
            Check("ROI focus restores height view", inactive.Visibility == Visibility.Collapsed
                && inactive.Content is null && vm.Accepted, Details());
            await Click("FitView");
            await Click("ReferenceView");
            Check("reference view", vm.ShowReference && vm.Accepted && ReferenceEquals(vm.Result, result), Details());
            await Capture("reference");
            await Click("MovingView");
            await Click("FitView");
            Check("moving and fit", !vm.ShowReference && vm.Accepted && ReferenceEquals(vm.Result, result), Details());
            await Click("RecordBrowse");
            Check("record alone", !history.IsEnabled && !vm.Accepted && !HasMean(), Details());
            await Click("ReportBrowse");
            Check("history inputs passive", history.IsEnabled && !vm.Accepted && !HasMean()
                && picks.SequenceEqual(["Spec", "Record", "Report"]), Details());
            await Click("History");
            Check("saved measurement", vm.Accepted && vm.FromRecord && HasMean(), Details());
            await Capture("history");
            receipt = "pitch.txt";
            await Click("ReportBrowse");
            Check("receipt replacement clears result", !vm.Accepted && !HasMean(), Details());
            await Click("History");
            Check("foreign receipt refused", !vm.Accepted && !HasMean(), Details());
            await Capture("invalid-report");
            var badDigest = Path.Combine(probe, "changed-receipt.txt");
            var digest = original[Input("evidence.json")];
            var text = File.ReadAllText(Input("saved.txt"));
            if (!text.Contains("TrackingRecord|sha256=" + digest, StringComparison.Ordinal))
                throw new InvalidDataException("Fixture receipt and record disagree.");
            File.WriteAllText(badDigest, text.Replace(digest, (digest[0] == '0' ? "1" : "0") + digest[1..], StringComparison.Ordinal));
            receipt = badDigest;
            await Click("ReportBrowse");
            await Click("History");
            Check("validly shaped wrong digest refused", !vm.Accepted && !HasMean() && !vm.HasMean,
                Details());
            receipt = "saved.txt";
            await Click("ReportBrowse");
            await Click("History");
            Check("history recovery", vm.Accepted && vm.FromRecord && HasMean(), Details());
            spec = "pitch.json";
            await Click("SpecBrowse");
            Check("spec changes clear history", !history.IsEnabled && !vm.Accepted && !HasMean(), Details());
            await Click("Preview");
            Check("wrong pitch", !vm.Accepted && !HasMean() && vm.Result is { Accepted: false } rejected && TrackingViewerHost.Overlays(rejected, false).Count == 0, Details());
            Check("A limit is not attributed to B", Text("LimitA").Contains("5 ~ 9") && Text("LimitB").Length == 0
                && !Button("ThreeDView").IsEnabled, Details());
            await Capture("pitch");
            var markReason = lang == "ko" ? "마크 오차 초과" : "Mark residual above limit";
            var cellReason = lang == "ko" ? "기준 셀 ROI 이탈" : "Target cell outside ROI";
            foreach (var (name, limit, column, reason) in new[]
            {
                ("residual", 0.1, 81, markReason),
                ("target", 2.0, 77, cellReason),
                ("both", 0.1, 0, markReason),
                ("other-mask", 2.0, 85, cellReason),
                ("recovered", 2.0, 81, "")
            })
            {
                var setup = JsonNode.Parse(File.ReadAllBytes(Input("rotated.json")))!;
                var policy = setup["PoseAgreement"]!;
                policy["maxResidualPixels"] = limit;
                policy["expectedTargetCell"] = new JsonObject
                {
                    ["roiId"] = setup["TrackedRoi"]!["id"]!.GetValue<string>(),
                    ["column"] = column, ["row"] = column == 85 ? 35 : 34,
                    ["movingSha256"] = setup["Moving"]!["ContentSha256"]!.GetValue<string>()
                };
                spec = Path.Combine(probe, name + ".json");
                File.WriteAllText(spec, setup.ToJsonString());
                await Click("SpecBrowse");
                await Click("Preview");
                Check(name + " cause", vm.Result is { } review && !vm.HasMean
                    && (reason.Length == 0
                        ? vm.Accepted && review.MovingPoints.Count == 4 && !Text("StatusText").Contains(cellReason, StringComparison.Ordinal)
                        : !vm.Accepted && review.MovingPoints.Count == 0 && Text("StatusText").EndsWith(reason, StringComparison.Ordinal)),
                    Details());
                if (name is "residual" or "target" or "recovered") await Capture(name);
            }

            var invalid = JsonNode.Parse(File.ReadAllBytes(Input("rotated.json")))!;
            var roi = invalid["TrackedRoi"]!.AsObject();
            roi.Remove("corners");
            roi["circle"] = new JsonObject { ["x"] = 72, ["y"] = 38, ["radius"] = 0 };
            spec = Path.Combine(probe, "zero-radius.json");
            File.WriteAllText(spec, invalid.ToJsonString());
            await Click("SpecBrowse");
            await Click("Preview");
            Check("zero radius not drawn", vm.Result is { Accepted: false, Radius: null, ReferencePoints.Count: 0,
                MovingPoints.Count: 0 } && !vm.HasMean && !Button("ThreeDView").IsEnabled, Details());
            spec = "rotated.json";
            await Click("SpecBrowse");
            await Click("Preview");
            Check("preview recovery", vm.Accepted && !vm.FromRecord && !HasMean(), Details());
            Check("no inspection", runs == 0 && ReferenceEquals(before, shell.Workbench.CurrentOrderedRunResult), $"runs={runs}");
            Check("source files unchanged", original.All(pair => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(pair.Key))) == pair.Value),
                $"files={original.Count}");
        }
        finally { window.Close(); }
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
