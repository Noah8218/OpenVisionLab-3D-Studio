using System.Security.Cryptography;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Geometry;
using static OpenVisionLab.ThreeD.Reporting.RunRecords.C3DLineProfileReport;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public sealed record ProfileDraft(C3DHeightFieldSnapshot Source, ProfileGrid Grid, ViewerLine? Line, string? PlanHash)
{
    internal string RecipeHash { get; init; } = "";
}

public sealed record ProfileReviewResult(C3DHeightFieldSnapshot Source, C3DHeightFieldSnapshot? ComparisonSource,
    string HeightUnit, string PlanarUnit, double Level, ProfileTrace Primary, ProfileTrace? Comparison, string PlanHash,
    IReadOnlyList<ProfileSection>? Sections = null, ProfileGrid? Grid = null,
    int? PeakSection = null, int? PeakSample = null);

public sealed record ProfileTrace(string Status, IReadOnlyList<ProfileSample> Samples, IReadOnlyList<ProfileCandidate> Candidates,
    double TotalLength, double CoveredLength, double? LengthAboveLevel, ProfileFeatureResult? Feature);

public sealed record ProfileSample(int Index, double X, double Y, double Distance, double? Z, string Status,
    bool? FromPreviousSupported, int? SupportCount, int? SegmentSupportCount);

public sealed record ProfileCandidate(string Direction, double Distance, double PlateauEndDistance, double X, double Y);
public sealed record ProfileSection(int Index, double Distance, string Status, double X, double Y, ProfileTrace? Trace = null);

/// <summary>Only explicit Load operations evaluate profiles. Coordinates remain in the declared planar grid.</summary>
public static class ProfileReview
{
    public static ProfileDraft Open(string recipe, string? plan = null, string? expectedHash = null)
    {
        if (plan is null)
        {
            if (expectedHash is not null) throw new InvalidDataException("A plan is required for hash verification.");
            var source = ToolRecipeDocumentStore.Load(recipe, out var recipeHash).Source;
            var grid = new ProfileGrid(source.Id, source.FrameId, source.Unit, "grid-index", 0, 0, 1, 1);
            var binding = BindMap(recipe, recipeHash, source.ContentSha256!, grid);
            return new(binding.Source, grid, null, null) { RecipeHash = recipeHash };
        }

        var (line, hash) = ReadPlan(plan, expectedHash);
        var savedGrid = GridOf(line);
        var (map, currentHash, snapshot) = BindMap(recipe, line.RecipeSha256, line.SourceSha256, savedGrid);
        return new(snapshot, savedGrid, Restore(line, map), hash) { RecipeHash = currentHash };
    }

    public static string Save(string output, string recipe, ProfileDraft draft, ViewerLine line) =>
        SaveViewerPlan(output, recipe, draft.Source.ContentSha256, draft.Grid, line, draft.RecipeHash);

    public static ProfileReviewResult LoadDraft(string recipe, ProfileDraft draft, ViewerLine line, string? comparison = null)
    {
        var (plan, map, source, bytes) = Prepare(recipe, draft.Source.ContentSha256, draft.Grid, line, draft.RecipeHash);
        return Review(plan, Convert.ToHexString(SHA256.HashData(bytes)), map, source, comparison, null);
    }

    public static ProfileReviewResult Load(string recipe, string plan, string? comparison = null,
        string? feature = null, string? expectedHash = null) =>
        Load(recipe, plan, comparison, feature, expectedHash, null);

    public static ProfileReviewResult Load(string recipe, string plan, string? comparison, string? feature,
        string? expectedHash, string? expectedFeatureHash)
    {
        var (line, hash) = ReadPlan(plan, expectedHash);
        var (map, _, source) = BindMap(recipe, line.RecipeSha256, line.SourceSha256, GridOf(line));
        return Review(line, hash, map, source, comparison, feature, expectedFeatureHash);
    }

    private static ProfileReviewResult Review(Plan line, string hash, HeightMap3D map, C3DHeightFieldSnapshot source,
        string? comparison, string? feature, string? expectedFeatureHash = null)
    {
        var grid = GridOf(line);
        ProfileFeatureOptions? options = null;
        if (feature is not null)
        {
            var settings = ProfileFeatureReport.ReadSettings(feature);
            if (expectedFeatureHash is not null && !settings.Hash.Equals(expectedFeatureHash, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Feature settings changed.");
            if (!hash.Equals(settings.Plan.LinePlanSha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Feature settings refer to a different line.");
            options = settings.Options;
        }

        C3DHeightFieldSnapshot? other = null;
        ProfileTrace? second = null;
        if (comparison is not null)
        {
            // A bare C3D contains no physical scale. Compare only like-indexed raw samples.
            if (grid.PlanarUnit != "grid-index" || grid.HeightUnit != "raw-height"
                || !comparison.EndsWith(".c3d", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Comparison requires raw C3D grid indices.");
            other = C3DHeightFieldSnapshot.LoadIdentified(comparison, source.EntityId, source.Unit, source.FrameId);
            if (other.Width != source.Width || other.Height != source.Height)
                throw new InvalidDataException("Comparison source dimensions differ.");
            var (repeat, support) = Evaluate(line, MapOf(other, grid));
            second = Trace(repeat, support);
        }
        var (profile, band) = Evaluate(line, map);
        var measured = options is null ? null : ProfileFeatureReport.Evaluate(profile, options);
        return new(source, other, grid.HeightUnit, grid.PlanarUnit, line.Level,
            Trace(profile, band, measured), second, hash, Grid: grid);
    }

    public static ProfileReviewResult LoadPath(string recipe, string plan, int index = 0)
    {
        var (path, hash, source, _, result) = PathSectionReport.Calculate(plan, recipe);
        var sections = result.Sections.Select(s => new ProfileSection(s.Index, s.Distance, s.Status.ToString(),
            s.Center.X, s.Center.Y, s.Profile is { } p ? Trace(p, null) : null)).ToArray();
        var selected = sections.SingleOrDefault(s => s.Index == index) ?? throw new ArgumentOutOfRangeException(nameof(index));
        var trace = selected.Trace ?? new ProfileTrace(selected.Status, [], [], 0, 0, null, null);
        return new(source, null, path.Grid.HeightUnit, path.Grid.PlanarUnit, path.Level, trace, null,
            hash, Array.AsReadOnly(sections), path.Grid, result.WorstIndex, result.WorstSampleIndex);
    }

    private static ProfileTrace Trace(HeightMapLineProfileResult profile, HeightMapBandProfileResult? band,
        ProfileFeatureResult? feature = null)
    {
        var samples = profile.Samples.Select((p, i) => new ProfileSample(i, p.X, p.Y, p.Distance,
            p.Status == HeightMapProfileSampleStatus.Measured ? p.Height : null, p.Status.ToString(),
            i == 0 ? null : profile.SupportedSegments[i - 1], band?.SampleSupportCounts[i],
            i == 0 ? null : band?.SegmentSupportCounts[i - 1])).ToArray();
        var candidates = profile.Success
            ? profile.Crossings.Select(c => new ProfileCandidate(c.Direction.ToString(), c.Distance,
                c.PlateauEndDistance, c.X, c.Y)).ToArray()
            : [];
        return new(profile.Status.ToString(), Array.AsReadOnly(samples), Array.AsReadOnly(candidates),
            profile.TotalLength, profile.CoveredLength, profile.LengthAboveLevel, feature);
    }
}
