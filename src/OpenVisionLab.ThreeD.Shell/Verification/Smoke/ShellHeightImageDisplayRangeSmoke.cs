using System.IO;
using System.Diagnostics;
using System.Globalization;
using OpenVisionLab.ThreeD.Presentation.Models;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using OpenVisionLab.ThreeD.Presentation.Controls;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Viewer;

namespace OpenVisionLab.ThreeD.Shell.Verification.Smoke;

/// <summary>
/// Owns the view-only Height Image display-range and palette Smoke scenario.
/// MainWindow supplies explicit Workbench, Viewer, and Dispatcher inputs and
/// retains only command-line sequencing plus failure/shutdown policy.
/// </summary>
internal static class ShellHeightImageDisplayRangeSmoke
{
    public static async Task<bool> RunAsync(
        string? paletteText,
        double? minimum,
        double? maximum,
        string? reportPath,
        ToolWorkbenchViewModel workbench,
        OpenVisionThreeDViewerControl viewer,
        Dispatcher dispatcher)
    {
        var heightImage = workbench.HeightImageViewer;
        var source = workbench.Source;
        if (string.IsNullOrWhiteSpace(source.Path)
            || minimum is not { } requestedMinimum
            || maximum is not { } requestedMaximum
            || !Enum.TryParse<C3DHeightImagePalette>(
                paletteText,
                ignoreCase: true,
                out var requestedPalette)
            || !Enum.IsDefined(requestedPalette))
        {
            WriteFailure(
                reportPath,
                source,
                "The source or requested palette/range was unavailable.");
            return false;
        }

        var beforeDirty = workbench.IsDirty;
        var beforeStepCount = workbench.PipelineSteps.Count;
        var beforeSelectionCount = workbench.Selections.Count;
        var beforeLogCount = workbench.RunLog.Count;
        var beforePreviewRunning = workbench.IsSelectedStepPreviewRunning;
        var beforeOutput = workbench.CurrentMeasurementOutput;

        await heightImage.EnsureSourceAsync(
            source.Path,
            source.Id,
            source.Unit,
            source.FrameId);
        if (!heightImage.HasImage || heightImage.HasError)
        {
            WriteFailure(
                reportPath,
                source,
                heightImage.Error);
            return false;
        }

        var nativePixelSha256 = heightImage.Frame!.PixelSha256;
        heightImage.SelectedPalette = requestedPalette;
        var rangeApplied = heightImage.TryApplyManualRange(
            requestedMinimum,
            requestedMaximum);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);

        var heightPresentation = viewer.HostState.Presentation;
        var heightImageToThreeDPassed =
            !heightPresentation.C3DHeightColorRangeAuto
            && heightPresentation.C3DHeightColorMinimumRaw == requestedMinimum
            && heightPresentation.C3DHeightColorMaximumRaw == requestedMaximum;

        var mismatchedSourcePath = Path.GetFullPath(Path.Combine(
            Environment.CurrentDirectory,
            "3D",
            "SyntheticValidation",
            "AffineInspectionPlateV1",
            "source-affine-inspection-plate-v1.C3D"));
        var mismatchedSourceIsolationPassed = false;
        if (File.Exists(mismatchedSourcePath))
        {
            await heightImage.EnsureSourceAsync(
                mismatchedSourcePath,
                "source.c3d.display-range-mismatch",
                source.Unit,
                source.FrameId);
            var mismatchedRangeApplied = heightImage.TryApplyManualRange(-10.0, 10.0);
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
            mismatchedSourceIsolationPassed = mismatchedRangeApplied
                && heightImage.Frame is { } mismatchedFrame
                    && !string.Equals(
                    mismatchedFrame.SourceContentSha256,
                    viewer.HostState.Presentation.C3DHeightDistributionSourceSha256,
                    StringComparison.OrdinalIgnoreCase)
                && viewer.HostState.Presentation.C3DHeightColorMinimumRaw == requestedMinimum
                && viewer.HostState.Presentation.C3DHeightColorMaximumRaw == requestedMaximum;

            await heightImage.EnsureSourceAsync(
                source.Path,
                source.Id,
                source.Unit,
                source.FrameId);
            await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        }

        var nativeSpan = heightImage.Frame.Maximum - heightImage.Frame.Minimum;
        var reciprocalMinimum = heightImage.Frame.Minimum + nativeSpan * 0.25;
        var reciprocalMaximum = heightImage.Frame.Maximum - nativeSpan * 0.25;
        var reciprocalApplied = viewer.TryApplyLinkedC3DHeightColorRange(
            reciprocalMinimum,
            reciprocalMaximum);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var threeDToHeightImagePassed = reciprocalApplied
            && !heightImage.IsAutoRange
            && heightImage.DisplayFrame?.Minimum == reciprocalMinimum
            && heightImage.DisplayFrame?.Maximum == reciprocalMaximum;

        viewer.TryResetC3DHeightColorRange();
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var autoRangePassed = viewer.HostState.Presentation.C3DHeightColorRangeAuto
            && heightImage.IsAutoRange
            && heightImage.DisplayFrame?.Minimum == heightImage.Frame.Minimum
            && heightImage.DisplayFrame?.Maximum == heightImage.Frame.Maximum;

        rangeApplied = heightImage.TryApplyManualRange(
            requestedMinimum,
            requestedMaximum);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var finalLinkedRangePassed = heightImageToThreeDPassed
            && mismatchedSourceIsolationPassed
            && threeDToHeightImagePassed
            && autoRangePassed
            && !viewer.HostState.Presentation.C3DHeightColorRangeAuto
            && viewer.HostState.Presentation.C3DHeightColorMinimumRaw == requestedMinimum
            && viewer.HostState.Presentation.C3DHeightColorMaximumRaw == requestedMaximum;

        var passed = rangeApplied
                     && finalLinkedRangePassed
                     && !heightImage.IsAutoRange
                     && heightImage.SelectedPalette == requestedPalette
                     && heightImage.DisplayFrame is
                     {
                         Minimum: var actualMinimum,
                         Maximum: var actualMaximum,
                         Palette: var actualPalette
                     }
                     && actualMinimum == requestedMinimum
                     && actualMaximum == requestedMaximum
                     && actualPalette == requestedPalette
                     && heightImage.DisplayPixelSha256 != nativePixelSha256
                     && workbench.IsDirty == beforeDirty
                     && workbench.PipelineSteps.Count == beforeStepCount
                     && workbench.Selections.Count == beforeSelectionCount
                     && workbench.RunLog.Count == beforeLogCount
                     && workbench.IsSelectedStepPreviewRunning == beforePreviewRunning
                     && ReferenceEquals(workbench.CurrentMeasurementOutput, beforeOutput);

        if (!string.IsNullOrWhiteSpace(reportPath))
        {
            var fullReportPath = Path.GetFullPath(reportPath);
            Directory.CreateDirectory(
                Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory);
            File.WriteAllLines(
                fullReportPath,
                [
                    $"HeightImageDisplayRangeSmoke|{(passed ? "Pass" : "Fail")}|viewOnly=true|recipeChanged=false|inspectionRun=false",
                    $"Source|path={source.Path}|entity={source.Id}|frame={source.FrameId}|unit={source.Unit}",
                    $"Native|width={heightImage.Frame.Width}|height={heightImage.Frame.Height}|min={heightImage.Frame.Minimum:R}|max={heightImage.Frame.Maximum:R}|pixelSha256={nativePixelSha256}|maskSha256={heightImage.Frame.InvalidCellMap.Sha256}",
                    $"Display|mode={heightImage.DisplayRangeMode}|palette={heightImage.SelectedPalette}|min={heightImage.DisplayFrame?.Minimum:R}|max={heightImage.DisplayFrame?.Maximum:R}|pixelSha256={heightImage.DisplayPixelSha256}",
                    $"LinkedRange|sourceMatch={string.Equals(viewer.HostState.Presentation.C3DHeightDistributionSourceSha256, heightImage.Frame.SourceContentSha256, StringComparison.OrdinalIgnoreCase)}|heightImageToThreeD={heightImageToThreeDPassed}|mismatchedSourceIsolated={mismatchedSourceIsolationPassed}|threeDToHeightImage={threeDToHeightImagePassed}|auto={autoRangePassed}|finalShared={finalLinkedRangePassed}|threeDMin={viewer.HostState.Presentation.C3DHeightColorMinimumRaw:R}|threeDMax={viewer.HostState.Presentation.C3DHeightColorMaximumRaw:R}",
                    $"Boundary|dirty={beforeDirty}->{workbench.IsDirty}|steps={beforeStepCount}->{workbench.PipelineSteps.Count}|selections={beforeSelectionCount}->{workbench.Selections.Count}|logs={beforeLogCount}->{workbench.RunLog.Count}|previewRunning={beforePreviewRunning}->{workbench.IsSelectedStepPreviewRunning}|outputSame={ReferenceEquals(workbench.CurrentMeasurementOutput, beforeOutput)}",
                    $"Error|{heightImage.RangeError}"
                ]);
        }

        return passed;
    }

    public static async Task<bool> VerifySliceAsync(string reportPath, ToolWorkbenchViewModel workbench,
        OpenVisionThreeDViewerControl viewer, Window window)
    {
        var root = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(root)!);
        var lines = new List<string>();
        var legend = (HeightLegendRangeBar)viewer.FindName("ViewerHeightLegendRangeBar");
        Button Control(string id) => ShellSmokeArtifacts.FindVisualDescendants<Button>(legend)
            .Single(button => AutomationProperties.GetAutomationId(button) == id);
        var start = Control("HeightLegendSlice");
        var restore = Control("HeightLegendReset");
        var colour = viewer.HeightColorRenderStateForSmoke;
        var originalWidth = legend.ActualWidth;
        var collapsed = legend.IsCollapsed;
        var camera = viewer.CaptureCameraState();
        var source = workbench.Source;
        var before = (workbench.IsDirty, workbench.RunLog.Count, workbench.PipelineSteps.Count, workbench.Selections.Count);
        var output = workbench.CurrentMeasurementOutput;
        async Task<bool> Frame(string name)
        {
            if (!await viewer.CompleteHeightDisplayFrameForSmokeAsync()) return false;
            window.UpdateLayout();
            var bounds = legend.TransformToAncestor(window).TransformBounds(new Rect(legend.RenderSize));
            var chart = viewer.TransformToAncestor(window).TransformBounds(new Rect(viewer.RenderSize));
            lines.Add(FormattableString.Invariant(
                $"{name}|active={legend.IsSliceActive}|lower={legend.SliceMinimum:R}|upper={legend.SliceMaximum:R}|legend={bounds}|viewer={chart}|colour={colour}|restore={restore.Content}|camera={viewer.CaptureCameraState()}|cameraUnchanged={camera == viewer.CaptureCameraState()}"));
            return chart.Contains(bounds) && Math.Abs(bounds.Width - originalWidth) < 0.25
                && restore.IsVisible && restore.IsEnabled
                && await ShellSmokeArtifacts.CaptureWindowWithRetryAsync(window, root + "." + name + ".png", root + "." + name + ".txt", name);
        }
        static void Drag(Thumb thumb, double verticalChange, bool cancel = false)
        {
            thumb.RaiseEvent(new DragStartedEventArgs(0, 0) { RoutedEvent = Thumb.DragStartedEvent });
            thumb.RaiseEvent(new DragDeltaEventArgs(0, verticalChange) { RoutedEvent = Thumb.DragDeltaEvent });
            thumb.RaiseEvent(new DragCompletedEventArgs(0, verticalChange, cancel) { RoutedEvent = Thumb.DragCompletedEvent });
        }
        bool Preserved() => before == (workbench.IsDirty, workbench.RunLog.Count, workbench.PipelineSteps.Count, workbench.Selections.Count)
            && ReferenceEquals(output, workbench.CurrentMeasurementOutput) && source == workbench.Source
            && colour == viewer.HeightColorRenderStateForSmoke && camera == viewer.CaptureCameraState();

        if (!legend.IsVisible || !start.IsVisible || !start.IsEnabled || !legend.CanStartSlice || !await Frame("full"))
        {
            File.WriteAllLines(root, [.. lines, $"FAIL|legend={legend.IsVisible}|button={start.IsVisible}|available={legend.CanStartSlice}"]);
            return false;
        }

        start.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var track = (Canvas)legend.FindName("Track");
        var lower = (Thumb)legend.FindName("LowerHandle");
        var upper = (Thumb)legend.FindName("UpperHandle");
        var body = (Thumb)legend.FindName("RangeBody");
        var span = track.ActualHeight - lower.ActualHeight;
        var ready = legend.IsSliceActive && !legend.IsEffectivelyCollapsed && !start.IsVisible && span > 0
            && legend.SliceMinimum == legend.DataMinimum && legend.SliceMaximum == legend.DataMaximum;
        Drag(lower, -span * 0.40);
        Drag(upper, span * 0.08);
        var selected = (legend.SliceMinimum, legend.SliceMaximum);
        var clipped = ready && selected.SliceMinimum > legend.DataMinimum && selected.SliceMaximum < legend.DataMaximum
            && selected.SliceMinimum < selected.SliceMaximum && Preserved() && await Frame("slice");
        Drag(body, span * 0.1, cancel: true);
        var cancelled = selected == (legend.SliceMinimum, legend.SliceMaximum);
        Drag(body, span * 0.3);
        var shifted = legend.SliceMinimum < selected.SliceMinimum && legend.SliceMaximum < selected.SliceMaximum && Preserved()
            && await Frame("shift");
        restore.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var restored = !legend.IsSliceActive && legend.CanStartSlice && start.IsVisible
            && legend.IsCollapsed == collapsed && legend.IsEffectivelyCollapsed == collapsed
            && Preserved() && await Frame("restored");
        var passed = clipped && cancelled && shifted && restored;
        lines.Add($"Summary|pass={passed}|ready={ready}|clipped={clipped}|cancel={cancelled}|shift={shifted}|restored={restored}|preserved={Preserved()}");
        File.WriteAllLines(root, lines);
        return passed;
    }

    public static async Task<bool> MeasureLatencyAsync(string reportPath, ToolWorkbenchViewModel workbench,
        OpenVisionThreeDViewerControl viewer, Dispatcher dispatcher)
    {
        var image = workbench.HeightImageViewer;
        var dirty = workbench.IsDirty;
        var logs = workbench.RunLog.Count;
        var output = workbench.CurrentMeasurementOutput;
        await workbench.EnsureHeightImageSourceAsync();
        workbench.SplitViewerVerticallyCommand.Execute(null);
        workbench.AuxiliaryViewerContentId = ToolWorkbenchViewModel.HeightImageViewerContentId;
        workbench.MainViewerPane.SetKindCommand.Execute(ViewerPaneKind.ThreeD);
        workbench.AuxiliaryViewerPane.SetKindCommand.Execute(ViewerPaneKind.Height);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        var lines = new List<string> { "FS-V08|actual Shell EXE|command-to-OpenGL Finish and next WPF composition event|no physical scanout claim" };
        var valid = image.Frame is { Width: 1280, Height: 840 } && viewer.IsVisible;
        var samples = new List<double>();
        var releaseSamples = new List<double>();
        var deferredCorrectly = true;
        if (image.Frame is { } frame)
        {
            lines.Add($"Source|width={frame.Width}|height={frame.Height}|sha256={frame.SourceContentSha256}");
            for (var index = 0; index < 12; index++)
            {
                image.UseAutoRange();
                await viewer.CompleteHeightDisplayFrameForSmokeAsync();
                var before = image.DisplayPixelSha256;
                var initialRender = viewer.HeightColorRenderStateForSmoke;
                image.HeightLegendEditCommand.Execute(new HeightLegendEditRequest(HeightLegendEditKind.Begin));
                var maximum = frame.Minimum + (frame.Maximum - frame.Minimum) * (0.92 - index * 0.02);
                var started = Stopwatch.GetTimestamp();
                image.HeightLegendEditCommand.Execute(new HeightLegendEditRequest(HeightLegendEditKind.Upper, maximum));
                var completed = await viewer.CompleteHeightDisplayFrameForSmokeAsync();
                var milliseconds = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var deferred = viewer.HeightColorRenderStateForSmoke;
                deferredCorrectly &= deferred.Deferred && deferred.Minimum == initialRender.Minimum && deferred.Maximum == initialRender.Maximum;
                var releaseStarted = Stopwatch.GetTimestamp();
                image.HeightLegendEditCommand.Execute(new HeightLegendEditRequest(HeightLegendEditKind.Commit));
                var released = await viewer.CompleteHeightDisplayFrameForSmokeAsync();
                var releaseMilliseconds = Stopwatch.GetElapsedTime(releaseStarted).TotalMilliseconds;
                releaseSamples.Add(releaseMilliseconds);
                var committed = viewer.HeightColorRenderStateForSmoke;
                valid &= released && !committed.Deferred && committed.Maximum == maximum;
                var linked = viewer.HostState.Presentation.C3DHeightColorMaximumRaw == maximum;
                var changed = before != image.DisplayPixelSha256;
                valid &= completed && linked && changed;
                samples.Add(milliseconds);
                lines.Add(FormattableString.Invariant($"Sample|index={index}|milliseconds={milliseconds:R}|releaseMilliseconds={releaseMilliseconds:R}|deferred={deferred.Deferred}|linked={linked}|pixelChanged={changed}|completed={completed}"));
            }
        }
        image.UseAutoRange();
        await viewer.CompleteHeightDisplayFrameForSmokeAsync();
        valid &= workbench.IsDirty == dirty && workbench.RunLog.Count == logs && ReferenceEquals(output, workbench.CurrentMeasurementOutput);
        var maximumLatency = samples.Count == 0 ? double.PositiveInfinity : samples.Max();
        var passed = valid && deferredCorrectly;
        lines.Add(FormattableString.Invariant($"Summary|pass={passed}|boundary={valid}|samples={samples.Count}|maximumMs={maximumLatency:R}|targetMs=100|targetMet={maximumLatency <= 100}|fallbackDeferred={deferredCorrectly}|maximumReleaseMs={(releaseSamples.Count == 0 ? double.NaN : releaseSamples.Max()):R}|dirty={dirty}->{workbench.IsDirty}|logs={logs}->{workbench.RunLog.Count}"));
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        return passed;
    }

    private static void WriteFailure(
        string? reportPath,
        ToolWorkbenchSourceItem source,
        string? failure)
    {
        if (string.IsNullOrWhiteSpace(reportPath))
        {
            return;
        }

        var fullReportPath = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(
            Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory);
        File.WriteAllLines(
            fullReportPath,
            [
                "HeightImageDisplayRangeSmoke|Fail|viewOnly=true|recipeChanged=false|inspectionRun=false",
                $"Source|path={source.Path}|entity={source.Id}|frame={source.FrameId}|unit={source.Unit}",
                $"Error|{failure}"
            ]);
    }
}
