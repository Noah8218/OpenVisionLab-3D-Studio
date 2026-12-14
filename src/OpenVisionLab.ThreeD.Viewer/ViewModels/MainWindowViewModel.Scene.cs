using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Models;

namespace OpenVisionLab.ThreeD.Viewer.ViewModels;

public sealed partial class MainWindowViewModel
{
    private double c3dFitDistance = 13.2;

    public void FitAll()
    {
        if (C3DSampleVisible)
        {
            SetCameraTarget(0.0, 0.0, 0.0);
            CameraDistance = 13.2;
        }
        else if (PointCloudVisible && CubeVisible)
        {
            SetCameraTarget(2.05, -0.25, 0.0);
            CameraDistance = 9.2;
        }
        else if (PointCloudVisible)
        {
            SetCameraTarget(3.2, -0.70, 0.0);
            CameraDistance = 7.2;
        }
        else if (GlbSampleVisible)
        {
            FitGlbCamera();
        }
        else if (LazSampleVisible)
        {
            FitLazCamera();
        }
        else
        {
            SetCameraTarget(0.0, 0.0, 0.0);
            CameraDistance = 5.2;
        }

        ViewerStatus = "Fit all visible entities";
        UpdateCameraStatus();
    }

    public void FitSelection()
    {
        if (SelectedEntity == "C3D Height Grid" && C3DSampleVisible)
        {
            SetCameraTarget(0.0, 0.0, 0.0);
            CameraDistance = 13.2;
            ViewerStatus = "Fit selected C3D height grid";
        }
        else if (SelectedEntity == "Generated Point Cloud" && PointCloudVisible)
        {
            SetCameraTarget(3.2, -0.70, 0.0);
            CameraDistance = 7.2;
            ViewerStatus = "Fit selected point cloud";
        }
        else if ((SelectedEntity == "Public GLB Mesh" || SelectedEntity == $"{ImportedMeshFormat} Mesh") && GlbSampleVisible)
        {
            FitGlbCamera();
            ViewerStatus = $"Fit selected {ImportedMeshFormat} mesh";
        }
        else if ((SelectedEntity == "Public LAZ/LAS Metadata" || SelectedEntity == "Public LAZ/LAS Point Cloud") && LazSampleVisible)
        {
            FitLazCamera();
            ViewerStatus = "Fit selected LAZ bounds";
        }
        else
        {
            SetCameraTarget(0.0, 0.0, 0.0);
            CameraDistance = 5.2;
            ViewerStatus = "Fit selected cube";
        }

        UpdateCameraStatus();
    }

    private void SetCameraOrientation(object? parameter)
    {
        if (parameter is not ("Top" or "Bottom" or "Front" or "Back" or "Right" or "Left" or "Home")) return;
        if (parameter is "Top")
        {
            TopViewRequested?.Invoke(this, EventArgs.Empty);
            return;
        }
        var orientation = parameter switch
        {
            "Bottom" => (Yaw: 0.0, Pitch: -90.0),
            "Front" => (Yaw: 0.0, Pitch: 0.0),
            "Back" => (Yaw: 180.0, Pitch: 0.0),
            "Right" => (Yaw: 90.0, Pitch: 0.0),
            "Left" => (Yaw: -90.0, Pitch: 0.0),
            "Home" => (Yaw: -24.0, Pitch: 42.0),
            _ => (Yaw: YawDegrees, Pitch: PitchDegrees)
        };
        ProjectionMode = ViewerProjectionMode.Perspective;
        CameraSession.ClearSavedPerspective();
        YawDegrees = orientation.Yaw;
        PitchDegrees = orientation.Pitch;
        FitAllRequested?.Invoke(this, EventArgs.Empty);
    }

    internal void SetC3DIsoOrientation(bool newSource)
    {
        if (newSource) CameraSession.ClearSavedPerspective();
        else if (IsPerspectiveView) CameraSession.SavePerspective();

        ProjectionMode = ViewerProjectionMode.Orthographic;
        YawDegrees = -45.0;
        PitchDegrees = 35.264;
    }

    public void ApplyC3DCameraFit(
        Vector3 target,
        double distance,
        bool useTopInspectionView,
        string status)
    {
        if (!float.IsFinite(target.X)
            || !float.IsFinite(target.Y)
            || !float.IsFinite(target.Z)
            || !double.IsFinite(distance)
            || distance <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(distance), "C3D camera fit must be finite and positive.");
        }

        ProjectionMode = ViewerProjectionMode.Perspective;
        CameraSession.ClearSavedPerspective();
        if (useTopInspectionView)
        {
            YawDegrees = 0.0;
            PitchDegrees = 80.0;
        }

        c3dFitDistance = distance;
        SetCameraTarget(target.X, target.Y, target.Z);
        CameraDistance = distance;
        ViewerStatus = status;
        UpdateCameraStatus();
    }

    public void ApplyTopOrthographicFit(
        Vector3 target,
        double height,
        double cameraDistance,
        string status,
        bool preserveOrientation = false)
    {
        if (!float.IsFinite(target.X)
            || !float.IsFinite(target.Y)
            || !float.IsFinite(target.Z)
            || !double.IsFinite(height)
            || height <= 0.0
            || !double.IsFinite(cameraDistance)
            || cameraDistance <= 0.0)
        {
            throw new ArgumentOutOfRangeException(nameof(height), "Top orthographic fit must be finite and positive.");
        }

        if (ProjectionMode == ViewerProjectionMode.Perspective)
        {
            CameraSession.SavePerspective();
        }

        ProjectionMode = preserveOrientation ? ViewerProjectionMode.Orthographic : ViewerProjectionMode.TopOrthographic;
        if (!preserveOrientation)
        {
            YawDegrees = 0.0;
            PitchDegrees = 90.0;
        }
        OrthographicHeight = height;
        SetCameraTarget(target.X, target.Y, target.Z);
        CameraDistance = cameraDistance;
        ViewerStatus = status;
        UpdateCameraStatus();
    }

    private void ToggleCameraProjection()
    {
        var scale = 2.0 * Math.Tan(Rendering.CameraMath.DefaultFieldOfViewDegrees * Math.PI / 360.0);
        if (IsOrthographicView)
        {
            CameraDistance = OrthographicHeight / scale;
            ProjectionMode = ViewerProjectionMode.Perspective;
        }
        else
        {
            OrthographicHeight = CameraDistance * scale;
            ProjectionMode = ViewerProjectionMode.Orthographic;
        }
        CameraSession.ClearSavedPerspective();
        ViewerStatus = IsOrthographicView ? "Orthographic projection" : "Perspective projection";
        UpdateCameraStatus();
    }

    public void RestorePerspectiveView(string status = "Perspective view")
    {
        if (ProjectionMode == ViewerProjectionMode.Perspective)
        {
            return;
        }

        ProjectionMode = ViewerProjectionMode.Perspective;
        if (CameraSession.TryGetSavedPerspective(out var savedPerspective))
        {
            YawDegrees = savedPerspective.YawDegrees;
            PitchDegrees = savedPerspective.PitchDegrees;
            CameraDistance = savedPerspective.Distance;
            SetCameraTarget(
                savedPerspective.TargetX,
                savedPerspective.TargetY,
                savedPerspective.TargetZ);
        }
        else if (C3DSampleVisible)
        {
            SetCameraOrientation("Home");
            return;
        }
        else
        {
            PitchDegrees = 80.0;
        }

        ViewerStatus = status;
        UpdateCameraStatus();
    }

    public void ExitTopOrthographicForOrbit()
    {
        if (ProjectionMode != ViewerProjectionMode.TopOrthographic)
        {
            return;
        }

        ProjectionMode = ViewerProjectionMode.Perspective;
        PitchDegrees = 80.0;
        CameraSession.ClearSavedPerspective();
        ViewerStatus = "Perspective orbit from Top view";
        UpdateCameraStatus();
    }

    public void Reset()
    {
        ProjectionMode = ViewerProjectionMode.Perspective;
        CameraSession.ClearSavedPerspective();
        YawDegrees = 38.0;
        PitchDegrees = 24.0;
        CameraDistance = 9.2;
        SetCameraTarget(2.05, -0.25, 0.0);
        SelectedEntity = "Generated Unit Cube";
        PickCoordinate = "(none)";
        ViewerStatus = "Camera reset";
        UpdateCameraStatus();
    }

    public void UsePointCloudSmokeScene()
    {
        HudDetailsVisible = true;
        SampleResultOverlayVisible = false;
        ClearC3DLinkedViews();
        CubeVisible = false;
        MeasurementVisible = false;
        ResultOverlayVisible = false;
        C3DSampleVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = false;
        PointCloudVisible = true;
        SelectedColorMode = "Height";
        SelectedEntity = "Generated Point Cloud";
        PickCoordinate = "(none)";
        CameraDistance = 7.2;
        SetCameraTarget(3.2, -0.70, 0.0);
        ViewerStatus = "Smoke scene: generated point cloud";
        UpdateCameraStatus();
    }

    public void UseSelectionSmokeScene(string mode)
    {
        SampleResultOverlayVisible = false;
        var keepCurrentC3DScene = (mode == "Section Plane" || mode == ThicknessRoiSelectionMode || mode == WarpageRoiSelectionMode || mode == "ROI Step Compare" || mode == "Gap / Flush" || mode == "Cross-section Dimensions") && C3DSampleVisible;
        if (!keepCurrentC3DScene)
        {
            UsePointCloudSmokeScene();
        }

        SelectionOverlayVisible = true;
        SelectedSelectionMode = mode;
        SelectedEntity = mode switch
        {
            "Box ROI" => "Box ROI",
            ThicknessRoiSelectionMode => "C3D Thickness ROI",
            WarpageRoiSelectionMode => "C3D Warpage ROI",
            "ROI Step Compare" => "ROI Step Compare",
            "Gap / Flush" => "C3D Gap / Flush",
            "Cross-section Dimensions" => "C3D Cross-section Dimensions",
            "Section Plane" => "Section Plane",
            _ => "Generated Point Cloud"
        };
        SelectionSummary = mode switch
        {
            "Section Plane" when SectionProfileVisible => SectionProfileSummary,
            "Section Plane" => "Section plane: profile not loaded",
            "Two Point Measure" => TwoPointMeasurementSummary,
            "Plane Distance" => PlaneReferenceMeasurementDetails,
            ThicknessRoiSelectionMode => ThicknessDetails,
            WarpageRoiSelectionMode => WarpageDetails,
            "ROI Step Compare" => RoiStepMeasurementDetails,
            "Gap / Flush" => GapFlushDetails,
            "Cross-section Dimensions" => CrossSectionDetails,
            "Box ROI" => "Box ROI: viewer state only",
            _ => "Point selection: generated point cloud peak"
        };
        ViewerStatus = $"Smoke scene: {mode}";
    }

    public void UseC3DSmokeScene() => UseC3DSmokeScene(resetCamera: true);

    internal void UseC3DSmokeScene(bool resetCamera)
    {
        SampleResultOverlayVisible = false;
        ClearInactiveC3DPreviewState();
        ClearActivePreviewResult();
        HudDetailsVisible = true;
        CubeVisible = false;
        PointCloudVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = false;
        C3DSampleVisible = true;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = "C3D Height Grid";
        PickCoordinate = "(none)";
        MeasurementSummary = "C3D sample loaded; no measurement tool published";
        SelectionSummary = "Selection overlay hidden";
        SelectedColorMode = "Height";
        if (resetCamera)
        {
            YawDegrees = -24.0;
            PitchDegrees = 42.0;
            CameraDistance = 13.2;
            c3dFitDistance = CameraDistance;
            SetCameraTarget(0.0, 0.0, 0.0);
        }
        ViewerStatus = "Smoke scene: C3D height grid";
        UpdateCameraStatus();
    }

    internal void SetWorkbenchResultScene(bool standaloneReferenceDisplay)
    {
        C3DSampleVisible = !standaloneReferenceDisplay;
        if (!standaloneReferenceDisplay) return;

        CubeVisible = false;
        PointCloudVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = false;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SampleResultOverlayVisible = false;
    }

    public void UseEmptyTeachingScene(string status)
    {
        HudDetailsVisible = true;
        SampleResultOverlayVisible = false;
        ClearC3DLinkedViews();
        CubeVisible = false;
        PointCloudVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = false;
        C3DSampleVisible = false;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = "No source";
        PickCoordinate = "(none)";
        TransformSummary = "Transform: not available";
        AlignmentSummary = "Alignment: no source";
        CoordinateMappingSummary = "Mapping: no source";
        MeasurementSummary = "No recipe source is ready.";
        SelectionSummary = "Load or relink a C3D source to begin teaching.";
        SelectedColorMode = "Height";
        YawDegrees = 34.0;
        PitchDegrees = 52.0;
        CameraDistance = 5.2;
        SetCameraTarget(0.0, 0.0, 0.0);
        ViewerStatus = status;
        UpdateCameraStatus();
    }

    public void UseGlbSmokeScene()
    {
        HudDetailsVisible = false;
        SampleResultOverlayVisible = false;
        var meshLabel = ImportedMeshDisplayName();
        ClearC3DLinkedViews();
        CubeVisible = false;
        PointCloudVisible = false;
        C3DSampleVisible = false;
        LazSampleVisible = false;
        GlbSampleVisible = true;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = meshLabel;
        PickCoordinate = "(not picked)";
        SelectionSummary = $"Mesh selection: {ImportedMeshFormat} mesh loaded";
        MeasurementSummary = $"{ImportedMeshFormat} mesh loaded; measurement tools pending";
        SelectedColorMode = Display.AvailableColorMaps[0];
        YawDegrees = 38.0;
        PitchDegrees = 26.0;
        FitGlbCamera();
        ViewerStatus = $"Smoke scene: {ImportedMeshFormat} mesh";
        UpdateCameraStatus();
    }

    public void UseGlbFailureScene(string summary)
    {
        HudDetailsVisible = true;
        SampleResultOverlayVisible = false;
        var meshLabel = ImportedMeshDisplayName();
        ClearC3DLinkedViews();
        CubeVisible = false;
        PointCloudVisible = false;
        C3DSampleVisible = false;
        LazSampleVisible = false;
        GlbSampleVisible = true;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = meshLabel;
        PickCoordinate = "(load failed)";
        SelectionSummary = summary;
        MeasurementSummary = $"{ImportedMeshFormat} load failed; see Viewer status and contract output.";
        SelectedColorMode = Display.AvailableColorMaps[0];
    }

    public void UseLazSmokeScene()
    {
        HudDetailsVisible = false;
        SampleResultOverlayVisible = false;
        ClearC3DLinkedViews();
        CubeVisible = false;
        PointCloudVisible = false;
        C3DSampleVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = true;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = "Public LAZ/LAS Metadata";
        PickCoordinate = "(metadata only)";
        SelectionSummary = "Point selection: LAZ/LAS metadata loaded";
        MeasurementSummary = "LAZ header loaded; compressed point records not decoded yet";
        SelectedColorMode = "Solid";
        YawDegrees = 34.0;
        PitchDegrees = 34.0;
        FitLazCamera();
        ViewerStatus = "Smoke scene: public LAZ/LAS metadata";
        UpdateCameraStatus();
    }

    public void UseLazFailureScene(string summary)
    {
        HudDetailsVisible = true;
        SampleResultOverlayVisible = false;
        ClearC3DLinkedViews();
        CubeVisible = false;
        PointCloudVisible = false;
        C3DSampleVisible = false;
        GlbSampleVisible = false;
        LazSampleVisible = true;
        MeasurementVisible = false;
        SelectionOverlayVisible = false;
        ResultOverlayVisible = false;
        SelectedEntity = "Public LAZ/LAS Point Cloud";
        PickCoordinate = "(load failed)";
        SelectionSummary = summary;
        MeasurementSummary = "LAZ/LAS load failed; see Viewer status and contract output.";
        SelectedColorMode = "Solid";
    }

    public void UseLazPointSmokeScene()
    {
        UseLazSmokeScene();
        SelectedEntity = "Public LAZ/LAS Point Cloud";
        PickCoordinate = "(sampled points)";
        SelectionSummary = "Point selection: LAZ/LAS sampled point cloud";
        MeasurementSummary = "LAZ/LAS point decode loaded; XYZ/RGB sampled points rendered.";
        SelectedColorMode = Display.AvailableColorMaps.Contains("RGB", StringComparer.Ordinal)
            ? "RGB"
            : "Height";
        ViewerStatus = "Smoke scene: public LAZ/LAS point cloud";
    }

    private void ClearC3DLinkedViews()
    {
        if (C3DSampleVisible)
        {
            ProjectionMode = ViewerProjectionMode.Perspective;
            CameraSession.ClearSavedPerspective();
        }

        ClearInactiveC3DPreviewState();
        ClearActivePreviewResult();
        ClearHeightMap();
        ClearSectionProfile();
    }

    public void UseResultSmokeScene()
    {
        UsePointCloudSmokeScene();
        SampleResultOverlayVisible = true;
        MeasurementVisible = true;
        SelectionOverlayVisible = true;
        SetActivePreviewResult(ViewerInspectionKind.SyntheticHeightDeviation, CreateSyntheticHeightDeviationPreview());
        ResultOverlayVisible = true;
        SelectedSelectionMode = "Box ROI";
        SelectedEntity = "Result Overlay";
        PickCoordinate = "(viewer-only sample)";
        ViewerStatus = "Smoke scene: result overlay";
    }

    public void SetTwoPointMeasurementStart(Vector3 point, float rawValue) =>
        SetTwoPointMeasurementStart(point, rawValue, "raw-height");

    public void SetTwoPointMeasurementStart(Vector3 point, float heightValue, string heightUnit)
    {
        TwoPointMeasurementVisible = true;
        TwoPointDistance = double.NaN;
        TwoPointDeltaX = double.NaN;
        TwoPointDeltaY = double.NaN;
        TwoPointDeltaZ = double.NaN;
        TwoPointRawHeightDelta = double.NaN;
        var valueLabel = heightUnit == "raw-height"
            ? $"raw {heightValue:0.##}"
            : $"height {heightValue:0.##} {heightUnit}";
        TwoPointMeasurementSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"P1: {FormatVector(point)} | {valueLabel}");
        TwoPointMeasurementDetails = "Pick P2 to measure distance and height delta.";
        SelectionSummary = TwoPointMeasurementSummary;
        MeasurementSummary = TwoPointMeasurementDetails;
        ViewerStatus = "Two-point P1 set";
    }

    public void SetTwoPointMeasurement(Vector3 first, float firstRaw, Vector3 second, float secondRaw) =>
        SetTwoPointMeasurement(first, firstRaw, second, secondRaw, "raw-height");

    public void SetTwoPointMeasurement(Vector3 first, float firstHeight, Vector3 second, float secondHeight, string heightUnit)
    {
        var delta = second - first;
        var distance = delta.Length();
        var heightDelta = secondHeight - firstHeight;
        var heightDeltaLabel = heightUnit == "raw-height"
            ? $"height delta {heightDelta:0.##} raw-height"
            : $"height delta {heightDelta:0.##} {heightUnit}";

        TwoPointMeasurementVisible = true;
        TwoPointDistance = distance;
        TwoPointDeltaX = delta.X;
        TwoPointDeltaY = delta.Y;
        TwoPointDeltaZ = delta.Z;
        TwoPointRawHeightDelta = heightDelta;
        TwoPointMeasurementSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"P1 {FormatVector(first)} -> P2 {FormatVector(second)}");
        TwoPointMeasurementDetails = string.Create(
            CultureInfo.InvariantCulture,
            $"Distance {distance:0.##} model | dX {delta.X:0.##}, dY {delta.Y:0.##}, dZ {delta.Z:0.##} | {heightDeltaLabel}");
        SelectionSummary = TwoPointMeasurementDetails;
        MeasurementSummary = TwoPointMeasurementDetails;
        LazTwoPointAcceptanceSummary = "LAZ/LAS acceptance: pending";
        ViewerStatus = "Two-point measurement updated";
    }

    public void SetLazTwoPointMeasurementPreview(Vector3 first, Vector3 second, double heightDelta, string heightUnit)
    {
        ClearInactiveC3DPreviewState(ViewerInspectionKind.LazTwoPointMeasurement);
        ClearActivePreviewResult();
        inspectionSession.Activate(ViewerInspectionKind.LazTwoPointMeasurement);
        lazTwoPointPreviewFirst = first;
        lazTwoPointPreviewSecond = second;
        lazTwoPointPreviewHeightUnit = string.IsNullOrWhiteSpace(heightUnit) ? "source-z-units" : heightUnit;
        SetField(ref resultOverlayVisible, true, nameof(ResultOverlayVisible));
        RefreshLazTwoPointAcceptanceState();
        ViewerStatus = "LAZ/LAS two-point result preview ready";
    }

    public void ClearTwoPointMeasurement()
    {
        TwoPointMeasurementVisible = false;
        TwoPointDistance = double.NaN;
        TwoPointDeltaX = double.NaN;
        TwoPointDeltaY = double.NaN;
        TwoPointDeltaZ = double.NaN;
        TwoPointRawHeightDelta = double.NaN;
        TwoPointMeasurementSummary = "Two-point: pick P1 and P2 on the C3D height grid.";
        TwoPointMeasurementDetails = "Distance and height delta: pending";
        lazTwoPointPreviewFirst = null;
        lazTwoPointPreviewSecond = null;
        LazTwoPointAcceptanceSummary = "LAZ/LAS acceptance: pending";
        if (SelectedSelectionMode == "Two Point Measure")
        {
            SelectionSummary = TwoPointMeasurementSummary;
        }

        ClearActivePreviewResult(ViewerInspectionKind.LazTwoPointMeasurement);
    }

    public void SetPlaneReferenceMeasurement(HeightFieldPlaneFitResult result, string referenceName)
    {
        PlaneReferenceMeasurementVisible = true;
        PlaneReferenceSignedDistance = result.TargetSignedDistance;
        PlaneReferenceAbsoluteDistance = result.TargetAbsoluteDistance;
        PlaneReferenceY = result.TargetProjection.Y;
        PlaneReferenceTargetY = result.Target.Y;
        PlaneReferenceRawHeightDelta = result.TargetRawHeightDelta;
        PlaneReferenceNormalX = result.Normal.X;
        PlaneReferenceNormalY = result.Normal.Y;
        PlaneReferenceNormalZ = result.Normal.Z;
        PlaneReferenceFitRms = result.RootMeanSquareDistance;
        PlaneReferenceSampleCount = result.SampleCount;
        PlaneReferenceMeasurementSummary = string.Create(
            CultureInfo.InvariantCulture,
            $"Fitted plane: {referenceName} | {result.SampleCount:N0} samples | normal {FormatVector(result.Normal)}");
        PlaneReferenceMeasurementDetails = string.Create(
            CultureInfo.InvariantCulture,
            $"Orthogonal distance {result.TargetSignedDistance:0.##} model | abs {result.TargetAbsoluteDistance:0.##} | RMS {result.RootMeanSquareDistance:0.##} | target {FormatVector(result.Target)} | raw residual {result.TargetRawHeightDelta:0.##} raw-height");
        SelectionSummary = PlaneReferenceMeasurementDetails;
        MeasurementSummary = PlaneReferenceMeasurementDetails;
        ViewerStatus = "Fitted C3D reference plane updated";
    }

    public void ClearPlaneReferenceMeasurement()
    {
        PlaneReferenceMeasurementVisible = false;
        PlaneReferenceSignedDistance = double.NaN;
        PlaneReferenceAbsoluteDistance = double.NaN;
        PlaneReferenceY = double.NaN;
        PlaneReferenceTargetY = double.NaN;
        PlaneReferenceRawHeightDelta = double.NaN;
        PlaneReferenceNormalX = double.NaN;
        PlaneReferenceNormalY = double.NaN;
        PlaneReferenceNormalZ = double.NaN;
        PlaneReferenceFitRms = double.NaN;
        PlaneReferenceSampleCount = 0;
        PlaneReferenceMeasurementSummary = "Plane reference: pending";
        PlaneReferenceMeasurementDetails = "Distance to reference plane: pending";
    }

}
