using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Reviews signed residual cells from a saved sidecar without refitting a datum or reading source paths.</summary>
public static class SignedRegionReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        Converters = { new JsonStringEnumConverter() }
    };

    internal sealed record Plan(int SchemaVersion, ToolRecipeSignedDeltaSidecarReference Binding, string SidecarSha256,
        string PlanarUnit, double PitchX, double PitchY, double PositiveThreshold, double NegativeThreshold,
        int MinimumCellCount, string Connectivity, string? TruthSha256);
    private sealed record Labels(int SchemaVersion, string ArtifactSha256, Label[] Objects);
    private sealed record Label(string Id, string Sign, C3DConnectedRegionArtifactCell[] Cells);

    internal static (Plan Plan, string PlanHash, C3DSignedHeightDeltaArtifact Artifact, HeightMap3D Map, SignedDeviationOptions Settings)
        Bind(string planPath, string sidecarPath, bool hasTruth, string? expectedHash = null)
    {
        var bytes = File.ReadAllBytes(planPath);
        var planHash = Convert.ToHexString(SHA256.HashData(bytes));
        if (expectedHash is not null && !planHash.Equals(expectedHash, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Signed region plan changed.");
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || plan.Connectivity is not ("Four" or "Eight")
            || plan.PlanarUnit is not ("model" or "px" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || !double.IsFinite(plan.PitchX) || plan.PitchX <= 0 || !double.IsFinite(plan.PitchY) || plan.PitchY <= 0
            || plan.PlanarUnit == "px" && (plan.PitchX != 1 || plan.PitchY != 1)
            || hasTruth != (plan.TruthSha256 is not null))
            throw new InvalidDataException("Invalid signed region plan, units or label binding.");

        var artifact = ReadSidecar(planPath, sidecarPath, plan.Binding, plan.SidecarSha256);
        var map = new HeightMap3D(artifact.Height, artifact.Width, 0, 0, plan.PitchX, plan.PitchY, artifact.Values.ToArray(),
            plan.PlanarUnit, artifact.Unit, artifact.FrameId, artifact.OutputEntityId);
        var settings = new SignedDeviationOptions
        {
            InputRequirements = new HeightMapInputRequirements(plan.PlanarUnit, artifact.Unit, artifact.FrameId),
            Connectivity = plan.Connectivity == "Four" ? ConnectedRegionConnectivity.Four : ConnectedRegionConnectivity.Eight,
            PositiveThreshold = plan.PositiveThreshold,
            NegativeThreshold = plan.NegativeThreshold,
            MinimumCellCount = plan.MinimumCellCount
        };
        return (plan, planHash, artifact, map, settings);
    }

    public static void Write(string planPath, string sidecarPath, string? truthPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new JSON report is required.");
        var (plan, planHash, artifact, map, settings) = Bind(planPath, sidecarPath, truthPath is not null);
        var truth = truthPath is null ? null : ReadTruth(truthPath, plan.TruthSha256!, artifact.ContentSha256);
        var result = new SignedDeviationRegionTool().Execute(map, settings, truth);
        if (!result.Success || result.MissingCount != artifact.MissingEitherSampleCount || result.ZeroCount != artifact.ZeroDeltaSampleCount)
            throw new InvalidDataException($"Signed region analysis failed: {result.Status}.");

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, semantics = SignedDeviationRegionTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256 = planHash,
            plan.SidecarSha256, artifact.ContentSha256, artifact.OutputContentSha256, artifact.StepId, artifact.OutputEntityId,
            artifact.CurrentSourceContentSha256, artifact.CurrentRootSourceSha256, artifact.BackgroundContentSha256,
            artifact.BackgroundRootSourceSha256, artifact.FrameId, artifact.Width, artifact.Height,
            artifact.GridOriginColumn, artifact.GridOriginRow, artifact.SubtractionPolicy, artifact.ZeroDeltaPolicy,
            coordinates = "local zero-based row,column; outline vertices on cell edges",
            heightUnit = artifact.Unit, plan.PlanarUnit, plan.PitchX, plan.PitchY,
            areaUnit = $"{plan.PlanarUnit}²", volumeUnit = $"{plan.PlanarUnit}²·{artifact.Unit}",
            volumeReference = "signed residual from zero over observed cells",
            plan.Connectivity, plan.PositiveThreshold, plan.NegativeThreshold, plan.MinimumCellCount,
            artifact.PairedValidSampleCount, artifact.ZeroDeltaSampleCount, artifact.PositiveDeltaSampleCount,
            artifact.NegativeDeltaSampleCount, result.MissingCount,
            objectCount = result.Regions.Count, includedCount = result.Regions.Count(r => r.Included),
            positiveCount = result.Regions.Count(r => r.Sign == DeviationSign.Positive),
            negativeCount = result.Regions.Count(r => r.Sign == DeviationSign.Negative),
            regions = result.Regions.Select(r => new
            {
                r.Index, r.Sign, r.Included, r.TouchesBorder, r.TouchesMissing,
                belowMinimum = r.CellCount < plan.MinimumCellCount,
                r.CellCount, r.Bounds, r.Extreme, r.ExtremeCell, observedArea = r.Area, observedSignedVolume = r.SignedVolume,
                r.Cells, r.Edges, r.Relation, r.TruthIds
            }),
            plan.TruthSha256,
            truth = truth is null ? null : result.Truth,
            comparison = truth is null ? null : new
            {
                oneToOne = result.Truth.Count(t => t.Relation == DeviationRelation.OneToOne),
                splitTruths = result.Truth.Count(t => t.Relation == DeviationRelation.Split),
                mergedRegions = result.Regions.Count(r => r.Relation == DeviationRelation.Merged),
                missedTruths = result.Truth.Count(t => t.Relation == DeviationRelation.Missed),
                extraRegions = result.Regions.Count(r => r.Relation == DeviationRelation.Extra),
                unobservableTruths = result.Truth.Count(t => t.Relation == DeviationRelation.Unobservable),
                excludedTruths = result.Truth.Count(t => t.Relation == DeviationRelation.Excluded),
                complexTruths = result.Truth.Count(t => t.Relation == DeviationRelation.Complex)
            }
        };
        // Stream cell sets and edges into the existing atomic writer without an additional full JSON string.
        InspectionRunRecordReports.WriteAtomically(output, writer => JsonSerializer.Serialize(writer.BaseStream, report, Options), overwrite: false);
    }

    internal static C3DSignedHeightDeltaArtifact ReadSidecar(string planPath, string sidecarPath,
        ToolRecipeSignedDeltaSidecarReference binding, string sidecarSha256)
    {
        var locator = Path.GetFullPath(binding.Path, Path.GetDirectoryName(Path.GetFullPath(planPath))!);
        if (!string.Equals(locator, Path.GetFullPath(sidecarPath), StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The selected sidecar differs from the plan.");
        using var sidecar = File.OpenRead(sidecarPath);
        if (!SameHash(sidecarSha256, sidecar))
            throw new InvalidDataException("Signed sidecar hash mismatch.");
        var artifact = C3DSignedHeightDeltaArtifactStore.Load(sidecarPath);
        if (!binding.TryValidateContract(artifact.StepId, C3DSignedHeightDeltaRecipePolicy.ToolId, artifact.OutputEntityId, artifact, out _)
            || artifact.OutputRootSourceSha256 != artifact.CurrentRootSourceSha256
            || artifact.Unit is not ("raw-height" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || !RunRecordHistoryAnalysis.ValidId(artifact.FrameId) || artifact.Values.Any(double.IsInfinity))
            throw new InvalidDataException("The signed map is incompatible with its source, grid, unit or frame.");
        return artifact;
    }

    private static bool SameHash(string expected, Stream input) =>
        Convert.ToHexString(SHA256.HashData(input)).Equals(expected, StringComparison.OrdinalIgnoreCase);

    private static SignedDeviationTruth[] ReadTruth(string path, string hash, string artifactHash)
    {
        using var input = File.OpenRead(path);
        if (!SameHash(hash, input)) throw new InvalidDataException("Truth mask file hash mismatch.");
        input.Position = 0;
        var labels = JsonSerializer.Deserialize<Labels>(input, Options);
        if (labels is not { SchemaVersion: 1 } || labels.ArtifactSha256 != artifactHash
            || labels.Objects.Any(o => o is null || !RunRecordHistoryAnalysis.ValidId(o.Id)
                || o.Sign is not ("Positive" or "Negative") || o.Cells.Any(cell => cell is null)))
            throw new InvalidDataException("Invalid truth object or foreign signed map.");
        return labels.Objects.Select(o => new SignedDeviationTruth(o.Id,
            o.Sign == "Positive" ? DeviationSign.Positive : DeviationSign.Negative,
            o.Cells.Select(c => new HeightGridCell(c.Row, c.Column)).ToArray())).ToArray();
    }
}
