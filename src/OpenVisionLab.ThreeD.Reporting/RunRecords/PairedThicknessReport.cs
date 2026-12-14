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

/// <summary>Diagnostic for two pre-registered, already scaled surfaces. No transforms or calibration factors are inferred.</summary>
public static class PairedThicknessReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record Plan(int SchemaVersion, string RegistrationSha256, string SpecimenId, string FrameId, string Unit,
        string Direction, double MaximumDistance, double LowerLimit, double UpperLimit);
    private sealed record Registration(int SchemaVersion, string Origin, string RegistrationId, string Evidence, Surface Front, Surface Back);
    private sealed record Surface(string Role, string EntityId, string SpecimenId, string FrameId, string Unit, string Convention,
        double OriginX, double OriginY, double PitchX, double PitchY, int Width, int Height,
        string SourceSha256, long ByteLength, string SensorId, DateTimeOffset AcquiredAtUtc, HeightMeasurementEvidence MeasurementEvidence);

    public static void Write(string planPath, string registrationPath, string frontPath, string backPath, string output)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || Path.Exists(output))
            throw new IOException("A new diagnostic report is required.");
        var plan = Read<Plan>(planPath, out var planHash);
        var registration = Read<Registration>(registrationPath, out var registrationHash);
        if (plan.SchemaVersion != 1 || registration.SchemaVersion != 1
            || !registrationHash.Equals(plan.RegistrationSha256, StringComparison.OrdinalIgnoreCase)
            || registration.Origin is not ("synthetic" or "declared") || !Id(registration.RegistrationId)
            || string.IsNullOrWhiteSpace(registration.Evidence) || !Id(plan.FrameId) || !Id(plan.SpecimenId)
            || plan.Direction is not ("HeightAxis" or "FrontNormal") || plan.Unit is not ("mm" or "µm" or "μm" or "um")
            || !double.IsFinite(plan.MaximumDistance) || !double.IsFinite(plan.LowerLimit) || !double.IsFinite(plan.UpperLimit)
            || plan.LowerLimit < 0 || plan.UpperLimit <= plan.LowerLimit || plan.MaximumDistance < plan.UpperLimit)
            throw new InvalidDataException("Incompatible registered pair or diagnostic limits.");

        var front = registration.Front;
        var back = registration.Back;
        var now = DateTimeOffset.UtcNow;
        Validate(front, "Front", plan, now);
        Validate(back, "Back", plan, now);
        if (front.SourceSha256.Equals(back.SourceSha256, StringComparison.OrdinalIgnoreCase)
            || front.EntityId.Equals(back.EntityId, StringComparison.OrdinalIgnoreCase)
            || front.Width != back.Width || front.Height != back.Height || front.OriginX != back.OriginX
            || front.OriginY != back.OriginY || front.PitchX != back.PitchX || front.PitchY != back.PitchY)
            throw new InvalidDataException("Two distinct sources in one registered grid are required.");

        var top = Load(frontPath, front);
        var bottom = Load(backPath, back);
        var result = new DualSurfaceMapTool().Execute(top, bottom, new DualSurfaceMapOptions
        {
            InputRequirements = new HeightMapInputRequirements(plan.Unit, plan.Unit, plan.FrameId),
            Direction = plan.Direction == "HeightAxis" ? DualSurfaceDirection.HeightAxis : DualSurfaceDirection.FrontNormal,
            MaximumDistance = plan.MaximumDistance
        });
        if (!result.Success || result.UnmatchedMask is null)
            throw new InvalidDataException($"Paired surface map failed: {result.Status}.");
        var report = new
        {
            schemaVersion = 1, diagnosticOnly = true, sdk = VisionSdkHeightMapInspection.PackageVersion,
            semantics = DualSurfaceMapTool.Semantics, planSha256 = planHash, registrationSha256 = registrationHash,
            registration.Origin, registration.RegistrationId, plan.SpecimenId, plan.FrameId, plan.Unit,
            registrationAppliedExternally = true, calibrationIndependentlyVerified = false,
            front = Identity(front), back = Identity(back), front.Convention, front.Width, front.Height,
            front.OriginX, front.OriginY, front.PitchX, front.PitchY,
            plan.Direction, plan.MaximumDistance, plan.LowerLimit, plan.UpperLimit,
            result.MatchedCount, unmatchedMaskRowMajor = result.UnmatchedMask.Foreground,
            summary = result.MatchedCount == 0 ? null : new
            {
                result.Minimum, result.Maximum, result.Mean, result.Range,
                below = result.Cells.Count(c => c.Status == DualSurfaceCellStatus.Matched && c.Distance < plan.LowerLimit),
                above = result.Cells.Count(c => c.Status == DualSurfaceCellStatus.Matched && c.Distance > plan.UpperLimit)
            },
            cells = result.Cells.Select(c => new
            {
                c.Row, c.Column, c.Status,
                source = new { x = top.GetX(c.Column), y = top.GetY(c.Row), height = Number(top.GetHeight(c.Row, c.Column)) },
                target = c.Status == DualSurfaceCellStatus.Matched ? new { x = c.Target.X, y = c.Target.Z, height = c.Target.Y } : null,
                distance = c.Status == DualSurfaceCellStatus.Matched ? c.Distance : (double?)null
            })
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => JsonSerializer.Serialize(writer.BaseStream, report, Options), overwrite: false);
    }

    private static object Identity(Surface side) => new
    {
        side.Role, side.EntityId, side.SourceSha256, side.ByteLength, side.SensorId, side.AcquiredAtUtc,
        side.MeasurementEvidence.CalibrationId, side.MeasurementEvidence.ExpiresAtUtc
    };

    private static void Validate(Surface side, string role, Plan plan, DateTimeOffset now)
    {
        var admission = C3DMemoryAdmissionPolicy.Evaluate(side.Width, side.Height);
        if (!admission.IsAdmitted || admission.SampleCount > DualSurfaceMapTool.MaximumCellCount
            || side.ByteLength != 8L + admission.SampleCount * sizeof(float)
            || side.Role != role || !Id(side.EntityId) || !Id(side.SensorId) || side.SpecimenId != plan.SpecimenId
            || side.Convention != "XRightYDownHTowardFront" || side.FrameId != plan.FrameId || side.Unit != plan.Unit
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(side.SourceSha256)
            || !double.IsFinite(side.OriginX) || !double.IsFinite(side.OriginY)
            || !double.IsFinite(side.PitchX) || !double.IsFinite(side.PitchY) || side.PitchX <= 0 || side.PitchY <= 0
            || side.AcquiredAtUtc == default || side.AcquiredAtUtc.Offset != TimeSpan.Zero || side.AcquiredAtUtc > now
            || side.MeasurementEvidence is not { State: HeightMeasurementEvidenceState.CalibratedPhysical, ExpiresAtUtc: { } expiry }
            || expiry.Offset != TimeSpan.Zero || !Id(side.MeasurementEvidence.CalibrationId)
            || !side.MeasurementEvidence.TryValidate(side.Unit, side.FrameId, side.SensorId, now, out _))
            throw new InvalidDataException("The paired surface identity, grid or calibration is unavailable.");
    }

    private static HeightMap3D Load(string path, Surface side)
    {
        if (!path.EndsWith(".c3d", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("A C3D file is required.");
        using var locked = File.OpenRead(path);
        if (locked.Length != side.ByteLength) throw new InvalidDataException("Unexpected paired surface size.");
        var snapshot = C3DHeightFieldSnapshot.LoadVerified(path, side.EntityId, side.Unit, side.FrameId,
            side.ByteLength, side.SourceSha256, side.Width, side.Height);
        return new HeightMap3D(side.Height, side.Width, side.OriginX, side.OriginY, side.PitchX, side.PitchY,
            snapshot.Values.ToArray(), side.Unit, side.Unit, side.FrameId, side.EntityId);
    }

    private static T Read<T>(string path, out string hash) where T : class
    {
        using var stream = File.OpenRead(path);
        hash = Convert.ToHexString(SHA256.HashData(stream));
        stream.Position = 0;
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException("Missing declaration.");
    }

    private static bool Id(string? id) => id is { Length: > 0 and <= 128 } && char.IsLetterOrDigit(id[0])
        && id.All(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.');
    private static double? Number(double value) => double.IsFinite(value) ? value : null;
}
