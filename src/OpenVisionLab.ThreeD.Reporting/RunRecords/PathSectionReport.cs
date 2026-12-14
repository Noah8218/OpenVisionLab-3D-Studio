using OpenVisionLab.ThreeD.Data;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.Vision3D.Inspection;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Ordered normal sections on the verified, full-resolution line-profile grid.</summary>
public static class PathSectionReport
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

    internal sealed record Plan(int SchemaVersion, string RecipeSha256, string SourceSha256,
        C3DLineProfileReport.ProfileGrid Grid, double HalfWidth, double MaximumSpacing, int SampleCount,
        double Level, bool AllowPartialCoverage, JsonElement Arc = default, JsonElement Polyline = default);
    private sealed record Arc(double CenterX, double CenterY, double Radius, double StartDegrees, double SweepDegrees);
    private sealed record Vertex(double X, double Y);

    internal static (Plan Plan, string Hash, C3DHeightFieldSnapshot Source, string RecipeHash, PathSectionResult Result)
        Calculate(string planPath, string recipePath)
    {
        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 }
            || (plan.Arc.ValueKind, plan.Polyline.ValueKind) is not
                ((JsonValueKind.Object, JsonValueKind.Undefined) or (JsonValueKind.Undefined, JsonValueKind.Array)))
            throw new InvalidDataException("Specify exactly one arc or open polyline.");
        var (map, recipeHash, source) = C3DLineProfileReport.BindMap(recipePath, plan.RecipeSha256, plan.SourceSha256, plan.Grid);
        var settings = new PathSectionOptions
        {
            InputRequirements = new HeightMapInputRequirements(plan.Grid.PlanarUnit, plan.Grid.HeightUnit, plan.Grid.FrameId),
            HalfWidth = plan.HalfWidth, MaximumSpacing = plan.MaximumSpacing,
            SampleCount = plan.SampleCount, Level = plan.Level, AllowPartialCoverage = plan.AllowPartialCoverage
        };
        var tool = new HeightMapPathSectionsTool();
        PathSectionResult result;
        if (plan.Arc.ValueKind == JsonValueKind.Object)
        {
            var arc = plan.Arc.Deserialize<Arc>(Options)!;
            result = tool.ExecuteArc(map, new GridPoint(arc.CenterX, arc.CenterY), arc.Radius, arc.StartDegrees, arc.SweepDegrees, settings);
        }
        else
        {
            var points = plan.Polyline.Deserialize<Vertex[]>(Options)!;
            if (points.Any(p => p is null)) throw new InvalidDataException("Missing polyline vertex.");
            result = tool.ExecutePolyline(map, points.Select(p => new GridPoint(p.X, p.Y)).ToArray(), settings);
        }
        if (!result.Success) throw new InvalidDataException($"Path section analysis unavailable: {result.Status}.");
        return (plan, Convert.ToHexString(SHA256.HashData(bytes)), source, recipeHash, result);
    }

    public static void Write(string planPath, string recipePath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("Choose a new section report.");
        var (plan, hash, _, recipeHash, result) = Calculate(planPath, recipePath);

        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, sdk = VisionSdkHeightMapInspection.PackageVersion,
            semantics = HeightMapPathSectionsTool.Semantics, planSha256 = hash,
            recipeSha256 = recipeHash, plan.SourceSha256, plan.Grid,
            path = plan.Arc.ValueKind == JsonValueKind.Object ? "Arc" : "Polyline",
            plan.HalfWidth, plan.MaximumSpacing, plan.SampleCount, plan.Level, plan.AllowPartialCoverage,
            sectionDirection = "left-to-right-y-down", result.TotalLength, sectionCount = result.Sections.Count,
            result.MeasuredCount, result.MissingCount, result.MissingRatio,
            worst = !result.WorstIndex.HasValue ? null : new
            {
                index = result.WorstIndex, sampleIndex = result.WorstSampleIndex, distance = result.WorstDistance,
                height = result.WorstHeight, position = result.WorstPosition
            },
            sections = result.Sections.Select(s => new
            {
                s.Index, s.Distance, s.Center, s.Tangent, s.Left, s.Right, s.Status,
                minimumHeight = Number(s.MinimumHeight), maximumHeight = Number(s.MaximumHeight), s.MaximumSampleIndex,
                profile = s.Profile is not { } profile ? null : new
                {
                    profile.ValidSampleCount, profile.ValidSegmentCount, profile.SupportedSegments,
                    coverageRatio = Number(profile.CoverageRatio),
                    samples = profile.Samples.Select(p => new { p.X, p.Y, p.Distance, p.Status, height = Number(p.Height) }),
                    crossings = profile.Success ? profile.Crossings : null
                }
            })
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => JsonSerializer.Serialize(writer.BaseStream, report, Options), overwrite: false);
    }

    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
