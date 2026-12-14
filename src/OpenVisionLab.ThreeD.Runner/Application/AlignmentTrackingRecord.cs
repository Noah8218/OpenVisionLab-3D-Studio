using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

/// <summary>Immutable evidence of an accepted pair. Checking it never runs alignment or inspection.</summary>
internal static class AlignmentTrackingRecord
{
    private const string Schema = TrackingPreview.RecordSchema;

    public static string Create(
        C3DHeightImageAlignmentRunnerSpecification spec,
        C3DHeightImageAlignmentArtifact primary, C3DHeightImageAlignmentArtifact secondary,
        GridRigidPoseAgreementResult agreement, double firstCoverage, double secondCoverage,
        GridRigidTransformResult mapping, string roiId, HeightMapRegionStatisticsResult? height)
    {
        return JsonSerializer.Serialize(new
        {
            schema = Schema,
            sdk = VisionSdkHeightMapInspection.PackageSourceCommit,
            alignmentVersion = C3DHeightImageAlignmentArtifact.ContractVersion,
            dependencies = TrackingPreview.Dependencies(spec),
            roles = new { anchor = primary.SelectionId, check = secondary.SelectionId, region = roiId,
                operation = height is null ? "Map" : "Height" },
            primary = new { primary.Pose, primary.ContentSha256 },
            secondary = new { secondary.Pose, secondary.ContentSha256 },
            agreement = new
            {
                agreement.ReferenceBaselinePixels, agreement.DetectedBaselinePixels,
                agreement.FirstResidualPixels, agreement.SecondResidualPixels, agreement.AngleDifferenceDegrees,
                agreement.RegionIntersectionOverUnion, firstCoverage, secondCoverage
            },
            movingCorners = mapping.TransformedPoints,
            inverseCorners = mapping.InverseMappedPoints,
            height = height is null ? null : new
            {
                height.TotalCellCount, height.FiniteCellCount, height.MissingCellCount,
                height.Minimum, height.Maximum, height.Mean, primary.Unit
            }
        });
    }

    public static string Digest(string json) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json + Environment.NewLine)));

    public static string Check(C3DHeightImageAlignmentRunnerSpecification spec, string path, string expected)
    {
        TrackingPreview.ReadCheckedRecord(spec, path, expected);
        return $"TrackingReview|status=Current|inspectionExecuted=False|sha256={expected.ToUpperInvariant()}";
    }
}
