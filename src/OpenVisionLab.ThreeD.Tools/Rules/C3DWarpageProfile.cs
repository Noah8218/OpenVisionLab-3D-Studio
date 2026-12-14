using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record C3DWarpageProfileZone(string Id, C3DGridRoi Roi);

public sealed record C3DWarpageProfilePlane(
    double SlopeX, double SlopeY, double Intercept,
    double NormalX, double NormalY, double NormalZ, double Offset);

public sealed record C3DWarpageProfileExtremum(int Row, int Column, double SignedResidual);

public sealed record C3DWarpageProfileRegion(
    string Id, C3DGridRoi Roi, string Support, string? UnmeasuredReason,
    int? ValidSampleCount, int? MissingSampleCount,
    C3DWarpageProfileExtremum? Minimum, C3DWarpageProfileExtremum? Maximum,
    double? PeakToValley, double? Rms);

public sealed record C3DWarpageProfileSample(int Row, int Column, double? RawHeight, bool Missing, double? SignedResidual);

public sealed record C3DWarpageProfileResult(
    C3DWarpageEvaluation OriginalWarpage,
    C3DWarpageProfilePlane? Plane,
    C3DWarpageProfileRegion Global,
    IReadOnlyList<C3DWarpageProfileRegion> Regions,
    IReadOnlyList<C3DWarpageProfileSample> TopLeftToBottomRight,
    IReadOnlyList<C3DWarpageProfileSample> TopRightToBottomLeft);

/// <summary>Composes SDK fixed-datum diagnostics without changing the legacy Warpage evaluation.</summary>
public static class C3DWarpageProfile
{
    public static C3DWarpageProfileResult Evaluate(
        C3DHeightGrid grid, C3DWarpageStep step, IReadOnlyList<C3DWarpageProfileZone> zones)
    {
        if (!string.Equals(step.Unit, "raw-height", StringComparison.Ordinal))
        {
            throw new InvalidDataException("The Warpage profile requires raw-height scalar input.");
        }

        var values = grid.ReadHeightMapValues();
        var original = C3DWarpageRule.Evaluate(new C3DWarpageInput(
            step.SourceEntityId, grid.Height, grid.Width, values, step.Roi, step.Acceptance,
            step.Unit, step.FrameId, step.MinimumValidSamples));
        var source = new VisionSdkHeightMapInput(
            step.SourceEntityId, grid.Height, grid.Width, 0, 0, 1, 1, values, step.Unit, step.FrameId);
        var plane = CreatePlane(original, out var reason);
        var global = EvaluateRegion("global", step.Roi, step.MinimumValidSamples, source, plane, reason);
        var regions = zones.Select(zone => EvaluateRegion(zone.Id, zone.Roi, 3, source, plane, reason)).ToArray();
        var roi = step.Roi;
        var lastRow = checked(roi.Row + roi.RowCount - 1);
        var lastColumn = checked(roi.Column + roi.ColumnCount - 1);
        var profilePlane = global.UnmeasuredReason is null ? plane : null;
        return new C3DWarpageProfileResult(
            original, plane, global, regions,
            ReadProfile(grid, roi.Row, roi.Column, lastRow, lastColumn, profilePlane),
            ReadProfile(grid, roi.Row, lastColumn, lastRow, roi.Column, profilePlane));
    }

    private static C3DWarpageProfilePlane? CreatePlane(C3DWarpageEvaluation original, out string? reason)
    {
        if (!original.HasMeasurement)
        {
            reason = original.Result.Message;
            return null;
        }

        var frame = new LevelFrameTool().Execute(new LevelFramePlane(
            original.PlaneSlopeX, original.PlaneSlopeY, original.PlaneIntercept, 0, 0));
        if (!frame.Success || frame.SourceToFrameValues.Count != 12)
        {
            reason = frame.Message;
            return null;
        }

        reason = null;
        return new C3DWarpageProfilePlane(
            original.PlaneSlopeX, original.PlaneSlopeY, original.PlaneIntercept,
            frame.HAxis.X, frame.HAxis.Y, frame.HAxis.Z, frame.SourceToFrameValues[11]);
    }

    private static C3DWarpageProfileRegion EvaluateRegion(
        string id, C3DGridRoi roi, int minimumSamples, VisionSdkHeightMapInput source,
        C3DWarpageProfilePlane? plane, string? planeFailure)
    {
        if (plane is null)
        {
            return new C3DWarpageProfileRegion(id, roi, "unavailable", planeFailure, null, null, null, null, null, null);
        }

        // The SDK requires a finite positive limit even when used for measurement only.
        var measurement = VisionSdkHeightMapInspection.EvaluateDatumPlaneRawHeightDeviation(
            new VisionSdkDatumPlaneRawHeightDeviationInspectionInput(
                source, new VisionSdkGridRoi(roi.Row, roi.Column, roi.RowCount, roi.ColumnCount),
                plane.NormalX, plane.NormalY, plane.NormalZ, plane.Offset, double.MaxValue, minimumSamples));
        var metrics = measurement.Result.Metrics.ToDictionary(metric => metric.Name, metric => metric.Value, StringComparer.Ordinal);
        var valid = ReadCount(metrics, "ValidSampleCount");
        var missing = ReadCount(metrics, "MissingSampleCount");
        var support = missing switch
        {
            null => "unavailable",
            0 => "complete",
            _ when valid == 0 => "missing",
            _ => "partial"
        };
        if (!measurement.HasMeasurement)
        {
            return new C3DWarpageProfileRegion(
                id, roi, support, measurement.Result.Message, valid, missing, null, null, null, null);
        }

        var minimum = new C3DWarpageProfileExtremum(
            checked((int)metrics["MinimumResidualRow"]), checked((int)metrics["MinimumResidualColumn"]),
            metrics["MinimumRawHeightResidual"]);
        var maximum = new C3DWarpageProfileExtremum(
            checked((int)metrics["MaximumResidualRow"]), checked((int)metrics["MaximumResidualColumn"]),
            metrics["MaximumRawHeightResidual"]);
        return new C3DWarpageProfileRegion(
            id, roi, support, null, valid, missing, minimum, maximum,
            metrics["PeakToValleyRawHeight"], metrics["RmsRawHeightResidual"]);
    }

    private static int? ReadCount(IReadOnlyDictionary<string, double> metrics, string name) =>
        metrics.TryGetValue(name, out var count) ? checked((int)count) : null;

    private static C3DWarpageProfileSample[] ReadProfile(
        C3DHeightGrid grid, int startRow, int startColumn, int endRow, int endColumn, C3DWarpageProfilePlane? plane) =>
        grid.ReadLineProfile(startRow, startColumn, endRow, endColumn, includeMissing: true).Select(point =>
        {
            var missing = !float.IsFinite(point.RawValue);
            double? signedResidual = null;
            if (!missing && plane is not null
                && VisionSdkHeightMapInspection.TryCalculateDatumPlaneRawHeightResidual(
                    plane.NormalX, plane.NormalY, plane.NormalZ, plane.Offset,
                    point.Column, point.Row, point.RawValue, out var residual))
            {
                signedResidual = residual;
            }

            return new C3DWarpageProfileSample(
                point.Row, point.Column, missing ? null : point.RawValue, missing, signedResidual);
        }).ToArray();
}
