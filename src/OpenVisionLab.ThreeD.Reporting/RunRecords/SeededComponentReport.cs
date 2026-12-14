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

/// <summary>Compares independent grid markers with one signed current-minus-background grid.</summary>
public static class SeededComponentReport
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

    internal sealed record Plan(int SchemaVersion, string GridPlanSha256, string DeltaSha256, string DeltaContentSha256,
        string BackgroundSha256, string DeltaOutputEntityId, string PlanarUnit, string HeightUnit, string MinimumVolumeUnit,
        int Connectivity, double DetectionHeight, double MinimumNeckHeight, int MinimumNeckWidthPx, double MinimumVolume,
        Window[] Windows);
    internal sealed record Window(string Id, int Row, int Column, int RowCount, int ColumnCount, Footprint[] Sites);
    internal sealed record Footprint(string DesignId, int Row, int Column, int RowCount, int ColumnCount);

    // Retain only sparse indices after each window. SDK masks span the entire source.
    internal sealed record Component(string DesignId, GridPositionSite Site, string Status, bool? MarkerQualified,
        int? CellCount, int[]? Indices, double? Volume, bool? BelowMinimumVolume);
    internal sealed record Analysis(Window Window, string Status, string Relation, bool NeckTested, bool? NeckWidthMet,
        double? SaddleHeight, int? TiedCount, int[]? TiedIndices, int? ExtraRegionCount, int? ExtraCellCount,
        int[]? ExtraIndices, List<Component> Items);

    public static void Write(string planPath, string gridPath, string recipePath, string observationsPath, string deltaPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new JSON report is required.");
        var grid = GridIndexReport.Bind(gridPath, recipePath, observationsPath);
        var (plan, planSha256, delta, analyses) = Calculate(planPath, grid, deltaPath);
        var rows = analyses.Select(analysis => Render(analysis, grid)).ToList();
        var report = new
        {
            schemaVersion = 1,
            diagnosticOnly = true,
            semantics = SeededComponentTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion,
            planSha256,
            plan.GridPlanSha256, grid.Plan.RecipeSha256, grid.Plan.SourceSha256, grid.Plan.ObservationsSha256,
            plan.DeltaSha256, plan.DeltaContentSha256, plan.BackgroundSha256, plan.DeltaOutputEntityId,
            delta.CurrentSourceEntityId, delta.BackgroundEntityId, delta.FrameId, delta.Width, delta.Height,
            grid.Plan.CoordinateConvention, maskConvention = "zero-based-source-row-major-indices",
            plan.PlanarUnit, plan.HeightUnit, plan.MinimumVolumeUnit, plan.Connectivity,
            plan.DetectionHeight, plan.MinimumNeckHeight, plan.MinimumNeckWidthPx, plan.MinimumVolume,
            windows = rows,
            extraObservations = grid.Result.Extras.Select(p => new { p.Id, p.Position.X, p.Position.Y })
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }

    internal static (Plan Plan, string Hash, C3DSignedHeightDeltaArtifact Delta, List<Analysis> Windows)
        Calculate(string planPath, GridIndexReport.Binding grid, string deltaPath)
    {
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1, PlanarUnit: "px", HeightUnit: "raw-height", MinimumVolumeUnit: "raw-height*px^2", Connectivity: 4 }
            || plan.GridPlanSha256 != grid.PlanHash || grid.Plan.ObservationKind != "points" || plan.Windows.Length == 0
            || !double.IsFinite(plan.DetectionHeight) || plan.DetectionHeight <= 0
            || !double.IsFinite(plan.MinimumNeckHeight) || plan.MinimumNeckHeight < plan.DetectionHeight
            || plan.MinimumNeckWidthPx < 1 || !double.IsFinite(plan.MinimumVolume) || plan.MinimumVolume <= 0)
            throw new InvalidDataException("Grid, observations or component criteria are incompatible.");

        var delta = ReadDelta(deltaPath, plan, grid.Source);
        // Finite zero is known background. Loading these values through the ordinary C3D codec would lose that distinction.
        var map = new HeightMap3D(delta.Height, delta.Width, 0.5, 0.5, 1, 1, delta.Values.ToArray(),
            "px", delta.Unit, delta.FrameId, delta.OutputEntityId);
        var indexed = grid.Result.Sites.ToDictionary(s => grid.Sites[(s.Row, s.Column)].Id, StringComparer.Ordinal);
        var windowIds = new HashSet<string>(StringComparer.Ordinal);
        var windows = new List<HeightMapRoi>();
        var rows = new List<Analysis>();
        foreach (var window in plan.Windows)
        {
            if (window is null || string.IsNullOrWhiteSpace(window.Id) || !windowIds.Add(window.Id)
                || window.Sites.Length is < 1 or > 2 || window.Sites.Any(s => s is null))
                throw new InvalidDataException("Each window requires a unique ID and one or two markers.");
            var roi = new HeightMapRoi(window.Row, window.Column, window.RowCount, window.ColumnCount);
            if (!roi.IsValidFor(map) || windows.Any(other => Overlap(roi, other)))
                throw new InvalidDataException("Component windows must be disjoint and inside the source.");
            windows.Add(roi);
            rows.Add(Analyze(map, plan, window, roi, grid, indexed));
        }
        return (plan, Convert.ToHexString(SHA256.HashData(bytes)), delta, rows);
    }

    private static C3DSignedHeightDeltaArtifact ReadDelta(string path, Plan plan, C3DHeightFieldSnapshot source)
    {
        using var stream = File.OpenRead(path);
        if (Convert.ToHexString(SHA256.HashData(stream)) != plan.DeltaSha256)
            throw new InvalidDataException("Signed delta file changed.");
        var delta = C3DSignedHeightDeltaArtifactStore.Load(path);
        if (delta.ContentSha256 != plan.DeltaContentSha256 || delta.OutputEntityId != plan.DeltaOutputEntityId
            || delta.BackgroundContentSha256 != plan.BackgroundSha256 || delta.BackgroundRootSourceSha256 != plan.BackgroundSha256
            || delta.CurrentSourceEntityId != source.EntityId || delta.CurrentByteLength != source.ByteLength
            || delta.CurrentSourceContentSha256 != source.ContentSha256 || delta.CurrentRootSourceSha256 != source.RootSourceSha256
            || delta.OutputRootSourceSha256 != source.RootSourceSha256 || delta.CurrentValidSampleCount != source.ValidCount
            || delta.GridOriginColumn != 0 || delta.GridOriginRow != 0 || delta.Width != source.Width || delta.Height != source.Height
            || delta.FrameId != source.FrameId || delta.Unit != source.Unit || delta.Unit != plan.HeightUnit)
            throw new InvalidDataException("Signed delta identity does not match the planned source and background.");
        for (var i = 0; i < delta.Values.Count; i++)
            if (double.IsNaN(source.Values.Span[i]) && !double.IsNaN(delta.Values[i]))
                throw new InvalidDataException("A missing input cannot supply a signed height.");
        return delta;
    }

    private static Analysis Analyze(HeightMap3D map, Plan plan, Window window, HeightMapRoi roi,
        GridIndexReport.Binding grid, Dictionary<string, GridPositionSite> indexed)
    {
        var locations = indexed.Where(pair => Contains(roi, pair.Value.Position)).Select(pair => pair.Key).ToHashSet(StringComparer.Ordinal);
        if (locations.Count != window.Sites.Length || !locations.SetEquals(window.Sites.Select(s => s.DesignId)))
            throw new InvalidDataException("All planned positions in the window must be accounted for.");

        var markers = new List<ComponentMarker>();
        var footprints = new List<HeightMapRoi>();
        var blocked = indexed.Any(pair => !locations.Contains(pair.Key) && pair.Value.Candidates.Any(c => Contains(roi, c.Position)));
        var noData = false;
        foreach (var item in window.Sites)
        {
            var site = indexed[item.DesignId];
            var support = new HeightMapRoi(item.Row, item.Column, item.RowCount, item.ColumnCount);
            if (!support.IsValidFor(map) || item.Row < roi.Row || item.Column < roi.Column
                || item.Row + item.RowCount > roi.Row + roi.RowCount || item.Column + item.ColumnCount > roi.Column + roi.ColumnCount
                || !Contains(support, site.Position) || footprints.Any(other => Overlap(support, other)))
                throw new InvalidDataException("Invalid or overlapping marker footprints.");
            footprints.Add(support);
            if (site.Status == GridPositionSiteStatus.Omitted) continue;
            noData |= grid.NoData.Contains(item.DesignId);
            blocked |= site.Status == GridPositionSiteStatus.Ambiguous;
            var observed = site.Status == GridPositionSiteStatus.Matched ? site.Candidates[0].Position : (GridPoint?)null;
            if (observed.HasValue && !Contains(support, observed.Value))
                throw new InvalidDataException("Observation outside the planned footprint.");
            markers.Add(new ComponentMarker(item.DesignId, site.Position, observed, support));
        }

        SeededComponentResult? result = null;
        if (!blocked && !noData && markers.Count != 0)
        {
            result = new SeededComponentTool().Execute(map, roi, markers, new SeededComponentOptions
            {
                InputRequirements = new HeightMapInputRequirements(plan.PlanarUnit, plan.HeightUnit, grid.Plan.FrameId),
                DetectionHeight = plan.DetectionHeight,
                MinimumNeckHeight = plan.MinimumNeckHeight,
                MinimumNeckWidthPx = plan.MinimumNeckWidthPx,
                MinimumVolume = plan.MinimumVolume,
                ExtraPositions = grid.Result.Extras.Select(p => p.Position).Where(p => Contains(roi, p)).ToArray()
            });
            if (result.Status is SeededComponentStatus.InvalidInput or SeededComponentStatus.InputContractMismatch)
                throw new InvalidDataException("Invalid component plan, seed or measurement contract.");
        }

        var status = noData ? "NoData" : blocked ? "Unresolved" : result?.Status.ToString() ?? "Omitted";
        var items = new List<Component>();
        foreach (var footprint in window.Sites)
        {
            var id = footprint.DesignId;
            var site = indexed[id];
            var item = result?.Items.SingleOrDefault(i => i.Id == id);
            var itemStatus = site.Status == GridPositionSiteStatus.Omitted ? "Omitted" : item?.Status.ToString() ?? status;
            items.Add(new(id, site, itemStatus, item?.MarkerQualified, item?.CellCount, Indices(item?.Mask),
                item is not null && double.IsFinite(item.Volume) ? item.Volume : null, item?.BelowMinimumVolume));
        }
        return new(window, status, result?.Relation.ToString() ?? "Unresolved", result?.NeckTested ?? false,
            result?.NeckWidthMet, result is not null && double.IsFinite(result.SaddleHeight) ? result.SaddleHeight : null,
            result?.TiedCount, Indices(result?.TiedMask), result?.ExtraRegionCount, result?.ExtraCellCount,
            Indices(result?.ExtraMask), items);
    }

    private static object Render(Analysis analysis, GridIndexReport.Binding grid)
    {
        var window = analysis.Window;
        var items = new List<object>();
        foreach (var component in analysis.Items)
        {
            var site = component.Site;
            var candidate = site.Status == GridPositionSiteStatus.Matched ? site.Candidates[0] : null;
            items.Add(new
            {
                component.DesignId, designX = site.Position.X, designY = site.Position.Y,
                indexStatus = grid.NoData.Contains(component.DesignId) ? "NoData" : site.Status.ToString(),
                observationId = candidate?.Id, observedX = candidate?.Position.X, observedY = candidate?.Position.Y,
                candidates = site.Candidates.Select(c => new { c.Id, c.Position.X, c.Position.Y }),
                component.Status, component.MarkerQualified, component.CellCount, component.Indices,
                component.Volume, component.BelowMinimumVolume
            });
        }
        return new
        {
            window.Id, window.Row, window.Column, window.RowCount, window.ColumnCount,
            footprints = window.Sites, analysis.Status, analysis.Relation, analysis.NeckTested, analysis.NeckWidthMet,
            analysis.SaddleHeight, analysis.TiedCount, analysis.TiedIndices, analysis.ExtraRegionCount,
            analysis.ExtraCellCount, analysis.ExtraIndices, items
        };
    }

    private static int[]? Indices(HeightGridMask? mask) => mask is null ? null
        : Enumerable.Range(0, mask.Foreground.Count).Where(i => mask.Foreground[i]).ToArray();

    private static bool Contains(HeightMapRoi area, GridPoint p) =>
        p.X >= area.Column && p.X < area.Column + area.ColumnCount && p.Y >= area.Row && p.Y < area.Row + area.RowCount;

    private static bool Overlap(HeightMapRoi a, HeightMapRoi b) =>
        a.Row < b.Row + b.RowCount && b.Row < a.Row + a.RowCount
        && a.Column < b.Column + b.ColumnCount && b.Column < a.Column + a.ColumnCount;
}
