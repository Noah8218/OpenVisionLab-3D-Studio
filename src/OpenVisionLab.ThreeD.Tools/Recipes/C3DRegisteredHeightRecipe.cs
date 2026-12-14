using System.Numerics;
using System.Text.Json;
using OpenVisionLab.ThreeD.Data;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record C3DRegisteredHeightRecipe(string FrameId, double PitchXmm, double PitchYmm,
    double MaxResidualMm, double MaxInvalidRatio)
{
    public const string RecipeType = "c3d-calibrated-registered-height";
    public const string Method = "calibrated-vertical-residual/1";

    public static C3DRegisteredHeightRecipe? TryParse(ReadOnlyMemory<byte> bytes)
    {
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("recipeType", out var type)
                || type.ValueKind != JsonValueKind.String || type.GetString() != RecipeType) return null;
            var rule = root.GetProperty("registeredHeight");
            var step = root.GetProperty("step");
            string? frame = step.GetProperty("frameId").GetString();
            double x = rule.GetProperty("pitchXmm").GetDouble(), y = rule.GetProperty("pitchYmm").GetDouble();
            double limit = rule.GetProperty("maxResidualMm").GetDouble(), invalid = rule.GetProperty("maxInvalidRatio").GetDouble();
            if (root.GetProperty("source").GetProperty("unit").GetString() != "mm" || step.GetProperty("unit").GetString() != "mm"
                || rule.GetProperty("method").GetString() != Method || string.IsNullOrWhiteSpace(frame)
                || !Positive(x) || !Positive(y) || !Positive(limit) || !double.IsFinite(invalid) || invalid is <= 0 or >= 1)
                throw new InvalidDataException("Invalid registered height recipe calibration.");
            return new(frame, x, y, limit, invalid);
        }
        catch (Exception ex) when (ex is JsonException or KeyNotFoundException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Invalid height recipe.", ex);
        }

        static bool Positive(double value) => double.IsFinite(value) && value > 0;
    }

    public RegisteredHeightMeasurement Measure(C3DHeightFieldSnapshot frame, CancellationToken token)
    {
        var samples = frame.Values.Span;
        int w = frame.Width, h = frame.Height;
        if (samples.Length is < 1 or > 65536 || frame.Unit != "mm" || frame.FrameId != FrameId)
            throw new InvalidDataException("Registered height source frame, unit or dimensions do not match the recipe.");
        int left = w, right = -1, top = h, bottom = -1;
        for (int index = 0; index < samples.Length; index++)
        {
            double z = samples[index];
            if (double.IsInfinity(z)) throw new InvalidDataException("Infinite registered height sample.");
            if (!double.IsFinite(z) || z <= 3) continue;
            int x = index % w, y = index / w;
            left = Math.Min(left, x); right = Math.Max(right, x);
            top = Math.Min(top, y); bottom = Math.Max(bottom, y);
        }
        if (right < left) return new(null, 0, 0, "NoTopSurface");

        var surface = new List<HeightFieldPlaneSample>();
        int roi = (right - left + 1) * (bottom - top + 1), invalid = 0;
        for (int y = top; y <= bottom; y++)
        {
            token.ThrowIfCancellationRequested();
            for (int x = left; x <= right; x++)
            {
                double z = samples[y * w + x];
                if (!double.IsFinite(z)) { invalid++; continue; }
                if (z > 3 && x > left + 1 && x < right - 1 && y > top + 1 && y < bottom - 1)
                    surface.Add(new(new Vector3((float)((frame.GridOriginColumn + x) * PitchXmm),
                        (float)z, (float)((frame.GridOriginRow + y) * PitchYmm)), z));
            }
        }

        if (left == 0 || right == w - 1 || top == 0 || bottom == h - 1)
            return new(null, roi, invalid, "SurfaceTouchesFrameBoundary");
        if ((double)invalid / roi > MaxInvalidRatio) return new(null, roi, invalid, "RoiInvalidRatioExceeded");
        if (surface.Count < 3) return new(null, roi, invalid, "InsufficientTopSamples");
        var fit = PlaneFlatnessRule.Evaluate(new(frame.EntityId, surface, surface, MaxResidualMm, "mm"));
        if (fit.ReferencePlane is not { } plane) return new(null, roi, invalid, "NoMeasuredPlane");
        var peak = surface.Max(p => Math.Abs(p.RawHeight - plane.EvaluateY(p.Position.X, p.Position.Z)));
        return double.IsFinite(peak) ? new(peak, roi, invalid, "Measured") : new(null, roi, invalid, "NoMeasuredPlane");
    }
}

public sealed record RegisteredHeightMeasurement(double? PeakResidualMm, int RoiCount, int InvalidCount, string Reason)
{
    public double InvalidRatio => RoiCount == 0 ? 0 : (double)InvalidCount / RoiCount;
}

