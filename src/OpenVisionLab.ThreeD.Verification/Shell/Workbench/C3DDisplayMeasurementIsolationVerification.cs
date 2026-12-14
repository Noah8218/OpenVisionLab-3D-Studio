using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.Coordination;
using OpenVisionLab.ThreeD.Shell.Layout;
using OpenVisionLab.ThreeD.Shell.Verification.Smoke;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.ThreeD.Verification.Viewer;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Loading;
using OpenVisionLab.ThreeD.Viewer.Models;
using OpenVisionLab.ThreeD.Viewer.Rendering;
using OpenVisionLab.ThreeD.Viewer.ViewModels;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class C3DDisplayMeasurementIsolationVerification
{
    internal delegate bool VerifyDisplaySettings(string reportPath, out string summary);

    internal static bool Verify(string reportPath, out string summary, VerifyDisplaySettings verifyDisplaySettings)
    {
        var displayPassed = verifyDisplaySettings(reportPath, out var displaySummary);
        var isolationReportPath = Path.ChangeExtension(reportPath, ".u08.txt");
        var lines = new List<string> { "OpenVisionLab 3D C3D display and measurement isolation verification", $"Generated: {DateTimeOffset.Now:O}" };
        var passed = 0;
        try
        {
            VerifyC3DDisplayMeasurementIsolation(isolationReportPath, lines, Check);
            summary = $"T-U08 managed verification: Pass ({passed} checks)";
        }
        catch (Exception exception)
        {
            summary = $"T-U08 managed verification failed after {passed} checks: {exception}";
            lines.Add(summary);
            File.WriteAllLines(isolationReportPath, lines);
            summary = $"{displaySummary}{Environment.NewLine}{summary}";
            return false;
        }

        lines.Add(summary);
        File.WriteAllLines(isolationReportPath, lines);
        summary = $"{displaySummary}{Environment.NewLine}{summary}";
        return displayPassed;

        void Check(string name, bool condition, string detail)
        {
            if (!condition)
                throw new InvalidOperationException($"{name}: {detail}");

            passed++;
            lines.Add($"PASS|{name}|{detail}");
        }
    }

    private static void VerifyC3DDisplayMeasurementIsolation(
        string reportPath, List<string> lines, Action<string, bool, string> check)
    {
        var root = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"u08-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        var fixture = Path.GetFullPath(Path.Combine("3D", "Samples", "ThicknessCouponV1"));
        var recipePath = Path.Combine(fixture, "inspection-recipe.ov3d-recipe.json");
        var sourcePath = Path.Combine(fixture, "thickness-coupon-v1.C3D");
        var previewPath = Path.Combine(fixture, "source-height-preview.png");
        var document = ToolRecipeDocumentStore.Load(recipePath);
        var expectedRois = document.Selections!.Select(selection => (selection.Id, selection.GridRectangle)).ToArray();
        using var truth = JsonDocument.Parse(File.ReadAllText(Path.Combine(fixture, "ground-truth.json")));
        var expectedMeans = truth.RootElement.GetProperty("measurements").EnumerateArray().Select(pad =>
            (Mean: pad.GetProperty("expectedSignedSeparation").GetDouble(),
                Minimum: pad.GetProperty("acceptance").GetProperty("minimum").GetDouble(),
                Maximum: pad.GetProperty("acceptance").GetProperty("maximum").GetDouble())).ToArray();

        string sourceHash;
        using (var sourceFile = File.OpenRead(sourcePath))
            sourceHash = Convert.ToHexString(SHA256.HashData(sourceFile));
        check("T-U08 tracked synthetic coupon and actual ROI binding",
            sourceHash == document.Source.ContentSha256 && expectedRois.Length == 16
            && expectedRois.All(roi => roi.GridRectangle is { RowCount: > 0, ColumnCount: > 0 }),
            $"source={sourcePath};sha256={sourceHash};grid={document.Source.GridWidth}x{document.Source.GridHeight};"
            + $"roi={string.Join(";", expectedRois.Select(roi => $"{roi.Id}:{roi.GridRectangle}"))}");

        var runRoot = Path.Combine(root, "runs");
        VerificationStaOperation.Run(
            () => new ShellMainWindowViewModel(recentRunRecordsPath: Path.Combine(root, "recent-runs.json"),
                recentRecipesPath: Path.Combine(root, "recent-recipes.json"), orderedRunRecordRoot: runRoot),
            async (shell, token) =>
            {
                var workbench = shell.Workbench;
                var runs = 0;
                workbench.OrderedRunCompleted += (_, _) => runs++;
                var opened = workbench.TryOpenTeachingRecipe(recipePath, out var message);
                check("T-U08 loading the coupon recipe starts no Run", opened && runs == 0, message);
                var started = await workbench.RunTeachingRecipeAsync();
                var baseline = workbench.CurrentOrderedRunResult
                    ?? throw new InvalidOperationException(workbench.OrderedRunStatus);
                var recordPath = workbench.CurrentOrderedRunRecordPath
                    ?? throw new InvalidOperationException("The explicit Run produced no record.");
                var recordBytes = File.ReadAllBytes(recordPath);
                var baselineMetrics = baseline.Steps.Select(step => step.Result.Metrics.ToArray()).ToArray();
                var baselineMeans = baselineMetrics.Select(metrics => metrics.Single(metric => metric.Name == "Mean")).ToArray();
                check("T-U08 explicit Run produces SDK values inside fixture limits",
                    started && runs == 1 && baseline.Status == ResultStatus.Pass && baseline.SourceContentSha256 == sourceHash
                    && baseline.Steps.All(step => step.Result.Status == ResultStatus.Pass)
                    && baselineMeans.Length == expectedMeans.Length
                    && baselineMeans.Zip(expectedMeans).All(pair => pair.First.Unit == "raw-height"
                        && pair.First.Value >= pair.Second.Minimum && pair.First.Value <= pair.Second.Maximum),
                    $"runs={runs};means={string.Join(",", baselineMeans.Select(metric => metric.Value.ToString("R", CultureInfo.InvariantCulture)))};"
                    + $"expected={string.Join(",", expectedMeans.Select(expected => expected.Mean))};record={recordPath}");

                var display = new ViewerDisplaySettingsViewModel();
                display.ConfigureC3DHeightGrid(deviationAvailable: false);
                var texture = new C3DTextureViewModel();
                var cache = new C3DHeightGridRenderProxyCache();

                (C3DHeightGrid Grid, int Points) SetDensity(string density)
                {
                    display.SelectedRenderDensity = density;
                    var grid = C3DSourceLoadCache.GetOrLoad(sourcePath, display.C3DMaxRenderedPoints, token);
                    texture.SetSource(grid);
                    return (grid, cache.GetOrCreate(grid).Points.Length);
                }

                void CheckCalculation(string stage, (C3DHeightGrid Grid, int Points) rendered)
                {
                    using var file = File.OpenRead(sourcePath);
                    var currentHash = Convert.ToHexString(SHA256.HashData(file));
                    var currentRois = workbench.GetCurrentAppliedTeachingSelections()
                        .Select(selection => (selection.Id, selection.GridRectangle));
                    var replay = ToolRecipeOrderedGraphExecution.Execute(document, sourcePath, cancellationToken: token);
                    check($"T-U08 {stage} preserves hash, ROIs, SDK metrics and Run count",
                        currentHash == sourceHash && rendered.Grid.ContentSha256 == sourceHash
                        && currentRois.SequenceEqual(expectedRois)
                        && replay.Status == baseline.Status && replay.SourceContentSha256 == sourceHash
                        && replay.Steps.Count == baselineMetrics.Length
                        && replay.Steps.Zip(baseline.Steps).All(pair => pair.First.StepId == pair.Second.StepId
                            && pair.First.Result.Status == pair.Second.Result.Status
                            && pair.First.Result.Metrics.SequenceEqual(pair.Second.Result.Metrics))
                        && runs == 1 && ReferenceEquals(baseline, workbench.CurrentOrderedRunResult)
                        && workbench.CurrentOrderedRunRecordPath == recordPath
                        && File.ReadAllBytes(recordPath).SequenceEqual(recordBytes)
                        && Directory.EnumerateFiles(runRoot, "run-record.json", SearchOption.AllDirectories).Count() == 1,
                        $"sha256={currentHash};roi={expectedRois.Length};steps={replay.Steps.Count};runs={runs};"
                        + $"density={display.SelectedRenderDensity};points={rendered.Points};color={display.EffectiveSettings.ColorMap};texture={texture.IsVisible}");
                }

                var sparse = SetDensity("Fast");
                var preview = C3DTextureImage.Load(previewPath);
                check("T-U08 different resolution alone does not reject an untagged preview",
                    (preview.Width != sparse.Grid.Width || preview.Height != sparse.Grid.Height) && texture.TryLoad(previewPath),
                    $"preview={preview.Width}x{preview.Height};grid={sparse.Grid.Width}x{sparse.Grid.Height}");

                var rotated = WriteTexture(root, "rotated.jpg", new JpegBitmapEncoder(), 6);
                var mirrored = WriteTexture(root, "mirrored.tif", new TiffBitmapEncoder(), 2);
                var normal = WriteTexture(root, "normal.tif", new TiffBitmapEncoder(), 1);
                var untagged = WriteTexture(root, "untagged.jpg", new JpegBitmapEncoder(), null);
                foreach (var path in new[] { rotated, mirrored })
                {
                    var decoded = TextureImageDecoder.DecodeBgra32(File.ReadAllBytes(path), false, 1024);
                    check("T-U08 untransformed decoder retains encoded axes and left marker",
                        decoded.Width == 32 && decoded.Height == 16 && decoded.Pixels[0] > 240 && decoded.Pixels[31 * 4] < 15, path);
                    check("T-U08 C3D rejects a declared transform without replacing the preview",
                        !texture.TryLoad(path) && texture.Error == OrientationDiagnostic
                        && texture.IsVisible && texture.Image?.Sha256 == preview.Sha256, $"{path};{texture.Error}");
                }
                check("T-U08 untagged and top-left images recover after orientation rejection",
                    texture.TryLoad(untagged) && texture.TryLoad(normal) && texture.IsVisible && texture.Error.Length == 0, normal);

                var imagePath = Path.Combine(root, "synthetic-grid-texture.png");
                var width = sparse.Grid.Width;
                var height = sparse.Grid.Height;
                var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, new byte[width * height], width);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using (var imageFile = File.Create(imagePath))
                    encoder.Save(imageFile);
                var loaded = texture.TryLoad(imagePath);
                var image = texture.Image ?? throw new InvalidOperationException(texture.Error);
                check("T-U08 sparse render attaches the same-size synthetic texture",
                    loaded && texture.IsVisible && sparse.Grid.PointStride > 1 && image.Width == width && image.Height == height,
                    $"points={sparse.Points};stride={sparse.Grid.PointStride};texture={image.Width}x{image.Height};sha256={image.Sha256}");
                CheckCalculation("sparse textured display", sparse);

                var dense = SetDensity("Detailed");
                check("T-U08 Detailed changes the actual render proxy density",
                    dense.Points > sparse.Points && ReferenceEquals(texture.Image, image) && texture.IsVisible,
                    $"Fast={sparse.Points};Detailed={dense.Points};sameTexture={ReferenceEquals(texture.Image, image)}");
                CheckCalculation("dense textured display", dense);

                var layoutStore = new StudioLayoutProfileStore(Path.Combine(root, "viewer-layout.json"));
                layoutStore.Save(StudioLayoutProfile.Default with
                {
                    PaneDisplays = new Dictionary<string, HeightDisplayProfile>
                    {
                        ["main/3d"] = new(new(), new Dictionary<string, string>(), document.Name) { Textures = texture.CaptureSettings() }
                    }
                });
                display.SelectedColorMap = "Solid";
                var hidden = texture.SetVisible(false);
                texture.Clear();
                check("T-U08 disabling scalar color and clearing texture changes display state",
                    hidden && !texture.HasImage && display.EffectiveSettings.ColorMap == ViewerColorMap.Solid,
                    display.EffectiveSummary);
                CheckCalculation("solid display without texture", dense);

                var layout = layoutStore.Load();
                var saved = layout.Profile.PaneDisplays!["main/3d"].Textures!;
                var incorrect = saved.ToDictionary(entry => entry.Key,
                    entry => entry.Value with { GridWidth = entry.Value.GridWidth + 1 });
                texture.RestoreSettings(incorrect);
                check("T-U08 stale saved source-grid dimensions are rejected",
                    !texture.HasImage && texture.Error.Contains("dimensions", StringComparison.Ordinal), texture.Error);
                var reversed = saved.ToDictionary(entry => entry.Key, entry => entry.Value with
                {
                    ImagePath = mirrored, ImageSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(mirrored)))
                });
                texture.RestoreSettings(reversed);
                check("T-U08 a hash-matched saved texture with reflected coordinates is rejected",
                    !texture.HasImage && texture.Error == OrientationDiagnostic, texture.Error);
                texture.RestoreSettings(saved);
                check("T-U08 pane presentation restores the saved texture and recovers from rejected settings",
                    layout.Status == StudioLayoutLoadStatus.Restored && texture.IsVisible && texture.Error.Length == 0
                    && texture.Image?.Sha256 == image.Sha256, $"layout={layout.Status};texture={texture.Image?.Sha256}");
                CheckCalculation("restored pane presentation", dense);

                if (Environment.GetEnvironmentVariable("OVL3D_DISPLAY_WINDOW") == "1")
                {
                    await VerifyWindowRestore(shell, sourcePath, preview, rotated, root, check, (stage, viewer) =>
                    {
                        display = viewer.ViewModel.Display;
                        texture = viewer.ViewModel.C3DTexture;
                        var grid = C3DSourceLoadCache.GetOrLoad(sourcePath, display.C3DMaxRenderedPoints, token);
                        CheckCalculation(stage, (grid, cache.GetOrCreate(grid).Points.Length));
                    });
                }
                else lines.Add("BOUNDARY | No window requested. Set OVL3D_DISPLAY_WINDOW=1 on a desktop to exercise close and reopen.");
                lines.Add("BOUNDARY | Untagged pixel data cannot establish physical alignment or detect unmarked offsets.");

                var reference = C3DHeightFieldSnapshot.LoadIdentified(sourcePath, document.Source.Id, document.Source.Unit, document.Source.FrameId, token);
                var foreign = C3DHeightFieldSnapshot.LoadIdentified(sourcePath, "source.foreign", document.Source.Unit, "frame.foreign", token);
                var alignment = C3DHeightImageAlignmentAdapter.Evaluate(new C3DHeightImageAlignmentInput(
                    "step.alignment", reference, foreign, expectedRois[0].Id, expectedRois[0].GridRectangle!,
                    "derived.alignment", C3DHeightImageAlignmentMode.BorderTemplate, .8, 80, 0, 0, 0, 1), token);
                check("T-U08 calculation alignment rejects identical bytes in a different declared source-grid frame",
                    reference.ContentSha256 == foreign.ContentSha256 && alignment.Output is null && alignment.Result.Status == ResultStatus.Error
                    && alignment.Result.Message.Contains("same source-grid frame", StringComparison.Ordinal), alignment.Result.Message);
            },
            shell => shell.Dispose(), CancellationToken.None, TimeSpan.FromSeconds(45), TimeSpan.FromSeconds(10));
    }

    private static string OrientationDiagnostic => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
        ? "Texture orientation mismatch (rotation or flip)." : "텍스처 방향 불일치 · 회전 또는 반전";

    private static string WriteTexture(string root, string fileName, BitmapEncoder encoder, ushort? orientation)
    {
        var pixels = new byte[32 * 16];
        for (var row = 0; row < 16; row++) Array.Fill(pixels, byte.MaxValue, row * 32, 8);
        var bitmap = BitmapSource.Create(32, 16, 96, 96, PixelFormats.Gray8, null, pixels, 32);
        BitmapMetadata? metadata = null;
        if (orientation.HasValue)
        {
            var jpeg = encoder is JpegBitmapEncoder;
            metadata = new BitmapMetadata(jpeg ? "jpg" : "tiff");
            metadata.SetQuery(jpeg ? "/app1/ifd/{ushort=274}" : "/ifd/{ushort=274}", orientation.Value);
        }
        encoder.Frames.Add(BitmapFrame.Create(bitmap, null, metadata, null));
        var path = Path.Combine(root, fileName);
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }

    private static async Task VerifyWindowRestore(
        ShellMainWindowViewModel shell, string sourcePath, C3DTextureImage preview, string rotated, string root,
        Action<string, bool, string> check, Action<string, OpenVisionThreeDViewerControl> checkCalculation)
    {
        if (!ShellWindowNativeInterop.TryGetLeftmostWorkArea(out var area)) throw new InvalidOperationException("No work area.");
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ThemesDictionary { Theme = global::Wpf.Ui.Appearance.ApplicationTheme.Dark });
        app.Resources.MergedDictionaries.Add(new global::Wpf.Ui.Markup.ControlsDictionary());
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("pack://application:,,,/OpenVisionLab.ThreeD.Shell;component/Themes/OpenVisionThreeDTheme.xaml") });
        var store = new StudioLayoutProfileStore(Path.Combine(root, "window-layout.json"));
        foreach (var (width, height, reopen) in new[] { (1920, 1040, false), (1280, 760, true) })
        {
            using var viewer = new OpenVisionThreeDViewerControl(false) { SidePanelsVisible = false };
            using var links = new ViewerWorkspaceLinkCoordinator();
            var bar = new ViewerPresentationBar { ViewerHost = viewer };
            var content = new DockPanel();
            DockPanel.SetDock(bar, Dock.Top);
            content.Children.Add(bar);
            content.Children.Add(viewer);
            var window = new Window
            {
                Content = content, Width = width, Height = height, Left = area.Left, Top = area.Top,
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, WindowStartupLocation = WindowStartupLocation.Manual,
                Background = (Brush)app.FindResource("ThreeD.PanelBrush"), Foreground = (Brush)app.FindResource("ThreeD.TextBrush")
            };
            try
            {
                window.Show();
                var handle = new WindowInteropHelper(window).Handle;
                ShellWindowNativeInterop.AppendWindowMonitorEvidence(window, Path.Combine(root, $"window-{width}.txt"));
                check($"T-U08 {width} window on leftmost monitor",
                    ShellWindowNativeInterop.TryGetWindowWorkArea(handle, out var actual) && actual == area
                    && area.IntersectsWith(new Rect(window.Left, window.Top, window.ActualWidth, window.ActualHeight))
                    && window.ActualWidth == width && window.ActualHeight == height,
                    $"hwnd={handle};size={window.ActualWidth}x{window.ActualHeight};area={area}");
                viewer.ViewModel.SelectedRenderDensity = reopen ? "Detailed" : "Fast";
                check($"T-U08 {width} loads the original source", viewer.LoadC3DSource(sourcePath)
                    && viewer.TryGetCurrentC3DSourceBinding(sourcePath, out var binding)
                    && binding.ContentSha256 == shell.Workbench.CurrentOrderedRunResult?.SourceContentSha256, sourcePath);
                links.SetWorkbench(shell.Workbench);
                links.SetMainViewer(viewer);
                if (reopen)
                {
                    var saved = store.Load();
                    check("T-U08 reopens a saved layout on a fresh viewer", saved.Status == StudioLayoutLoadStatus.Restored
                        && !viewer.HostState.Presentation.HasC3DTexture, saved.Status.ToString());
                    links.RestoreDisplayProfiles(saved.Profile.PaneDisplays!);
                }
                else if (!viewer.TryLoadC3DTexture(preview.Path)) throw new InvalidDataException(viewer.ViewModel.C3DTexture.Error);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var texture = viewer.ViewModel.C3DTexture;
                check($"T-U08 {width} restored source texture visible", texture.IsVisible && texture.Image?.Sha256 == preview.Sha256
                    && texture.Error.Length == 0, $"reopen={reopen};image={texture.Image?.Sha256};error={texture.Error}");
                checkCalculation(reopen ? "reopened window" : "initial window", viewer);
                bar.Presentation!.OpenDisplaySettingsCommand.Execute(null);
                await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                var popup = (Popup)bar.FindName("ViewerDisplaySettingsPopup");
                var error = ShellSmokeArtifacts.FindVisualDescendants<TextBlock>(popup.Child)
                    .Single(item => AutomationProperties.GetAutomationId(item) == "ViewerTextureError");
                var scroll = (ScrollViewer)bar.FindName("ViewerDisplayOptionsScroll");
                var dialog = ShellSmokeArtifacts.FindVisualDescendants<Border>(popup.Child)
                    .Single(item => AutomationProperties.GetAutomationId(item) == "ViewerDisplaySettingsDialog");
                var originalLanguage = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    var accepted = viewer.TryLoadC3DTexture(rotated);
                    foreach (var language in new[] { OpenVisionLanguage.Korean, OpenVisionLanguage.English })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        var bounds = error.TransformToAncestor(scroll).TransformBounds(new Rect(error.RenderSize));
                        check($"T-U08 {width} {language} orientation diagnostic visible without replacing texture",
                            !accepted && popup.IsOpen && error.IsVisible && error.Text == OrientationDiagnostic
                            && bounds.Height > 0 && bounds.Top >= 0 && bounds.Bottom <= scroll.ActualHeight
                            && error.ActualHeight + 1 >= error.DesiredSize.Height && texture.IsVisible && texture.Image?.Sha256 == preview.Sha256,
                            $"text={error.Text};bounds={bounds};viewport={scroll.ActualWidth}x{scroll.ActualHeight};focus={popup.Child.IsKeyboardFocusWithin}");
                        Capture(dialog, Path.Combine(root, $"orientation-{language}-{width}.png"));
                    }
                    var recovered = viewer.TryLoadC3DTexture(preview.Path);
                    foreach (var language in new[] { OpenVisionLanguage.English, OpenVisionLanguage.Korean })
                    {
                        OpenVisionLanguageService.SetLanguage(language, save: false);
                        await Dispatcher.Yield(DispatcherPriority.ContextIdle);
                        check($"T-U08 {width} {language} valid replacement clears diagnostic", recovered && texture.IsVisible
                            && error.Text.Length == 0 && texture.Image?.Sha256 == preview.Sha256, texture.ImageName);
                        Capture(dialog, Path.Combine(root, $"recovered-{language}-{width}.png"));
                    }
                }
                finally { OpenVisionLanguageService.SetLanguage(originalLanguage, save: false); }
                popup.IsOpen = false;
                if (!reopen) store.Save(StudioLayoutProfile.Default with { PaneDisplays = links.CaptureDisplayProfiles() });
                checkCalculation($"after {width} rejection and recovery", viewer);
            }
            finally
            {
                bar.ViewerHost = null;
                window.Close();
            }
            check($"T-U08 {width} window closed", !window.IsVisible && new WindowInteropHelper(window).Handle == IntPtr.Zero, root);
        }
    }

    private static void Capture(FrameworkElement element, string path)
    {
        var image = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        image.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }
}
