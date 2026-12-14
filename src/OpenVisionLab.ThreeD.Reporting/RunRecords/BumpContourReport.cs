using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Measures a specified absolute height contour only at unique, source-bound observations.</summary>
public static class BumpContourReport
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

    internal sealed record Plan(int SchemaVersion, string GridPlanSha256, string FrameId,
        string HeightUnit, string PlanarUnit, double PitchX, double PitchY, double Level, string Model,
        double MaximumAngularGapDegrees, int MinimumCrossings, double MaximumFitError, Site[] Sites);
    internal sealed record Site(string DesignId, string ObservationId);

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
            if (!measured.TryGetValue(id, out var item))
                throw new InvalidDataException("Contour results do not match the requested IDs.");
            var candidate = site.Candidates.Single();
            rows.Add(new
            {
                designId = id, site.Row, site.Column, designX = site.Position.X, designY = site.Position.Y, indexStatus,
                observationId = candidate.Id, observedX = candidate.Position.X, observedY = candidate.Position.Y,
                status = item.Status.ToString(), item.CrossingCount, item.MissingEdgeCount,
                angularGapDegrees = Number(item.AngularGapDegrees), fitError = Number(item.FitError),
                measurement = !item.Success ? null : new
                {
                    centerX = item.Center.X, centerY = item.Center.Y,
                    item.OffsetX, item.OffsetY, item.OffsetDistance, item.MajorDiameter, item.MinorDiameter,
                    angleDegrees = Number(item.AngleDegrees), item.NearestId, nearestDistance = Number(item.NearestDistance)
                }
            });
        }

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, calibrated = false, semantics = HeightContourTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256,
            plan.GridPlanSha256, grid.Plan.RecipeSha256, grid.Plan.SourceSha256, grid.Plan.ObservationsSha256,
            sourceEntityId = source.EntityId, source.FrameId, grid.Plan.ObservationKind, grid.Plan.CoordinateConvention,
            coordinateUnit = "px", plan.PlanarUnit, plan.PitchX, plan.PitchY, plan.HeightUnit, plan.Level, plan.Model,
            plan.MaximumAngularGapDegrees, plan.MinimumCrossings, plan.MaximumFitError,
            angleConvention = "counterclockwise-from-X-modulo-180", neighborScope = "measured-sites-only",
            sites = rows, extras = grid.Result.Extras.Select(p => new { p.Id, p.Position.X, p.Position.Y })
        };
        BumpReportOutput.Write(output, report, Options);
    }

    internal static (Plan Plan, string Hash, Dictionary<string, HeightContourItem> Sites)
        Calculate(string planPath, GridIndexReport.Binding grid)
    {
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        var source = grid.Source;
        if (plan is not { SchemaVersion: 1 } || plan.GridPlanSha256 != grid.PlanHash || plan.FrameId != source.FrameId
            || plan.HeightUnit != source.Unit || string.IsNullOrWhiteSpace(source.Unit) || source.Unit != source.Unit.Trim()
            || plan.PlanarUnit is not ("model" or "px" or "mm" or "µm" or "μm" or "um" or "nm" or "m")
            || plan.PlanarUnit == "px" && (plan.PitchX != 1 || plan.PitchY != 1)
            || plan.Model is not ("Circle" or "Ellipse") || plan.Sites.Any(s => s is null))
            throw new InvalidDataException("Contour plan, units, model or source frame mismatch.");

        var pairs = plan.Sites.ToDictionary(s => s.DesignId, s => s.ObservationId, StringComparer.Ordinal);
        var seeds = new List<HeightContourSeed>();
        var guards = grid.Result.Extras.Select(p => p.Position).ToList();
        foreach (var site in grid.Result.Sites)
        {
            if (site.Status != GridPositionSiteStatus.Matched)
            {
                guards.AddRange(site.Candidates.Select(c => c.Position));
                continue;
            }
            var id = grid.Sites[(site.Row, site.Column)].Id;
            var candidate = site.Candidates.Single();
            if (!pairs.Remove(id, out var observationId) || observationId != candidate.Id)
                throw new InvalidDataException("The plan must identify every unique grid match.");
            seeds.Add(new HeightContourSeed(id, candidate.Position, site.Position));
        }
        if (pairs.Count != 0)
            throw new InvalidDataException("The contour plan contains unmatched sites.");

        // Grid positions remain pixel-edge coordinates. The SDK applies the declared planar scale for fitting.
        var map = new HeightMap3D(source.Height, source.Width, 0.5, 0.5, 1, 1, source.Values.ToArray(),
            "px", source.Unit, source.FrameId, source.EntityId);
        var result = new HeightContourTool().Execute(map, seeds, new HeightContourOptions
        {
            InputRequirements = new HeightMapInputRequirements("px", plan.HeightUnit, plan.FrameId),
            PitchX = plan.PitchX, PitchY = plan.PitchY, PlanarUnit = plan.PlanarUnit,
            Model = plan.Model == "Circle" ? HeightContourModel.Circle : HeightContourModel.Ellipse,
            Level = plan.Level, MaximumAngularGapDegrees = plan.MaximumAngularGapDegrees,
            MinimumCrossings = plan.MinimumCrossings, MaximumFitError = plan.MaximumFitError,
            GuardPositions = guards
        });
        if (!result.Success || result.Items.Count != seeds.Count)
            throw new InvalidDataException($"Contour analysis unavailable: {result.Status}.");

        var measured = result.Items.ToDictionary(item => item.Id, StringComparer.Ordinal);
        if (seeds.Any(seed => !measured.ContainsKey(seed.Id)))
            throw new InvalidDataException("Contour results do not match the requested IDs.");
        return (plan, Convert.ToHexString(SHA256.HashData(bytes)), measured);
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
