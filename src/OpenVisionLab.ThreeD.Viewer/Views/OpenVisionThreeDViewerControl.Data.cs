using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Viewer.Hosting;
using OpenVisionLab.ThreeD.Viewer.Loading;
using OpenVisionLab.ThreeD.Viewer.Models;
using OpenVisionLab.ThreeD.Viewer.Recipes;
using OpenVisionLab.ThreeD.Viewer.Rendering;
using OpenVisionLab.ThreeD.Viewer.ViewModels;
using OpenVisionLab.ThreeD.Tools;
using SharpGL;
using SharpGL.WPF;

namespace OpenVisionLab.ThreeD.Viewer;

public sealed partial class OpenVisionThreeDViewerControl
{
    private ViewerCameraState? lastSourceAutoFit;

    public string? CurrentC3DSourcePath => c3dSample?.SourcePath;

    public C3DSourceReadLease? TryAcquireSourceReadLease()
    {
        VerifyHostDispatcherAccess(nameof(TryAcquireSourceReadLease));
        return C3DSourceReadLease.TryAcquire(c3dSample);
    }

    public string? CurrentViewerOnlySourcePath { get; private set; }

    public string? CurrentViewerOnlySourceFormat { get; private set; }

    /// <summary>
    /// Imports a verified mesh or point-cloud source into the Viewer only.
    /// The current recipe source and inspection lifecycle are not changed.
    /// </summary>
    public async Task<bool> LoadViewerOnlySourceAsync(
        string path,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null)
    {
        VerifyHostDispatcherAccess(nameof(LoadViewerOnlySourceAsync));
        CancelPendingSourceAutoFit();
        using var operation = sourceLoadOperations.Begin(cancellationToken);
        IProgress<double>? operationProgress = progress is null
            ? null
            : new Progress<double>(value =>
            {
                if (operation.IsCurrent)
                {
                    progress.Report(value);
                }
            });
        try
        {
            var request = ViewerOnlySourceLoadCoordinator.Prepare(
                path,
                viewModel.LazMaxSampledPoints);
            if (!request.FileExists)
            {
                if (operation.IsCurrent)
                {
                    viewModel.ViewerStatus = $"3D import failed; current source retained: file not found ({request.SourceName})";
                    RenderNow();
                }

                return false;
            }

            operationProgress?.Report(0.0);
            var loaded = await viewerOnlySourceLoadCoordinator.LoadAsync(
                request,
                operation.Token,
                operationProgress,
                () => operation.IsCurrent && !operation.IsCancellationRequested,
                LoadLazPointCloudAsync);
            operation.Token.ThrowIfCancellationRequested();
            if (loaded is not { } result)
            {
                return false;
            }

            var applied = result.Mesh is { } mesh
                ? sourceLoadOperations.TryApply(
                    operation,
                    () => ApplyViewerOnlyMesh(mesh, result.Format))
                : result.PointCloud is { } pointCloud
                    ? sourceLoadOperations.TryApply(
                        operation,
                        () => ApplyViewerOnlyPointCloud(
                            pointCloud,
                            result.Format,
                            result.LoadMilliseconds,
                            result.Reused))
                    : false;
            if (!applied)
            {
                operation.Token.ThrowIfCancellationRequested();
                return false;
            }

            if (!operation.IsCurrent)
            {
                return false;
            }

            operationProgress?.Report(100.0);
            return true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (!operation.IsCurrent || !operation.IsExternalCancellationRequested)
            {
                return false;
            }

            viewModel.ViewerStatus = "3D import cancelled; current source retained.";
            RenderNow();

            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException or JsonException or FormatException or OverflowException)
        {
            if (operation.IsCurrent)
            {
                viewModel.ViewerStatus = $"3D import failed; current source retained: {exception.Message}";
                RenderNow();
            }

            return false;
        }
    }

    private void ApplyViewerOnlyMesh(ImportedMesh mesh, string format)
    {
        ResetImportedMeshTextureUpload();
        importedMesh = mesh;
        selectedImportedMeshPoint = null;
        selectedImportedMeshTriangleIndex = null;
        selectedImportedMeshSurfaceNormal = null;
        importedMeshTwoPointFirst = null;
        importedMeshTwoPointSecond = null;
        viewModel.ClearTwoPointMeasurement();
        SetGlbSampleStatus();
        viewModel.UseGlbSmokeScene();
        CurrentViewerOnlySourcePath = Path.GetFullPath(mesh.SourcePath);
        CurrentViewerOnlySourceFormat = format;
        viewModel.ViewerStatus = $"{format} imported for Viewer only; recipe source unchanged: {Path.GetFileName(mesh.SourcePath)}";
        RenderNow();
    }

    private void ApplyViewerOnlyPointCloud(
        LazPointCloud pointCloud,
        string format,
        double loadMilliseconds,
        bool reused)
    {
        lazSourceState.SetPointCloud(pointCloud);
        SetLoadedLazPointCloudTelemetry(pointCloud, loadMilliseconds, reused);
        selectedLazPoint = null;
        lazTwoPointFirst = null;
        lazTwoPointSecond = null;
        viewModel.ClearTwoPointMeasurement();
        SetLazSampleStatus();
        viewModel.UseLazPointSmokeScene();
        viewModel.SelectedEntity = $"{Path.GetFileName(pointCloud.SourcePath)} ({format})";
        viewModel.SelectionSummary = $"Point selection: {format} sampled point cloud";
        CurrentViewerOnlySourcePath = Path.GetFullPath(pointCloud.SourcePath);
        CurrentViewerOnlySourceFormat = format;
        viewModel.ViewerStatus = $"{format} imported for Viewer only; recipe source unchanged: {Path.GetFileName(pointCloud.SourcePath)}";
        RenderNow();
    }

    public bool TryGetCurrentC3DSourceBinding(
        string path,
        out ToolRecipeSelectionSourceBinding binding)
    {
        VerifyHostDispatcherAccess(nameof(TryGetCurrentC3DSourceBinding));
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (c3dSample is null
            || !string.Equals(
                Path.GetFullPath(c3dSample.SourcePath),
                fullPath,
                StringComparison.OrdinalIgnoreCase))
        {
            binding = null!;
            return false;
        }

        binding = ToolRecipeSelectionSourceBindingVerifier.FromHeightGrid(c3dSample);
        return true;
    }

    public C3DSourceLoadPerformance? LastC3DSourceLoadPerformance { get; private set; }

    public C3DSourceApplyPerformance? LastC3DSourceApplyPerformance { get; private set; }

    /// <summary>
    /// Loads a C3D source for recipe teaching. This only changes Viewer source
    /// state; it does not configure, preview, publish, or run an inspection.
    /// </summary>
    public bool LoadC3DSource(string path)
    {
        VerifyHostDispatcherAccess(nameof(LoadC3DSource));
        CancelPendingSourceAutoFit();
        using var operation = sourceLoadOperations.Begin();
        try
        {
            LastC3DSourceLoadPerformance = null;
            var fullPath = C3DSourceLoadPreparation.GetExistingPath(path);
            var loaded = C3DSourceLoadPreparation.LoadSynchronously(fullPath, viewModel.C3DMaxRenderedPoints);
            return sourceLoadOperations.TryApply(
                operation,
                () => ApplyLoadedC3DSource(loaded, fullPath));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (operation.IsCurrent)
            {
                viewModel.ViewerStatus = $"C3D source load failed: {exception.Message}";
                RenderNow();
            }

            return false;
        }
    }

    public async Task<bool> LoadC3DSourceAsync(
        string path,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null)
    {
        VerifyHostDispatcherAccess(nameof(LoadC3DSourceAsync));
        CancelPendingSourceAutoFit();
        using var operation = sourceLoadOperations.Begin(cancellationToken);
        IProgress<double>? operationProgress = progress is null
            ? null
            : new Progress<double>(value =>
            {
                if (operation.IsCurrent)
                {
                    progress.Report(value);
                }
            });
        try
        {
            var prepared = await C3DSourceLoadPreparation.LoadAsync(
                path,
                viewModel.C3DMaxRenderedPoints,
                operation.Token,
                operationProgress);
            operation.Token.ThrowIfCancellationRequested();
            if (!operation.IsCurrent)
            {
                return false;
            }

            var fullPath = prepared.FullPath;
            var applied = false;
            var applyMilliseconds = 0.0;
            applied = sourceLoadOperations.TryApply(
                operation,
                () =>
                {
                    var applyStart = Stopwatch.GetTimestamp();
                    ApplyLoadedC3DSource(
                        prepared.Grid,
                        fullPath,
                        prepared.RenderProxy,
                        prepared.Positions);
                    applyMilliseconds = Stopwatch.GetElapsedTime(applyStart).TotalMilliseconds;
                });
            if (!applied)
            {
                operation.Token.ThrowIfCancellationRequested();
                return false;
            }

            if (!operation.IsCurrent)
            {
                return false;
            }

            LastC3DSourceLoadPerformance = new C3DSourceLoadPerformance(
                prepared.GridPerformance,
                prepared.TopologyMilliseconds,
                prepared.PositionsMilliseconds,
                prepared.WorkerMilliseconds,
                applyMilliseconds)
            {
                ReusedGrid = prepared.ReusedGrid,
                ApplyDetail = LastC3DSourceApplyPerformance
            };
            operationProgress?.Report(100.0);
            return true;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            if (!operation.IsCurrent || !operation.IsExternalCancellationRequested)
            {
                return false;
            }

            viewModel.ViewerStatus = "C3D source load cancelled; current source retained.";
            RenderNow();

            throw;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (operation.IsCurrent)
            {
                viewModel.ViewerStatus = $"C3D source load failed; current source retained: {exception.Message}";
                RenderNow();
            }

            return false;
        }
    }

    private void ApplyLoadedC3DSource(
        C3DHeightGrid loaded,
        string fullPath,
        C3DHeightGridRenderProxy? preparedRenderProxy = null,
        Vector3[]? preparedPositions = null)
    {
        var totalStart = Stopwatch.GetTimestamp();
        var displayListBuildCountBefore = c3dDisplayListBuildCount;
        var sourceStateMilliseconds = 0.0;
        var clearStateMilliseconds = 0.0;
        var sampleStatusMilliseconds = 0.0;
        var sceneMilliseconds = 0.0;
        var displayMilliseconds = 0.0;
        var alignmentMilliseconds = 0.0;
        var statusMilliseconds = 0.0;
        var finalRenderMilliseconds = 0.0;
        c3dSourceApplyRenderState.Begin();
        try
        {
            var stageStart = Stopwatch.GetTimestamp();
            var preserveCamera = HasAdjustedCameraFor(loaded);
            c3dSample = loaded;
            CurrentViewerOnlySourcePath = null;
            CurrentViewerOnlySourceFormat = null;
            if (preparedRenderProxy is not null && preparedPositions is not null)
            {
                c3dRenderProxyCache.Set(loaded, preparedRenderProxy);
                c3dRenderPositionCache.Set(
                    preparedRenderProxy,
                    ModelTransform.Identity,
                    preparedPositions);
                c3dRenderResources.InvalidateGpuForRenderProxy();
                c3dDisplayListKey = null;
                c3dInteractionDisplayListKey = null;
                pendingC3DDisplayListBuildReason = "source-applied";
            }
            ResetInteractionWireframeLodForSourceChange(sourceApplied: true);
            sourceStateMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            ClearTeachingSelectionsForSourceChange();
            planeFlatnessEvaluation = null;
            planeReferenceMeasurement = null;
            ClearWarpageTransientInspectionState();
            viewModel.ClearThicknessPreview();
            viewModel.ClearWarpagePreview();
            viewModel.ClearPlaneFlatnessRecipeStep();
            viewModel.ClearPointPairDimensionsRecipeStep();
            viewModel.ClearGapFlushRecipeStep();
            viewModel.ClearVolumeRecipeStep();
            viewModel.ClearCrossSectionRecipeStep();
            clearStateMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            SetC3DSampleStatus();
            sampleStatusMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            viewModel.UseC3DSmokeScene(resetCamera: false);
            sceneMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            viewModel.Display.ResetC3DHeightGridGeometryStyle();
            displayMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            viewModel.SetC3DAlignment(
                ModelTransform.Identity,
                "C3D grid-index scalar frame",
                Path.GetFileNameWithoutExtension(fullPath));
            if (!preserveCamera) FitNewC3DSource();
            alignmentMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            viewModel.ViewerStatus = $"C3D source loaded for teaching: {Path.GetFileName(fullPath)}";
            statusMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;

            stageStart = Stopwatch.GetTimestamp();
            c3dSourceApplyRenderState.AllowRender();
            RenderNow();
            finalRenderMilliseconds = Stopwatch.GetElapsedTime(stageStart).TotalMilliseconds;
        }
        finally
        {
            c3dSourceApplyRenderState.Complete();
            LastC3DSourceApplyPerformance = new C3DSourceApplyPerformance(
                sourceStateMilliseconds,
                clearStateMilliseconds,
                sampleStatusMilliseconds,
                sceneMilliseconds,
                displayMilliseconds,
                alignmentMilliseconds,
                statusMilliseconds,
                finalRenderMilliseconds,
                Stopwatch.GetElapsedTime(totalStart).TotalMilliseconds,
                c3dSourceApplyRenderState.RenderRequestCount,
                c3dSourceApplyRenderState.SuppressedRenderRequestCount,
                c3dSourceApplyRenderState.RenderExecutionCount,
                c3dSourceApplyRenderState.RenderExecutionMilliseconds,
                c3dDisplayListBuildCount - displayListBuildCountBefore,
                lastC3DDisplayListBuildReason);
        }
    }

    /// <summary>
    /// Clears stale C3D geometry when a teaching recipe has no trusted source.
    /// This does not modify the authored recipe.
    /// </summary>
    public void ClearC3DTeachingSource(string status)
    {
        // 선택·오버레이 상태를 지우는 속성 변경마다 RenderNow가 장면을 그리지 않도록 마지막에 한 번만 그린다.
        using var renderBatch = BeginRenderBatch();
        CancelPendingSourceAutoFit();
        using var operation = sourceLoadOperations.Begin();
        sourceLoadOperations.TryApply(
            operation,
            () =>
            {
                ResetInteractionWireframeLodForSourceChange(sourceApplied: false);
                c3dSample = null;
                ClearTeachingSelectionsForSourceChange();
                planeFlatnessEvaluation = null;
                planeReferenceMeasurement = null;
                ClearWarpageTransientInspectionState();
                SetC3DSampleStatus();
                viewModel.UseEmptyTeachingScene(status);
                RenderNow();
            });
    }

    /// <summary>
    /// Displays a verified, same-grid C3D workbench result without changing
    /// the authored recipe source or clearing recipe-owned selections.
    /// </summary>
    public bool ShowC3DWorkbenchResult(string path, string label)
    {
        using var renderBatch = BeginRenderBatch();
        CancelPendingSourceAutoFit();
        using var operation = sourceLoadOperations.Begin();
        try
        {
            var fullPath = Path.GetFullPath(path);
            var loaded = C3DSourceLoadPreparation.LoadSynchronously(fullPath, viewModel.C3DMaxRenderedPoints);
            return sourceLoadOperations.TryApply(operation, () => ApplyC3DWorkbenchResult(loaded, label, HasAdjustedCameraFor(loaded)));
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (operation.IsCurrent) ShowWorkbenchResultError(exception);
            return false;
        }
    }

    /// <summary>Displays validation evidence. A cancelled or superseded request returns null.</summary>
    public async Task<bool?> ShowC3DWorkbenchResultAsync(string path, string label, CancellationToken cancellationToken)
    {
        VerifyHostDispatcherAccess(nameof(ShowC3DWorkbenchResultAsync));
        if (cancellationToken.IsCancellationRequested) return null;

        using var operation = sourceLoadOperations.Begin(cancellationToken);
        CancelPendingSourceAutoFit();
        var previousPath = viewModel.C3DSampleVisible ? c3dSample?.SourcePath : null;
        var previousHash = c3dSample?.ContentSha256;
        var maximumRenderedPoints = viewModel.C3DMaxRenderedPoints;
        // Detach picking immediately. Let a ready replacement skip the intermediate empty scene.
        c3dSample = null;
        try
        {
            // Collapse changes from the same selection event before starting file I/O.
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            if (!operation.IsCurrent || operation.IsCancellationRequested) return null;
            var prepareStart = FrameTimingForSmoke is null ? 0 : Stopwatch.GetTimestamp();
            var load = sourceLoadOperations.PrepareValidationAsync(operation, token =>
            {
                var grid = C3DSourceLoadCache.GetOrLoad(Path.GetFullPath(path), maximumRenderedPoints, token);
                token.ThrowIfCancellationRequested();
                var start = prepareStart == 0 ? 0 : Stopwatch.GetTimestamp();
                var proxy = C3DSourceLoadCache.GetOrCreateRenderProxy(grid, token);
                return (grid, proxy, start, end: start == 0 ? 0 : Stopwatch.GetTimestamp());
            });
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            if (!load.IsCompleted && operation.IsCurrent && !operation.IsCancellationRequested)
            {
                using var pendingBatch = BeginRenderBatch();
                viewModel.SetWorkbenchResultScene(standaloneReferenceDisplay: true);
                SetC3DSampleStatus();
                viewModel.ViewerStatus = Path.GetFileName(path);
                RenderNow();
            }
            var (loaded, preparedProxy, topologyStart, topologyEnd) = await load;
            var applyStart = FrameTimingForSmoke is null ? 0 : Stopwatch.GetTimestamp();
            bool applied;
            using (BeginRenderBatch())
            {
                applied = sourceLoadOperations.TryApply(operation, () =>
                {
                    c3dRenderProxyCache.Set(loaded, preparedProxy);
                    ApplyC3DWorkbenchResult(loaded, label, HasAdjustedCameraFor(loaded, previousPath, previousHash));
                });
            }
            if (prepareStart != 0 && applyStart != 0 && operation.IsCurrent)
            {
                FrameTimingForSmoke?.Invoke("validationTopology", topologyStart, topologyEnd);
                FrameTimingForSmoke?.Invoke("prepareUntilResume", prepareStart, applyStart);
                FrameTimingForSmoke?.Invoke("apply", applyStart, Stopwatch.GetTimestamp());
            }
            return applied && operation.IsCurrent ? true : null;
        }
        catch (OperationCanceledException) when (operation.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!operation.IsCurrent || operation.IsCancellationRequested) return null;
            ShowWorkbenchResultError(exception);
            return false;
        }
    }

    private void ApplyC3DWorkbenchResult(C3DHeightGrid loaded, string label, bool preserveCamera)
    {
        c3dSample = loaded;
        SetC3DSampleStatus();
        viewModel.UseC3DSmokeScene(resetCamera: false);
        viewModel.SetC3DAlignment(ModelTransform.Identity, "C3D grid-index scalar frame", label);
        if (!preserveCamera) FitNewC3DSource();
        viewModel.ViewerStatus = $"Workbench display: {label}";
        RenderNow();
    }

    private void ShowWorkbenchResultError(Exception exception)
    {
        viewModel.ViewerStatus = $"Workbench result display failed: {exception.Message}";
        RenderNow();
    }

    /// <summary>Shows an already-executed signed map without encoding it as C3D or changing the recipe input.</summary>
    public bool ShowSignedDeltaFrame(C3DHeightImageFrame frame)
    {
        VerifyHostDispatcherAccess(nameof(ShowSignedDeltaFrame));
        using var operation = sourceLoadOperations.Begin();
        try
        {
            var loaded = C3DHeightGrid.CreateSignedDelta(frame, viewModel.C3DMaxRenderedPoints);
            return sourceLoadOperations.TryApply(operation, () =>
            {
                CancelPendingSourceAutoFit();
                c3dSample = loaded;
                SetC3DSampleStatus();
                viewModel.UseC3DSmokeScene();
                viewModel.SetC3DAlignment(ModelTransform.Identity, "Signed delta display frame", frame.SourceEntityId);
                TryFitCurrentC3D(false, "Signed delta fitted to perspective view");
                RequestSettledSourceAutoFit();
                viewModel.ViewerStatus = "Signed delta · finite zero retained · display only";
                RenderNow();
            });
        }
        catch (Exception exception) when (exception is InvalidDataException or ArgumentException or OverflowException)
        {
            viewModel.ViewerStatus = $"Signed delta display failed; current view retained: {exception.Message}";
            return false;
        }
    }

    private bool HasAdjustedCameraFor(C3DHeightGrid loaded) =>
        viewModel.C3DSampleVisible && c3dSample is { } current
        && HasAdjustedCameraFor(loaded, current.SourcePath, current.ContentSha256);

    private bool HasAdjustedCameraFor(C3DHeightGrid loaded, string? previousPath, string? previousHash) =>
        string.Equals(previousPath, loaded.SourcePath, StringComparison.OrdinalIgnoreCase)
        && previousHash == loaded.ContentSha256
        && CaptureCameraState() != lastSourceAutoFit;

    private void FitNewC3DSource()
    {
        viewModel.SetC3DIsoOrientation(newSource: true);
        TryFitCurrentC3DOrthographic(viewModel.ViewerStatus);
        RequestSettledSourceAutoFit();
    }

    private void RefitCurrentC3D()
    {
        var fitted = viewModel.IsOrthographicView
            ? TryFitCurrentC3DOrthographic(viewModel.ViewerStatus)
            : TryFitCurrentC3D(useTopInspectionView: false, viewModel.ViewerStatus);
        if (fitted) RequestVisibleFrame();
    }

    private void CancelPendingSourceAutoFit()
    {
        pendingSourceAutoFit?.Abort();
        pendingSourceAutoFit = null;
        if (pendingSourceAutoFitLayoutUpdated is { } layoutUpdated) LayoutUpdated -= layoutUpdated;
        if (pendingSourceAutoFitShutdown is { } shutdown) Dispatcher.ShutdownStarted -= shutdown;
        pendingSourceAutoFitLayoutUpdated = null;
        pendingSourceAutoFitShutdown = null;
    }

    private void RequestSettledSourceAutoFit()
    {
        CancelPendingSourceAutoFit();
        if (IsDisposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished) return;
        var source = c3dSample;
        var camera = CaptureCameraState();
        var aspect = Math.Max(1.0, Viewport.ActualWidth) / Math.Max(1.0, Viewport.ActualHeight);
        var loadedPhaseReached = false;
        void CompleteSourceAutoFit()
        {
            if (!loadedPhaseReached) return;
            if (IsDisposed || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished
                || !ReferenceEquals(c3dSample, source) || CaptureCameraState() != camera)
            {
                CancelPendingSourceAutoFit();
                return;
            }
            if (VisualTreeHelper.GetParent(this) is null) return;
            for (DependencyObject? visual = Viewport; visual is not null; visual = VisualTreeHelper.GetParent(visual))
                if (visual is UIElement { Visibility: not Visibility.Visible }) return;
            if (Viewport.ActualWidth <= 0 || Viewport.ActualHeight <= 0) return;
            var settledAspect = Viewport.ActualWidth / Viewport.ActualHeight;
            CancelPendingSourceAutoFit();
            if (settledAspect == aspect) return;
            RefitCurrentC3D();
        }
        pendingSourceAutoFitLayoutUpdated = (_, _) => CompleteSourceAutoFit();
        pendingSourceAutoFitShutdown = (_, _) => CancelPendingSourceAutoFit();
        LayoutUpdated += pendingSourceAutoFitLayoutUpdated;
        Dispatcher.ShutdownStarted += pendingSourceAutoFitShutdown;
        pendingSourceAutoFit = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            pendingSourceAutoFit = null;
            loadedPhaseReached = true;
            CompleteSourceAutoFit();
        }));
    }

    private C3DHeightGrid? LoadDefaultC3DSample()
    {
        var path = samplePathResolver.Resolve(DefaultC3DSamplePath);
        if (path is null)
        {
            return null;
        }

        try
        {
            return C3DSourceLoadPreparation.LoadSynchronously(path, viewModel.C3DMaxRenderedPoints);
        }
        catch (IOException)
        {
            return null;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private ImportedMesh? LoadDefaultGlbSample()
    {
        var path = samplePathResolver.Resolve(DefaultGlbSamplePath);
        return path is null ? null : LoadGlbSample(path);
    }

    private LazPointCloudMetadata? LoadDefaultLazSample()
    {
        var path = samplePathResolver.Resolve(DefaultLazSamplePath);
        return path is null ? null : LoadLazSample(path);
    }

    private ImportedMesh? LoadGlbSample(string path)
    {
        ResetImportedMeshTextureUpload();
        var candidate = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        viewModel.SetGlbSampleSource(path, Path.GetFileNameWithoutExtension(path), "GLB");
        if (!File.Exists(candidate))
        {
            viewModel.GlbSampleTriangleCount = "(missing)";
            viewModel.GlbSampleSummary = $"Missing GLB sample: {path}";
            return null;
        }

        try
        {
            var mesh = GlbMesh.Load(candidate);
            viewModel.SetGlbSampleSource(path, Path.GetFileNameWithoutExtension(path), "GLB");
            return mesh;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            viewModel.GlbSampleTriangleCount = "(unsupported)";
            viewModel.GlbSampleSummary = $"Unsupported or corrupt GLB: {ex.Message}";
            return null;
        }
    }

    private ImportedMesh? LoadStlSample(string path)
    {
        ResetImportedMeshTextureUpload();
        var candidate = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        viewModel.SetGlbSampleSource(path, Path.GetFileNameWithoutExtension(path), "STL");
        if (!File.Exists(candidate))
        {
            viewModel.GlbSampleTriangleCount = "(missing)";
            viewModel.GlbSampleSummary = $"Missing STL sample: {path}";
            return null;
        }

        try
        {
            var mesh = StlMesh.Load(candidate);
            viewModel.SetGlbSampleSource(path, Path.GetFileNameWithoutExtension(path), "STL");
            return mesh;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or FormatException or OverflowException)
        {
            viewModel.GlbSampleTriangleCount = "(unsupported)";
            viewModel.GlbSampleSummary = $"Unsupported or corrupt STL: {ex.Message}";
            return null;
        }
    }

    private void ResetImportedMeshTextureUpload()
    {
        importedMeshTextureState.ResetForSourceChange();
    }

    private void ReleaseImportedMeshTexture(OpenGL gl)
    {
        if (importedMeshTextureState.TextureId != 0)
        {
            try
            {
                gl.DeleteTextures(1, [importedMeshTextureState.TextureId]);
                importedMeshTextureState.RecordRelease(succeeded: true);
            }
            catch
            {
                importedMeshTextureState.RecordRelease(succeeded: false);
                throw;
            }
        }

        importedMeshTextureState.ClearAfterRelease();
    }

    private LazPointCloudMetadata? LoadLazSample(string path)
    {
        lazPointCloud = null;
        lazSceneTransform = default;
        var candidate = Path.IsPathRooted(path) ? path : Path.GetFullPath(path);
        viewModel.SetLazSampleSource(path, Path.GetFileNameWithoutExtension(path));
        if (!File.Exists(candidate))
        {
            viewModel.LazSamplePointCount = "(missing)";
            viewModel.LazSampleSummary = $"Missing LAZ/LAS sample: {path}";
            return null;
        }

        try
        {
            var metadata = LazPointCloudMetadata.Load(candidate);
            SetLazSceneTransform(metadata);
            viewModel.SetLazSampleSource(path, Path.GetFileNameWithoutExtension(path));
            return metadata;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException)
        {
            viewModel.LazSamplePointCount = "(unsupported)";
            viewModel.LazSampleSummary = $"Unsupported or corrupt LAZ/LAS: {ex.Message}";
            lazSceneTransform = default;
            return null;
        }
    }

    private LazPointCloud? LoadLazPointCloud(string path) => LoadLazPointCloud(path, viewModel.LazMaxSampledPoints);

    private LazPointCloud? LoadLazPointCloud(string path, int maxSampledPoints)
    {
        var request = ViewerLazPointCloudLoadPreparation.Prepare(path, maxSampledPoints);
        viewModel.SetLazSampleSource(path, Path.GetFileNameWithoutExtension(path));
        if (!request.FileExists)
        {
            viewModel.LazSamplePointCount = "(missing)";
            viewModel.LazSampleSummary = $"Missing LAZ/LAS sample: {path}";
            lazSceneTransform = default;
            return null;
        }

        try
        {
            var loadResult = ViewerLazPointCloudLoadPreparation.Load(
                lazPointCloudLoadCoordinator,
                request);
            if (loadResult.PointCloud is not { } pointCloud)
            {
                return null;
            }

            if (loadResult.Reused)
            {
                lazPointCloudLoadTelemetry.RecordCacheHit();
            }
            else
            {
                lazPointCloudLoadTelemetry.RecordDecode();
            }

            SetLoadedLazPointCloudTelemetry(pointCloud, loadResult.LoadMilliseconds, loadResult.Reused);
            return pointCloud;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            viewModel.LazSamplePointCount = "(unsupported)";
            viewModel.LazSampleSummary = $"Unsupported or corrupt LAZ/LAS point decode: {ex.Message}";
            viewModel.ClearLazSamplingTelemetry("LAZ/LAS sampling: load failed");
            lazSceneTransform = default;
            return null;
        }
    }

    private async Task<LazPointCloudLoadResult?> LoadLazPointCloudAsync(
        string path,
        int maxSampledPoints,
        CancellationToken externalCancellationToken = default,
        IProgress<double>? externalProgress = null,
        Func<bool>? isCurrent = null)
    {
        var request = ViewerLazPointCloudLoadPreparation.Prepare(path, maxSampledPoints);
        var sourceName = request.SourceName;
        if (!request.FileExists)
        {
            if (isCurrent?.Invoke() ?? true)
            {
                viewModel.FailLazPointCloudLoad(sourceName, "file not found");
            }

            return null;
        }

        lazPointCloudLoadTelemetry.RecordLoadRequest();
        if (isCurrent?.Invoke() ?? true)
        {
            viewModel.BeginLazPointCloudLoad(sourceName);
        }

        try
        {
            externalProgress?.Report(0.0);
            var result = await ViewerLazPointCloudLoadPreparation.LoadAsync(
                lazPointCloudLoadCoordinator,
                request,
                externalCancellationToken,
                new Progress<double>(value =>
                {
                    if (!(isCurrent?.Invoke() ?? true))
                    {
                        return;
                    }

                    var progress = lazPointCloudLoadTelemetry.RecordProgress(value);
                    viewModel.ReportLazPointCloudLoadProgress(sourceName, progress);
                    externalProgress?.Report(progress);
                    CaptureLazProgressSmokeScreenshotIfRequested();
                }),
                isCurrent);
            if (result is not { } loadResult)
            {
                return null;
            }

            if (loadResult.WasCanceled)
            {
                lazPointCloudLoadTelemetry.RecordCancellation();
                if (isCurrent?.Invoke() ?? true)
                {
                    viewModel.CancelLazPointCloudLoad(sourceName);
                }

                return null;
            }

            if (loadResult.PointCloud is not { } pointCloud)
            {
                return null;
            }

            if (!(isCurrent?.Invoke() ?? true))
            {
                return null;
            }

            if (loadResult.Reused)
            {
                lazPointCloudLoadTelemetry.RecordCacheHit();
                externalProgress?.Report(100.0);
            }
            else
            {
                lazPointCloudLoadTelemetry.RecordDecode();
            }

            return loadResult;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (isCurrent?.Invoke() ?? true)
            {
                viewModel.FailLazPointCloudLoad(sourceName, ex.Message);
            }

            return null;
        }
    }

    private async Task ReloadCurrentLazPointCloudAsync()
    {
        try
        {
            await ReloadCurrentLazPointCloudCoreAsync();
        }
        catch (OperationCanceledException)
        {
            // A newer density request or Viewer disposal intentionally retires
            // this load. Callers observe a completed reload task, not an
            // unobserved cancellation fault from the ViewModel event path.
        }
    }

    private async Task ReloadCurrentLazPointCloudCoreAsync()
    {
        if (lazPointCloud is null)
        {
            return;
        }

        using var operation = sourceLoadOperations.Begin();
        var sourcePath = lazPointCloud.SourcePath;
        var reloaded = await LoadLazPointCloudAsync(
            sourcePath,
            viewModel.LazMaxSampledPoints,
            operation.Token,
            isCurrent: () => operation.IsCurrent && !operation.IsCancellationRequested);
        operation.Token.ThrowIfCancellationRequested();
        if (reloaded is not { PointCloud: { } pointCloud })
        {
            return;
        }

        var loadResult = reloaded.Value;

        sourceLoadOperations.TryApply(
            operation,
            () =>
            {
                lazSourceState.SetPointCloud(pointCloud);
                SetLoadedLazPointCloudTelemetry(pointCloud, loadResult.LoadMilliseconds, loadResult.Reused);
                selectedLazPoint = null;
                lazTwoPointFirst = null;
                lazTwoPointSecond = null;
                viewModel.ClearTwoPointMeasurement();
                SetLazSampleStatus();
                viewModel.SelectionSummary = "Point selection: reset after point-cloud density change";
                viewModel.MeasurementSummary = "Distance and height delta: reset after point-cloud density change";
                viewModel.PickCoordinate = "(none)";
                viewModel.ViewerStatus = $"Point cloud re-sampled: {viewModel.SelectedRenderDensity}";
                RenderNow();
            });
    }

    private void SetLoadedLazPointCloudTelemetry(
        LazPointCloud pointCloud,
        double loadMilliseconds,
        bool reused)
    {
        SetLazSceneTransform(pointCloud.Metadata);
        viewModel.SetLazSampleSource(pointCloud.SourcePath, Path.GetFileNameWithoutExtension(pointCloud.SourcePath));
        viewModel.SetLazSamplingTelemetry(
            pointCloud.DecodedPointCount,
            pointCloud.SampledPointView.Count,
            pointCloud.SampleStride,
            loadMilliseconds);
        viewModel.CompleteLazPointCloudLoad(Path.GetFileName(pointCloud.SourcePath), loadMilliseconds, reused);
    }

    private void CaptureLazProgressSmokeScreenshotIfRequested()
    {
        if (smokeLazProgressScreenshotCaptured
            || smokeScenario.LazProgressScreenshotPath is null
            || lazPointCloudLoadTelemetry.LastProgress is <= 0.0 or >= 100.0
            || !IsLoaded)
        {
            return;
        }

        smokeLazProgressScreenshotCaptured = true;
        UpdateLayout();
        CaptureWindow(smokeScenario.LazProgressScreenshotPath);
    }

    private void SetLazSceneTransform(LazPointCloudMetadata metadata)
    {
        lazSceneTransform = LazSceneTransform.FromMetadata(metadata);
        var corners = lazSceneTransform.CreateBoundsCorners(metadata);
        var min = corners[0];
        var max = corners[0];
        foreach (var corner in corners)
        {
            min = Vector3.Min(min, corner);
            max = Vector3.Max(max, corner);
        }

        viewModel.SetLazSampleBounds(min, max);
    }

    private void SetC3DSampleStatus() => SetC3DSampleStatus(preserveInspectionState: false);

    private void SetC3DSampleStatus(bool preserveInspectionState)
    {
        ResetC3DGridHoverForSourceChange();
        ResetProfileIfSourceChanged();
        if (c3dSample is null)
        {
            InvalidateC3DRenderProxy();
            viewModel.SetTeachingRoiDisplayHeightStep(1.0);
            viewModel.SetC3DDisplayCapabilities(surfaceGeometryAvailable: false);
            viewModel.C3DSamplePointCount = "(missing)";
            viewModel.C3DSampleSummary = $"Missing sample: {DefaultC3DSamplePath}";
            viewModel.C3DTexture.SetSource(null);
            viewModel.ClearC3DHeightDistribution();
            viewModel.ClearHeightMap();
            viewModel.ClearSectionProfile();
            return;
        }

        viewModel.SetTeachingRoiDisplayHeightStep(
            Math.Max((c3dSample.Max - c3dSample.Min) * 0.01, 10.0));
        var renderProxy = GetC3DRenderProxy();
        viewModel.SetC3DDisplayCapabilities(
            renderProxy.HasSurface,
            SourceChannelCatalogAnalyzer.CreateForC3DHeightGrid());
        viewModel.C3DSamplePointCount = c3dSample.Points.Length.ToString("N0", CultureInfo.InvariantCulture);
        viewModel.C3DSampleSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"{c3dSample.Width} x {c3dSample.Height} | rendered {c3dSample.Points.Length:N0} | density {viewModel.SelectedRenderDensity} | valid {c3dSample.ValidSampleCount:N0} | zero {c3dSample.ZeroSampleCount:N0} | min {c3dSample.Min:0.##} | max {c3dSample.Max:0.##}");
        viewModel.SetC3DHeightDistribution(
            c3dSample.HeightDistribution,
            c3dSample.ContentSha256,
            default, c3dSample.Width, c3dSample.Height, c3dSample.IsSignedDelta, c3dSample.DisplayUnit,
            c3dSample.GetSharedHeightMapValues);
        viewModel.C3DTexture.SetSource(c3dSample);
        UpdateHeightMapFromC3D();
        if (!preserveInspectionState) UpdateSectionProfileFromC3D();
    }

    private void SetGlbSampleStatus()
    {
        var normalQuality = importedMesh is { } normalMesh
            ? ImportedMeshNormalQualityAnalyzer.Create(normalMesh)
            : null;
        viewModel.SetImportedMeshDisplayCapabilities(
            importedMesh is { } mesh && (mesh.HasVertexColors || mesh.HasBaseColorTexture),
            importedMesh is { } importedMeshValue
                ? SourceChannelCatalogAnalyzer.CreateForImportedMesh(importedMeshValue)
                : null,
            normalQuality);

        if (importedMesh is null)
        {
            viewModel.GlbSampleTriangleCount = "(missing)";
            viewModel.GlbSampleSummary = $"Missing sample: {DefaultGlbSamplePath}";
            return;
        }

        viewModel.GlbSampleTriangleCount = importedMesh.TriangleCount.ToString("N0", CultureInfo.InvariantCulture);
        var colorSummary = importedMesh.HasVertexColors
            ? $"vertex colors {importedMesh.VertexColors.Length:N0}"
            : "vertex colors none";
        var textureSummary = importedMesh.HasBaseColorTexture
            ? $"texture {importedMesh.BaseColorTexture!.MimeType} {importedMesh.BaseColorTexture.Bytes.Length:N0} bytes | texcoords {importedMesh.TextureCoordinates.Length:N0}"
            : "texture none";
        var normalSummary = normalQuality is { } report
            ? $"normals {report.State} {report.NormalCount:N0}/{report.PositionCount:N0} | normal evidence {report.Evidence}"
            : "normals unavailable";
        viewModel.GlbSampleSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"{Path.GetFileName(importedMesh.SourcePath)} | format {importedMesh.Format} | vertices {importedMesh.Positions.Length:N0} | triangles {importedMesh.TriangleCount:N0} | {colorSummary} | {textureSummary} | {normalSummary} | bounds {FormatDisplayVector(importedMesh.Min)} to {FormatDisplayVector(importedMesh.Max)}");
        viewModel.SetGlbSampleSource(importedMesh.SourcePath, Path.GetFileNameWithoutExtension(importedMesh.SourcePath), importedMesh.Format);
        viewModel.SetGlbSampleBounds(importedMesh.Min, importedMesh.Max);
    }

    private void SetLazSampleStatus()
    {
        viewModel.SetLazDisplayCapabilities(
            lazPointCloud?.HasRgb == true,
            lazPointCloud?.HasIntensity == true,
            lazPointCloud is { } pointCloud
                ? SourceChannelCatalogAnalyzer.CreateForLazPointCloud(pointCloud)
                : null);

        if (lazSample is null)
        {
            viewModel.LazSamplePointCount = "(missing)";
            viewModel.LazSampleSummary = $"Missing sample: {DefaultLazSamplePath}";
            viewModel.SetLazHeightRange(double.NaN, double.NaN, "source-z");
            viewModel.ClearLazSamplingTelemetry("LAZ/LAS sampling: not loaded");
            return;
        }

        viewModel.LazSamplePointCount = lazSample.PointCount.ToString("N0", CultureInfo.InvariantCulture);
        if (lazPointCloud is null)
        {
            viewModel.LazSampleSummary = $"{lazSample.FormatSummary()} | metadata only; point rendering pending";
            viewModel.ClearLazSamplingTelemetry("LAZ/LAS sampling: metadata only");
        }
        else
        {
            viewModel.LazSamplePointCount = string.Create(
                CultureInfo.InvariantCulture,
                $"{lazPointCloud.DecodedPointCount:N0} / sampled {lazPointCloud.SampledPointView.Count:N0}");
            viewModel.LazSampleSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"{Path.GetFileName(lazPointCloud.SourcePath)} | decoded {lazPointCloud.DecodedPointCount:N0} | sampled {lazPointCloud.SampledPointView.Count:N0} | density {viewModel.SelectedRenderDensity} | load {viewModel.LazLoadMilliseconds:F0} ms | sample {viewModel.LazSamplePercent:F2}% | RGB {lazPointCloud.HasRgb} | bounds match {lazPointCloud.BoundsMatch}");
        }

        viewModel.SetLazSampleSource(lazSample.SourcePath, Path.GetFileNameWithoutExtension(lazSample.SourcePath));
        viewModel.SetLazHeightRange(lazSample.MinZ, lazSample.MaxZ, "source-z");
    }

    private bool EnsureImportedMeshTexture(OpenGL gl)
    {
        if (importedMesh is null || !importedMesh.HasBaseColorTexture)
        {
            return false;
        }

        if (importedMeshTextureState.MatchesSource(importedMesh))
        {
            return importedMeshTextureState.TextureId != 0;
        }

        if (importedMeshTextureState.UploadFailed)
        {
            return false;
        }

        try
        {
            var limit = new int[1];
            gl.GetInteger(0x0D33, limit); // GL_MAX_TEXTURE_SIZE for this context, as in the C3D upload owner.
            var texture = DecodeTexture(importedMesh.BaseColorTexture!.Bytes, limit[0]);
            var ids = new uint[1];
            gl.GenTextures(1, ids);
            var textureId = ids[0];
            importedMeshTextureState.RecordAllocation(textureId);
            gl.BindTexture(GlTexture2D, textureId);
            gl.TexParameter(GlTexture2D, GlTextureMinFilter, (int)GlLinear);
            gl.TexParameter(GlTexture2D, GlTextureMagFilter, (int)GlLinear);
            gl.TexParameter(GlTexture2D, GlTextureWrapS, (int)GlRepeat);
            gl.TexParameter(GlTexture2D, GlTextureWrapT, (int)GlRepeat);
            gl.PixelStore(GlUnpackAlignment, 1);
            gl.TexImage2D(
                GlTexture2D,
                0,
                GlRgba,
                texture.Width,
                texture.Height,
                0,
                GlBgra,
                GlUnsignedByte,
                texture.Pixels);
            var uploadSummary = string.Create(
                CultureInfo.InvariantCulture,
                $"uploaded {texture.Width}x{texture.Height} {importedMesh.BaseColorTexture.MimeType}");
            importedMeshTextureState.RecordUpload(importedMesh, textureId, uploadSummary);
            return true;
        }
        catch (Exception ex) when (IsImportedMeshTextureFailure(ex))
        {
            ReleaseImportedMeshTexture(gl);
            importedMeshTextureState.RecordUploadFailure($"upload failed: {ex.Message}");
            return false;
        }
    }

    private static (int Width, int Height, byte[] Pixels) DecodeTexture(byte[] encodedImage, int maximumTextureDimension) =>
        TextureImageDecoder.DecodeBgra32(encodedImage, requireSingleFrame: false, maximumTextureDimension: maximumTextureDimension);

    // InvalidDataException is a sibling of IOException, not its subtype.
    // Keep expected texture-data failures local without catching cancellation,
    // allocation failures or unrelated program errors.
    private static bool IsImportedMeshTextureFailure(Exception exception) =>
        exception is InvalidOperationException or IOException or InvalidDataException or NotSupportedException;

    private void UpdateHeightMapFromC3D()
    {
        if (c3dSample is null || c3dSample.Points.Length == 0)
        {
            viewModel.ClearHeightMap();
            return;
        }

        const int pixelWidth = 240;
        const int pixelHeight = 72;
        var pixels = C3DHeightMapRasterizer.CreatePixels(c3dSample, pixelWidth, pixelHeight);

        var bitmap = BitmapSource.Create(
            pixelWidth,
            pixelHeight,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            pixelWidth * 4);
        bitmap.Freeze();

        viewModel.SetHeightMap(
            bitmap,
            c3dSample.Width,
            c3dSample.Height,
            c3dSample.Points.Length,
            c3dSample.Min,
            c3dSample.Max,
            c3dSample.Mean,
            pixelWidth,
            pixelHeight);
    }

    private void UpdateSectionProfileFromC3D()
    {
        if (c3dSample is null || c3dSample.Points.Length < 2)
        {
            viewModel.ClearSectionProfile();
            return;
        }

        var centerZ = c3dSample.Points.MinBy(point => Math.Abs(point.Position.Z)).Position.Z;
        var samples = c3dSample.Points
            .Where(point => Math.Abs(point.Position.Z - centerZ) < 0.0005f)
            .OrderBy(point => point.Position.X)
            .ToArray();

        if (samples.Length < 2)
        {
            viewModel.ClearSectionProfile();
            return;
        }

        var min = samples.Min(point => point.RawValue);
        var max = samples.Max(point => point.RawValue);
        var mean = samples.Average(point => point.RawValue);
        var rowIndex = EstimateProfileRowIndex(centerZ);
        viewModel.SetSectionProfile(
            "Thickness Coupon v1",
            rowIndex,
            samples.Length,
            min,
            max,
            mean,
            C3DSectionProfilePathBuilder.Build(samples, min, max));
    }

    private int EstimateProfileRowIndex(float z)
    {
        if (c3dSample is null || c3dSample.ZHalfExtent <= 0.0f)
        {
            return 0;
        }

        var normalized = (z + c3dSample.ZHalfExtent) / (c3dSample.ZHalfExtent * 2.0f);
        return (int)Math.Round(Math.Clamp(normalized, 0.0f, 1.0f) * (c3dSample.Height - 1));
    }

    private void ReloadDefaultC3DSample()
    {
        if (c3dSample is not { } currentSample) return;

        C3DHeightGrid renderSample;
        try
        {
            renderSample = currentSample.WithMaxRenderedPoints(viewModel.C3DMaxRenderedPoints);
        }
        catch (Exception ex) when (ex is ArgumentException or OverflowException)
        {
            viewModel.ViewerStatus = $"C3D render-density update failed; current source retained: {ex.Message}";
            return;
        }

        c3dSample = renderSample;
        SetC3DSampleStatus(preserveInspectionState: true);
    }

}

public sealed record C3DSourceLoadPerformance(
    C3DHeightGridLoadPerformance Grid,
    double TopologyMilliseconds,
    double PositionsMilliseconds,
    double WorkerMilliseconds,
    double ApplyMilliseconds)
{
    public bool ReusedGrid { get; init; }
    public C3DSourceApplyPerformance? ApplyDetail { get; init; }
}

public sealed record C3DSourceApplyPerformance(
    double SourceStateMilliseconds,
    double ClearStateMilliseconds,
    double SampleStatusMilliseconds,
    double SceneMilliseconds,
    double DisplayMilliseconds,
    double AlignmentMilliseconds,
    double StatusMilliseconds,
    double FinalRenderMilliseconds,
    double TotalMilliseconds,
    int RenderRequestCount,
    int SuppressedRenderRequestCount,
    int RenderExecutionCount,
    double RenderExecutionMilliseconds,
    int DisplayListBuildCount,
    string LastDisplayListBuildReason);
