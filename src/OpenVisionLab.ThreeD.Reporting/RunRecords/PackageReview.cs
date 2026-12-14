using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public sealed record PackageReviewResult(C3DHeightFieldSnapshot Source, IReadOnlyList<PackageReviewRow> Rows,
    string HeightUnit, string? PlanarUnit, string? VolumeUnit, double Radius);

// X/Y are pixel-edge coordinates, observed when present and otherwise the design location.
// Only contour diameters and nearest measured pitch use PlanarUnit.
public sealed record PackageReviewRow(string? DesignId, string? ObservationId, string Status, double X, double Y,
    double? DesignX, double? DesignY, string? WindowId, string? ComponentStatus, string? Relation,
    IReadOnlyList<int> Indices, double? Volume, string? HeightStatus, double? Height, string? ContourStatus,
    double? MajorDiameter, double? MinorDiameter, string? NearestId, double? Pitch,
    string? WindowStatus, bool? BelowMinimumVolume);

public static class PackageReview
{
    public static PackageReviewResult Load(string grid, string recipe, string observations, string? height,
        string? contour, string? components, string? delta)
    {
        if ((components is null) != (delta is null))
            throw new InvalidDataException("A component plan and its signed delta must be supplied together.");

        var binding = GridIndexReport.Bind(grid, recipe, observations);
        var heights = height is null ? null : BumpHeightReport.Calculate(height, binding).Sites;
        string? planarUnit = null;
        Dictionary<string, HeightContourItem>? contours = null;
        if (contour is not null)
        {
            var analysis = BumpContourReport.Calculate(contour, binding);
            planarUnit = analysis.Plan.PlanarUnit;
            contours = analysis.Sites;
        }

        string? volumeUnit = null;
        var members = new Dictionary<string, (SeededComponentReport.Analysis Window, SeededComponentReport.Component Member)>(StringComparer.Ordinal);
        if (components is not null)
        {
            var analysis = SeededComponentReport.Calculate(components, binding, delta!);
            volumeUnit = analysis.Plan.MinimumVolumeUnit;
            foreach (var window in analysis.Windows)
                foreach (var member in window.Items)
                    if (!members.TryAdd(member.DesignId, (window, member)))
                        throw new InvalidDataException("A design ID belongs to more than one component window.");
        }

        var rows = new List<PackageReviewRow>();
        foreach (var row in GridIndexReport.Rows(binding))
        {
            var position = row.Position ?? row.Site!.Position;
            var id = row.DesignId ?? "";
            var bump = heights?.GetValueOrDefault(id).Result;
            var shape = contours?.GetValueOrDefault(id);
            var measured = shape is { Success: true } ? shape : null;
            var (window, member) = members.GetValueOrDefault(id);
            var indices = member?.Indices;
            rows.Add(new(row.DesignId, row.ObservationId, row.Status, position.X, position.Y,
                row.Site?.Position.X, row.Site?.Position.Y, window?.Window.Id, member?.Status, window?.Relation,
                indices is null ? Array.Empty<int>() : Array.AsReadOnly(indices), member?.Volume,
                bump?.Status.ToString(), bump is { Success: true } ? bump.Height : null, shape?.Status.ToString(),
                measured?.MajorDiameter, measured?.MinorDiameter, measured?.NearestId,
                measured is not null && double.IsFinite(measured.NearestDistance) ? measured.NearestDistance : null,
                window?.Status, member?.BelowMinimumVolume));
        }
        return new(binding.Source, rows.AsReadOnly(), binding.Source.Unit, planarUnit, volumeUnit, binding.Plan.Radius);
    }
}
