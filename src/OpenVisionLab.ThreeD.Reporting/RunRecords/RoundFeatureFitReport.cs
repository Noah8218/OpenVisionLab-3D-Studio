using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Fits an explicitly selected 3D circle or sphere in one declared, source-bound XYZ frame.</summary>
public static class RoundFeatureFitReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private sealed record Plan(int SchemaVersion, string SourceSha256, long SourceByteLength, string SourceEntityId,
        string FrameId, string Unit, string[] PointIds, string Model, int MinimumInlierCount,
        double MaximumResidual, double MaximumConditionNumber, double MinimumModelSeparation, double? MaximumGapDegrees);

    public static void Write(string planPath, string pointsPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new fit report is required.");
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || plan.PointIds.Length is < 1 or > 32
            || (plan.Model, plan.MaximumGapDegrees) is not (("Circle", > 0 and < 180) or ("Sphere", null)))
            throw new InvalidDataException("Invalid point count, geometry or angular coverage limit.");

        var source = DieTiltReport.ReadPoints(pointsPath, plan.SourceSha256, plan.SourceByteLength, plan.SourceEntityId, plan.FrameId, plan.Unit);
        var points = source.SelectPoints(plan.PointIds);
        var result = new RoundFeatureFitTool().Execute(points, new RoundFeatureFitOptions
        {
            Model = plan.Model == "Circle" ? RoundFeatureModel.Circle : RoundFeatureModel.Sphere,
            MinimumInlierCount = plan.MinimumInlierCount,
            MaximumResidual = plan.MaximumResidual,
            MaximumConditionNumber = plan.MaximumConditionNumber,
            MinimumModelSeparation = plan.MinimumModelSeparation,
            MaximumGapDegrees = plan.MaximumGapDegrees
        });
        if (result.Status is RoundFeatureFitStatus.InvalidInput or RoundFeatureFitStatus.CapacityExceeded
            || result.Success && result.Residuals.Count != plan.PointIds.Length)
            throw new InvalidDataException("Invalid fit settings or incomplete residual evidence.");

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, sdk = VisionSdkHeightMapInspection.PackageVersion,
            semantics = RoundFeatureFitTool.Semantics, status = result.Status.ToString(),
            planSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            sourceSha256 = source.SourceHash, sourceByteLength = source.SourceLength, source.SourceEntityId,
            source.FrameId, source.Unit, source.CoordinateConvention, source.Origin, sourcePointCount = source.Points.Count,
            settings = new
            {
                plan.Model, plan.PointIds, plan.MinimumInlierCount, plan.MaximumResidual, plan.MaximumConditionNumber,
                plan.MinimumModelSeparation, plan.MaximumGapDegrees
            },
            result.HypothesisCount,
            measurement = !result.Success ? null : new
            {
                result.Center, result.Radius, result.PlaneNormal, result.InlierRms, result.ConditionNumber,
                maximumGapDegrees = double.IsFinite(result.MaximumGapDegrees) ? result.MaximumGapDegrees : (double?)null,
                result.ContainsCenter, inlierCount = result.InlierIndices.Count,
                points = plan.PointIds.Select((id, i) => new
                {
                    pointId = id, position = points[i], residual = result.Residuals[i], inlier = result.InlierIndices.Contains(i)
                })
            }
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }
}
