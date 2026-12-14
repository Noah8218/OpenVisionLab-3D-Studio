using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class PathSectionReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(PathSectionReportTests));
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Plan => Path.Combine(root, "path.json");
    private string Output => Path.Combine(root, "report.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void ProfileReviewKeepsClippedSectionsInPlaceWithoutInventingSamples()
    {
        var plan = Fixture();
        plan["arc"]!["centerY"] = 11;
        File.WriteAllText(Plan, plan.ToJsonString());
        var review = ProfileReview.LoadPath(Recipe, Plan, 1);
        Assert.Equal(3, review.Sections!.Count);
        Assert.NotEmpty(review.Sections[0].Trace!.Samples);
        Assert.Null(review.Sections[1].Trace);
        Assert.Equal("OutsideGrid", review.Primary.Status);
        Assert.Empty(review.Primary.Samples);
        Assert.Throws<ArgumentOutOfRangeException>(() => ProfileReview.LoadPath(Recipe, Plan, 3));
        Assert.False(File.Exists(Output));
    }

    [Theory]
    [InlineData(false, 12, 8)]
    [InlineData(true, 8, 12)]
    public void ArcReversalSwapsSidesAndPreservesTheOnlyBurr(bool reverse, int leftY, int rightY)
    {
        var plan = Fixture();
        if (reverse)
        {
            plan["arc"]!["startDegrees"] = 180;
            plan["arc"]!["sweepDegrees"] = -180;
        }
        var data = Review(plan);
        Assert.Equal(3, data["measuredCount"]!.GetValue<int>());
        Assert.Equal(1, data["worst"]!["index"]!.GetValue<int>());
        Assert.Equal(2, data["worst"]!["sampleIndex"]!.GetValue<int>());
        Assert.Equal(240, data["worst"]!["height"]!.GetValue<double>());
        Assert.Equal(5 * Math.PI, data["worst"]!["distance"]!.GetValue<double>(), 10);
        Assert.Equal(20, data["worst"]!["position"]!["x"]!.GetValue<double>());
        Assert.Equal(10, data["worst"]!["position"]!["y"]!.GetValue<double>());
        var middle = data["sections"]![1]!;
        Assert.Equal(leftY, middle["left"]!["y"]!.GetValue<double>());
        Assert.Equal(rightY, middle["right"]!["y"]!.GetValue<double>());
        Assert.Equal(Hash(Plan), data["planSha256"]!.GetValue<string>());
        Assert.Throws<IOException>(() => PathSectionReport.Write(Plan, Recipe, Output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MissingIntervalsDoNotProduceCrossings(bool partial)
    {
        var plan = Fixture(gap: true);
        plan["sampleCount"] = 3;
        plan["allowPartialCoverage"] = partial;
        var middle = Review(plan)["sections"]![1]!;
        var evidence = middle["profile"]!;
        Assert.Equal(3, evidence["validSampleCount"]!.GetValue<int>());
        Assert.Equal("[true,false]", evidence["supportedSegments"]!.ToJsonString());
        Assert.Equal(partial ? "PartialCoverage" : "InsufficientCoverage", middle["status"]!.GetValue<string>());
        if (partial)
        {
            Assert.Single(evidence["crossings"]!.AsArray());
            Assert.Equal(240, middle["maximumHeight"]!.GetValue<double>());
        }
        else
        {
            Assert.Null(evidence["crossings"]);
            Assert.Null(middle["maximumHeight"]);
        }
    }

    [Fact]
    public void OutOfGridSectionsHaveNoProfileAndKeepTheirPlaceInTheDenominator()
    {
        var plan = Fixture();
        plan["arc"]!["centerY"] = 11;
        var data = Review(plan);
        Assert.Equal(1, data["missingCount"]!.GetValue<int>());
        Assert.Equal(1d / 3, data["missingRatio"]!.GetValue<double>());
        var clipped = data["sections"]![1]!;
        Assert.Equal("OutsideGrid", clipped["status"]!.GetValue<string>());
        Assert.Null(clipped["profile"]);
        Assert.Null(clipped["maximumHeight"]);
    }

    [Fact]
    public void InvalidPathOrStaleSourceLeavesNoReportBeforeAValidTurn()
    {
        var original = Fixture();
        var polyline = JsonSerializer.SerializeToNode(new[] { new { x = 10, y = 20 }, new { x = 20, y = 20 }, new { x = 20, y = 10 } })!;
        void Reject(Action<JsonNode> change)
        {
            var invalid = original.DeepClone();
            change(invalid);
            Assert.Throws<InvalidDataException>(() => Review(invalid));
            Assert.False(File.Exists(Output));
        }
        Reject(p => p["sourceSha256"] = new string('A', 64));
        Reject(p => p["recipeSha256"] = new string('B', 64));
        Reject(p => p["halfWidth"] = 10);
        Reject(p => p["maximumSpacing"] = 0.000001);
        Reject(p => p["sampleCount"] = 4);
        Reject(p => p["polyline"] = polyline.DeepClone());
        Reject(p => p["arc"] = null);
        Reject(p =>
        {
            p.AsObject().Remove("arc");
            p["polyline"] = JsonNode.Parse("""[{"x":8,"y":8},{"x":24,"y":24},{"x":8,"y":24},{"x":24,"y":8}]""");
        });
        original.AsObject().Remove("arc");
        original["polyline"] = polyline;
        original["maximumSpacing"] = 10;
        var turn = Review(original)["sections"]![1]!;
        Assert.Equal(20 - Math.Sqrt(2), turn["left"]!["x"]!.GetValue<double>(), 10);
        Assert.Equal(20 + Math.Sqrt(2), turn["right"]!["y"]!.GetValue<double>(), 10);
    }

    private JsonNode Review(JsonNode plan)
    {
        File.WriteAllText(Plan, plan.ToJsonString());
        PathSectionReport.Write(Plan, Recipe, Output);
        return JsonNode.Parse(File.ReadAllText(Output))!;
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private JsonNode Fixture(bool gap = false)
    {
        const int width = 81, height = 41;
        var values = Enumerable.Range(0, width * height).Select(i => 100 + (i % width) * .5 + 2 * (i / width)).ToArray();
        values[10 * width + 40] = 240;
        if (gap) values[9 * width + 40] = 0;
        var map = C3DHeightFieldSnapshot.CreateForVerification("source", width, height, values);
        map.SaveC3D(Path.Combine(root, "source.C3D"));
        var source = new ToolRecipeSource(map.EntityId, "input", "C3D", map.Unit, map.FrameId, "source.C3D",
            map.ByteLength, map.ContentSha256, width, height);
        var roi = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, map.EntityId,
            map.FrameId, new("C3D", map.ContentSha256, width, height), new(0, 0, height, width), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "test", source, [], [step], [roi]));
        return JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = map.ContentSha256,
            grid = new C3DLineProfileReport.ProfileGrid(map.EntityId, map.FrameId, map.Unit, "mm", 0, 0, .5, 1),
            halfWidth = 2, maximumSpacing = 16, sampleCount = 5, level = 180, allowPartialCoverage = false,
            arc = new { centerX = 20, centerY = 20, radius = 10, startDegrees = 0, sweepDegrees = 180 }
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase })!;
    }
}
