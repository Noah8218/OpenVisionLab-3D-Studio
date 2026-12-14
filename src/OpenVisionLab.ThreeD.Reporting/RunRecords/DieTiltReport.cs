using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>One identified Cartesian point set. The datum and both surfaces move in the same source frame.</summary>
public static class DieTiltReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        WriteIndented = true
    };

    private sealed record Sample(string Id, double X, double Y, double Z);
    private sealed record Source(int SchemaVersion, string SourceEntityId, string FrameId, string Unit,
        string CoordinateConvention, string Origin, Sample[] Points);
    private sealed record Plan(int SchemaVersion, string SourceSha256, long SourceByteLength, string SourceEntityId,
        string FrameId, string Unit, string[] BoardPointIds, string[] DiePointIds,
        string DatumOriginId, string DatumXId, string DatumYId, double CenterU, double CenterV, double HalfWidth, double HalfHeight);

    internal sealed record BoundPoints(string SourceHash, long SourceLength, string SourceEntityId, string FrameId,
        string Unit, string Origin, string CoordinateConvention, IReadOnlyDictionary<string, ThreeDPoint> Points)
    {
        internal ThreeDPoint[] SelectPoints(string[] ids, HashSet<string>? used = null)
        {
            used ??= new HashSet<string>(StringComparer.Ordinal);
            var selected = new ThreeDPoint[ids.Length];
            for (var i = 0; i < ids.Length; i++)
            {
                if (!ValidId(ids[i]) || !used.Add(ids[i]) || !Points.TryGetValue(ids[i], out var value))
                    throw new InvalidDataException("A point is missing, repeated or used for both surfaces.");
                selected[i] = value;
            }
            return selected;
        }
    }

    internal static BoundPoints ReadPoints(string path, string expectedSha256, long expectedLength,
        string sourceEntityId, string frameId, string unit)
    {
        var source = Read<Source>(path, out var sourceHash, out var sourceLength);
        if (source.SchemaVersion != 1 || !sourceHash.Equals(expectedSha256, StringComparison.OrdinalIgnoreCase)
            || sourceLength != expectedLength || !ValidId(source.SourceEntityId) || source.SourceEntityId != sourceEntityId
            || !ValidId(source.FrameId) || source.FrameId != frameId || source.CoordinateConvention != "XYZ-right-handed"
            || source.Unit != unit || source.Unit is not ("mm" or "µm" or "μm" or "um")
            || source.Origin is not ("synthetic" or "declared"))
            throw new InvalidDataException("The XYZ identity, coordinate convention or length unit does not match the plan.");

        var points = new Dictionary<string, ThreeDPoint>(StringComparer.Ordinal);
        foreach (var p in source.Points)
        {
            if (p is null || !ValidId(p.Id) || !double.IsFinite(p.X) || !double.IsFinite(p.Y) || !double.IsFinite(p.Z)
                || !points.TryAdd(p.Id, new ThreeDPoint(p.X, p.Y, p.Z)))
                throw new InvalidDataException("XYZ samples require unique point IDs and finite coordinates.");
        }

        return new BoundPoints(sourceHash, sourceLength, source.SourceEntityId, source.FrameId,
            source.Unit, source.Origin, source.CoordinateConvention, points);
    }

    public static void Write(string planPath, string pointsPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || File.Exists(output) || Directory.Exists(output))
            throw new IOException("A new JSON report is required.");
        var plan = Read<Plan>(planPath, out var planHash, out _);
        if (plan.SchemaVersion != 1) throw new InvalidDataException("Unsupported die tilt plan.");
        var source = ReadPoints(pointsPath, plan.SourceSha256, plan.SourceByteLength, plan.SourceEntityId, plan.FrameId, plan.Unit);
        var points = source.Points;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var board = source.SelectPoints(plan.BoardPointIds, used);
        string[] datum = [plan.DatumOriginId, plan.DatumXId, plan.DatumYId];
        if (datum.Distinct(StringComparer.Ordinal).Count() != 3 || !datum.All(used.Contains))
            throw new InvalidDataException("The datum requires three different board point IDs.");
        var die = source.SelectPoints(plan.DiePointIds, used);
        var result = new RelativePlaneTool().Execute(board, die, points[plan.DatumOriginId], points[plan.DatumXId],
            points[plan.DatumYId], plan.CenterU, plan.CenterV, plan.HalfWidth, plan.HalfHeight);
        if (!result.Success)
            throw new InvalidDataException($"Relative plane measurement failed: {result.Status}.");

        string[] order = ["U-V-", "U+V-", "U+V+", "U-V+"];
        if (result.CornerHeights.Count != order.Length || result.ReferenceResiduals.Count != board.Length
            || result.MeasuredResiduals.Count != die.Length)
            throw new InvalidDataException("Relative plane evidence is incomplete.");

        var report = new
        {
            schemaVersion = 1,
            diagnosticOnly = true,
            semantics = RelativePlaneTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion,
            status = result.Status.ToString(),
            source.Origin,
            source.CoordinateConvention,
            source.FrameId,
            source.Unit,
            source.SourceEntityId,
            sourcePointCount = source.Points.Count,
            sourceByteLength = source.SourceLength,
            sourceSha256 = source.SourceHash,
            planSha256 = planHash,
            boardFrame = new
            {
                plan.DatumOriginId, plan.DatumXId, plan.DatumYId,
                result.Origin, result.UAxis, result.VAxis, result.HAxis
            },
            heightConvention = "signed-board-normal",
            positionBasis = "fitted-die-plane",
            plan.CenterU, plan.CenterV, plan.HalfWidth, plan.HalfHeight,
            result.SlopeU, result.SlopeV, result.TiltUDegrees, result.TiltVDegrees,
            result.CenterHeight,
            corners = order.Select((position, i) => new { position, signedHeight = result.CornerHeights[i] }),
            board = new
            {
                peakToValley = result.ReferencePeakToValley,
                rms = result.ReferenceRms,
                residuals = plan.BoardPointIds.Select((pointId, i) => new { pointId, signedResidual = result.ReferenceResiduals[i] })
            },
            die = new
            {
                peakToValley = result.MeasuredPeakToValley,
                rms = result.MeasuredRms,
                residuals = plan.DiePointIds.Select((pointId, i) => new { pointId, signedResidual = result.MeasuredResiduals[i] })
            }
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }

    private static bool ValidId(string? id) => !string.IsNullOrWhiteSpace(id) && id == id.Trim() && !id.Any(char.IsControl);

    private static T Read<T>(string path, out string hash, out long length) where T : class
    {
        using var stream = File.OpenRead(path);
        hash = Convert.ToHexString(SHA256.HashData(stream));
        length = stream.Length;
        stream.Position = 0;
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException("Empty input.");
    }
}
