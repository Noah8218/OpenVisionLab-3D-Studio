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

/// <summary>Describes rank-trimmed residuals without changing the Warpage plane, PV, RMS or decision.</summary>
public static class WarpageTrimReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        WriteIndented = true
    };

    private sealed record Correction(string RecipeSha256, string StepId, string OutputSha256);
    private sealed record Plan(int SchemaVersion, string RecipeSha256, string SourceSha256, double TailFraction,
        Correction? NinePoint = null);

    public static void Write(string recipePath, string planPath, string output, string? ninePointRecipe = null)
    {
        if (!output.EndsWith(".json", StringComparison.OrdinalIgnoreCase) || File.Exists(output) || Directory.Exists(output))
            throw new IOException("A new JSON report is required.");

        var bytes = File.ReadAllBytes(planPath);
        using var stream = new MemoryStream(bytes, writable: false);
        var plan = JsonSerializer.Deserialize<Plan>(stream, Options);
        if (plan is not { SchemaVersion: 1 } || !double.IsFinite(plan.TailFraction) || plan.TailFraction is < 0 or >= 0.5
            || (plan.NinePoint is null) != (ninePointRecipe is null))
            throw new InvalidDataException("Invalid tail fraction or missing correction binding.");

        // Keep the same recipe locked for reading while using the existing legacy validation path.
        using var recipeStream = File.OpenRead(recipePath);
        var recipeHash = Convert.ToHexString(SHA256.HashData(recipeStream));
        if (!recipeHash.Equals(plan.RecipeSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The Warpage recipe changed.");
        var recipe = C3DWarpageRecipe.Load(recipePath);
        var step = recipe.Step;
        if (!recipe.OutputEnabled || !step.Enabled || step.Unit != "raw-height" || recipe.Source.Unit != step.Unit)
            throw new InvalidDataException("An enabled raw-height Warpage step is required.");
        var sourcePath = Path.GetFullPath(recipe.Source.Path, Path.GetDirectoryName(Path.GetFullPath(recipePath))!);
        var source = C3DHeightFieldSnapshot.LoadIdentified(sourcePath, recipe.Source.EntityId, step.Unit, step.FrameId);
        if (!source.ContentSha256.Equals(plan.SourceSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The source changed.");

        var raw = Measure(source, step, plan.TailFraction);
        var corrected = plan.NinePoint is { } pin
            ? Measure(Correct(source, pin, ninePointRecipe!), step, plan.TailFraction)
            : null;
        var report = new
        {
            schemaVersion = 1,
            semantics = EmpiricalQuantileTool.Semantics,
            sdk = VisionSdkHeightMapInspection.PackageVersion,
            diagnosticOnly = true,
            decisionBasis = "untrimmed-pv-rms",
            planSha256 = Convert.ToHexString(SHA256.HashData(bytes)),
            recipeSha256 = recipeHash,
            stepId = step.Id,
            step.FrameId,
            step.Unit,
            step.Roi,
            step.Acceptance,
            step.MinimumValidSamples,
            plan.TailFraction,
            raw,
            ninePoint = plan.NinePoint is null ? null : new
            {
                plan.NinePoint.RecipeSha256,
                plan.NinePoint.StepId,
                semantics = ToolRecipeNinePointSurfaceCompensationExecution.Semantics,
                corrected
            }
        };
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(JsonSerializer.Serialize(report, Options)), overwrite: false);
    }

    private static C3DHeightFieldSnapshot Correct(C3DHeightFieldSnapshot source, Correction pin, string path)
    {
        var document = ToolRecipeDocumentStore.Load(path, out var hash);
        var input = document.Source;
        var step = document.Steps.SingleOrDefault(step => step.Id == pin.StepId);
        if (!hash.Equals(pin.RecipeSha256, StringComparison.OrdinalIgnoreCase)
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(pin.OutputSha256)
            || input.Format != "C3D" || input.Id != source.EntityId || input.FrameId != source.FrameId || input.Unit != source.Unit
            || input.GridWidth != source.Width || input.GridHeight != source.Height || input.ByteLength != source.ByteLength
            || !source.ContentSha256.Equals(input.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || step is not { ToolId: ToolRecipeNinePointSurfaceCompensationExecution.ToolId, OutputEnabled: true }
            || step.InputEntityIds is not [var id] || id != source.EntityId)
            throw new InvalidDataException("The nine-point recipe or input is not bound to this source.");

        var result = ToolRecipeNinePointSurfaceCompensationExecution.Execute(document, step.Id, source);
        if (result.Result.Status != ResultStatus.Pass || result.Output is not { } output
            || output.EntityId != step.OutputEntityId || output.RootSourceSha256 != source.ContentSha256
            || !output.ContentSha256.Equals(pin.OutputSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The nine-point result is missing or has changed.");
        return output;
    }

    private static object Measure(C3DHeightFieldSnapshot source, C3DWarpageStep step, double fraction)
    {
        var values = source.Values.ToArray();
        var original = C3DWarpageRule.Evaluate(new C3DWarpageInput(source.EntityId, source.Height, source.Width,
            values, step.Roi, step.Acceptance, source.Unit, source.FrameId, step.MinimumValidSamples));
        if (!original.HasMeasurement || original.Result.Status is not (ResultStatus.Pass or ResultStatus.Fail))
            throw new InvalidDataException("Warpage has no usable measurement.");

        // The ordinary Studio rule exposes the fitted SDK coefficients. Never refit on a trimmed set.
        var map = new HeightMap3D(source.Height, source.Width, 0, 0, 1, 1, values, "grid-index", source.Unit, source.FrameId, source.EntityId);
        var roi = new HeightMapRoi(step.Roi.Row, step.Roi.Column, step.Roi.RowCount, step.Roi.ColumnCount);
        var plane = new ThreeDPlaneFit(original.PlaneSlopeX, original.PlaneSlopeY, original.PlaneIntercept);
        var ranks = new EmpiricalQuantileTool().ExecutePlaneResiduals(map, roi, plane, fraction);
        if (!ranks.Success || ranks.FiniteCount != original.ValidSampleCount || ranks.Range != original.PeakToValley
            || ranks.Minimum != original.MinimumResidual || ranks.Maximum != original.MaximumResidual)
            throw new InvalidDataException("Residuals do not match the original plane measurement.");

        return new
        {
            sourceEntityId = source.EntityId,
            sourceSha256 = source.ContentSha256,
            originalStatus = original.Result.Status.ToString(),
            original.PeakToValley,
            original.Rms,
            original.MinimumResidual,
            original.MaximumResidual,
            plane = new { original.PlaneSlopeX, original.PlaneSlopeY, original.PlaneIntercept },
            ranks.FiniteCount,
            ranks.MissingCount,
            ranks.ExcludedPerTail,
            ranks.LowerQuantile,
            ranks.UpperQuantile,
            trimmedPeakToValley = ranks.Spread
        };
    }
}
