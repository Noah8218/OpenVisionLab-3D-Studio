using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Reports observed depth slices. A through opening is a declaration, never inferred from absent samples.</summary>
public static class ApertureReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        WriteIndented = true
    };

    private sealed record Plan(int SchemaVersion, string GridPlanSha256, string FrameId, string PlanarUnit,
        string HeightUnit, double PitchX, double PitchY, Site[] Sites);
    private sealed record Site(string DesignId, string ObservationId, string BottomMode, string? EvidenceId,
        C3DConnectedRegionArtifactCell[]? BottomCells, double BottomRadius, double SearchRadius, double RimInnerRadius,
        double RimOuterRadius, double UpperDepth, double LowerDepth, int MinimumRimCount, int MinimumBottomCount,
        double MinimumRimCoverage, double MinimumBottomCoverage, double MaximumRimRms, double MaximumBottomRms);

    public static void Write(string planPath, string gridPath, string recipePath, string observationsPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new JSON report is required.");
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        var grid = GridIndexReport.Bind(gridPath, recipePath, observationsPath);
        var source = grid.Source;
        if (plan is not { SchemaVersion: 1 } || plan.GridPlanSha256 != grid.PlanHash || plan.FrameId != source.FrameId
            || plan.HeightUnit != source.Unit || !RunRecordHistoryAnalysis.ValidId(plan.HeightUnit)
            || plan.PlanarUnit is not ("model" or "px" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || !double.IsFinite(plan.PitchX) || !double.IsFinite(plan.PitchY) || plan.PitchX <= 0 || plan.PitchY <= 0
            || plan.PlanarUnit == "px" && (plan.PitchX != 1 || plan.PitchY != 1)
            || plan.Sites.Any(s => s is null))
            throw new InvalidDataException("The grid, height unit, coordinate frame or pitch is incompatible.");

        var profiles = plan.Sites.ToDictionary(s => s.DesignId, StringComparer.Ordinal);
        var map = new HeightMap3D(source.Height, source.Width, 0.5, 0.5, 1, 1, source.Values.ToArray(),
            "px", source.Unit, source.FrameId, source.EntityId);
        var tool = new HeightMapApertureTool();
        var requirements = new HeightMapInputRequirements("px", plan.HeightUnit, plan.FrameId);
        var rows = new List<object>();
        foreach (var site in grid.Result.Sites)
        {
            var id = grid.Sites[(site.Row, site.Column)].Id;
            var indexStatus = grid.NoData.Contains(id) ? "NoData" : site.Status.ToString();
            if (site.Status != GridPositionSiteStatus.Matched)
            {
                rows.Add(new
                {
                    designId = id, site.Row, site.Column, designX = site.Position.X, designY = site.Position.Y, indexStatus,
                    candidates = site.Candidates.Select(c => new { c.Id, c.Position.X, c.Position.Y })
                });
                continue;
            }

            var candidate = site.Candidates.Single();
            if (!profiles.Remove(id, out var settings) || settings.ObservationId != candidate.Id
                || settings.BottomMode != "Unknown" && !RunRecordHistoryAnalysis.ValidId(settings.EvidenceId))
                throw new InvalidDataException("A unique observation and declared bottom evidence are required.");

            var mode = settings.BottomMode switch
            {
                "Unknown" => ApertureBottomMode.Unknown,
                "Through" => ApertureBottomMode.Through,
                "Observed" => ApertureBottomMode.Observed,
                _ => throw new InvalidDataException("Unknown aperture bottom mode.")
            };
            var mask = BottomMask(map, settings.BottomCells, mode);
            var result = tool.Execute(map, candidate.Position, mask, new ApertureOptions
            {
                InputRequirements = requirements,
                PitchX = plan.PitchX, PitchY = plan.PitchY, PlanarUnit = plan.PlanarUnit,
                BottomMode = mode, BottomRadius = settings.BottomRadius, SearchRadius = settings.SearchRadius,
                RimInnerRadius = settings.RimInnerRadius, RimOuterRadius = settings.RimOuterRadius,
                UpperDepth = settings.UpperDepth, LowerDepth = settings.LowerDepth,
                MinimumRimCount = settings.MinimumRimCount, MinimumBottomCount = settings.MinimumBottomCount,
                MinimumRimCoverage = settings.MinimumRimCoverage, MinimumBottomCoverage = settings.MinimumBottomCoverage,
                MaximumRimRms = settings.MaximumRimRms, MaximumBottomRms = settings.MaximumBottomRms
            });
            if (result.Status is ApertureStatus.InvalidInput or ApertureStatus.InputContractMismatch)
                throw new InvalidDataException("Invalid aperture geometry, observation mask or measurement contract.");

            rows.Add(new
            {
                designId = id, site.Row, site.Column, designX = site.Position.X, designY = site.Position.Y, indexStatus,
                observationId = candidate.Id, observedX = candidate.Position.X, observedY = candidate.Position.Y,
                candidate.DeltaX, candidate.DeltaY, settings,
                status = result.Status.ToString(), bottomStatus = result.BottomStatus.ToString(),
                result.RimCount, result.RimTotalCount, rimRms = Number(result.RimRms),
                referenceHeight = Number(result.ReferenceHeight), slopeX = Number(result.SlopeX), slopeY = Number(result.SlopeY),
                result.SearchCount, result.SearchTotalCount, result.UpperCount, result.LowerCount,
                upperArea = Number(result.UpperArea), lowerArea = Number(result.LowerArea), unknownArea = Number(result.UnknownArea),
                result.BottomCount, result.BottomTotalCount, result.MissingBottomCount, result.UnmarkedBottomCount,
                bottomArea = Number(result.BottomArea), bottomRms = Number(result.BottomRms), bottomDepth = Number(result.BottomDepth)
            });
        }
        if (profiles.Count != 0) throw new InvalidDataException("Unassigned aperture settings.");

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, semantics = HeightMapApertureTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            plan.GridPlanSha256, grid.Plan.RecipeSha256, grid.Plan.SourceSha256, grid.Plan.ObservationsSha256,
            sourceEntityId = source.EntityId, source.Width, source.Height, plan.FrameId, grid.Plan.ObservationKind,
            grid.Plan.CoordinateConvention, positionUnit = "px", plan.PlanarUnit, plan.PitchX, plan.PitchY,
            plan.HeightUnit, areaUnit = $"{plan.PlanarUnit}²", slopeUnit = $"{plan.HeightUnit}/{plan.PlanarUnit}",
            depthReference = "vertical rim plane minus stored height",
            areaBasis = "observed cells at or below each depth slice",
            sites = rows,
            extras = grid.Result.Extras.Select(p => new { p.Id, p.Position.X, p.Position.Y })
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }

    private static HeightGridMask? BottomMask(HeightMap3D source, C3DConnectedRegionArtifactCell[]? cells, ApertureBottomMode mode)
    {
        if (mode != ApertureBottomMode.Observed)
        {
            if (cells is not null) throw new InvalidDataException("Only observed bottoms allow a mask.");
            return null;
        }
        if (cells is not { Length: > 0 }) throw new InvalidDataException("An observed bottom requires explicit cells.");

        var selected = new bool[checked(source.Rows * source.Columns)];
        foreach (var cell in cells)
        {
            if (cell is null || cell.Row < 0 || cell.Column < 0 || cell.Row >= source.Rows || cell.Column >= source.Columns)
                throw new InvalidDataException("Invalid bottom cell.");
            var index = cell.Row * source.Columns + cell.Column;
            if (selected[index]) throw new InvalidDataException("Duplicate bottom cell.");
            selected[index] = true;
        }
        return new HeightGridMask(source.Rows, source.Columns, selected);
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
