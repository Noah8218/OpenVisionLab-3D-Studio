using System.IO;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.ThreeD.Viewer.Hosting;
using OpenVisionLab.ThreeD.Viewer.Models;
using OpenVisionLab.ThreeD.Viewer.ViewModels;

namespace OpenVisionLab.ThreeD.Verification.Shell.Tools;

internal static class ViewerPropertyChangePolicyVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        var lines = new List<string>
        {
            "OpenVisionLab 3D Viewer property-change policy verification",
            $"Generated: {DateTimeOffset.Now:O}"
        };
        var passed = 0;
        var total = 0;

        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition)
            {
                passed++;
            }
        }

        var none = ViewerViewModelPropertyChangePolicy.Classify(null);
        Check("null property is ignored", none == ViewerViewModelPropertyChangeEffects.None, Describe(none));

        foreach (var scale in new[] { nameof(MainWindowViewModel.OrthographicHeight), nameof(MainWindowViewModel.CameraDistance) })
        {
            var effects = ViewerViewModelPropertyChangePolicy.Classify(scale);
            Check($"camera scale {scale} does not force an intermediate draw",
                effects == ViewerViewModelPropertyChangeEffects.None, Describe(effects));
        }

        var legend = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.DeviationLegendVisible));
        Check(
            "deviation legend maps only to legend refresh",
            legend == ViewerViewModelPropertyChangeEffects.UpdateDeviationLegendVisibility,
            Describe(legend));

        var pointCloudLegend = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.PointCloudColorLegendVisible));
        Check(
            "point-cloud legend maps only to legend refresh",
            pointCloudLegend == ViewerViewModelPropertyChangeEffects.UpdatePointCloudColorLegendVisibility,
            Describe(pointCloudLegend));

        var display = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.PointSize));
        Check(
            "display property requests render",
            display == ViewerViewModelPropertyChangeEffects.Render,
            Describe(display));

        var peakTolerance = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.RecipePeakTolerance));
        Check(
            "peak tolerance refreshes the rule and render",
            Has(peakTolerance, ViewerViewModelPropertyChangeEffects.Render)
            && Has(peakTolerance, ViewerViewModelPropertyChangeEffects.ApplyHeightDeviationRule)
            && !Has(peakTolerance, ViewerViewModelPropertyChangeEffects.ReloadRenderDensity),
            Describe(peakTolerance));

        var transform = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.C3DModelTransform));
        Check(
            "model transform covers ROI, reference plane, flatness, and render",
            Has(transform, ViewerViewModelPropertyChangeEffects.Render)
            && Has(transform, ViewerViewModelPropertyChangeEffects.UpdateRoiStepMeasurement)
            && Has(transform, ViewerViewModelPropertyChangeEffects.FitReferencePlane)
            && Has(transform, ViewerViewModelPropertyChangeEffects.InvalidatePlaneFlatness),
            Describe(transform));

        var density = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.SelectedRenderDensity));
        Check(
            "render density selects the reload branch",
            density == ViewerViewModelPropertyChangeEffects.ReloadRenderDensity,
            Describe(density));

        var roi = ViewerViewModelPropertyChangePolicy.Classify(
            nameof(MainWindowViewModel.RecipeRoiLeftCenterX));
        Check(
            "recipe ROI edit selects parameter synchronization",
            Has(roi, ViewerViewModelPropertyChangeEffects.SyncRecipeRoiParameters)
            && Has(roi, ViewerViewModelPropertyChangeEffects.Render)
            && !Has(roi, ViewerViewModelPropertyChangeEffects.ReloadRenderDensity),
            Describe(roi));

        Check(
            "recipe ROI classification covers both sides",
            ViewerViewModelPropertyChangePolicy.IsRecipeRoiEditProperty(
                nameof(MainWindowViewModel.RecipeRoiRightHalfDepth))
            && !ViewerViewModelPropertyChangePolicy.IsRecipeRoiEditProperty(
                nameof(MainWindowViewModel.RecipePeakTolerance)),
            "left/right=True|unrelated=False");

        Check(
            "host map preserves public C3D visibility name",
            ViewerHostStatePropertyMap.Map("C3DSampleVisible")
                == nameof(ViewerHostState.C3DSampleVisible),
            ViewerHostStatePropertyMap.Map("C3DSampleVisible") ?? "(null)");
        Check(
            "host map exposes imported mesh visibility",
            ViewerHostStatePropertyMap.Map("GlbSampleVisible")
                == nameof(ViewerHostState.GlbSampleVisible),
            ViewerHostStatePropertyMap.Map("GlbSampleVisible") ?? "(null)");
        Check(
            "host map exposes point-cloud visibility",
            ViewerHostStatePropertyMap.Map("LazSampleVisible")
                == nameof(ViewerHostState.LazSampleVisible),
            ViewerHostStatePropertyMap.Map("LazSampleVisible") ?? "(null)");
        Check(
            "host map preserves selection name",
            ViewerHostStatePropertyMap.Map("SelectedSelectionMode")
                == nameof(ViewerHostState.SelectionMode),
            ViewerHostStatePropertyMap.Map("SelectedSelectionMode") ?? "(null)");
        Check(
            "host map groups selection summary",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SelectionSummary))
                == nameof(ViewerHostState.Selection),
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SelectionSummary)) ?? "(null)");
        Check(
            "host map exposes selection overlay visibility",
            ViewerHostStatePropertyMap.Map("SelectionOverlayVisible")
                == nameof(ViewerHostState.SelectionOverlayVisible),
            ViewerHostStatePropertyMap.Map("SelectionOverlayVisible") ?? "(null)");
        Check(
            "host map exposes Nominal/Actual input presence",
            ViewerHostStatePropertyMap.Map("NominalActualInput")
                == nameof(ViewerHostState.HasNominalActualInput),
            ViewerHostStatePropertyMap.Map("NominalActualInput") ?? "(null)");
        Check(
            "host map exposes nested Nominal/Actual state",
            ViewerHostStatePropertyMap.Map("NominalActual.State")
                == nameof(ViewerHostState.NominalActualState),
            ViewerHostStatePropertyMap.Map("NominalActual.State") ?? "(null)");
        Check(
            "host map groups Nominal/Actual evidence display state",
            ViewerHostStatePropertyMap.Map("NominalActual.InputsReady")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.EvidenceSummary")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.StateSummary")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.DirectionSummary")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.CurrentDisplaySamplingSummary")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.NextPreviewSamplingSummary")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.DisplaySamplingChangePending")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.ProgressPercent")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.DistributionVisible")
                == nameof(ViewerHostState.NominalActualDisplay)
            && ViewerHostStatePropertyMap.Map("NominalActual.DistributionSummary")
                == nameof(ViewerHostState.NominalActualDisplay),
            $"inputs={ViewerHostStatePropertyMap.Map("NominalActual.InputsReady") ?? "(null)"}|evidence={ViewerHostStatePropertyMap.Map("NominalActual.EvidenceSummary") ?? "(null)"}|state={ViewerHostStatePropertyMap.Map("NominalActual.StateSummary") ?? "(null)"}|progress={ViewerHostStatePropertyMap.Map("NominalActual.ProgressPercent") ?? "(null)"}|distribution={ViewerHostStatePropertyMap.Map("NominalActual.DistributionSummary") ?? "(null)"}");
        Check(
            "host map groups C3D thickness evidence display state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ThicknessVisible))
                == nameof(ViewerHostState.ThicknessEvidence)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ThicknessValidSampleCount))
                == nameof(ViewerHostState.ThicknessEvidence),
            $"visible={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ThicknessVisible)) ?? "(null)"}|samples={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ThicknessValidSampleCount)) ?? "(null)"}");
        Check(
            "host map groups height profile state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ProfileSummary))
                == nameof(ViewerHostState.Profile)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ProfileLinkedCursorMarkerTop))
                == nameof(ViewerHostState.Profile),
            $"summary={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ProfileSummary)) ?? "(null)"}|marker={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ProfileLinkedCursorMarkerTop)) ?? "(null)"}");
        Check(
            "host map groups section profile state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SectionProfileSummary))
                == nameof(ViewerHostState.SectionProfile)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SectionProfilePathData))
                == nameof(ViewerHostState.SectionProfile),
            $"summary={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SectionProfileSummary)) ?? "(null)"}|path={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SectionProfilePathData)) ?? "(null)"}");
        Check(
            "host map groups source sample display state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSampleName))
                == nameof(ViewerHostState.SourceSamples)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSampleSummary))
                == nameof(ViewerHostState.SourceSamples)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.GlbSampleName))
                == nameof(ViewerHostState.SourceSamples)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.GlbSampleSummary))
                == nameof(ViewerHostState.SourceSamples),
            $"lazName={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSampleName)) ?? "(null)"}|lazSummary={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSampleSummary)) ?? "(null)"}|meshName={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.GlbSampleName)) ?? "(null)"}|meshSummary={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.GlbSampleSummary)) ?? "(null)"}");
        Check(
            "host map groups scene display state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SceneContractSummary))
                == nameof(ViewerHostState.SceneDisplay)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.TransformSummary))
                == nameof(ViewerHostState.SceneDisplay)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.AlignmentSummary))
                == nameof(ViewerHostState.SceneDisplay)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.CoordinateMappingSummary))
                == nameof(ViewerHostState.SceneDisplay)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DSamplePointCount))
                == nameof(ViewerHostState.SceneDisplay)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSamplingSummary))
                == nameof(ViewerHostState.SceneDisplay),
            "scene=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SceneContractSummary)) ?? "(null)")
            + "|transform=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.TransformSummary)) ?? "(null)")
            + "|alignment=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.AlignmentSummary)) ?? "(null)")
            + "|mapping=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.CoordinateMappingSummary)) ?? "(null)")
            + "|c3d=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DSamplePointCount)) ?? "(null)")
            + "|laz=" + (ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.LazSamplingSummary)) ?? "(null)"));
        Check(
            "host map groups presentation state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.HudDetailsVisible))
                == nameof(ViewerHostState.Presentation)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DHeightEmphasis))
                == nameof(ViewerHostState.Presentation)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DHeightColorRangeRevision))
                == nameof(ViewerHostState.Presentation),
            $"hud={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.HudDetailsVisible)) ?? "(null)"}|emphasis={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DHeightEmphasis)) ?? "(null)"}|range={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.C3DHeightColorRangeRevision)) ?? "(null)"}");
        Check(
            "host map groups ViewerPresentationBar display state",
            ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SelectedColorMode))
                == nameof(ViewerHostState.Presentation)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ResultOverlayVisible))
                == nameof(ViewerHostState.Presentation)
            && ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.MeasurementVisible))
                == nameof(ViewerHostState.Presentation),
            $"color={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.SelectedColorMode)) ?? "(null)"}|result={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.ResultOverlayVisible)) ?? "(null)"}|measurement={ViewerHostStatePropertyMap.Map(nameof(MainWindowViewModel.MeasurementVisible)) ?? "(null)"}");
        Check(
            "unknown host notification is suppressed",
            ViewerHostStatePropertyMap.Map("UnknownProperty") is null,
            "mapped=(null)");

        var hostViewModel = new MainWindowViewModel
        {
            C3DSampleVisible = true,
            SelectedEntity = "C3D Height Map",
            SelectedSelectionMode = "Point",
            PickCoordinate = "pick",
            MeasurementSummary = "measure",
            ResultSummary = "result",
            RecipeSummary = "recipe",
            ViewerStatus = "status",
            HudDetailsVisible = true,
            GlbSampleVisible = true,
            LazSampleVisible = true,
            SelectionOverlayVisible = true,
            SelectedColorMode = "Height"
        };
        var sourceState = new ViewerHostSourceState("c3d-path", "mesh-path", "GLB");
        hostViewModel.ViewerStatus = "status";
        var hostNotifications = new List<ViewerHostStateChangedEventArgs>();
        var hostDisposed = false;
        var hostStateCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => hostDisposed,
            hostNotifications.Add);
        var hostState = hostStateCoordinator.Current;
        Check(
            "host state coordinator snapshots ViewModel display state",
            hostState.C3DSampleVisible
            && hostState.ActiveEntity == "C3D Height Map"
            && hostState.SelectionMode == "Point"
            && hostState.PickCoordinate == "pick"
            && hostState.MeasurementSummary == "measure"
            && hostState.ResultSummary == "result"
            && hostState.RecipeSummary == "recipe"
            && hostState.ViewerStatus == "status"
            && hostState.GlbSampleVisible
            && hostState.LazSampleVisible
            && hostState.SelectionOverlayVisible
            && hostState.Presentation.HudDetailsVisible
            && !hostState.Presentation.C3DHeightDistributionVisible
            && hostState.Presentation.C3DHeightColorRangeAuto
            && hostState.Presentation.C3DHeightDistributionSourceSha256 == "not loaded"
            && hostState.Presentation.AvailableColorMaps.Count > 0
            && hostState.Presentation.SelectedColorMap == "Height"
            && !hostState.Presentation.ResultOverlayVisible
            && hostState.Presentation.MeasurementVisible
            && hostState.NominalActualState == ViewerNominalActualState.NoInputs
            && !hostState.HasNominalActualInput
            && hostState.NominalActualDisplay == ViewerHostNominalActualDisplayState.Empty
            && hostState.ThicknessEvidence == ViewerHostThicknessEvidenceState.Empty
            && hostState.Profile == ViewerHostProfileState.Empty
            && hostState.SectionProfile == ViewerHostSectionProfileState.Empty
            && hostState.SourceSamples == ViewerHostSourceSamplesState.Empty
            && hostState.SceneDisplay.SceneContractSummary == hostViewModel.SceneContractSummary
            && hostState.SceneDisplay.TransformSummary == hostViewModel.TransformSummary
            && hostState.SceneDisplay.AlignmentSummary == hostViewModel.AlignmentSummary
            && hostState.SceneDisplay.CoordinateMappingSummary == hostViewModel.CoordinateMappingSummary
            && hostState.SceneDisplay.C3DSamplePointCount == hostViewModel.C3DSamplePointCount
            && hostState.SceneDisplay.LazSamplingSummary == hostViewModel.LazSamplingSummary
            && hostState.Selection.Summary == hostViewModel.SelectionSummary
            && hostState.CoordinateFrameSummary == hostViewModel.CoordinateFrameSummary,
            $"activeEntity={hostState.ActiveEntity}|selectionMode={hostState.SelectionMode}|viewerStatus={hostState.ViewerStatus}|hud={hostState.Presentation.HudDetailsVisible}|distribution={hostState.Presentation.C3DHeightDistributionVisible}|auto={hostState.Presentation.C3DHeightColorRangeAuto}|source={hostState.Presentation.C3DHeightDistributionSourceSha256}|maps={hostState.Presentation.AvailableColorMaps.Count}|selectedMap={hostState.Presentation.SelectedColorMap}|result={hostState.Presentation.ResultOverlayVisible}|measurement={hostState.Presentation.MeasurementVisible}|nominalActualState={hostState.NominalActualState}|hasNominalActualInput={hostState.HasNominalActualInput}|profile={hostState.Profile.Visible}|frame={hostState.CoordinateFrameSummary}");
        hostViewModel.SetProfileStart(4, 7, new System.Numerics.Vector3(1.0f, 2.0f, 3.0f), 105.0f);
        var profileState = ViewerHostStateProjection.From(hostViewModel, sourceState).Profile;
        Check(
            "host state projects profile display snapshot",
            profileState.Visible
            && profileState.ValidSampleCount == 1
            && profileState.MissingSampleCount == 0
            && profileState.EndpointSummary.Contains("P2: not set", StringComparison.Ordinal)
            && profileState.PathData == "M 0,30 L 240,30",
            $"visible={profileState.Visible}|valid={profileState.ValidSampleCount}|missing={profileState.MissingSampleCount}|endpoint={profileState.EndpointSummary}|path={profileState.PathData}");
        hostViewModel.SetSectionProfile("section", 2, 3, 0.5, 2.5, 1.5, "M 0,30 L 240,12");
        var sectionProfileState = ViewerHostStateProjection.From(hostViewModel, sourceState).SectionProfile;
        Check(
            "host state projects section profile display snapshot",
            sectionProfileState.Visible
            && sectionProfileState.SampleCount == 3
            && sectionProfileState.Summary.Contains("section", StringComparison.Ordinal)
            && sectionProfileState.Range.Contains("min 0.5,", StringComparison.Ordinal)
            && sectionProfileState.PathData == "M 0,30 L 240,12",
            $"visible={sectionProfileState.Visible}|samples={sectionProfileState.SampleCount}|summary={sectionProfileState.Summary}|range={sectionProfileState.Range}|path={sectionProfileState.PathData}");
        hostViewModel.SetLazSampleSource("laz-path", "Sample LAZ");
        hostViewModel.LazSampleSummary = "Point cloud summary";
        hostViewModel.SetGlbSampleSource("mesh-path", "Sample GLB", "GLB");
        hostViewModel.GlbSampleSummary = "Mesh summary";
        var sourceSamplesState = ViewerHostStateProjection.From(hostViewModel, sourceState).SourceSamples;
        Check(
            "host state projects source sample display snapshot",
            sourceSamplesState.PointCloudName == "Sample LAZ"
            && sourceSamplesState.PointCloudSummary == "Point cloud summary"
            && sourceSamplesState.MeshName == "Sample GLB"
            && sourceSamplesState.MeshSummary == "Mesh summary",
            $"pointCloud={sourceSamplesState.PointCloudName}|pointSummary={sourceSamplesState.PointCloudSummary}|mesh={sourceSamplesState.MeshName}|meshSummary={sourceSamplesState.MeshSummary}");
        var sourceSampleNotifications = new List<ViewerHostStateChangedEventArgs>();
        var sourceSampleCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => false,
            sourceSampleNotifications.Add);
        sourceSampleCoordinator.Notify(nameof(MainWindowViewModel.LazSampleSummary));
        Check(
            "host state coordinator publishes source sample display changes",
            sourceSampleNotifications.Count == 1
            && sourceSampleNotifications[0].PropertyName == nameof(ViewerHostState.SourceSamples)
            && sourceSampleNotifications[0].State.SourceSamples == sourceSamplesState,
            $"count={sourceSampleNotifications.Count}|property={sourceSampleNotifications.FirstOrDefault()?.PropertyName ?? "(none)"}|mesh={sourceSampleNotifications.FirstOrDefault()?.State.SourceSamples.MeshName ?? "(none)"}");
        var sceneDisplayState = ViewerHostStateProjection.From(hostViewModel, sourceState).SceneDisplay;
        Check(
            "host state projects scene display snapshot",
            sceneDisplayState.SceneContractSummary == hostViewModel.SceneContractSummary
            && sceneDisplayState.TransformSummary == hostViewModel.TransformSummary
            && sceneDisplayState.AlignmentSummary == hostViewModel.AlignmentSummary
            && sceneDisplayState.CoordinateMappingSummary == hostViewModel.CoordinateMappingSummary
            && sceneDisplayState.C3DSamplePointCount == hostViewModel.C3DSamplePointCount
            && sceneDisplayState.LazSamplingSummary == hostViewModel.LazSamplingSummary,
            $"scene={sceneDisplayState.SceneContractSummary}|transform={sceneDisplayState.TransformSummary}|alignment={sceneDisplayState.AlignmentSummary}|mapping={sceneDisplayState.CoordinateMappingSummary}|c3d={sceneDisplayState.C3DSamplePointCount}|laz={sceneDisplayState.LazSamplingSummary}");
        var sceneDisplayNotifications = new List<ViewerHostStateChangedEventArgs>();
        var sceneDisplayCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => false,
            sceneDisplayNotifications.Add);
        sceneDisplayCoordinator.Notify(nameof(MainWindowViewModel.TransformSummary));
        Check(
            "host state coordinator publishes scene display changes",
            sceneDisplayNotifications.Count == 1
            && sceneDisplayNotifications[0].PropertyName == nameof(ViewerHostState.SceneDisplay)
            && sceneDisplayNotifications[0].State.SceneDisplay == sceneDisplayState,
            $"count={sceneDisplayNotifications.Count}|property={sceneDisplayNotifications.FirstOrDefault()?.PropertyName ?? "(none)"}|transform={sceneDisplayNotifications.FirstOrDefault()?.State.SceneDisplay.TransformSummary ?? "(none)"}");
        Check(
            "host state projects source and selection DTOs",
            hostState.Sources == sourceState
            && hostState.Selection == new ViewerHostSelectionState(
                "C3D Height Map",
                "Point",
                "pick",
                true)
            {
                Summary = hostViewModel.SelectionSummary
            },
            $"c3d={hostState.Sources.CurrentC3DSourcePath}|viewerOnly={hostState.Sources.CurrentViewerOnlySourcePath}|selection={hostState.Selection.SelectionMode}|summary={hostState.Selection.Summary}");
        hostStateCoordinator.Notify(nameof(MainWindowViewModel.ViewerStatus));
        Check(
            "host state coordinator publishes known property changes",
            hostNotifications.Count == 1
            && hostNotifications[0].PropertyName == nameof(ViewerHostState.ViewerStatus)
            && hostNotifications[0].State.ViewerStatus == "status",
            $"count={hostNotifications.Count}|property={hostNotifications.FirstOrDefault()?.PropertyName ?? "(none)"}");
        hostViewModel.SetThicknessPreview(
            new C3DThicknessEvaluation(
                new ToolResult(
                    "C3D Thickness",
                    ResultStatus.Pass,
                    "pass",
                    TimeSpan.Zero,
                    [new Metric("Mean", MetricKind.Length, 1.25, "model", ResultStatus.Pass)],
                    []),
                HasMeasurement: true,
                PackageResultStatus: "Pass",
                PackageErrorCode: "None",
                Roi: new C3DGridRoi(1, 2, 3, 4),
                Mean: 1.25,
                Minimum: 0.50,
                Maximum: 2.00,
                Range: 1.50,
                ValidSampleCount: 8,
                BelowLowerLimitCount: 1,
                AboveUpperLimitCount: 0));
        var thicknessEvidenceState = ViewerHostStateProjection.From(hostViewModel, sourceState).ThicknessEvidence;
        Check(
            "host state projects C3D thickness evidence display snapshot",
            thicknessEvidenceState.Visible
            && thicknessEvidenceState.Summary.Contains("mean 1.25", StringComparison.Ordinal)
            && thicknessEvidenceState.Details.Contains("row 1, column 2", StringComparison.Ordinal)
            && Math.Abs(thicknessEvidenceState.Mean - 1.25) < 0.001
            && Math.Abs(thicknessEvidenceState.MinimumMeasured - 0.50) < 0.001
            && Math.Abs(thicknessEvidenceState.MaximumMeasured - 2.00) < 0.001
            && Math.Abs(thicknessEvidenceState.Range - 1.50) < 0.001
            && thicknessEvidenceState.ValidSampleCount == 8,
            $"visible={thicknessEvidenceState.Visible}|mean={thicknessEvidenceState.Mean:G6}|minimum={thicknessEvidenceState.MinimumMeasured:G6}|maximum={thicknessEvidenceState.MaximumMeasured:G6}|range={thicknessEvidenceState.Range:G6}|samples={thicknessEvidenceState.ValidSampleCount}");
        var thicknessNotifications = new List<ViewerHostStateChangedEventArgs>();
        var thicknessCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => false,
            thicknessNotifications.Add);
        thicknessCoordinator.Notify(nameof(MainWindowViewModel.ThicknessSummary));
        Check(
            "host state coordinator publishes C3D thickness evidence changes",
            thicknessNotifications.Count == 1
            && thicknessNotifications[0].PropertyName == nameof(ViewerHostState.ThicknessEvidence)
            && thicknessNotifications[0].State.ThicknessEvidence == thicknessEvidenceState,
            $"count={thicknessNotifications.Count}|property={thicknessNotifications.FirstOrDefault()?.PropertyName ?? "(none)"}|samples={thicknessNotifications.FirstOrDefault()?.State.ThicknessEvidence.ValidSampleCount.ToString() ?? "(none)"}");
        var sectionNotifications = new List<ViewerHostStateChangedEventArgs>();
        var sectionCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => false,
            sectionNotifications.Add);
        sectionCoordinator.Notify(nameof(MainWindowViewModel.SectionProfileSummary));
        Check(
            "host state coordinator publishes section profile changes",
            sectionNotifications.Count == 1
            && sectionNotifications[0].PropertyName == nameof(ViewerHostState.SectionProfile)
            && sectionNotifications[0].State.SectionProfile == sectionProfileState,
            $"count={sectionNotifications.Count}|property={sectionNotifications.FirstOrDefault()?.PropertyName ?? "(none)"}|samples={sectionNotifications.FirstOrDefault()?.State.SectionProfile.SampleCount.ToString() ?? "(none)"}");
        hostViewModel.ConfigureNominalActualComparison(
            new NominalActualComparisonInput(
                "step.nominal-actual",
                new NominalActualFileIdentity(
                    "source.actual",
                    "Actual",
                    "actual.stl",
                    100,
                    new string('A', 64)),
                new NominalActualFileIdentity(
                    "source.nominal",
                    "Nominal",
                    "nominal.stl",
                    200,
                    new string('B', 64)),
                new NominalActualFileIdentity(
                    "source.query",
                    "Query",
                    "query.ply",
                    300,
                    new string('C', 64)),
                "model",
                "frame.fixture",
                "alignment.fixture",
                -0.3,
                0.3));
        var configuredHostState = ViewerHostStateProjection.From(hostViewModel, sourceState);
        Check(
            "host state projects Nominal/Actual lifecycle",
            configuredHostState.HasNominalActualInput
            && configuredHostState.NominalActualState == ViewerNominalActualState.InputsReady
            && configuredHostState.NominalActualDisplay.InputsReady
            && configuredHostState.NominalActualDisplay.EvidenceSummary == "No comparison evidence."
            && configuredHostState.NominalActualDisplay.StateSummary == "Status: Inputs ready"
            && configuredHostState.NominalActualDisplay.DirectionSummary == "Direction: Actual to Nominal"
            && configuredHostState.NominalActualDisplay.CurrentDisplaySamplingSummary == "Current display: no comparison result"
            && configuredHostState.NominalActualDisplay.NextPreviewSamplingSummary == "Next Preview: Balanced | up to 60,000 points"
            && !configuredHostState.NominalActualDisplay.DisplaySamplingChangePending
            && configuredHostState.NominalActualDisplay.ProgressPercent == 0.0
            && !configuredHostState.NominalActualDisplay.DistributionVisible
            && configuredHostState.NominalActualDisplay.DistributionSummary == "Deviation distribution: not available",
            $"state={configuredHostState.NominalActualState}|hasInput={configuredHostState.HasNominalActualInput}|inputsReady={configuredHostState.NominalActualDisplay.InputsReady}|evidence={configuredHostState.NominalActualDisplay.EvidenceSummary}|summary={configuredHostState.NominalActualDisplay.StateSummary}|direction={configuredHostState.NominalActualDisplay.DirectionSummary}|current={configuredHostState.NominalActualDisplay.CurrentDisplaySamplingSummary}|next={configuredHostState.NominalActualDisplay.NextPreviewSamplingSummary}|pending={configuredHostState.NominalActualDisplay.DisplaySamplingChangePending}|progress={configuredHostState.NominalActualDisplay.ProgressPercent:G6}|distributionVisible={configuredHostState.NominalActualDisplay.DistributionVisible}|distribution={configuredHostState.NominalActualDisplay.DistributionSummary}");
        hostStateCoordinator.Notify("NominalActualInput");
        hostStateCoordinator.Notify("NominalActual.State");
        hostStateCoordinator.Notify("NominalActual.InputsReady");
        hostStateCoordinator.Notify("NominalActual.EvidenceSummary");
        Check(
            "host state coordinator publishes Nominal/Actual changes",
            hostNotifications.Count == 5
            && hostNotifications[1].PropertyName == nameof(ViewerHostState.HasNominalActualInput)
            && hostNotifications[1].State.HasNominalActualInput
            && hostNotifications[2].PropertyName == nameof(ViewerHostState.NominalActualState)
            && hostNotifications[2].State.NominalActualState == ViewerNominalActualState.InputsReady
            && hostNotifications[3].PropertyName == nameof(ViewerHostState.NominalActualDisplay)
            && hostNotifications[3].State.NominalActualDisplay.InputsReady
            && hostNotifications[4].PropertyName == nameof(ViewerHostState.NominalActualDisplay)
            && hostNotifications[4].State.NominalActualDisplay.EvidenceSummary == "No comparison evidence.",
            $"count={hostNotifications.Count}|input={hostNotifications.ElementAtOrDefault(1)?.PropertyName ?? "(none)"}|state={hostNotifications.ElementAtOrDefault(2)?.State.NominalActualState.ToString() ?? "(none)"}|display={hostNotifications.ElementAtOrDefault(3)?.PropertyName ?? "(none)"},{hostNotifications.ElementAtOrDefault(4)?.PropertyName ?? "(none)"}");
        var nominalActualDisplayNotifications = new List<ViewerHostStateChangedEventArgs>();
        var nominalActualDisplayCoordinator = new ViewerHostStateCoordinator(
            () => ViewerHostStateProjection.From(hostViewModel, sourceState),
            () => false,
            nominalActualDisplayNotifications.Add);
        nominalActualDisplayCoordinator.Notify("NominalActual.StateSummary");
        nominalActualDisplayCoordinator.Notify("NominalActual.ProgressPercent");
        nominalActualDisplayCoordinator.Notify("NominalActual.DistributionVisible");
        nominalActualDisplayCoordinator.Notify("NominalActual.DistributionSummary");
        Check(
            "host state coordinator publishes Nominal/Actual display changes",
            nominalActualDisplayNotifications.Count == 4
            && nominalActualDisplayNotifications.All(notification =>
                notification.PropertyName == nameof(ViewerHostState.NominalActualDisplay))
            && nominalActualDisplayNotifications[0].State.NominalActualDisplay.StateSummary == "Status: Inputs ready"
            && nominalActualDisplayNotifications[1].State.NominalActualDisplay.ProgressPercent == 0.0
            && !nominalActualDisplayNotifications[2].State.NominalActualDisplay.DistributionVisible
            && nominalActualDisplayNotifications[3].State.NominalActualDisplay.DistributionSummary == "Deviation distribution: not available",
            $"count={nominalActualDisplayNotifications.Count}|properties={string.Join(",", nominalActualDisplayNotifications.Select(notification => notification.PropertyName))}|summary={nominalActualDisplayNotifications.FirstOrDefault()?.State.NominalActualDisplay.StateSummary ?? "(none)"}|progress={nominalActualDisplayNotifications.ElementAtOrDefault(1)?.State.NominalActualDisplay.ProgressPercent.ToString("G6") ?? "(none)"}|distributionVisible={nominalActualDisplayNotifications.ElementAtOrDefault(2)?.State.NominalActualDisplay.DistributionVisible.ToString() ?? "(none)"}|distribution={nominalActualDisplayNotifications.ElementAtOrDefault(3)?.State.NominalActualDisplay.DistributionSummary ?? "(none)"}");
        hostStateCoordinator.Notify("UnknownProperty");
        Check(
            "host state coordinator suppresses unknown properties",
            hostNotifications.Count == 5,
            $"count={hostNotifications.Count}");
        hostDisposed = true;
        hostStateCoordinator.Notify(nameof(MainWindowViewModel.ViewerStatus));
        Check(
            "host state coordinator suppresses disposed notifications",
            hostNotifications.Count == 5,
            $"count={hostNotifications.Count}");
        Check(
            "presentation bar adapter forwards Host state and mutations",
            VerifyPresentationBarAdapter(),
            "Host-backed adapter forwards two-way display changes and releases its event subscription");
        VerifyValidationPresentationBarNotifications(Check);
        Check(
            "height profile adapter projects Host state and releases subscription",
            VerifyHeightProfileAdapter(out var profileAdapterDetail),
            profileAdapterDetail);
        Check("Viewer A-B save and reopen preserve the current Host",
            VerifyProfilePlan(reportPath, out var planDetail), planDetail);

        summary = $"Viewer property-change policy verification: {(passed == total ? "Pass" : "Fail")} ({passed}/{total} checks)";
        lines.Add(summary);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        return passed == total;
    }

    private static bool Has(
        ViewerViewModelPropertyChangeEffects effects,
        ViewerViewModelPropertyChangeEffects expected) =>
        (effects & expected) != 0;

    private static string Describe(ViewerViewModelPropertyChangeEffects effects) =>
        effects.ToString();

    private static bool VerifyPresentationBarAdapter()
    {
        var host = new PresentationBarFakeHost();
        using var adapter = new ViewerPresentationBarViewModel(host);
        var propertyChangedCount = 0;
        adapter.PropertyChanged += (_, _) => propertyChangedCount++;

        var initialCount = propertyChangedCount;
        adapter.SelectedColorMap = "Solid";
        adapter.SelectionOverlayVisible = true;
        adapter.ResultOverlayVisible = true;
        adapter.MeasurementVisible = true;
        adapter.DecreaseHeightMinimumCommand.Execute(null);
        adapter.IncreaseHeightMinimumCommand.Execute(null);
        adapter.DecreaseHeightMaximumCommand.Execute(null);
        adapter.IncreaseHeightMaximumCommand.Execute(null);
        adapter.ResetHeightColorRangeCommand.Execute(null);
        var forwarded = host.SelectedColorMap == "Solid"
            && host.SelectionOverlayVisible
            && host.ResultOverlayVisible
            && host.MeasurementVisible
            && host.MinimumDirections.SequenceEqual([-1, 1])
            && host.MaximumDirections.SequenceEqual([-1, 1])
            && host.ResetCount == 1
            && propertyChangedCount > initialCount;

        var reads = host.HostReads;
        var changes = propertyChangedCount;
        adapter.PropertyChanged += (sender, args) =>
        {
            _ = adapter.SelectedColorMap;
            _ = adapter.IsRoiMode;
            _ = adapter.CanSelectHeightColorMap;
        };
        host.RaiseStateChanged(nameof(ViewerHostState.ViewerStatus));
        var silent = changes == propertyChangedCount;
        host.RaiseStateChanged(nameof(ViewerHostState.Presentation));
        var shared = propertyChangedCount > changes && host.HostReads == reads;
        _ = adapter.SelectedColorMap;
        var fresh = host.HostReads > reads;
        var countBeforeDispose = propertyChangedCount;
        adapter.Dispose();
        host.RaiseStateChanged(nameof(ViewerHostState.Presentation));
        return forwarded && silent && shared && fresh
            && !adapter.DecreaseHeightMinimumCommand.CanExecute(null)
            && propertyChangedCount == countBeforeDispose;
    }

    private static void VerifyValidationPresentationBarNotifications(Action<string, bool, string> check)
    {
        var host = new PresentationBarFakeHost();
        using var adapter = new ViewerPresentationBarViewModel(host);
        var bindings = new List<string?>();
        var measureAvailability = new List<bool>();
        adapter.PropertyChanged += (_, args) => bindings.Add(args.PropertyName);
        adapter.MeasureCommand.CanExecuteChanged += (_, _) =>
            measureAvailability.Add(adapter.MeasureCommand.CanExecute(null));

        void Report(string name, bool passed) => check(name, passed,
            $"bindings={bindings.Count}|measureCanExecuteChanged={measureAvailability.Count}");

        void Publish(ViewerHostState state, string propertyName = nameof(ViewerHostState.Presentation))
        {
            bindings.Clear();
            measureAvailability.Clear();
            host.PublishState(state, propertyName);
        }

        var state = host.HostState;
        state = state with
        {
            Presentation = state.Presentation with
            {
                HeightDisplayWorkspace = "validate",
                C3DHeightColorRangeAuto = true
            }
        };
        Publish(state);
        Report("first validation presentation notifies bindings and commands",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.AvailableColorMaps))
            && measureAvailability.SequenceEqual([true]));

        Publish(state);
        Report("repeated validation state is silent", bindings.Count == 0 && measureAvailability.Count == 0);

        state = state with { Presentation = state.Presentation with { AvailableColorMaps = ["Height", "Solid"] } };
        Publish(state);
        Report("equivalent validation color-map list is silent", bindings.Count == 0 && measureAvailability.Count == 0);

        state = state with { Presentation = state.Presentation with { AvailableColorMaps = ["Height", "Thermal"] } };
        Publish(state);
        Report("changed validation color-map list updates bindings",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.AvailableColorMaps))
            && adapter.AvailableColorMaps.SequenceEqual(["Height", "Thermal"]));

        state = state with { Presentation = state.Presentation with { C3DHeightColorMaximumRaw = 12 } };
        Publish(state);
        Report("changed validation height bound updates bindings",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.DefaultHeightRangeSummary))
            && adapter.DefaultHeightRangeSummary == "0.00 - 12.00 raw-height");

        state = state with { SelectionMode = "Move" };
        Publish(state, nameof(ViewerHostState.SelectionMode));
        Report("changed validation selection mode updates bindings",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.IsMoveMode))
            && adapter.IsMoveMode && !adapter.IsRotateMode);

        state = state with { C3DSampleVisible = false };
        Publish(state, nameof(ViewerHostState.C3DSampleVisible));
        Report("validation sample visibility updates bindings and command availability",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.ShowC3DViewControls))
            && !adapter.ShowC3DViewControls && measureAvailability.SequenceEqual([false]));

        Publish(state, nameof(ViewerHostState.C3DSampleVisible));
        Report("repeated validation sample visibility is silent", bindings.Count == 0 && measureAvailability.Count == 0);

        state = state with { Presentation = state.Presentation with { HeightDisplayWorkspace = "teach" } };
        Publish(state);
        Publish(state);
        Report("repeated teaching presentation continues to notify bindings and commands",
            bindings.Contains(nameof(ViewerPresentationBarViewModel.AvailableColorMaps))
            && measureAvailability.SequenceEqual([false]));
    }

    private static bool VerifyProfilePlan(string reportPath, out string detail)
    {
        var folder = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(reportPath))!, $"viewer-line-{Guid.NewGuid():N}");
        Directory.CreateDirectory(folder);
        var recipe = Path.Combine(folder, "recipe.json");
        var output = Path.Combine(folder, "line.json");
        var snapshot = C3DHeightFieldSnapshot.CreateForVerification("viewer-source", 5, 3,
            [1, 2, 3, 4, 5, 6, 7, 8, 0, 10, 11, 12, 13, 14, 15]);
        snapshot.SaveC3D(Path.Combine(folder, "input.C3D"));
        var source = new ToolRecipeSource(snapshot.EntityId, "input", "C3D", snapshot.Unit, snapshot.FrameId,
            "input.C3D", snapshot.ByteLength, snapshot.ContentSha256, 5, 3);
        var roi = new ToolRecipeSelection("whole", "test", ToolRecipeSelectionKinds.GridRectangle, source.Id,
            source.FrameId, new("C3D", snapshot.ContentSha256, 5, 3), new(0, 0, 3, 5), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "measure", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "test", source, [], [step], [roi]));
        var host = new PresentationBarFakeHost();
        using var adapter = new HeightProfileViewModel(host);
        var profile = ViewerHostProfileState.Empty with
        {
            Visible = true, HasEndpoints = true, SourceSha256 = snapshot.ContentSha256,
            FirstRow = 1, FirstColumn = 4, SecondRow = 1, SecondColumn = 0
        };
        var grid = new C3DLineProfileReport.ProfileGrid(source.Id, source.FrameId, source.Unit, "mm", 0, 0, 3, 4);
        var band = new C3DLineProfileReport.BandSettings(8, 3, 2);
        host.SetProfile(profile with { IsPicking = true });
        try
        {
            adapter.SaveLinePlan(output, recipe, grid, 5, 7, true, band);
            detail = "Unfinished pick accepted";
            return false;
        }
        catch (InvalidOperationException) { }
        host.SetProfile(profile);
        var saved = adapter.SaveLinePlan(output, recipe, grid, 5, 7, true, band);
        var preserved = ReferenceEquals(host.HostState.Profile, profile);
        host.SetProfile(ViewerHostProfileState.Empty with { SourceSha256 = snapshot.ContentSha256 });
        var before = host.HostState;
        var reopened = adapter.OpenLinePlan(output, recipe, grid, saved);
        var untouched = ReferenceEquals(before, host.HostState);
        host.SetSampleVisible(false);
        try
        {
            adapter.OpenLinePlan(output, recipe, grid, saved);
            detail = "Plan reopened without visible source";
            return false;
        }
        catch (InvalidOperationException) { }
        host.SetSampleVisible(true);
        host.SetProfile(profile with { SourceSha256 = new string('F', 64) });
        try
        {
            adapter.OpenLinePlan(output, recipe, grid, saved);
            detail = "Foreign source accepted";
            return false;
        }
        catch (InvalidDataException) { }
        detail = $"plan={output}|sha256={saved}|unchanged={preserved && untouched}";
        return preserved && untouched && reopened == new C3DLineProfileReport.ViewerLine(1, 4, 1, 0, 5, 7, true, band);
    }

    private static bool VerifyHeightProfileAdapter(out string detail)
    {
        var host = new PresentationBarFakeHost();
        using var adapter = new HeightProfileViewModel(host);
        var propertyChangedCount = 0;
        adapter.PropertyChanged += (_, _) => propertyChangedCount++;
        var initialCount = propertyChangedCount;
        var initialProjection = !adapter.ProfileVisible
            && adapter.ProfileSummary == host.HostState.Profile.Summary
            && adapter.ProfilePathData == host.HostState.Profile.PathData;

        var currentProfile = host.HostState.Profile;
        var readsBefore = host.HostReads;
        string? deliveredSummary = null;
        adapter.PropertyChanged += (_, _) =>
        {
            deliveredSummary = adapter.ProfileSummary;
            _ = adapter.ProfileHasInput;
            _ = adapter.ProfileActionCommand.CanExecute(ViewerHeightProfileAction.Begin);
        };
        host.SetProfile(currentProfile with
        {
            Visible = true,
            Summary = "P1-P2 profile | distance 2.000 viewer",
            PathData = "M 0,30 L 240,10",
            LinkedCursorVisible = true,
            LinkedCursorX = 120.0,
            LinkedCursorY = 27.0
        });
        var updatedProjection = host.HostReads == readsBefore
            && deliveredSummary == "P1-P2 profile | distance 2.000 viewer"
            && adapter.ProfileVisible && host.HostReads > readsBefore
            && adapter.ProfileSummary.Contains("P1-P2", StringComparison.Ordinal)
            && adapter.ProfilePathData == "M 0,30 L 240,10"
            && adapter.ProfileLinkedCursorVisible
            && Math.Abs(adapter.ProfileLinkedCursorX - 120.0) < 0.001
            && Math.Abs(adapter.ProfileLinkedCursorY - 27.0) < 0.001
            && propertyChangedCount > initialCount;
        var updatedSummary = adapter.ProfileSummary;
        var updatedPath = adapter.ProfilePathData;

        var review = host.HostState;
        review = review with { Presentation = review.Presentation with { HeightDisplayWorkspace = "validate" } };
        host.PublishState(review, nameof(ViewerHostState.Profile));
        var reviewChanges = propertyChangedCount;
        host.PublishState(review, nameof(ViewerHostState.Profile));
        var repeatedProfileSilent = propertyChangedCount == reviewChanges;
        host.PublishState(review with { C3DSampleVisible = false }, nameof(ViewerHostState.C3DSampleVisible));
        var inputChanged = propertyChangedCount > reviewChanges && !adapter.ProfileHasInput
            && !adapter.ProfileActionCommand.CanExecute(ViewerHeightProfileAction.Begin);
        host.SetProfile(review.Profile with { Summary = "next profile" });
        var profileChanged = deliveredSummary == "next profile";

        var countBeforeDispose = propertyChangedCount;
        adapter.Dispose();
        host.SetProfile(host.HostState.Profile with { Summary = "ignored after dispose" });
        var postDisposeChangeCount = propertyChangedCount;
        var passed = initialProjection
            && updatedProjection && repeatedProfileSilent && inputChanged && profileChanged
            && postDisposeChangeCount == countBeforeDispose;
        detail = $"initial={initialProjection};updated={updatedProjection};changes={postDisposeChangeCount};beforeDispose={countBeforeDispose};summary={updatedSummary};path={updatedPath}";
        return passed;
    }

    private sealed class PresentationBarFakeHost : IOpenVisionThreeDViewerHost
    {
        private ViewerHostState state = new(
            C3DSampleVisible: true,
            ActiveEntity: "C3D",
            SelectionMode: "Point",
            PickCoordinate: "",
            MeasurementSummary: "",
            ResultSummary: "",
            RecipeSummary: "",
            ViewerStatus: "Ready",
            CoordinateFrameSummary: "Scene")
        {
            SelectionOverlayVisible = false,
            Profile = new ViewerHostProfileState(
                Visible: false,
                Summary: "Profile: choose P1 and P2 on the C3D height grid.",
                EndpointSummary: "P1: not set | P2: not set",
                Range: "Height range: pending",
                PathData: "M 0,30 L 240,30",
                ValidSampleCount: 0,
                MissingSampleCount: 0,
                LinkedCursorVisible: false,
                LinkedCursorX: 0.0,
                LinkedCursorY: 0.0,
                LinkedCursorMarkerLeft: 0.0,
                LinkedCursorMarkerTop: 0.0,
                LinkedCursorSummary: "Linked cursor: unavailable until P1–P2 trace is ready."),
            Presentation = new ViewerHostPresentationState(
                HudDetailsVisible: true,
                C3DHeightDistributionVisible: true,
                C3DHeightDistributionSourceSha256: "fixture",
                C3DHeightColorMinimumRaw: 0,
                C3DHeightColorMaximumRaw: 1,
                C3DHeightColorRangeAuto: false,
                C3DHeightEmphasis: 1,
                C3DHeightColorRangeRevision: 1,
                C3DHeightColorRangeSummary: "fixture range")
            {
                AvailableColorMaps = ["Height", "Solid"],
                SelectedColorMap = "Height",
                CanSelectColorMap = true,
                DiagnosticChannelOptions = [],
                CanSelectDiagnosticChannel = false,
                DiagnosticChannelSummary = "fixture diagnostics",
                ResultOverlayVisible = false,
                MeasurementVisible = false
            }
        };

        public string HostApiVersion => "1.0-test";

        public int HostReads { get; private set; }
        public ViewerHostState HostState
        {
            get { HostReads++; return state; }
        }

        public event EventHandler<ViewerHostStateChangedEventArgs>? HostStateChanged;

        public string SelectedColorMap => state.Presentation.SelectedColorMap;

        public bool SelectionOverlayVisible => state.SelectionOverlayVisible;

        public bool ResultOverlayVisible => state.Presentation.ResultOverlayVisible;

        public bool MeasurementVisible => state.Presentation.MeasurementVisible;

        public void PublishState(ViewerHostState next, string propertyName)
        {
            state = next;
            RaiseStateChanged(propertyName);
        }

        public void SetSampleVisible(bool visible)
        {
            state = state with { C3DSampleVisible = visible };
            RaiseStateChanged(nameof(ViewerHostState.C3DSampleVisible));
        }

        public void SetProfile(ViewerHostProfileState profile)
        {
            state = state with { Profile = profile };
            RaiseStateChanged(nameof(ViewerHostState.Profile));
        }

        public int MinimumShift { get; private set; }

        public List<int> MinimumDirections { get; } = [];

        public int MaximumShift { get; private set; }

        public List<int> MaximumDirections { get; } = [];

        public int ResetCount { get; private set; }

        public bool LoadC3DSource(string path) => true;

        public Task<bool> LoadC3DSourceAsync(string path, CancellationToken cancellationToken = default, IProgress<double>? progress = null) => Task.FromResult(true);

        public Task<bool> LoadViewerOnlySourceAsync(string path, CancellationToken cancellationToken = default, IProgress<double>? progress = null) => Task.FromResult(true);

        public bool TryGetCurrentC3DSourceBinding(string path, out ToolRecipeSelectionSourceBinding binding)
        {
            binding = new ToolRecipeSelectionSourceBinding("C3D", "fixture", 1, 1);
            return true;
        }

        public ViewerCameraState CaptureCameraState() =>
            new(0, 0, 1, 0, 0, 0, ViewerProjectionMode.Perspective, 1);

        public bool TryApplyCameraState(ViewerCameraState cameraState) => cameraState.IsValid;

        public bool TrySetSelectionMode(string selectionMode) => true;

        public bool TrySetSelectionOverlayVisible(bool visible)
        {
            state = state with { SelectionOverlayVisible = visible };
            RaiseStateChanged(nameof(ViewerHostState.SelectionOverlayVisible));
            return true;
        }

        public bool TrySetHudDetailsVisible(bool visible) => true;

        public bool TrySetC3DSampleVisible(bool visible) => true;

        public bool TrySetSelectedColorMap(string colorMap)
        {
            state = state with
            {
                Presentation = state.Presentation with { SelectedColorMap = colorMap }
            };
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return true;
        }

        public bool TrySetSelectedDiagnosticChannel(ViewerDiagnosticChannelOption? channel) => true;

        public bool TrySetResultOverlayVisible(bool visible)
        {
            state = state with
            {
                Presentation = state.Presentation with { ResultOverlayVisible = visible }
            };
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return true;
        }

        public bool TrySetMeasurementVisible(bool visible)
        {
            state = state with
            {
                Presentation = state.Presentation with { MeasurementVisible = visible }
            };
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return true;
        }

        public bool TrySetC3DHeightColorMinimumRaw(double value) => true;

        public bool TrySetC3DHeightColorMaximumRaw(double value) => true;

        public bool TryShiftC3DHeightColorMinimum(int direction)
        {
            MinimumDirections.Add(direction);
            MinimumShift += direction;
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return direction != 0;
        }

        public bool TryShiftC3DHeightColorMaximum(int direction)
        {
            MaximumDirections.Add(direction);
            MaximumShift += direction;
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return direction != 0;
        }

        public bool TryResetC3DHeightColorRange()
        {
            ResetCount++;
            RaiseStateChanged(nameof(ViewerHostState.Presentation));
            return true;
        }

        public bool TryApplyLinkedC3DHeightColorRange(double minimum, double maximum) => true;

        public bool TrySetC3DHeightEmphasis(int emphasis) => emphasis is 1 or 2 or 3 or 5;

        public void FitAll()
        {
        }

        public void FitSelection()
        {
        }

        public void ResetView()
        {
        }

        public bool SaveRecipe(string path) => true;

        public void RaiseStateChanged(string? propertyName) =>
            HostStateChanged?.Invoke(this, new ViewerHostStateChangedEventArgs(state, propertyName));
    }
}
