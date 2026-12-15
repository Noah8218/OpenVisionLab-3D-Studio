using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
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
    /// <summary>Optional timings for explicit draws on this Viewer, in Stopwatch ticks.</summary>
    public event Action<string, long, long>? FrameTimingForSmoke;

    /// <summary>Captures cache sample sizes and renderer lifetime counters for the shell smoke test.</summary>
    public object CaptureC3DMemoryForSmoke()
    {
        var (cachedGrids, cachedSampleBytes) = C3DSourceLoadCache.CaptureSampleMemoryForSmoke();
        var grid = c3dSample;
        return new
        {
            cachedGrids,
            cachedSampleBytes,
            currentGridBytes = grid is null ? 0L : (long)grid.Width * grid.Height * sizeof(float),
            textureUploads = importedMeshTextureState.UploadCount,
            textureReleases = importedMeshTextureState.ReleaseCount,
            textureReleaseFailures = importedMeshTextureState.ReleaseFailureCount,
            gpuBufferUploads = c3dGpuTelemetry.UploadCount,
            gpuBufferReleases = c3dGpuTelemetry.ReleaseCount,
            gpuBufferReleaseFailures = c3dGpuTelemetry.ReleaseFailureCount
        };
    }

    private void WriteSceneContracts(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var displaySettings = viewModel.Display.EffectiveSettings;
        var c3dRenderProxyForContract = c3dSample is null ? null : GetC3DRenderProxy();
        var geometryRenderBridge = displaySettings.Source switch
        {
            ViewerDisplaySourceKind.C3DHeightGrid => "SharpGLC3DSampledGrid",
            ViewerDisplaySourceKind.ImportedTriangleMesh => "SharpGLImportedTriangleMesh",
            _ => "Pending"
        };
        var lines = new List<string>
        {
            viewModel.SceneContractSummary,
            "SourceEntities"
        };

        lines.AddRange(viewModel.SourceEntities.Select(InspectionContractText.FormatSourceEntity));
        lines.Add("EntityLayers");
        lines.AddRange(viewModel.EntityLayers.Select(InspectionContractText.FormatEntityLayer));
        lines.Add(InspectionContractText.PreviewToolResultMarker);
        var result = viewModel.PreviewToolResult;
        lines.Add(InspectionContractText.FormatToolResult(result));
        lines.Add(InspectionContractText.PreviewMetricsMarker);
        lines.AddRange(result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.PreviewOverlaysMarker);
        lines.AddRange(result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        lines.Add("ColorScaleLegend");
        lines.Add($"DeviationLegend|visible={viewModel.DeviationLegendVisible}|{viewModel.DeviationLegendStatus}|{viewModel.DeviationLegendPeak}|{viewModel.DeviationLegendTolerance}|{viewModel.DeviationLegendScale}");
        lines.Add($"PointCloudColorLegend|visible={viewModel.PointCloudColorLegendVisible}|{viewModel.PointCloudColorLegendLow}|{viewModel.PointCloudColorLegendHigh}|{viewModel.PointCloudColorLegendScale}");
        lines.Add($"C3DHeightDistribution|visible={viewModel.C3DHeightDistributionVisible}|overlayVisible=False|sourceSha256={CleanContractText(viewModel.C3DHeightDistributionSourceSha256)}|colorMapId={CleanContractText(viewModel.SelectedColorMode)}|bins={viewModel.C3DHeightDistributionBinCount}|binSum={viewModel.C3DHeightDistributionBinSum}|valid={viewModel.C3DHeightDistributionValidSampleCount}|missing={viewModel.C3DHeightDistributionMissingSampleCount}|minRaw={FormatPreciseContractNumber(viewModel.C3DHeightDistributionMinimumRaw)}|meanRaw={FormatPreciseContractNumber(viewModel.C3DHeightDistributionMeanRaw)}|maxRaw={FormatPreciseContractNumber(viewModel.C3DHeightDistributionMaximumRaw)}|peakLowerRaw={FormatPreciseContractNumber(viewModel.C3DHeightDistributionPeakLowerRaw)}|peakUpperRaw={FormatPreciseContractNumber(viewModel.C3DHeightDistributionPeakUpperRaw)}|peakFraction={FormatPreciseContractNumber(viewModel.C3DHeightDistributionPeakFraction)}|constant={viewModel.C3DHeightDistributionIsConstant}|unit=raw-height|rangeMode={(viewModel.C3DHeightColorRangeAuto ? "auto" : "manual")}|colorMinRaw={FormatPreciseContractNumber(viewModel.C3DHeightColorMinimumRaw)}|colorMaxRaw={FormatPreciseContractNumber(viewModel.C3DHeightColorMaximumRaw)}|displayOnly=True|physicalScale=Unverified|hitTest=False");
        lines.Add(viewModel.CreateHeightRangeContractLine());
        lines.Add("RenderControls");
        lines.Add($"PointSize|value={viewModel.PointSize.ToString("F1", CultureInfo.InvariantCulture)}");
        lines.Add($"ColorMode|mode={CleanContractText(viewModel.SelectedColorMode)}");
        lines.Add($"DisplaySettings|sourceId={displaySettings.Source}|activeSource={CleanContractText(viewModel.Display.ActiveSource)}|geometryStyleId={displaySettings.GeometryStyle}|geometryStyle={CleanContractText(viewModel.Display.EffectiveGeometryStyle)}|geometrySelectable={viewModel.Display.CanSelectGeometryStyle}|availableGeometry={CleanContractText(string.Join(",", viewModel.Display.AvailableGeometryStyles))}|colorMapId={displaySettings.ColorMap}|colorMap={CleanContractText(viewModel.Display.EffectiveColorMap)}|colorSelectable={viewModel.Display.CanSelectColorMap}|availableColorMaps={CleanContractText(string.Join(",", viewModel.Display.AvailableColorMaps))}|fallbackApplied={viewModel.Display.FallbackApplied}|fallback={CleanContractText(viewModel.Display.FallbackSummary)}|displayOnly={displaySettings.IsDisplayOnly}|renderBridge=ColorCompatibilitySnapshot|geometryRenderBridge={geometryRenderBridge}");
        var selectedDiagnosticChannel = viewModel.Display.SelectedDiagnosticChannel;
        var diagnosticChannelOptions = string.Join(",", viewModel.Display.DiagnosticChannelOptions.Select(option =>
            $"{option.Channel}:{option.State}:selectable={option.IsSelectable}"));
        lines.Add($"DiagnosticChannel|selected={CleanContractText(selectedDiagnosticChannel?.Channel.ToString() ?? "(none)")}|selectable={viewModel.Display.CanSelectDiagnosticChannel}|options={CleanContractText(diagnosticChannelOptions)}|summary={CleanContractText(viewModel.Display.DiagnosticChannelSummary)}|displayOnly=True");
        lines.Add($"MeasurementOverlay|visible={viewModel.MeasurementVisible}");
        var surfaceMatch = viewModel.WorkbenchSurfaceMatch;
        lines.Add(surfaceMatch is null
            ? "SurfaceMatchOverlay|visible=False|displayOnly=True|acceptancePolicy=none"
            : $"SurfaceMatchOverlay|visible={viewModel.SurfaceMatchEvidenceVisible}|state={surfaceMatch.PoseResult.State}|modelSha256={surfaceMatch.ModelContentSha256}|sceneSha256={surfaceMatch.SceneContentSha256}|poseSha256={surfaceMatch.PoseResult.ContentSha256}|overlaySha256={surfaceMatch.Overlay?.ContentSha256 ?? "(none)"}|executionSha256={surfaceMatch.ContentSha256}|coverage={FormatPreciseContractNumber(surfaceMatch.PoseResult.Coverage.CoverageRatio)}|rmse={(surfaceMatch.PoseResult.Coverage.InlierRmse is { } rmse ? FormatPreciseContractNumber(rmse) : "unavailable")}|points={surfaceMatch.Overlay?.TransformedPoints.Length ?? 0}|triangles={surfaceMatch.Overlay?.Triangles.Length ?? 0}|displayOnly=True|acceptancePolicy=none");
        lines.Add($"RenderDensity|mode={viewModel.SelectedRenderDensity}|maxRenderedPoints={viewModel.C3DMaxRenderedPoints}|maxLazSampledPoints={viewModel.LazMaxSampledPoints}|maxImportedMeshTriangles={viewModel.ImportedMeshMaxRenderedTriangles}|maxNominalActualDisplaySamples={viewModel.NominalActualMaxDisplaySamples}|renderedC3DPoints={c3dSample?.Points.Length ?? 0}|sampledLazPoints={lazPointCloud?.SampledPointView.Count ?? 0}|renderedImportedMeshTriangles={GetImportedMeshRenderedTriangleCount()}|summary={viewModel.RenderDensitySummary}");
        lines.Add(c3dSample is null
            ? "C3DMap|loaded=False|displayFrame=NotAvailable|physicalScale=Unverified"
            : string.Create(
                CultureInfo.InvariantCulture,
                $"C3DMap|loaded=True|displayFrame=right-handed-y-up|x=column|y=raw-height|z=row|modelUnit=unitless|rawUnit=raw-height|horizontalSpan={C3DHeightGrid.ViewerHorizontalSpan:R}|horizontalScale={c3dSample.HorizontalScale:R}|heightScale={C3DHeightGrid.ViewerHeightScale:R}|heightEmphasis={viewModel.C3DHeightEmphasis}|heightCenterRaw={c3dSample.Mean:R}|stride={c3dSample.PointStride}|physicalScale=Unverified"));
        lines.Add(c3dRenderProxyForContract is null
            ? "C3DRenderProxy|loaded=False"
            : $"C3DRenderProxy|loaded=True|points={c3dRenderProxyForContract.Points.Length}|triangles={c3dRenderProxyForContract.TriangleCount}|edges={c3dRenderProxyForContract.EdgeCount}|gridEdges={c3dRenderProxyForContract.GridEdgeCount}|mediumGridEdges={c3dRenderProxyForContract.InteractionGridEdgeCount}|coarseGridEdges={c3dRenderProxyForContract.CoarseInteractionGridEdgeCount}|mediumLineInterval={C3DHeightGridRenderProxy.MediumWireframeLineInterval}|coarseLineInterval={C3DHeightGridRenderProxy.CoarseWireframeLineInterval}|surfaceEdges={c3dRenderProxyForContract.SurfaceEdgeCount}|surfaceEdgeInterval={C3DHeightGridRenderProxy.SurfaceEdgeSampleInterval}|topology=sampled-grid-neighbors|effectiveStyle={displaySettings.GeometryStyle}|renderCache={(c3dGpuBuffersAvailable ? "OpenGLVboIbo" : "OpenGLDisplayListFallback")}|renderCacheReady={c3dGpuBuffersAvailable || c3dDisplayListId != 0}|gpuBufferReady={c3dGpuBuffersAvailable}|wireframeLod={interactionWireframeLodLevel}|interactionLodActive={interactionWireframeLodActive}|displayOnly=True|measurementGeometry=SourceCells");
        lines.Add($"OpenGLCapabilities|vendor={CleanContractText(openGLVendor)}|renderer={CleanContractText(openGLRenderer)}|version={CleanContractText(openGLVersion)}|c3dPath={(c3dGpuBuffersAvailable ? "VBO+IBO+DrawElements" : "DisplayListFallback")}|usage=GL_STATIC_DRAW|uploads={c3dGpuTelemetry.UploadCount}|draws={c3dGpuTelemetry.DrawCount}|uploadedBytes={c3dGpuTelemetry.UploadedBytes}|lastUploadMs={FormatContractNumber(c3dGpuTelemetry.LastUploadMilliseconds)}|fallbacks={c3dGpuTelemetry.FallbackCount}|failure={CleanContractText(c3dGpuTelemetry.LastFailure)}");
        var managedOpenGLHandlesCleared = c3dGpuBuffers is null
            && c3dDisplayListId == 0
            && c3dInteractionDisplayListId == 0
            && importedMeshTextureState.TextureId == 0;
        var renderContextProvider = Viewport.OpenGL.RenderContextProvider;
        var renderContextHandleActive = renderContextProvider is { RenderContextHandle: var activeRenderHandle }
            && activeRenderHandle != IntPtr.Zero;
        lines.Add($"OpenGLResourceLifetime|disposed={IsDisposed}|c3dGpuActive={c3dGpuBuffers is not null}|c3dGpuAvailable={c3dGpuBuffersAvailable}|c3dGpuReleases={c3dGpuTelemetry.ReleaseCount}|c3dGpuReleaseFailures={c3dGpuTelemetry.ReleaseFailureCount}|displayListReleases={c3dDisplayListReleaseCount}|displayListReleaseFailures={c3dDisplayListReleaseFailureCount}|meshTextureReleases={importedMeshTextureState.ReleaseCount}|meshTextureReleaseFailures={importedMeshTextureState.ReleaseFailureCount}|retirementAttempts={openGLResourceRetirementTelemetry.AttemptCount}|retirementCallbacks={openGLResourceRetirementTelemetry.CallbackCount}|retirementContextUnavailable={openGLResourceRetirementTelemetry.ContextUnavailableCount}|retirementFailures={openGLResourceRetirementTelemetry.FailureCount}|managedHandlesCleared={managedOpenGLHandlesCleared}|renderContextDisposeAttempted={renderContextLifetime.DisposeAttempted}|renderContextDisposeUnavailable={renderContextLifetime.DisposeUnavailable}|renderContextDisposed={renderContextLifetime.DisposeSucceeded}|renderContextDisposeAttempts={renderContextLifetime.DisposeAttempts}|renderContextDisposeFailures={renderContextLifetime.DisposeFailures}|renderContextDisposeFailureType={CleanContractText(renderContextLifetime.FailureType)}|renderContextHandleActive={renderContextHandleActive}");
        lines.Add($"PointCloudPerformance|loadMs={FormatContractNumber(viewModel.LazLoadMilliseconds)}|samplePercent={FormatContractNumber(viewModel.LazSamplePercent)}|sampleStride={viewModel.LazSampleStride}|summary={CleanContractText(viewModel.LazSamplingSummary)}");
        lines.Add($"PointCloudLoadLifecycle|running={viewModel.IsLazPointCloudLoading}|progress={FormatContractNumber(viewModel.LazPointCloudLoadProgress)}|requests={lazPointCloudLoadTelemetry.LoadRequestCount}|densityEventReloads={lazPointCloudLoadTelemetry.DensityEventReloadCount}|smokeReloads={lazPointCloudLoadTelemetry.SmokeReloadCount}|decodes={lazPointCloudLoadTelemetry.DecodeCount}|cacheHits={lazPointCloudLoadTelemetry.CacheHitCount}|cancellations={lazPointCloudLoadTelemetry.CancellationCount}|progressUpdates={lazPointCloudLoadTelemetry.ProgressUpdateCount}|lastProgress={FormatContractNumber(lazPointCloudLoadTelemetry.LastProgress)}|progressCapture={smokeLazProgressScreenshotCaptured}");
        var lazCacheSnapshot = lazPointCloudCache.GetSnapshot();
        lines.Add($"PointCloudCacheMemory|source={CleanContractText(lazCacheSnapshot.SourcePath ?? "(none)")}|entries={lazCacheSnapshot.EntryCount}|capacity={lazCacheSnapshot.Capacity}|byteBudget={lazCacheSnapshot.ByteBudget}|cachedSampledPoints={lazCacheSnapshot.SampledPointCount}|estimatedSampledPointBytes={lazCacheSnapshot.EstimatedSampledPointBytes}|sourceBytes={lazCacheSnapshot.SourceByteLength}|sourceSha256={CleanContractText(lazCacheSnapshot.SourceContentSha256 ?? "(none)")}|scope=managed-sampled-array-payload-only|processMemory=Unverified|nativeGpu=Unverified");
        lines.Add("ImportedMesh");
        lines.Add(CreateImportedMeshContractLine());
        var normalQuality = viewModel.Display.ImportedMeshNormalQuality;
        lines.Add($"NormalDiagnostic|state={normalQuality?.State.ToString() ?? "Unavailable"}|dense={normalQuality?.IsDense ?? false}|usable={viewModel.Display.IsImportedMeshNormalDisplayable}|normalCount={normalQuality?.NormalCount ?? 0}|positionCount={normalQuality?.PositionCount ?? 0}|selected={viewModel.Display.EffectiveSettings.ColorMap == ViewerColorMap.Normal}|source=declared-vertex-normals|displayOnly=True|evidence={CleanContractText(normalQuality?.Evidence ?? "No declared normal-quality report is available.")}");
        lines.Add("ImportedPointCloud");
        lines.Add(CreateLazContractLine());
        lines.Add(CreateLazLoadPlanContractLine());
        lines.Add($"ViewerInternalHud|detailsVisible={viewModel.HudDetailsVisible}|importedMeshDetailsVisible={viewModel.ImportedMeshHudDetailsVisible}|lazDetailsVisible={viewModel.LazHudDetailsVisible}");
        var nominalActual = viewModel.NominalActual;
        var nominalActualInput = viewModel.NominalActualInput;
        var nominalActualResult = nominalActual.PreviewResult;
        lines.Add("NominalActualComparison");
        lines.Add($"NominalActualViewModel|type={nameof(NominalActualComparisonViewModel)}|state={nominalActual.State}|inputsReady={nominalActual.InputsReady}|outputEnabled={nominalActual.OutputEnabled}|canEdit={nominalActual.CanEdit}|canPreview={nominalActual.CanPreview}|canCancel={nominalActual.CanCancel}|canPublish={nominalActual.CanPublish}|actualVisible={nominalActual.ActualVisible}|nominalVisible={nominalActual.NominalVisible}|hudVisible={nominalActual.HudVisible}|legendVisible={nominalActual.LegendVisible}|distributionVisible={nominalActual.DistributionVisible}|typedResult={nominalActual.PreviewResult is not null}|lowerTolerance={FormatContractNumber(nominalActual.LowerTolerance)}|upperTolerance={FormatContractNumber(nominalActual.UpperTolerance)}|inputFingerprint={CleanContractText(nominalActual.CurrentInputFingerprint)}|previewFingerprint={CleanContractText(nominalActual.CompletedPreviewFingerprint)}|publishedFingerprint={CleanContractText(nominalActual.PublishedPreviewFingerprint)}");
        lines.Add($"NominalActualSummary|state={CleanContractText(nominalActual.StateSummary)}|validation={CleanContractText(nominalActual.ValidationSummary)}|actual={CleanContractText(nominalActual.ActualSourceSummary)}|nominal={CleanContractText(nominalActual.NominalSourceSummary)}|query={CleanContractText(nominalActual.QuerySourceSummary)}|frame={CleanContractText(nominalActual.FrameSummary)}|alignment={CleanContractText(nominalActual.AlignmentSummary)}|result={CleanContractText(nominalActual.ResultSummary)}|evidence={CleanContractText(nominalActual.EvidenceSummary)}");
        lines.Add(nominalActualInput is null
            ? "NominalActualInput|configured=False"
            : $"NominalActualInput|configured=True|step={CleanContractText(nominalActualInput.StepId)}|direction={NominalActualComparisonInput.Direction}|unit={CleanContractText(nominalActualInput.Unit)}|frame={CleanContractText(nominalActualInput.FrameId)}|alignment={CleanContractText(nominalActualInput.AlignmentId)}|actualId={CleanContractText(nominalActualInput.ActualSource.Id)}|actualBytes={nominalActualInput.ActualSource.ByteLength}|actualSha256={nominalActualInput.ActualSource.Sha256}|nominalId={CleanContractText(nominalActualInput.NominalSource.Id)}|nominalBytes={nominalActualInput.NominalSource.ByteLength}|nominalSha256={nominalActualInput.NominalSource.Sha256}|queryId={CleanContractText(nominalActualInput.QuerySource.Id)}|queryBytes={nominalActualInput.QuerySource.ByteLength}|querySha256={nominalActualInput.QuerySource.Sha256}|sourceFingerprint={nominalActualInput.SourceFingerprint}");
        lines.Add(nominalActualResult is null
            ? "NominalActualResult|available=False"
            : $"NominalActualResult|available=True|status={nominalActualResult.Status}|message={CleanContractText(nominalActualResult.Message)}|executionFingerprint={nominalActualResult.Input.ExecutionFingerprint}|points={nominalActualResult.ComparedPointCount}|below={nominalActualResult.BelowLowerToleranceCount}|within={nominalActualResult.WithinToleranceCount}|above={nominalActualResult.AboveUpperToleranceCount}|directSign={nominalActualResult.DirectSignResolvedCount}|robustRecovered={nominalActualResult.RobustSignRecoveredCount}|indexMs={FormatContractNumber(nominalActualResult.IndexElapsed.TotalMilliseconds)}|calculationMs={FormatContractNumber(nominalActualResult.CalculationElapsed.TotalMilliseconds)}|totalMs={FormatContractNumber(nominalActualResult.TotalElapsed.TotalMilliseconds)}|fullQuery=True");
        if (nominalActualResult is not null)
        {
            lines.Add($"NominalActualSignedStatistics|count={nominalActualResult.Signed.Count}|min={FormatPreciseContractNumber(nominalActualResult.Signed.Minimum)}|max={FormatPreciseContractNumber(nominalActualResult.Signed.Maximum)}|mean={FormatPreciseContractNumber(nominalActualResult.Signed.Mean)}|stdPopulation={FormatPreciseContractNumber(nominalActualResult.Signed.StandardDeviationPopulation)}|rms={FormatPreciseContractNumber(nominalActualResult.Signed.RootMeanSquare)}|unit={CleanContractText(nominalActualResult.Input.Unit)}");
            lines.Add($"NominalActualUnsignedStatistics|count={nominalActualResult.Unsigned.Count}|min={FormatPreciseContractNumber(nominalActualResult.Unsigned.Minimum)}|max={FormatPreciseContractNumber(nominalActualResult.Unsigned.Maximum)}|mean={FormatPreciseContractNumber(nominalActualResult.Unsigned.Mean)}|stdPopulation={FormatPreciseContractNumber(nominalActualResult.Unsigned.StandardDeviationPopulation)}|rms={FormatPreciseContractNumber(nominalActualResult.Unsigned.RootMeanSquare)}|unit={CleanContractText(nominalActualResult.Input.Unit)}");
            lines.Add($"NominalActualDisplaySampling|samples={nominalActualResult.DisplaySamples.Count}|stride={nominalActualResult.DisplaySampleStride}|measuredPoints={nominalActualResult.ComparedPointCount}|metricsIndependent=True|colorScale=zero-centred-blue-white-red");
        }
        lines.Add($"NominalActualDisplayDensityState|current={CleanContractText(nominalActual.CurrentDisplayDensity)}|currentBudget={nominalActual.CurrentDisplaySampleBudget}|next={CleanContractText(nominalActual.NextPreviewDisplayDensity)}|nextBudget={nominalActual.NextPreviewDisplaySampleBudget}|changePending={nominalActual.DisplaySamplingChangePending}|explicitPreviewRequired={nominalActual.DisplaySamplingChangePending}|currentSummary={CleanContractText(nominalActual.CurrentDisplaySamplingSummary)}|nextSummary={CleanContractText(nominalActual.NextPreviewSamplingSummary)}");
        lines.Add(nominalActual.SelectedDeviation is not { } selectedDeviation
            ? "NominalActualSelectedDeviation|selected=False"
            : $"NominalActualSelectedDeviation|selected=True|queryIndex={selectedDeviation.QueryPointIndex}|position={FormatVector(selectedDeviation.Position)}|signedDeviation={FormatPreciseContractNumber(selectedDeviation.SignedDeviation)}|unsignedDeviation={FormatPreciseContractNumber(selectedDeviation.UnsignedDeviation)}|nominalTriangleIndex={selectedDeviation.NominalTriangleIndex}|closestNominal={FormatVector(selectedDeviation.ClosestNominalPoint)}|toleranceStatus={CleanContractText(nominalActual.SelectedDeviationToleranceStatus)}|robustSignRecovered={selectedDeviation.RobustSignRecovered}|actualId={CleanContractText(nominalActualResult!.Input.ActualSource.Id)}|queryId={CleanContractText(nominalActualResult.Input.QuerySource.Id)}|unit={CleanContractText(nominalActualResult.Input.Unit)}");
        lines.Add($"ViewerStatus|summary={CleanContractText(viewModel.ViewerStatus)}|smokeExitCode={smokeScenario.ExitCode}");
        lines.Add($"CoordinateFrame|visible=True|summary={CleanContractText(viewModel.CoordinateFrameSummary)}");
        lines.Add($"Camera|yaw={FormatContractNumber(viewModel.YawDegrees)}|pitch={FormatContractNumber(viewModel.PitchDegrees)}|distance={FormatContractNumber(viewModel.CameraDistance)}|target={FormatVector(GetCameraTarget())}|summary={CleanContractText(viewModel.BottomStatus)}");
        var cameraEye = GetCameraPosition();
        var cameraTarget = GetCameraTarget();
        lines.Add($"OrientationTriad|visible={OrientationTriadPanel.Visibility == Visibility.Visible}|frame=viewer-display/right-handed-y-up|cameraAware=True|x={FormatVector2(CameraMath.ProjectWorldDirectionToScreen(Vector3.UnitX, cameraEye, cameraTarget))}|y={FormatVector2(CameraMath.ProjectWorldDirectionToScreen(Vector3.UnitY, cameraEye, cameraTarget))}|z={FormatVector2(CameraMath.ProjectWorldDirectionToScreen(Vector3.UnitZ, cameraEye, cameraTarget))}|hitTest={OrientationTriadPanel.IsHitTestVisible}");
        lines.Add(CreatePointerInputRegressionContractLine());
        lines.Add($"SelectionMode|value={viewModel.SelectedSelectionMode}");
        lines.Add($"PickCoordinate|value={CleanContractText(viewModel.PickCoordinate)}");
        lines.Add(CreateImportedMeshPickContractLine());
        lines.Add(CreateImportedMeshSurfaceOverlayContractLine());
        lines.Add(CreateLazPickContractLine());
        lines.Add($"Performance|fps={FormatContractNumber(viewModel.ViewportFps)}|drawMs={FormatContractNumber(viewModel.ViewportDrawMilliseconds)}|summary={CleanContractText(viewModel.PerformanceSummary)}");
        lines.Add($"PerformanceSmoke|configured={smokeScenario.RenderFrameCount > 0}|requestedFrames={smokeScenario.RenderFrameCount}|completedFrames={smokeScenario.RenderFramesCompleted}|finite={double.IsFinite(viewModel.ViewportFps) && double.IsFinite(viewModel.ViewportDrawMilliseconds)}|interactionLodRequested={smokeScenario.InteractionLodRequested}|interactionLodActive={interactionWireframeLodActive}|measurement=SharpGL.DoRender");
        lines.Add("TransformAlignment");
        lines.Add($"C3DTransform|entity={ViewerEntityIds.C3DEntityId}|tx={FormatContractNumber(viewModel.C3DModelTransform.TranslateX)}|ty={FormatContractNumber(viewModel.C3DModelTransform.TranslateY)}|tz={FormatContractNumber(viewModel.C3DModelTransform.TranslateZ)}|rx={FormatContractNumber(viewModel.C3DModelTransform.RotateXDegrees)}|ry={FormatContractNumber(viewModel.C3DModelTransform.RotateYDegrees)}|rz={FormatContractNumber(viewModel.C3DModelTransform.RotateZDegrees)}|scale={FormatContractNumber(viewModel.C3DModelTransform.Scale)}|summary={CleanContractText(viewModel.TransformSummary)}");
        lines.Add($"Alignment|summary={CleanContractText(viewModel.AlignmentSummary)}|mapping={CleanContractText(viewModel.CoordinateMappingSummary)}");
        lines.Add($"AlignmentWorkflow|summary={CleanContractText(viewModel.AlignmentWorkflowSummary)}");
        lines.Add("TwoPointMeasurement");
        lines.Add($"TwoPoint|visible={viewModel.TwoPointMeasurementVisible}|distance={FormatContractNumber(viewModel.TwoPointDistance)}|dx={FormatContractNumber(viewModel.TwoPointDeltaX)}|dy={FormatContractNumber(viewModel.TwoPointDeltaY)}|dz={FormatContractNumber(viewModel.TwoPointDeltaZ)}|heightDeltaRaw={FormatContractNumber(viewModel.TwoPointRawHeightDelta)}|summary={CleanContractText(viewModel.TwoPointMeasurementDetails)}");
        lines.Add($"HeightProfile|visible={viewModel.ProfileVisible}|validSamples={viewModel.ProfileValidSampleCount}|missingSamples={viewModel.ProfileMissingSampleCount}|summary={CleanContractText(viewModel.ProfileSummary)}|endpoints={CleanContractText(viewModel.ProfileEndpointSummary)}|range={CleanContractText(viewModel.ProfileRange)}|displayOnly=True|explicitPreviewRunUnchanged=True");
        lines.Add($"LAZAcceptance|visible={viewModel.LazSampleVisible}|summary={CleanContractText(viewModel.LazTwoPointAcceptanceSummary)}");
        lines.Add($"LAZAcceptanceParameters|visible={viewModel.LazSampleVisible}|expectedDistance={FormatContractNumber(viewModel.LazTwoPointExpectedDistance)}|distanceTolerance={FormatContractNumber(viewModel.LazTwoPointDistanceTolerance)}|expectedHeightDelta={FormatContractNumber(viewModel.LazTwoPointExpectedHeightDelta)}|heightDeltaTolerance={FormatContractNumber(viewModel.LazTwoPointHeightDeltaTolerance)}");
        lines.Add("ThicknessInspection");
        if (viewModel.ThicknessConfigured)
        {
            var thicknessStep = viewModel.CreateThicknessRecipeStep();
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                thicknessStep.Id,
                C3DThicknessRule.ToolName,
                thicknessStep.SourceEntityId,
                thicknessStep.RoiReferenceId,
                thicknessStep.Enabled)));
            lines.Add($"C3DThicknessStep|configured=True|id={thicknessStep.Id}|source={thicknessStep.SourceEntityId}|reference={thicknessStep.RoiReferenceId}|row={thicknessStep.Roi.Row}|column={thicknessStep.Roi.Column}|rowCount={thicknessStep.Roi.RowCount}|columnCount={thicknessStep.Roi.ColumnCount}|minimum={FormatContractNumber(thicknessStep.Acceptance.MinimumThickness)}|maximum={FormatContractNumber(thicknessStep.Acceptance.MaximumThickness)}|minimumValidSamples={thicknessStep.MinimumValidSamples}|unit={CleanContractText(thicknessStep.Unit)}|frame={CleanContractText(thicknessStep.FrameId)}|enabled={thicknessStep.Enabled}");
        }
        else
        {
            lines.Add("C3DThicknessStep|configured=False");
        }

        lines.Add($"C3DThickness|visible={viewModel.ThicknessVisible}|status={(viewModel.ThicknessVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|mean={FormatContractNumber(viewModel.ThicknessMean)}|minimum={FormatContractNumber(viewModel.ThicknessMinimumMeasured)}|maximum={FormatContractNumber(viewModel.ThicknessMaximumMeasured)}|range={FormatContractNumber(viewModel.ThicknessRange)}|validSamples={viewModel.ThicknessValidSampleCount}|below={viewModel.ThicknessBelowLowerLimitCount}|above={viewModel.ThicknessAboveUpperLimitCount}|summary={CleanContractText(viewModel.ThicknessSummary)}|details={CleanContractText(viewModel.ThicknessDetails)}");
        lines.Add("PointPairDimensionsInspection");
        var pointPairStep = viewModel.CreatePointPairDimensionsRecipeStep();
        if (pointPairStep is not null)
        {
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                pointPairStep.Id,
                PointPairDimensionsRule.ToolName,
                pointPairStep.SourceEntityId,
                $"{pointPairStep.First.Id},{pointPairStep.Second.Id}",
                pointPairStep.Enabled)));
            lines.Add($"PointPairDimensionsStep|configured=True|id={pointPairStep.Id}|source={pointPairStep.SourceEntityId}|first={pointPairStep.First.Id}@({pointPairStep.First.Row},{pointPairStep.First.Column})|second={pointPairStep.Second.Id}@({pointPairStep.Second.Row},{pointPairStep.Second.Column})|enabled={pointPairStep.Enabled}|expectedDistance={FormatContractNumber(pointPairStep.Acceptance.ExpectedDistance)}|distanceTolerance={FormatContractNumber(pointPairStep.Acceptance.DistanceTolerance)}|expectedWidth={FormatContractNumber(pointPairStep.Acceptance.ExpectedWidth)}|widthTolerance={FormatContractNumber(pointPairStep.Acceptance.WidthTolerance)}|expectedAngle={FormatContractNumber(pointPairStep.Acceptance.ExpectedElevationAngleDegrees)}|angleTolerance={FormatContractNumber(pointPairStep.Acceptance.ElevationAngleToleranceDegrees)}|unit={pointPairStep.Unit}");
        }
        else
        {
            lines.Add($"PointPairDimensionsStep|configured=False|references={viewModel.HasPointPairReferences}");
        }

        lines.Add($"PointPairDimensions|visible={viewModel.PointPairDimensionsVisible}|status={(viewModel.PointPairDimensionsVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|distance={FormatContractNumber(viewModel.PointPairDistance)}|width={FormatContractNumber(viewModel.PointPairWidth)}|angleDegrees={FormatContractNumber(viewModel.PointPairAngleDegrees)}|summary={CleanContractText(viewModel.PointPairDimensionsSummary)}|details={CleanContractText(viewModel.PointPairDimensionsDetails)}");
        lines.Add("GapFlushInspection");
        if (viewModel.GapFlushConfigured)
        {
            var gapFlushStep = viewModel.CreateGapFlushRecipeStep();
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                gapFlushStep.Id,
                GapFlushRule.ToolName,
                gapFlushStep.SourceEntityId,
                $"{gapFlushStep.LeftReferenceId},{gapFlushStep.RightReferenceId}",
                gapFlushStep.Enabled)));
            lines.Add($"GapFlushStep|configured=True|id={gapFlushStep.Id}|source={gapFlushStep.SourceEntityId}|leftReference={gapFlushStep.LeftReferenceId}|rightReference={gapFlushStep.RightReferenceId}|left={FormatContractRegion(gapFlushStep.LeftRegion)}|right={FormatContractRegion(gapFlushStep.RightRegion)}|expectedGap={FormatContractNumber(gapFlushStep.Acceptance.ExpectedGap)}|gapTolerance={FormatContractNumber(gapFlushStep.Acceptance.GapTolerance)}|expectedFlush={FormatContractNumber(gapFlushStep.Acceptance.ExpectedFlush)}|flushTolerance={FormatContractNumber(gapFlushStep.Acceptance.FlushTolerance)}|gapUnit={gapFlushStep.GapUnit}|flushUnit={gapFlushStep.FlushUnit}|maxSampledPoints={gapFlushStep.MaxSampledPoints}|enabled={gapFlushStep.Enabled}");
        }
        else
        {
            lines.Add("GapFlushStep|configured=False");
        }

        lines.Add($"GapFlush|visible={viewModel.GapFlushVisible}|status={(viewModel.GapFlushVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|gap={FormatContractNumber(viewModel.GapFlushGap)}|flush={FormatContractNumber(viewModel.GapFlushFlush)}|modelFlush={FormatContractNumber(viewModel.GapFlushModelFlush)}|leftCount={viewModel.GapFlushLeftPointCount}|rightCount={viewModel.GapFlushRightPointCount}|summary={CleanContractText(viewModel.GapFlushSummary)}|details={CleanContractText(viewModel.GapFlushDetails)}");
        lines.Add("VolumeInspection");
        if (viewModel.VolumeConfigured)
        {
            var volumeStep = viewModel.CreateVolumeRecipeStep();
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(volumeStep.Id, VolumeRule.ToolName, volumeStep.SourceEntityId, $"{volumeStep.ReferenceId},{volumeStep.MeasurementId}", volumeStep.Enabled)));
            lines.Add($"VolumeStep|configured=True|id={volumeStep.Id}|source={volumeStep.SourceEntityId}|reference={volumeStep.ReferenceId}|measurement={volumeStep.MeasurementId}|referenceRegion={FormatContractRegion(volumeStep.ReferenceRegion)}|measurementRegion={FormatContractRegion(volumeStep.MeasurementRegion)}|expectedNet={FormatContractNumber(volumeStep.ExpectedNetVolume)}|tolerance={FormatContractNumber(volumeStep.Tolerance)}|unit={volumeStep.Unit}|maxSampledPoints={volumeStep.MaxSampledPoints}|enabled={volumeStep.Enabled}");
        }
        else lines.Add("VolumeStep|configured=False");
        lines.Add($"Volume|visible={viewModel.VolumeVisible}|status={(viewModel.VolumeVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|above={FormatContractNumber(viewModel.VolumeAbove)}|below={FormatContractNumber(viewModel.VolumeBelow)}|net={FormatContractNumber(viewModel.VolumeNet)}|referenceSamples={viewModel.VolumeReferenceSampleCount}|measurementSamples={viewModel.VolumeMeasurementSampleCount}|summary={CleanContractText(viewModel.VolumeSummary)}|details={CleanContractText(viewModel.VolumeDetails)}");
        lines.Add("CrossSectionInspection");
        if (viewModel.CrossSectionConfigured)
        {
            var crossSectionStep = viewModel.CreateCrossSectionRecipeStep();
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(crossSectionStep.Id, CrossSectionDimensionsRule.ToolName, crossSectionStep.SourceEntityId, crossSectionStep.ReferenceId, crossSectionStep.Enabled)));
            lines.Add($"CrossSectionStep|configured=True|id={crossSectionStep.Id}|source={crossSectionStep.SourceEntityId}|reference={crossSectionStep.ReferenceId}|row={crossSectionStep.Row}|startColumn={crossSectionStep.StartColumn}|endColumn={crossSectionStep.EndColumn}|expectedWidth={FormatContractNumber(crossSectionStep.ExpectedWidth)}|widthTolerance={FormatContractNumber(crossSectionStep.WidthTolerance)}|expectedHeightRange={FormatContractNumber(crossSectionStep.ExpectedHeightRange)}|heightTolerance={FormatContractNumber(crossSectionStep.HeightTolerance)}|widthUnit={crossSectionStep.WidthUnit}|heightUnit={crossSectionStep.HeightUnit}|enabled={crossSectionStep.Enabled}");
        }
        else lines.Add("CrossSectionStep|configured=False");
        lines.Add($"CrossSection|visible={viewModel.CrossSectionVisible}|status={(viewModel.CrossSectionVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|width={FormatContractNumber(viewModel.CrossSectionWidth)}|heightRange={FormatContractNumber(viewModel.CrossSectionHeightRange)}|rawMinimum={FormatContractNumber(viewModel.CrossSectionRawMinimum)}|rawMaximum={FormatContractNumber(viewModel.CrossSectionRawMaximum)}|validSamples={viewModel.CrossSectionValidSampleCount}|summary={CleanContractText(viewModel.CrossSectionSummary)}|details={CleanContractText(viewModel.CrossSectionDetails)}");
        lines.Add("PlaneReferenceMeasurement");
        lines.Add($"PlaneReference|visible={viewModel.PlaneReferenceMeasurementVisible}|fit=least-squares-height-field|sampleBudget={C3DReferencePlaneFitCoordinator.MaxSampledPoints}|samples={viewModel.PlaneReferenceSampleCount}|normal=({FormatContractNumber(viewModel.PlaneReferenceNormalX)},{FormatContractNumber(viewModel.PlaneReferenceNormalY)},{FormatContractNumber(viewModel.PlaneReferenceNormalZ)})|rms={FormatContractNumber(viewModel.PlaneReferenceFitRms)}|signedDistance={FormatContractNumber(viewModel.PlaneReferenceSignedDistance)}|absoluteDistance={FormatContractNumber(viewModel.PlaneReferenceAbsoluteDistance)}|referenceY={FormatContractNumber(viewModel.PlaneReferenceY)}|targetY={FormatContractNumber(viewModel.PlaneReferenceTargetY)}|rawHeightDelta={FormatContractNumber(viewModel.PlaneReferenceRawHeightDelta)}|summary={CleanContractText(viewModel.PlaneReferenceMeasurementDetails)}");
        lines.Add("PlaneFlatnessInspection");
        if (viewModel.PlaneFlatnessConfigured)
        {
            var flatnessStep = viewModel.CreatePlaneFlatnessRecipeStep();
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                flatnessStep.Id,
                PlaneFlatnessRule.ToolName,
                flatnessStep.SourceEntityId,
                flatnessStep.ReferenceId,
                flatnessStep.Enabled)));
            lines.Add($"PlaneFlatnessStep|configured=True|id={flatnessStep.Id}|source={flatnessStep.SourceEntityId}|reference={flatnessStep.ReferenceId}|enabled={flatnessStep.Enabled}|roi={FormatContractRegion(flatnessStep.ReferenceRegion)}|tolerance={FormatContractNumber(flatnessStep.Tolerance)}|unit={flatnessStep.Unit}|maxSampledPoints={flatnessStep.MaxSampledPoints}");
        }
        else
        {
            lines.Add("PlaneFlatnessStep|configured=False");
        }

        lines.Add($"PlaneFlatness|visible={viewModel.PlaneFlatnessVisible}|status={(viewModel.PlaneFlatnessVisible ? viewModel.PreviewToolResult.Status : ResultStatus.NotRun)}|referenceSamples={viewModel.PlaneFlatnessReferenceSampleCount}|measurementSamples={viewModel.PlaneFlatnessMeasurementSampleCount}|minimum={FormatContractNumber(viewModel.PlaneFlatnessMinimumDeviation)}|maximum={FormatContractNumber(viewModel.PlaneFlatnessMaximumDeviation)}|flatness={FormatContractNumber(viewModel.PlaneFlatnessValue)}|rms={FormatContractNumber(viewModel.PlaneFlatnessRms)}|summary={CleanContractText(viewModel.PlaneFlatnessSummary)}");
        lines.Add("RoiStepMeasurement");
        lines.Add($"RoiStep|visible={viewModel.RoiStepMeasurementVisible}|mode={viewModel.RoiStepSelectionMode}|leftCount={viewModel.RoiStepLeftPointCount}|rightCount={viewModel.RoiStepRightPointCount}|leftMeanRaw={FormatContractNumber(viewModel.RoiStepLeftRawMean)}|rightMeanRaw={FormatContractNumber(viewModel.RoiStepRightRawMean)}|heightDeltaRaw={FormatContractNumber(viewModel.RoiStepRawHeightDelta)}|modelDeltaY={FormatContractNumber(viewModel.RoiStepModelHeightDelta)}|summary={CleanContractText(viewModel.RoiStepMeasurementDetails)}|edit={CleanContractText(viewModel.RoiStepEditSummary)}");
        lines.Add("RecipeState");
        lines.Add($"RecipeOutputPolicy|enabled={viewModel.RecipeOutputEnabled}|previewAllowed={viewModel.RecipeOutputEnabled}|publishAllowed={viewModel.RecipeOutputEnabled}|runPolicy=runner-owned");
        if (nominalActualInput is not null)
        {
            lines.Add($"RecipeType|value={NominalActualComparisonRecipe.SupportedRecipeType}|version=1.0");
            lines.Add($"RecipeTolerance|lower={FormatPreciseContractNumber(nominalActual.LowerTolerance)}|upper={FormatPreciseContractNumber(nominalActual.UpperTolerance)}|unit={CleanContractText(nominalActualInput.Unit)}");
            lines.Add($"RecipeSource|actual={CleanContractText(nominalActualInput.ActualSource.Id)}|nominal={CleanContractText(nominalActualInput.NominalSource.Id)}|query={CleanContractText(nominalActualInput.QuerySource.Id)}");
            lines.Add($"RecipeFrame|direction={NominalActualComparisonInput.Direction}|sampling={NominalActualComparisonRecipe.FullQuerySampling}|frame={CleanContractText(nominalActualInput.FrameId)}|alignment={CleanContractText(nominalActualInput.AlignmentId)}");
            lines.Add("RecipeValidation|summary=Validation: OK");
            lines.Add("RecipeParameterSummary|summary=Full-query metrics / display sampling independent");
            lines.Add("RecipeTransform|applicable=False|reason=alignment-contract-owned");
            lines.Add("RecipeRoiStep|configured=False");
        }
        else
        {
            lines.Add($"RecipeTolerance|value={viewModel.RecipePeakTolerance.ToString("F3", CultureInfo.InvariantCulture)}|unit={viewModel.RecipeSourceUnit}");
            lines.Add($"RecipeSource|name={viewModel.RecipeSourceName}|path={viewModel.RecipeSourcePath}");
            lines.Add($"RecipeValidation|summary={CleanContractText(string.IsNullOrWhiteSpace(viewModel.RecipeValidationSummary) ? "Validation: OK" : viewModel.RecipeValidationSummary)}");
            lines.Add($"RecipeParameterSummary|summary={CleanContractText(viewModel.RecipeParameterSummary)}");
            lines.Add($"RecipeTransform|tx={FormatContractNumber(viewModel.C3DModelTransform.TranslateX)}|ty={FormatContractNumber(viewModel.C3DModelTransform.TranslateY)}|tz={FormatContractNumber(viewModel.C3DModelTransform.TranslateZ)}|rx={FormatContractNumber(viewModel.C3DModelTransform.RotateXDegrees)}|ry={FormatContractNumber(viewModel.C3DModelTransform.RotateYDegrees)}|rz={FormatContractNumber(viewModel.C3DModelTransform.RotateZDegrees)}|scale={FormatContractNumber(viewModel.C3DModelTransform.Scale)}");
            lines.Add(roiEditingSession.CreateCurrentRoiStepRecipe() is { } roiStep
                ? $"RecipeRoiStep|configured=True|mode={roiStep.Mode}|maxSampledPoints={roiStep.MaxSampledPoints}|left={FormatContractRegion(roiStep.Left)}|right={FormatContractRegion(roiStep.Right)}"
                : "RecipeRoiStep|configured=False");
        }
        lines.Add($"RecipeSave|summary={viewModel.RecipeSaveSummary}");
        lines.Add("LinkedViewHeightMap");
        lines.Add($"HeightMap|visible={viewModel.HeightMapVisible}|pixels={viewModel.HeightMapPixelWidth}x{viewModel.HeightMapPixelHeight}|summary={viewModel.HeightMapSummary.Replace('|', '/')}");
        lines.Add($"HeightMapRange|summary={viewModel.HeightMapRange.Replace('|', '/')}");
        lines.Add("LinkedViewProfile");
        lines.Add($"SectionProfile|visible={viewModel.SectionProfileVisible}|samples={viewModel.SectionProfileSampleCount}|summary={viewModel.SectionProfileSummary.Replace('|', '/')}");
        lines.Add($"SectionProfileRange|summary={viewModel.SectionProfileRange.Replace('|', '/')}");
        lines.Add("TeachingResultLabels");
        lines.AddRange(viewModel.TeachingResultLabels.Select(label => $"TeachingResultLabel|step={CleanContractText(label.StepId)}|metric={CleanContractText(label.MetricName)}|value={label.Value?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? "(none)"}|unit={CleanContractText(label.Unit)}|current={label.IsCurrent}|shown={label.IsVisible}|captionRendered={teachingResultCaptionCache.ContainsKey($"{label.StepId}|{label.MetricName}")}|source={label.Anchor.SourceBinding.ContentSha256}|row={label.Anchor.GridRectangle?.Row}|column={label.Anchor.GridRectangle?.Column}|caption={CleanContractText(label.Caption)}"));
        lines.Add("PublishedResultEntities");
        lines.AddRange(viewModel.ResultEntities.Select(InspectionContractText.FormatResultEntity));
        lines.Add("PublishedMetrics");
        lines.AddRange(viewModel.ResultEntities.SelectMany(entity => entity.Metrics.Select(metric =>
            InspectionContractText.FormatMetric(metric, entity.Id))));
        lines.Add("PublishedOverlays");
        lines.AddRange(viewModel.ResultEntities.SelectMany(entity => entity.Overlays.Select(overlay =>
            InspectionContractText.FormatOverlay(overlay, entity.Id))));

        File.WriteAllLines(path, lines);
    }

    private string FormatC3DPoint(HeightGridPoint point)
    {
        var aligned = TransformC3DPosition(point.Position);
        if (ModelTransformIsIdentity(viewModel.C3DModelTransform))
        {
            return string.Create(CultureInfo.InvariantCulture, $"{CameraMath.FormatPoint(point.Position)} | raw {point.RawValue:0.##}");
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"src {CameraMath.FormatPoint(point.Position)} -> aligned {CameraMath.FormatPoint(aligned)} | raw {point.RawValue:0.##}");
    }

    private void SetLazPick(LazPointCloudPoint point, string status)
    {
        selectedLazPoint = point;
        var summary = FormatLazPoint(point);
        viewModel.SelectedEntity = "Public LAZ/LAS Point Cloud";
        viewModel.SelectedSelectionMode = "Point";
        viewModel.PickCoordinate = summary;
        viewModel.SelectionSummary = $"LAZ/LAS point: {summary}";
        viewModel.MeasurementSummary = $"LAZ/LAS point pick: {summary}";
        viewModel.ViewerStatus = status;
    }

    private void SetNominalActualDeviationPick(
        NominalActualDeviationSample sample,
        string status)
    {
        var comparison = viewModel.NominalActual;
        if (!comparison.SelectDeviation(sample))
        {
            viewModel.ViewerStatus = "Nominal/actual pick rejected: Preview sample is stale";
            return;
        }

        selectedImportedMeshPoint = null;
        selectedImportedMeshTriangleIndex = null;
        selectedImportedMeshSurfaceNormal = null;
        selectedLazPoint = null;
        viewModel.SelectedEntity = "Nominal / Actual Deviation Point";
        viewModel.SelectedSelectionMode = "Point";
        viewModel.PickCoordinate = string.Create(
            CultureInfo.InvariantCulture,
            $"query #{sample.QueryPointIndex:N0} | {CameraMath.FormatPoint(sample.Position)} | signed {sample.SignedDeviation:0.##} {comparison.PreviewResult!.Input.Unit}");
        viewModel.SelectionSummary = comparison.SelectedDeviationSummary;
        viewModel.MeasurementSummary = comparison.SelectedDeviationDetails;
        viewModel.ViewerStatus = status;
    }

    private void SetImportedMeshPick(
        Vector3 point,
        string status,
        string kind = "mesh point",
        int? triangleIndex = null,
        Vector3? surfaceNormal = null)
    {
        selectedImportedMeshPoint = point;
        selectedImportedMeshPickKind = kind;
        selectedImportedMeshTriangleIndex = triangleIndex;
        selectedImportedMeshSurfaceNormal = surfaceNormal;
        selectedLazPoint = null;
        var summary = FormatImportedMeshPoint(point, kind, surfaceNormal);
        var format = viewModel.ImportedMeshFormat;
        viewModel.SelectedEntity = format == "GLB" ? "Public GLB Mesh" : $"{format} Mesh";
        viewModel.SelectedSelectionMode = "Point";
        viewModel.PickCoordinate = summary;
        viewModel.SelectionSummary = $"{format} {kind}: {summary}";
        viewModel.MeasurementSummary = $"{format} pick: {summary}";
        viewModel.ViewerStatus = status;
    }

    private Vector3 FindImportedMeshSmokePickTarget()
    {
        var mesh = importedMesh!;
        var center = (mesh.Min + mesh.Max) * 0.5f;
        return mesh.Positions.MinBy(position => Vector3.DistanceSquared(position, center));
    }

    private Vector3 FindImportedMeshSmokeSurfacePickTarget()
    {
        var mesh = importedMesh!;
        var center = (mesh.Min + mesh.Max) * 0.5f;
        var best = FindImportedMeshSmokePickTarget();
        var bestDistanceSquared = Vector3.DistanceSquared(best, center);

        for (var i = 0; i + 2 < mesh.Indices.Length; i += 3)
        {
            var firstIndex = mesh.Indices[i];
            var secondIndex = mesh.Indices[i + 1];
            var thirdIndex = mesh.Indices[i + 2];
            if (!ImportedMeshIndexInRange(mesh, firstIndex) || !ImportedMeshIndexInRange(mesh, secondIndex) || !ImportedMeshIndexInRange(mesh, thirdIndex))
            {
                continue;
            }

            var centroid = (mesh.Positions[firstIndex] + mesh.Positions[secondIndex] + mesh.Positions[thirdIndex]) / 3.0f;
            var distanceSquared = Vector3.DistanceSquared(centroid, center);
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                best = centroid;
            }
        }

        return best;
    }

    private (Vector3 First, Vector3 Second) FindImportedMeshSmokeMeasurementPair()
    {
        var mesh = importedMesh!;
        var positions = mesh.Positions;
        var extent = mesh.Max - mesh.Min;
        var axis = extent.X >= extent.Y && extent.X >= extent.Z
            ? 0
            : extent.Y >= extent.Z ? 1 : 2;

        var first = positions[0];
        var second = positions[0];
        var minValue = AxisValue(first, axis);
        var maxValue = minValue;

        foreach (var position in positions)
        {
            var value = AxisValue(position, axis);
            if (value < minValue)
            {
                minValue = value;
                first = position;
            }
            else if (value > maxValue)
            {
                maxValue = value;
                second = position;
            }
        }

        return (first, second);
    }

    private static float AxisValue(Vector3 point, int axis) => axis switch
    {
        0 => point.X,
        1 => point.Y,
        _ => point.Z
    };

    private LazPointCloudPoint FindLazSmokePickTarget()
    {
        var metadata = lazPointCloud!.Metadata;
        var sourceCenter = new Vector3(
            (float)((metadata.MinX + metadata.MaxX) * 0.5),
            (float)((metadata.MinY + metadata.MaxY) * 0.5),
            (float)((metadata.MinZ + metadata.MaxZ) * 0.5));
        var viewerCenter = MapLazPosition(sourceCenter);
        return lazPointCloud.SampledPointView.MinBy(point => Vector3.DistanceSquared(MapLazPosition(point), viewerCenter));
    }

    private string FormatLazPoint(LazPointCloudPoint point)
    {
        var viewer = MapLazPosition(point);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"src {FormatLazSourceCoordinate(point, "0.##")} -> viewer {FormatDisplayVector(viewer)} | RGB {point.Red},{point.Green},{point.Blue}");
    }

    private static string FormatLazSourceCoordinate(LazPointCloudPoint point, string format = "G17")
    {
        var source = point.HasPreciseSourceCoordinate
            ? point.SourceCoordinate
            : new LazPointCloudSourceCoordinate(point.Position.X, point.Position.Y, point.Position.Z, 0);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"({source.X.ToString(format, CultureInfo.InvariantCulture)},{source.Y.ToString(format, CultureInfo.InvariantCulture)},{source.Z.ToString(format, CultureInfo.InvariantCulture)})");
    }

    private static string FormatImportedMeshPoint(
        Vector3 point,
        string kind = "mesh point",
        Vector3? surfaceNormal = null)
    {
        var summary = string.Create(
            CultureInfo.InvariantCulture,
            $"{kind} {FormatDisplayVector(point)}");
        if (surfaceNormal is not { } normal
            || !float.IsFinite(normal.X)
            || !float.IsFinite(normal.Y)
            || !float.IsFinite(normal.Z)
            || normal.LengthSquared() <= 0.0f)
        {
            return summary;
        }

        return string.Create(
            CultureInfo.InvariantCulture,
            $"{summary} | normal {FormatDisplayVector(Vector3.Normalize(normal))}");
    }

    private Vector3 TransformC3DPosition(Vector3 sourcePosition) =>
        viewModel.C3DModelTransform.Apply(sourcePosition);

    private Vector3 TransformC3DDisplayPosition(Vector3 sourcePosition) =>
        TransformC3DPosition(new Vector3(sourcePosition.X, sourcePosition.Y * viewModel.C3DHeightEmphasis, sourcePosition.Z));

    private static bool ModelTransformIsIdentity(ModelTransform transform) =>
        transform.TranslateX == 0.0
        && transform.TranslateY == 0.0
        && transform.TranslateZ == 0.0
        && transform.RotateXDegrees == 0.0
        && transform.RotateYDegrees == 0.0
        && transform.RotateZDegrees == 0.0
        && transform.Scale == 1.0;

    private static string FormatDisplayVector(Vector3 point) =>
        string.Create(CultureInfo.InvariantCulture, $"({point.X:0.##}, {point.Y:0.##}, {point.Z:0.##})");

    private static string FormatVector(Vector3 point) =>
        string.Create(CultureInfo.InvariantCulture, $"({point.X:F3}, {point.Y:F3}, {point.Z:F3})");

    private static string FormatVector2(Vector2 point) =>
        string.Create(CultureInfo.InvariantCulture, $"({point.X:F3}, {point.Y:F3})");

    private string CreateImportedMeshContractLine()
    {
        var format = CleanContractText(viewModel.ImportedMeshFormat);
        if (importedMesh is null)
        {
            return $"{format}|loaded=False|source={CleanContractText(viewModel.GlbSampleSourcePath)}|summary={CleanContractText(viewModel.GlbSampleSummary)}";
        }

        var normalQuality = viewModel.Display.ImportedMeshNormalQuality;
        return $"{format}|loaded=True|entity={MainWindowViewModel.GlbEntityId}|visible={viewModel.GlbSampleVisible}|source={CleanContractText(viewModel.GlbSampleSourcePath)}|vertices={importedMesh.Positions.Length}|triangles={importedMesh.TriangleCount}|renderedTriangles={GetImportedMeshRenderedTriangleCount()}|renderTriangleStride={GetImportedMeshRenderTriangleStride()}|vertexColors={importedMesh.VertexColors.Length}|usesVertexColors={importedMesh.HasVertexColors}|texCoords={importedMesh.TextureCoordinates.Length}|hasTexture={importedMesh.HasBaseColorTexture}|textureBytes={importedMesh.BaseColorTexture?.Bytes.Length ?? 0}|textureMime={importedMesh.BaseColorTexture?.MimeType ?? "(none)"}|normals={importedMesh.Normals.Length}|declaredNormals={importedMesh.DeclaredNormalCount}|normalQuality={normalQuality?.State.ToString() ?? "Unavailable"}|normalQualityUsable={viewModel.Display.IsImportedMeshNormalDisplayable}|textureUpload={CleanContractText(importedMeshTextureState.UploadSummary)}|textureUploads={importedMeshTextureState.UploadCount}|textureReleases={importedMeshTextureState.ReleaseCount}|min={FormatVector(importedMesh.Min)}|max={FormatVector(importedMesh.Max)}|summary={CleanContractText(viewModel.GlbSampleSummary)}";
    }

    private string CreateLazContractLine()
    {
        if (lazSample is null)
        {
            return $"LAZ|loaded=False|source={CleanContractText(viewModel.LazSampleSourcePath)}|summary={CleanContractText(viewModel.LazSampleSummary)}";
        }

        var common = $"LAZ|loaded=True|entity={ViewerEntityIds.LazEntityId}|visible={viewModel.LazSampleVisible}|source={CleanContractText(viewModel.LazSampleSourcePath)}|version={lazSample.Version}|pointFormat={lazSample.PointDataFormat}|rawPointFormat={lazSample.RawPointDataFormat}|compressed={lazSample.IsCompressed}|laszipVlr={lazSample.HasLaszipVlr}|points={lazSample.PointCount}|recordLength={lazSample.PointDataRecordLength}|offset={lazSample.PointDataOffset}|boundsX={FormatContractNumber(lazSample.MinX)}..{FormatContractNumber(lazSample.MaxX)}|boundsY={FormatContractNumber(lazSample.MinY)}..{FormatContractNumber(lazSample.MaxY)}|boundsZ={FormatContractNumber(lazSample.MinZ)}..{FormatContractNumber(lazSample.MaxZ)}";
        return lazPointCloud is null
            ? $"{common}|decoder=metadata-only|summary={CleanContractText(viewModel.LazSampleSummary)}"
            : $"{common}|decoder=points-decoded|decodedPoints={lazPointCloud.DecodedPointCount}|sampledPoints={lazPointCloud.SampledPointView.Count}|sampleStride={lazPointCloud.SampleStride}|rgb={lazPointCloud.HasRgb}|boundsMatch={lazPointCloud.BoundsMatch}|avgRgb={FormatContractNumber(lazPointCloud.AverageRed)},{FormatContractNumber(lazPointCloud.AverageGreen)},{FormatContractNumber(lazPointCloud.AverageBlue)}|summary={CleanContractText(viewModel.LazSampleSummary)}";
    }

    private string CreateLazLoadPlanContractLine()
    {
        var source = CleanContractText(viewModel.LazSampleSourcePath);
        var scope = CleanContractText(LazPointCloudLoadPlan.EstimateScope);
        if (lazSample is null)
        {
            return $"LAZLoadPlan|available=False|source={source}|reason=metadata-unavailable|scope={scope}";
        }

        try
        {
            var plan = LazPointCloudLoadPlan.Create(lazSample, viewModel.LazMaxSampledPoints);
            return $"LAZLoadPlan|available=True|source={source}|pointCount={plan.PointCount}|requestedSampleLimit={plan.RequestedSampleLimit}|sampledPointCount={plan.SampledPointCount}|sourceBytes={plan.SourceFileBytes}|estimatedDecodedRecordBytes={plan.EstimatedDecodedRecordBytes}|estimatedManagedSampleBytes={plan.EstimatedManagedSampleBytes}|estimatesSaturated={plan.EstimatesSaturated}|fullPointStreamDecodeRequired={plan.FullPointStreamDecodeRequired}|scope={scope}";
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            return $"LAZLoadPlan|available=False|source={source}|reason={CleanContractText(exception.Message)}|scope={scope}";
        }
    }

    private string CreateImportedMeshPickContractLine()
    {
        var format = CleanContractText(viewModel.ImportedMeshFormat);
        if (selectedImportedMeshPoint is not { } point)
        {
            return $"{format}Pick|selected=False";
        }

        var triangleIndex = selectedImportedMeshTriangleIndex?.ToString(CultureInfo.InvariantCulture) ?? "(none)";
        var normal = selectedImportedMeshSurfaceNormal is { } surfaceNormal ? FormatVector(surfaceNormal) : "(none)";
        return $"{format}Pick|selected=True|kind={CleanContractText(selectedImportedMeshPickKind)}|triangleIndex={triangleIndex}|normal={normal}|position={FormatVector(point)}|summary={CleanContractText(viewModel.PickCoordinate)}";
    }

    private string CreateImportedMeshSurfaceOverlayContractLine()
    {
        var format = CleanContractText(viewModel.ImportedMeshFormat);
        var visible = selectedImportedMeshPoint is not null
            && selectedImportedMeshTriangleIndex is not null
            && selectedImportedMeshSurfaceNormal is not null;
        var triangleIndex = selectedImportedMeshTriangleIndex?.ToString(CultureInfo.InvariantCulture) ?? "(none)";
        var normal = selectedImportedMeshSurfaceNormal is { } surfaceNormal ? FormatVector(surfaceNormal) : "(none)";
        return $"{format}SurfaceOverlay|visible={visible}|triangleIndex={triangleIndex}|normal={normal}|normalScale={FormatContractNumber(visible ? GetImportedMeshSurfaceOverlayScale() : double.NaN)}";
    }

    private string CreateLazPickContractLine()
    {
        if (selectedLazPoint is not { } point)
        {
            return "LAZPick|selected=False";
        }

        return $"LAZPick|selected=True|source={FormatLazSourceCoordinate(point)}|viewer={FormatVector(MapLazPosition(point))}|rgb={point.Red},{point.Green},{point.Blue}|summary={CleanContractText(viewModel.PickCoordinate)}";
    }

    private static string FormatContractNumber(double value) =>
        double.IsFinite(value) ? value.ToString("F3", CultureInfo.InvariantCulture) : "(pending)";

    private static string FormatPreciseContractNumber(double value) =>
        double.IsFinite(value) ? value.ToString("G17", CultureInfo.InvariantCulture) : "(pending)";

    private static string FormatContractRegion(HeightDeviationRecipeRoiRegion region) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"cx={region.CenterX:F3},cz={region.CenterZ:F3},halfWidth={region.HalfWidth:F3},halfDepth={region.HalfDepth:F3}");

    private static string CleanContractText(string value) => value.Replace('|', '/').Replace(Environment.NewLine, " ");

    private static void Quad(OpenGL gl, (double X, double Y, double Z) a, (double X, double Y, double Z) b, (double X, double Y, double Z) c, (double X, double Y, double Z) d)
    {
        gl.Vertex(a.X, a.Y, a.Z);
        gl.Vertex(b.X, b.Y, b.Z);
        gl.Vertex(c.X, c.Y, c.Z);
        gl.Vertex(d.X, d.Y, d.Z);
    }

    private static void Edge(OpenGL gl, (double X, double Y, double Z) a, (double X, double Y, double Z) b)
    {
        gl.Vertex(a.X, a.Y, a.Z);
        gl.Vertex(b.X, b.Y, b.Z);
    }

    // 원본 교체·선택 해제처럼 한 번의 작업 안에서 속성 변경이 여러 번 일어나는 구간은
    // 변경마다 RenderNow가 Viewport.DoRender를 동기 호출해 같은 장면을 수십 번 그렸다.
    // 이 구간에서는 요청만 기록해 두고 구간이 끝날 때 한 번만 그린다.
    private int renderBatchDepth;
    private bool renderBatchPending;

    private RenderBatchScope BeginRenderBatch()
    {
        renderBatchDepth++;
        return new RenderBatchScope(this);
    }

    private void EndRenderBatch()
    {
        if (renderBatchDepth == 0 || --renderBatchDepth != 0 || !renderBatchPending)
        {
            return;
        }

        renderBatchPending = false;
        RenderNow();
    }

    internal void RenderDeferredByBatch() => RenderNow();

    private readonly struct RenderBatchScope(OpenVisionThreeDViewerControl owner) : IDisposable
    {
        public void Dispose() => owner.EndRenderBatch();
    }

    private void RenderNow()
    {
        if (IsDisposed || viewModel.HeightDisplayOptions.IsRangeDragActive)
        {
            return;
        }

        if (renderBatchDepth > 0)
        {
            renderBatchPending = true;
            return;
        }

        // 여러 뷰어를 함께 바꾸는 동작(탭 전환)이 끝날 때 뷰어마다 한 번만 그린다.
        if (ViewerRenderBatch.TryDefer(this)) return;

        if (c3dSourceApplyRenderState.TrySuppressRenderRequest())
        {
            return;
        }

        // Selection notifications describe intermediate ROI state; its public setter renders the final state synchronously.
        if (updatingTeachingSelection) return;

        if (pointerInputRegressionActive && interactionTelemetry.IsHandlingMouseMove)
        {
            interactionTelemetry.RecordImmediateMouseMoveRender();
        }

        UpdateOrientationTriad();
        if (Viewport.IsLoaded && Viewport.OpenGL.RenderContextProvider is { RenderContextHandle: var renderHandle }
            && renderHandle != IntPtr.Zero)
        {
            var renderStart = Stopwatch.GetTimestamp();
            SharpGlFramePresenter.Render(Viewport, FrameTimingForSmoke);
            c3dSourceApplyRenderState.RecordRenderExecution(
                Stopwatch.GetElapsedTime(renderStart).TotalMilliseconds);
        }
    }
}
