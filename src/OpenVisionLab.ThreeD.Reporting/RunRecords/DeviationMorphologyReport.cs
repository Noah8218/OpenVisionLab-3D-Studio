using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Describes signed components using declared shape thresholds. Labels are never inputs.</summary>
public static class DeviationMorphologyReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record Plan(int SchemaVersion, string RegionPlanSha256, double MaximumCompactAspect,
        double MinimumScratchAspect, double MinimumAbsoluteHeight, double MinimumScratchLength, double MinimumBend);

    private sealed record Truth(int SchemaVersion, string Origin, string EvidenceId, string ArtifactSha256,
        string PlanarUnit, double? NormalArea, Mark[] Objects);
    private sealed record Mark(string Id, string Kind, Pixel[] Cells);
    private sealed record Pixel(int Row, int Column);

    public static void Write(string planPath, string regionPath, string sidecarPath, string output,
        string? truthPath = null, string? truthSha256 = null)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new morphology report is required.");
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || string.IsNullOrWhiteSpace(plan.RegionPlanSha256))
            throw new InvalidDataException("A pinned signed region plan is required.");
        var (region, hash, artifact, map, segmentation) = SignedRegionReport.Bind(regionPath, sidecarPath, false, plan.RegionPlanSha256);
        var result = new DeviationMorphologyTool().Execute(map, segmentation, new DeviationMorphologyOptions
        {
            MaximumCompactAspect = plan.MaximumCompactAspect,
            MinimumScratchAspect = plan.MinimumScratchAspect,
            MinimumAbsoluteHeight = plan.MinimumAbsoluteHeight,
            MinimumScratchLength = plan.MinimumScratchLength,
            MinimumBend = plan.MinimumBend
        });
        if (!result.Success) throw new InvalidDataException($"Morphology analysis unavailable: {result.Status}.");
        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, sdk = VisionSdkHeightMapInspection.PackageVersion,
            semantics = DeviationMorphologyTool.Semantics, segmentationSemantics = SignedDeviationRegionTool.Semantics,
            planSha256 = Convert.ToHexString(SHA256.HashData(bytes)), regionPlanSha256 = hash, sourceSha256 = region.SidecarSha256,
            artifact.ContentSha256, artifact.OutputEntityId, artifact.FrameId, artifact.GridOriginColumn, artifact.GridOriginRow,
            artifact.Width, artifact.Height, artifact.PairedValidSampleCount, artifact.ZeroDeltaSampleCount, artifact.MissingEitherSampleCount,
            heightUnit = artifact.Unit, region.PlanarUnit, region.PitchX, region.PitchY,
            angleConvention = "counterclockwise-from-X-modulo-180",
            curvatureModel = "signed second differences at the extreme; Hessian eigenvalues for isotropic footprints",
            curvatureUnit = $"{artifact.Unit}/{region.PlanarUnit}²", region.Connectivity, region.MinimumCellCount,
            region.PositiveThreshold, region.NegativeThreshold, plan.MaximumCompactAspect, plan.MinimumScratchAspect,
            plan.MinimumAbsoluteHeight, plan.MinimumScratchLength, plan.MinimumBend,
            objectCount = result.Items.Count, unclassifiedCount = result.Items.Count(i => i.Kind == DeviationKind.Unclassified),
            items = result.Items.Select(item => new
            {
                item.Region.Index, item.Region.Sign, item.Region.Bounds, item.Region.CellCount,
                item.Region.ExtremeCell, item.Region.Extreme, item.Region.Area,
                item.Region.Included, item.Region.TouchesBorder, item.Region.TouchesMissing,
                item.Kind, item.Reason, length = Number(item.Length), width = Number(item.Width),
                aspectRatio = Number(item.AspectRatio), angleDegrees = Number(item.AngleDegrees),
                alongCurvature = Number(item.AlongCurvature), acrossCurvature = Number(item.AcrossCurvature)
            })
        };
        // The classifier never sees the reference labels. Only score after all predictions are fixed.
        if ((truthPath is null) != (truthSha256 is null)) throw new InvalidDataException("Incomplete truth binding.");
        object payload = truthPath is null ? report : new
        {
            classification = report,
            validation = Compare(truthPath, truthSha256!, artifact.ContentSha256, region.PlanarUnit,
                artifact.MissingEitherSampleCount, map, segmentation, result)
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => JsonSerializer.Serialize(writer.BaseStream, payload, Options), overwrite: false);
    }

    private static object Compare(string path, string sha, string artifact, string unit, long missing,
        HeightMap3D map, SignedDeviationOptions settings, DeviationMorphologyResult classified)
    {
        using var input = File.OpenRead(path);
        string digest = Convert.ToHexString(SHA256.HashData(input));
        if (!digest.Equals(sha, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Class reference changed.");
        input.Position = 0;
        var truth = JsonSerializer.Deserialize<Truth>(input, Options);
        if (truth is not { SchemaVersion: 1 } || truth.Origin is not ("synthetic" or "reference")
            || !RunRecordHistoryAnalysis.ValidId(truth.EvidenceId) || truth.ArtifactSha256 != artifact
            || truth.PlanarUnit != unit || (truth.Objects.Length == 0) != truth.NormalArea.HasValue
            || truth.NormalArea is { } area && (!double.IsFinite(area) || area <= 0 || missing != 0)
            || truth.Objects.Any(o => o is null || !RunRecordHistoryAnalysis.ValidId(o.Id)
                || o.Kind is not ("Scratch" or "Bump" or "Dent") || o.Cells.Length == 0 || o.Cells.Any(c => c is null))
            || truth.Objects.Select(o => o.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count() != truth.Objects.Length)
            throw new InvalidDataException("Invalid class reference.");

        var masks = truth.Objects.Select(o => new SignedDeviationTruth(o.Id,
            o.Kind == "Bump" ? DeviationSign.Positive : DeviationSign.Negative,
            o.Cells.Select(c => new HeightGridCell(c.Row, c.Column)).ToArray())).ToArray();
        var matched = new SignedDeviationRegionTool().Execute(map, settings, masks);
        if (!matched.Success || matched.Regions.Count != classified.Items.Count)
            throw new InvalidDataException("Invalid class mask coverage.");
        var predictions = classified.Items.ToDictionary(item => item.Region.Index, item => item.Kind);
        var kinds = truth.Objects.ToDictionary(o => o.Id, o => o.Kind);
        var observed = matched.Truth.Where(t => t.Relation != DeviationRelation.Unobservable).ToArray();
        var eligible = matched.Regions.Where(r => r.Included && r.Relation != DeviationRelation.Unobservable).ToArray();
        var counts = new DerivedMeasurementTool();
        double? Rate(int count, double denominator)
        {
            if (denominator == 0) return null;
            var rate = counts.Execute(DerivedMeasurementOperation.Ratio, [count, denominator]);
            return rate.Success ? rate.Value : throw new InvalidDataException("Unrepresentable rate.");
        }
        var classes = new[] { DeviationKind.Scratch, DeviationKind.Dent, DeviationKind.Bump }.Select(kind =>
        {
            int expected = observed.Count(t => kinds[t.Id] == kind.ToString());
            var predicted = eligible.Where(r => predictions[r.Index] == kind).ToArray();
            int correct = predicted.Count(r => r.Relation == DeviationRelation.OneToOne
                && kinds[r.TruthIds.Single()] == kind.ToString());
            return new { kind, expected, predicted = predicted.Length, correct,
                precision = Rate(correct, predicted.Length), recall = Rate(correct, expected) };
        }).ToArray();
        return new
        {
            truthSha256 = digest, truth.Origin, truth.EvidenceId, truth.NormalArea, areaUnit = unit + "²",
            correspondence = "same-sign-cell-overlap-one-to-one", classes,
            falseCallsPerUnitArea = truth.NormalArea is { } normal
                ? Rate(eligible.Count(r => predictions[r.Index] != DeviationKind.Unclassified), normal) : null,
            unclassified = eligible.Count(r => predictions[r.Index] == DeviationKind.Unclassified),
            references = matched.Truth.Select(t => new { t.Id, kind = kinds[t.Id], t.Relation, t.RegionIndices }),
            detections = matched.Regions.Select(r => new { r.Index, kind = predictions[r.Index], r.Relation, r.TruthIds })
        };
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
