using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ApertureReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(ApertureReportTests));
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Plan => Path.Combine(root, "plan.json");
    private string Grid => Path.Combine(root, "grid.json");
    private string Observations => Path.Combine(root, "points.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData(false, 25, 27.5, 12.5, 0)]
    [InlineData(true, 24, 27, 12, 0.5)]
    public void OnlyObservedCellsContributeToSlicesAndDepth(bool partial, int count, double upper, double lower, double unknown)
    {
        Fixture("Observed", partial ? "partial" : "blind");
        var item = Review();
        Assert.Equal("Measured", Text(item, "bottomStatus"));
        Assert.Equal(16.5, Value(item, "observedX"));
        Assert.Equal(11.5, Value(item, "observedY"));
        Assert.Equal(128, Value(item, "referenceHeight"), 9);
        Assert.Equal(0.5, Value(item, "slopeX"), 9);
        Assert.Equal(0.125, Value(item, "slopeY"), 9);
        Assert.Equal(upper, Value(item, "upperArea"));
        Assert.Equal(lower, Value(item, "lowerArea"));
        Assert.Equal(unknown, Value(item, "unknownArea"));
        Assert.Equal(count, item["bottomCount"]!.GetValue<int>());
        Assert.Equal(25, item["bottomTotalCount"]!.GetValue<int>());
        Assert.Equal(lower, Value(item, "bottomArea"));
        Assert.Equal(8, Value(item, "bottomDepth"), 9);
    }

    [Theory]
    [InlineData("Through", "hidden", "DeclaredThrough")]
    [InlineData("Unknown", "hidden", "Unknown")]
    [InlineData("Unknown", "blind", "Unknown")]
    [InlineData("Observed", "center", "CenterMissing")]
    [InlineData("Observed", "sparse", "InsufficientSupport")]
    [InlineData("Observed", "shallow", "TooShallow")]
    [InlineData("Observed", "rough", "RmsExceeded")]
    public void NothingInventsDepthOrHoleType(string mode, string variant, string status)
    {
        Fixture(mode, variant);
        var item = Review();
        Assert.Equal(status, Text(item, "bottomStatus"));
        Assert.Null(item["bottomDepth"]);
        if (mode != "Observed") Assert.Null(item["bottomArea"]);
        if (variant == "hidden")
        {
            Assert.Equal(12.5, Value(item, "unknownArea"));
            Assert.Equal(15, Value(item, "upperArea"));
            Assert.Equal(0, Value(item, "lowerArea"));
        }
    }

    [Fact]
    public void AperturePlanRequiresTheRegisteredObservationAndIndependentBottomEvidence()
    {
        Fixture("Observed", "blind");
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var plan = JsonNode.Parse(original)!;
            edit(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }

        Reject(p => p["gridPlanSha256"] = new string('F', 64));
        Reject(p => p["frameId"] = "other");
        Reject(p => p["pitchX"] = 0);
        Reject(p => p["heightUnit"] = "um");
        Reject(p => p["sites"]![0]!["observationId"] = "unknown");
        Reject(p => p["sites"]![0]!["evidenceId"] = null);
        Reject(p => p["sites"]![0]!["bottomMode"] = "Through");
        Reject(p => p["sites"]![0]!["bottomCells"] = null);
        Reject(p => p["sites"]![0]!["bottomCells"]![0]!["row"] = 0);
        Reject(p => p["sites"]![0]!["bottomCells"]!.AsArray().Add(new JsonObject { ["row"] = 11, ["column"] = 16 }));
        File.WriteAllText(Plan, original);
        Write();
        var prior = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(prior, Hash(Report));
    }

    private void Write() => ApertureReport.Write(Plan, Grid, Recipe, Observations, Report);

    private JsonNode Review()
    {
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        Assert.Equal("mm²", Text(report, "areaUnit"));
        Assert.Equal("raw-height", Text(report, "heightUnit"));
        Assert.Equal(Hash(Grid), Text(report, "gridPlanSha256"));
        return report["sites"]![0]!;
    }

    private void Fixture(string mode, string variant)
    {
        const int w = 32, h = 24;
        var heights = new double[w * h];
        var cells = new List<object>();
        for (int row = 0; row < h; row++)
        for (int col = 0; col < w; col++)
        {
            int dx = col - 16, dy = row - 11;
            var r2 = dx * dx + 4 * dy * dy;
            var value = 128 + dx / 4d + dy / 8d;
            if (r2 <= 16)
            {
                if (variant != "sparse" || r2 <= 4) cells.Add(new { row, column = col });
                value -= variant == "shallow" ? 4 : 8;
                if (variant == "rough" && r2 == 0) value -= 2;
                if (variant == "hidden" || variant == "center" && r2 == 0 || variant == "partial" && dx == 4)
                    value = 0;
            }
            else if (r2 <= 36) value -= 4;
            heights[row * w + col] = value;
        }

        var map = C3DHeightFieldSnapshot.CreateForVerification("source", w, h, heights);
        map.SaveC3D(Path.Combine(root, "input.C3D"));
        var source = new ToolRecipeSource(map.EntityId, "input", "C3D", map.Unit, map.FrameId, "input.C3D",
            map.ByteLength, map.ContentSha256, w, h);
        var roi = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, source.Id,
            source.FrameId, new("C3D", map.ContentSha256, w, h), new(0, 0, h, w), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "fixture", source, [], [step], [roi]));
        File.WriteAllText(Observations, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256 = map.ContentSha256, frameId = map.FrameId, coordinateConvention = "pixel-edge",
            points = new[] { new { id = "observed", x = 16.5, y = 11.5 } }
        }));
        File.WriteAllText(Grid, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = map.ContentSha256, frameId = map.FrameId,
            coordinateConvention = "pixel-edge", observationKind = "points", observationsSha256 = Hash(Observations),
            rows = 1, columns = 1, originX = 15.5, originY = 12.5, pitchX = 32, pitchY = 24, angleDegrees = 0, radius = 2,
            sites = new[] { new { id = "A", row = 0, column = 0, omitted = false } }, noDataIds = Array.Empty<string>()
        }));
        var site = new
        {
            designId = "A", observationId = "observed", bottomMode = mode,
            evidenceId = mode == "Unknown" ? null : "synthetic", bottomCells = mode == "Observed" ? cells : null,
            bottomRadius = 2, searchRadius = 4, rimInnerRadius = 5, rimOuterRadius = 6, upperDepth = 2, lowerDepth = 6,
            minimumRimCount = 40, minimumBottomCount = 12, minimumRimCoverage = 0.7, minimumBottomCoverage = 0.65,
            maximumRimRms = 0.05, maximumBottomRms = 0.05
        };
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, gridPlanSha256 = Hash(Grid), frameId = map.FrameId, planarUnit = "mm",
            pitchX = 0.5, pitchY = 1, heightUnit = map.Unit, sites = new[] { site }
        }));
    }

    private static string Text(JsonNode item, string name) => item[name]!.GetValue<string>();
    private static double Value(JsonNode item, string name) => item[name]!.GetValue<double>();
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
