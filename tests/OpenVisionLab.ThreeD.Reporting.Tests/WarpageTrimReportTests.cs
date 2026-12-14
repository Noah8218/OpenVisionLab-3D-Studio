using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class WarpageTrimReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(WarpageTrimReportTests));
    private string Recipe => Path.Combine(root, "warpage.json");
    private string Input => Path.Combine(root, "input.C3D");
    private string Plan => Path.Combine(root, "plan.json");
    private string Nine => Path.Combine(root, "nine.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void BothPlanesRetainOriginalVerdictsAndTrimmingDoesNotMaskTheLocalFeature()
    {
        var expected = Substrate();
        var sourceHash = Hash(Input);
        var recipeHash = Hash(Recipe);
        WritePlan(0.03, expected);
        WarpageTrimReport.Write(Recipe, Plan, Report, Nine);
        var result = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal("symmetric-rank-type7-quartiles-v1", result["semantics"]!.GetValue<string>());
        Assert.True(result["diagnosticOnly"]!.GetValue<bool>());
        var raw = result["raw"]!;
        var corrected = result["ninePoint"]!["corrected"]!;
        Assert.Equal(sourceHash, raw["sourceSha256"]!.GetValue<string>());
        Assert.Equal(expected, corrected["sourceSha256"]!.GetValue<string>());
        foreach (var measurement in new[] { raw, corrected })
        {
            Assert.Equal(79, measurement["finiteCount"]!.GetValue<int>());
            Assert.Equal(2, measurement["missingCount"]!.GetValue<int>());
            Assert.Equal(2, measurement["excludedPerTail"]!.GetValue<int>());
            Assert.Equal("Fail", measurement["originalStatus"]!.GetValue<string>());
            Assert.True(measurement["minimumResidual"]!.GetValue<double>() < 0);
            Assert.True(measurement["maximumResidual"]!.GetValue<double>() > 0);
        }
        // The two high and two low spikes span 40. The four smaller peaks remain after removing both tails.
        Assert.Equal(40, corrected["peakToValley"]!.GetValue<double>(), 10);
        Assert.Equal(4, corrected["trimmedPeakToValley"]!.GetValue<double>(), 10);
        Assert.True(corrected["lowerQuantile"]!.GetValue<double>() < 0);
        Assert.True(corrected["upperQuantile"]!.GetValue<double>() > 0);

        var next = Path.Combine(root, "zero.json");
        WritePlan(0);
        WarpageTrimReport.Write(Recipe, Plan, next);
        var zero = JsonNode.Parse(File.ReadAllText(next))!;
        Assert.Null(zero["ninePoint"]);
        var original = zero["raw"]!;
        foreach (var key in new[] { "peakToValley", "rms", "plane", "minimumResidual", "maximumResidual", "originalStatus" })
            Assert.True(JsonNode.DeepEquals(original[key], raw[key]), key);
        Assert.True(JsonNode.DeepEquals(original["peakToValley"], original["trimmedPeakToValley"]));
        Assert.Equal(0, original["excludedPerTail"]!.GetValue<int>());
        Assert.Equal(sourceHash, Hash(Input));
        Assert.Equal(recipeHash, Hash(Recipe));
    }

    [Theory]
    [InlineData(0.24, 0)]
    [InlineData(0.25, 1)]
    public void FourTiedSamplesCountRanksAtTheExactFractionBoundary(double fraction, int excluded)
    {
        SaveWarpage(2, [7, 7, 7, 7]);
        WritePlan(fraction);
        WarpageTrimReport.Write(Recipe, Plan, Report);
        var raw = JsonNode.Parse(File.ReadAllText(Report))!["raw"]!;
        Assert.Equal(excluded, raw["excludedPerTail"]!.GetValue<int>());
        Assert.Equal(0, raw["trimmedPeakToValley"]!.GetValue<double>());
        Assert.Equal("Pass", raw["originalStatus"]!.GetValue<string>());
    }

    [Fact]
    public void RejectsUnpinnedOrChangedCorrectionAndLeavesNoReportUntilRecovery()
    {
        var expected = Substrate();
        void Write() => WarpageTrimReport.Write(Recipe, Plan, Report, Nine);
        WritePlan(0.03);
        Assert.Throws<InvalidDataException>(Write);
        WritePlan(0.03, new string('A', 64));
        Assert.Throws<InvalidDataException>(Write);
        WritePlan(0.03, expected);
        Assert.Throws<InvalidDataException>(() => WarpageTrimReport.Write(Recipe, Plan, Report));
        foreach (var path in new[] { Recipe, Nine, Input })
        {
            var original = File.ReadAllBytes(path);
            if (path == Input)
            {
                var changed = original.ToArray();
                changed[^1] ^= 1;
                File.WriteAllBytes(path, changed);
            }
            else
                File.AppendAllText(path, " ");
            Assert.Throws<InvalidDataException>(Write);
            File.WriteAllBytes(path, original);
        }
        Assert.False(File.Exists(Report));
        Write();
        var hash = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(hash, Hash(Report));
    }

    [Fact]
    public void LegacyRecipeWithNoReferenceModeIsRejectedBeforeAnalysis()
    {
        SaveWarpage(2, [1, 2, 3, 4]);
        var recipe = JsonNode.Parse(File.ReadAllText(Recipe))!;
        Assert.True(recipe["step"]!.AsObject().Remove("referenceMode"));
        File.WriteAllText(Recipe, recipe.ToJsonString());
        WritePlan(0.1);
        Assert.Throws<InvalidDataException>(() => WarpageTrimReport.Write(Recipe, Plan, Report));
        Assert.False(File.Exists(Report));
    }

    [Fact]
    public void InvalidFractionsAndMissingPlaneCannotProduceAValue()
    {
        SaveWarpage(2, [1, 2, 0, 0]);
        foreach (var fraction in new[] { -0.01, 0.5, 0.1 })
        {
            WritePlan(fraction);
            Assert.Throws<InvalidDataException>(() => WarpageTrimReport.Write(Recipe, Plan, Report));
        }
        Assert.False(File.Exists(Report));
    }

    private string Substrate()
    {
        var raw = new double[81];
        var expected = new double[81];
        for (var i = 0; i < raw.Length; i++)
        {
            if (i is 10 or 70) continue;
            var delta = i switch { 30 or 50 => 20, 32 or 48 => -20, 20 or 24 or 56 or 60 => 4, _ => 0 };
            raw[i] = 100 + 0.125 * (i / 9) * (i % 9) + delta;
            expected[i] = 50 + delta;
        }
        var snapshot = SaveWarpage(9, raw);
        var source = new ToolRecipeSource(snapshot.EntityId, "input", "C3D", snapshot.Unit, snapshot.FrameId, "input.C3D",
            snapshot.ByteLength, snapshot.ContentSha256, 9, 9);
        var step = new ToolRecipeStep("step.nine", ToolRecipeNinePointSurfaceCompensationExecution.ToolId, "Nine-point", 1,
            [source.Id], "output.nine", [new("MiddleRow", "4"), new("MiddleColumn", "4"), new("TargetHeight", "50"),
                new("Semantics", ToolRecipeNinePointSurfaceCompensationExecution.Semantics)]);
        ToolRecipeDocumentStore.Save(Nine, new(ToolRecipeDocument.CurrentSchemaVersion, "Synthetic", source, [], [step], []));
        return C3DHeightFieldSnapshot.CreateForVerification("expected", 9, 9, expected).ContentSha256;
    }

    private C3DHeightFieldSnapshot SaveWarpage(int size, double[] values)
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification("source.nine", size, size, values);
        source.SaveC3D(Input);
        var step = new C3DWarpageStep("warpage", source.EntityId, "reference", C3DWarpageRecipe.BestFitInspectionRoiReferenceMode,
            new(0, 0, size, size), new(10), source.Unit, source.FrameId);
        new C3DWarpageRecipe(C3DWarpageRecipe.SupportedRecipeType, "1.0",
            new(source.EntityId, "source", "input.C3D", source.Unit), step).Save(Recipe);
        return source;
    }

    private void WritePlan(double tailFraction, string? outputSha256 = null)
    {
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = Hash(Input), tailFraction,
            ninePoint = outputSha256 is null ? null : new { recipeSha256 = Hash(Nine), stepId = "step.nine", outputSha256 }
        }));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
