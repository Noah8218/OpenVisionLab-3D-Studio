using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Read-only review evidence. Reopening never resolves source paths or invokes inspection.</summary>
public sealed record PackageReviewSnapshot(int Version, string Sdk, string SourcePath, string SourceSha256, string EntityId,
    string FrameId, int Width, int Height, double Radius, string HeightUnit, string? PlanarUnit, string? VolumeUnit,
    IReadOnlyList<PackageReviewRow> Rows)
{
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static PackageReviewSnapshot Capture(PackageReviewResult result)
    {
        var source = result.Source;
        return new(1, VisionSdkHeightMapInspection.PackageVersion, source.SourcePath, source.ContentSha256, source.EntityId,
            source.FrameId, source.Width, source.Height, result.Radius, result.HeightUnit, result.PlanarUnit, result.VolumeUnit, result.Rows);
    }

    public void Save(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".ovpkg", StringComparison.OrdinalIgnoreCase) || Path.Exists(path))
            throw new IOException("Choose a new package review file.");
        Validate();
        var bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        var digest = Convert.ToHexString(SHA256.HashData(bytes));
        InspectionRunRecordReports.WriteAtomically(path, writer =>
        {
            writer.Write(digest);
            writer.Write('\n');
            writer.Write(System.Text.Encoding.UTF8.GetString(bytes));
        }, overwrite: false);
    }

    public static PackageReviewSnapshot Open(string path)
    {
        var bytes = File.ReadAllBytes(path);
        if (bytes.Length <= 65 || bytes[64] != 10 ||
            !System.Text.Encoding.ASCII.GetString(bytes, 0, 64).Equals(Convert.ToHexString(SHA256.HashData(bytes.AsSpan(65))), StringComparison.Ordinal))
            throw new InvalidDataException("Package review checksum mismatch.");
        var snapshot = JsonSerializer.Deserialize<PackageReviewSnapshot>(bytes.AsSpan(65), Options)
            ?? throw new InvalidDataException();
        snapshot.Validate();
        return snapshot;
    }

    private void Validate()
    {
        if (Version != 1 || Width < 1 || Height < 1 || (long)Width * Height > int.MaxValue ||
            !double.IsFinite(Radius) || Radius <= 0 || SourceSha256.Length != 64 || !SourceSha256.All(char.IsAsciiHexDigit)
            || !Path.IsPathFullyQualified(SourcePath) || string.IsNullOrWhiteSpace(EntityId) || string.IsNullOrWhiteSpace(FrameId)
            || Rows.Count == 0 || string.IsNullOrWhiteSpace(HeightUnit))
            throw new InvalidDataException();
        var keys = new HashSet<(string?, string?)>();
        foreach (var row in Rows)
        {
            if (row is null || !keys.Add((row.DesignId, row.ObservationId))
                || string.IsNullOrWhiteSpace(row.DesignId) && string.IsNullOrWhiteSpace(row.ObservationId)
                || row.Status is not ("Matched" or "Missing" or "Omitted" or "Ambiguous" or "NoData" or "Extra")
                || !double.IsFinite(row.X) || !double.IsFinite(row.Y) || row.X < 0 || row.X > Width || row.Y < 0 || row.Y > Height
                || row.Indices.Any(i => i < 0 || i >= Width * Height)
                || new[] { row.DesignX, row.DesignY, row.Height, row.MajorDiameter, row.MinorDiameter, row.Volume, row.Pitch }
                    .Any(value => value.HasValue && !double.IsFinite(value.Value)))
                throw new InvalidDataException();
        }
    }
}
