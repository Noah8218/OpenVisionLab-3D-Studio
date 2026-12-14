using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Compares the minimum slab of selected samples with the range along an explicit fixed datum normal.</summary>
public static class PlaneZoneReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    private sealed record Plan(int SchemaVersion, string SourceSha256, long SourceByteLength, string SourceEntityId,
        string FrameId, string Unit, string[] PointIds, string DatumId, ThreeDPoint DatumPoint, ThreeDPoint DatumNormal);

    public static void Write(string planPath, string pointsPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new JSON report is required.");
        using var stream = File.OpenRead(planPath);
        var planHash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || !RunRecordHistoryAnalysis.ValidId(plan.DatumId))
            throw new InvalidDataException("A versioned plan with a named datum is required.");

        var source = DieTiltReport.ReadPoints(pointsPath, plan.SourceSha256, plan.SourceByteLength,
            plan.SourceEntityId, plan.FrameId, plan.Unit);
        var selected = source.SelectPoints(plan.PointIds);
        var result = new ParallelPlaneZoneTool().Execute(selected, plan.DatumPoint, plan.DatumNormal);
        if (!result.Success || result.DatumDeviations.Count != selected.Length)
            throw new InvalidDataException($"Plane zone measurement unavailable: {result.Status}.");

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, semantics = ParallelPlaneZoneTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, status = result.Status.ToString(),
            planSha256 = planHash, sourceSha256 = source.SourceHash, sourceByteLength = source.SourceLength,
            source.SourceEntityId, source.FrameId, source.Unit, source.CoordinateConvention, source.Origin,
            sourcePointCount = source.Points.Count, plan.PointIds,
            minimumZone = new
            {
                method = "minimum-parallel-plane-separation-on-selected-points",
                width = result.MinimumWidth, normal = result.MinimumNormal,
                lowerPointIds = result.MinimumLowerIndices.Select(index => plan.PointIds[index]),
                upperPointIds = result.MinimumUpperIndices.Select(index => plan.PointIds[index])
            },
            parallelism = new
            {
                method = "range-of-signed-distances-along-fixed-normal",
                plan.DatumId, plan.DatumPoint, suppliedNormal = plan.DatumNormal, unitNormal = result.DatumNormal,
                minimum = result.DatumMinimum, maximum = result.DatumMaximum, range = result.DatumRange,
                // Preserve all IDs tied at the SDK's reported precision. The drawing decides the contact direction.
                minimumPointIds = plan.PointIds.Where((_, i) => result.DatumDeviations[i] == result.DatumMinimum),
                maximumPointIds = plan.PointIds.Where((_, i) => result.DatumDeviations[i] == result.DatumMaximum),
                deviations = plan.PointIds.Select((pointId, i) => new { pointId, signedDistance = result.DatumDeviations[i] })
            }
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }
}
