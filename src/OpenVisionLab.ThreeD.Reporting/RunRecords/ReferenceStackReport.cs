using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Frozen reference and independent Test for already registered C3D acquisitions.</summary>
public static class ReferenceStackReport
{
    private sealed record Grid(string FrameId, string HeightUnit, string PlanarUnit, int Width, int Height,
        double PitchX, double PitchY, double OriginX, double OriginY, string RegistrationId);
    private sealed record Acquisition(string Role, string Specimen, string EvidenceId, string File, string Sha256,
        long ByteLength, Grid Grid);
    private sealed record Plan(int SchemaVersion, int MinimumSupport, double AbsoluteFloor, double Multiplier,
        Acquisition[] Tuning);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static void Freeze(string planPath, string output)
    {
        var (_, _, frozen) = Fit(planPath);
        WriteNew(output, stream => stream.Write(frozen));
    }

    public static void Compare(string planPath, string referencePath, string pinnedHash, string testPath, string output)
    {
        if (!ToolRecipeValidationSampleDefinition.IsValidSourceSha256(pinnedHash))
            throw new InvalidDataException("Missing reference hash.");
        using (var stream = File.OpenRead(referencePath))
        {
            if (!Matches(pinnedHash, Convert.ToHexString(SHA256.HashData(stream))))
                throw new InvalidDataException("Reference changed.");
        }
        var (plan, model, frozen) = Fit(planPath);
        if (!Matches(Hash(frozen), pinnedHash))
            throw new InvalidDataException("Reference does not reproduce from Tuning.");
        var test = Read<Acquisition>(testPath, out var digest);
        if (plan.Tuning.Any(source => Matches(source.Specimen, test.Specimen)
            || Matches(source.Sha256, test.Sha256)))
            throw new InvalidDataException("Test overlaps Tuning.");
        var values = Load(testPath, test, "Test", plan.Tuning[0].Grid);
        var result = new HeightMapReferenceStackTool().Execute(values, model, plan.AbsoluteFloor, plan.Multiplier);
        if (!result.Success) throw new InvalidDataException($"Test failed: {result.Status}.");
        WriteNew(output, stream => JsonSerializer.Serialize(stream, new
        {
            schemaVersion = 1, diagnosticOnly = true, referenceSha256 = pinnedHash, testPlanSha256 = digest,
            test.Sha256, test.Grid, plan.AbsoluteFloor, plan.Multiplier, plan.MinimumSupport,
            cells = Enumerable.Range(0, values.Count).Select(i => new
            {
                index = i, support = model.Support[i], height = Number(values[i]),
                delta = Number(result.Delta[i]), threshold = Number(result.Threshold[i]),
                outlier = double.IsFinite(result.Delta[i]) ? (bool?)result.Outlier[i] : null
            })
        }, Json));
    }

    private static (Plan Plan, HeightMapReferenceModel Model, byte[] Frozen) Fit(string path)
    {
        var plan = Read<Plan>(path, out var digest);
        if (plan.SchemaVersion != 1 || plan.Tuning is not { Length: >= 3 and <= HeightMapReferenceStackTool.MaximumTuningCount }
            || plan.Tuning.Any(a => a is null) || plan.MinimumSupport < 2 || plan.MinimumSupport > plan.Tuning.Length
            || !Positive(plan.AbsoluteFloor) || !Positive(plan.Multiplier)
            || plan.Tuning.DistinctBy(a => a.Specimen, StringComparer.OrdinalIgnoreCase).Count() != plan.Tuning.Length
            || plan.Tuning.DistinctBy(a => a.Sha256, StringComparer.OrdinalIgnoreCase).Count() != plan.Tuning.Length)
            throw new InvalidDataException("Invalid Tuning plan or duplicate acquisition.");

        var grid = plan.Tuning[0].Grid;
        if (grid is null || grid.Width < 1 || grid.Height < 1 || (long)grid.Width * grid.Height > HeightMapReferenceStackTool.MaximumCellCount
            || (long)grid.Width * grid.Height * plan.Tuning.Length > HeightMapReferenceStackTool.MaximumObservationCount
            || !Positive(grid.PitchX) || !Positive(grid.PitchY)
            || !double.IsFinite(grid.OriginX) || !double.IsFinite(grid.OriginY)
            || new[] { grid.FrameId, grid.PlanarUnit, grid.HeightUnit, grid.RegistrationId }.Any(string.IsNullOrWhiteSpace))
            throw new InvalidDataException("Invalid grid or stack capacity.");
        var stack = plan.Tuning.Select(a => Load(path, a, "TuningOK", grid)).ToArray();
        var model = new HeightMapReferenceStackTool().Execute(stack, plan.MinimumSupport);
        if (!model.Success) throw new InvalidDataException($"Tuning failed: {model.Status}.");
        var frozen = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1, semantics = HeightMapReferenceStackTool.Semantics, sdk = VisionSdkHeightMapInspection.PackageVersion, planSha256 = digest,
            grid, plan.MinimumSupport, plan.AbsoluteFloor, plan.Multiplier,
            inputs = plan.Tuning.Select(t => t.Sha256), support = model.Support,
            median = model.Median.Select(Number), mad = model.Mad.Select(Number)
        }, Json);
        return (plan, model, frozen);
    }

    private static IReadOnlyList<double> Load(string manifest, Acquisition a, string role, Grid grid)
    {
        if (a.Role != role || a.Grid != grid || string.IsNullOrWhiteSpace(a.Specimen) || a.Specimen != a.Specimen.Trim()
            || string.IsNullOrWhiteSpace(a.EvidenceId) || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(a.Sha256)
            || string.IsNullOrWhiteSpace(a.File) || a.File != Path.GetFileName(a.File) || a.File.Contains(':')
            || !a.File.EndsWith(".c3d", StringComparison.OrdinalIgnoreCase)
            || a.ByteLength != 8L + 4L * grid.Width * grid.Height)
            throw new InvalidDataException("Invalid acquisition identity, role or grid.");
        var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, a.File);
        if (new FileInfo(file).Length != a.ByteLength)
            throw new InvalidDataException("Acquisition length changed.");
        var field = C3DHeightFieldSnapshot.LoadVerified(file, a.Specimen, grid.HeightUnit, grid.FrameId,
            a.ByteLength, a.Sha256, grid.Width, grid.Height);
        return MemoryMarshal.TryGetArray(field.Values, out var segment) ? segment : field.Values.ToArray();
    }

    private static T Read<T>(string path, out string digest) where T : class
    {
        if (new FileInfo(path).Length > 1048576) throw new InvalidDataException("Oversize plan.");
        var bytes = File.ReadAllBytes(path);
        digest = Hash(bytes);
        return JsonSerializer.Deserialize<T>(bytes, Json) ?? throw new InvalidDataException("Empty input.");
    }

    private static bool Positive(double value) => double.IsFinite(value) && value > 0;
    private static bool Matches(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
    private static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
    private static double? Number(double value) => double.IsFinite(value) ? value : null;

    private static void WriteNew(string path, Action<Stream> write)
    {
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Expected a report file.");
        string staging = Path.GetFullPath(path) + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        try
        {
            write(stream);
            stream.Close();
            File.Move(staging, path);
        }
        finally
        {
            stream.Dispose();
            File.Delete(staging);
        }
    }
}
