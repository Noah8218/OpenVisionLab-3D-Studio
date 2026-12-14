using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Measures only uniquely observed grid sites, using the original C3D and explicit per-site settings.</summary>
public static class BumpHeightReport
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

    internal sealed record Plan(int SchemaVersion, string GridPlanSha256, string HeightUnit, string PlanarUnit, SitePlan[] Sites);
    internal sealed record SitePlan(string DesignId, string ObservationId, string Mode, double CoreRadius,
        double RingInnerRadius, double RingOuterRadius, double NeighborRadius, int MinimumCoreCount, int MinimumRingCount,
        double SaturationHeight, double MaximumCoreRms, double MaximumRingRms);

    public static void Write(string planPath, string gridPath, string recipePath, string observationsPath, string output)
    {
        BumpReportOutput.RequireNew(output);
        var grid = GridIndexReport.Bind(gridPath, recipePath, observationsPath);
        var source = grid.Source;
        var (plan, planSha256, measured) = Calculate(planPath, grid);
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
            var (profile, result) = measured[id];
            rows.Add(new
            {
                designId = id, site.Row, site.Column, designX = site.Position.X, designY = site.Position.Y, indexStatus,
                observationId = candidate.Id, observedX = candidate.Position.X, observedY = candidate.Position.Y,
                candidate.DeltaX, candidate.DeltaY,
                settings = profile,
                status = result.Status.ToString(),
                height = result.Success ? result.Height : (double?)null,
                referenceHeight = Number(result.ReferenceHeight),
                radialCoefficient = Number(result.RadialCoefficient),
                coreRms = Number(result.CoreRms),
                ringRms = Number(result.RingRms),
                result.CoreCount, result.RingCount, result.ExcludedNeighborCount,
                result.MissingCoreCount, result.MissingRingCount, result.SaturatedCoreCount, result.SaturatedRingCount
            });
        }

        var report = new
        {
            schemaVersion = 1,
            diagnosticOnly = true,
            semantics = HeightMapBumpHeightTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion,
            planSha256,
            plan.GridPlanSha256, grid.Plan.RecipeSha256, grid.Plan.SourceSha256, grid.Plan.ObservationsSha256,
            sourceEntityId = source.EntityId, source.FrameId, grid.Plan.ObservationKind, grid.Plan.CoordinateConvention,
            plan.PlanarUnit, plan.HeightUnit,
            radialCoefficientUnit = $"{plan.HeightUnit}/px²",
            sites = rows,
            extras = grid.Result.Extras.Select(p => new { p.Id, p.Position.X, p.Position.Y })
        };
        BumpReportOutput.Write(output, report, Options);
    }

    internal static (Plan Plan, string Hash, Dictionary<string, (SitePlan Profile, BumpHeightResult Result)> Sites)
        Calculate(string planPath, GridIndexReport.Binding grid)
    {
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        var source = grid.Source;
        if (plan is not { SchemaVersion: 1, PlanarUnit: "px" } || grid.PlanHash != plan.GridPlanSha256
            || source.Unit != plan.HeightUnit || string.IsNullOrWhiteSpace(source.Unit) || source.Unit != source.Unit.Trim()
            || plan.Sites.Length != grid.Result.Sites.Count(s => s.Status == GridPositionSiteStatus.Matched))
            throw new InvalidDataException("Grid plan, units or matched site count changed.");

        var settings = new Dictionary<string, SitePlan>(StringComparer.Ordinal);
        foreach (var site in plan.Sites)
            if (site is null || !settings.TryAdd(site.DesignId, site) || site.Mode is not ("FlatTop" or "Apex"))
                throw new InvalidDataException("Each matched site needs a unique plan and a supported mode.");

        // Pixel-edge coordinates are inherited from the grid index, never converted to physical XY.
        var map = new HeightMap3D(source.Height, source.Width, 0.5, 0.5, 1, 1, source.Values.ToArray(),
            "px", source.Unit, source.FrameId, source.EntityId);
        var requirements = new HeightMapInputRequirements(plan.PlanarUnit, plan.HeightUnit, grid.Plan.FrameId);
        var tool = new HeightMapBumpHeightTool();
        var measured = new Dictionary<string, (SitePlan, BumpHeightResult)>(StringComparer.Ordinal);
        foreach (var site in grid.Result.Sites)
        {
            var id = grid.Sites[(site.Row, site.Column)].Id;
            if (site.Status != GridPositionSiteStatus.Matched) continue;
            var candidate = site.Candidates.Single();
            if (!settings.TryGetValue(id, out var profile) || candidate.Id != profile.ObservationId)
                throw new InvalidDataException("The plan does not identify the unique observation at this design site.");

            var result = tool.Execute(map, candidate.Position, NeighborCenters(grid.Result, site), new BumpHeightOptions
            {
                InputRequirements = requirements,
                Mode = profile.Mode == "Apex" ? BumpHeightMode.Apex : BumpHeightMode.FlatTop,
                CoreRadius = profile.CoreRadius,
                RingInnerRadius = profile.RingInnerRadius,
                RingOuterRadius = profile.RingOuterRadius,
                NeighborRadius = profile.NeighborRadius,
                MinimumCoreCount = profile.MinimumCoreCount,
                MinimumRingCount = profile.MinimumRingCount,
                SaturationHeight = profile.SaturationHeight,
                MaximumCoreRms = profile.MaximumCoreRms,
                MaximumRingRms = profile.MaximumRingRms
            });
            if (result.Status is BumpHeightStatus.InvalidInput or BumpHeightStatus.InputContractMismatch
                || result.SourceId != source.EntityId || result.FrameId != source.FrameId
                || result.HeightUnit != plan.HeightUnit || result.PlanarUnit != plan.PlanarUnit)
                throw new InvalidDataException("Invalid bump parameters or measurement contract.");
            measured.Add(id, (profile, result));
        }
        return (plan, Convert.ToHexString(SHA256.HashData(bytes)), measured);
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;

    // A missing match does not establish bare substrate. Guard design locations as well as actual observations.
    private static GridPoint[] NeighborCenters(GridPositionIndexResult grid, GridPositionSite current)
    {
        var points = new HashSet<GridPoint>();
        foreach (var other in grid.Sites)
        {
            if (other == current || other.Status == GridPositionSiteStatus.Omitted) continue;
            points.Add(other.Position);
            foreach (var candidate in other.Candidates) points.Add(candidate.Position);
        }
        foreach (var extra in grid.Extras) points.Add(extra.Position);
        return points.ToArray();
    }
}
