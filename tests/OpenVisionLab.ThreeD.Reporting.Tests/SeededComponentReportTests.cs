using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class SeededComponentReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(SeededComponentReportTests));
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Points => Path.Combine(root, "points.json");
    private string Grid => Path.Combine(root, "grid.json");
    private string Delta => Path.Combine(root, "change.sdelta.json");
    private string Plan => Path.Combine(root, "plan.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void PackageReviewLinksBothBridgeMembersInGridOrderAndRejectsAChangedGrid()
    {
        Fixture("bridge");
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        var sites = plan["windows"]![0]!["sites"]!.AsArray();
        var first = sites[0]!;
        sites.RemoveAt(0);
        sites.Add(first);
        File.WriteAllText(Plan, plan.ToJsonString());

        PackageReviewResult Load() => PackageReview.Load(Grid, Recipe, Points, null, null, Plan, Delta);
        var review = Load();
        Assert.Equal("raw-height*px^2", review.VolumeUnit);
        Assert.Collection(review.Rows,
            left => Assert.True(left is { DesignId: "L", ObservationId: "left", X: 4.5, Y: 5.5 }),
            right => Assert.True(right is { DesignId: "R", ObservationId: "right", X: 16.5, Y: 5.5 }));
        Assert.All(review.Rows, row => Assert.True(row is
        {
            Status: "Matched", WindowId: "pair", Relation: "Bridge", ComponentStatus: "Merged",
            Volume: null, BelowMinimumVolume: null, Height: null, MajorDiameter: null, Pitch: null
        }));
        File.AppendAllText(Grid, " ");
        Assert.Throws<InvalidDataException>(() => Load());
        Assert.False(File.Exists(Report));
    }

    [Theory]
    [InlineData("bridge", "Bridge", 4)]
    [InlineData("narrow", "Touching", 8)]
    [InlineData("low", "Touching", 3)]
    [InlineData("mixed", "Touching", 8)]
    public void NeckRequiresWidthAndHeightOnOnePathWithoutAssigningTies(string shape, string relation, double saddle)
    {
        Fixture(shape);
        var window = Review();
        Assert.Equal(relation, window["relation"]!.GetValue<string>());
        Assert.True(window["neckTested"]!.GetValue<bool>());
        Assert.Equal(relation == "Bridge", window["neckWidthMet"]!.GetValue<bool>());
        Assert.Equal(saddle, window["saddleHeight"]!.GetValue<double>());
        if (shape == "bridge")
        {
            Assert.Equal(21, window["tiedCount"]!.GetValue<int>());
            Assert.Equal(21, window["tiedIndices"]!.AsArray().Count);
        }
        foreach (var item in window["items"]!.AsArray())
        {
            Assert.Equal("Merged", item!["status"]!.GetValue<string>());
            Assert.True(item["markerQualified"]!.GetValue<bool>());
            Assert.Null(item["volume"]);
            Assert.Null(item["belowMinimumVolume"]);
        }
    }

    [Theory]
    [InlineData("gap", "NoData")]
    [InlineData("noData", "NoData")]
    [InlineData("ambiguous", "Unresolved")]
    [InlineData("third", "Unresolved")]
    [InlineData("weak", "InsufficientNeckSupport")]
    public void IncompleteOrUnqualifiedEvidenceIsNeverReportedAsNoBridge(string shape, string status)
    {
        Fixture(shape);
        var window = Review();
        Assert.Equal(status, window["status"]!.GetValue<string>());
        Assert.False(window["neckTested"]!.GetValue<bool>());
        Assert.Null(window["neckWidthMet"]);
        Assert.All(window["items"]!.AsArray(), i => Assert.Null(i!["volume"]));
    }

    [Fact]
    public void TwoIslandsCanMeanOneMissingSiteAndOneExtraAtTheSameTime()
    {
        Fixture("missingExtra");
        var window = Review();
        var items = window["items"]!;
        Assert.Equal("Isolated", items[0]!["status"]!.GetValue<string>());
        Assert.Equal(250, items[0]!["volume"]!.GetValue<double>());
        Assert.False(items[0]!["belowMinimumVolume"]!.GetValue<bool>());
        Assert.Equal("Missing", items[1]!["status"]!.GetValue<string>());
        Assert.Null(items[1]!["volume"]);
        Assert.Equal(1, window["extraRegionCount"]!.GetValue<int>());
        Assert.Equal(9, window["extraCellCount"]!.GetValue<int>());
        Assert.Equal(9, window["extraIndices"]!.AsArray().Count);
    }

    [Fact]
    public void NegativeGapAndMeasuredZeroStayBackgroundAndLowVolumeUsesTheDeclaredUnit()
    {
        Fixture("small");
        var window = Review();
        Assert.Equal("Separate", window["relation"]!.GetValue<string>());
        var low = window["items"]![1]!;
        Assert.Equal(90, low["volume"]!.GetValue<double>());
        Assert.True(low["belowMinimumVolume"]!.GetValue<bool>());
        Assert.Contains("raw-height*px^2", File.ReadAllText(Report));
    }

    [Fact]
    public void RejectsUnboundOrOverlappingInputsAndPreservesEvidenceOnRetry()
    {
        Fixture("bridge");
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var plan = JsonNode.Parse(original)!;
            edit(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }

        foreach (var field in new[] { "gridPlanSha256", "deltaSha256", "deltaContentSha256", "deltaOutputEntityId",
            "backgroundSha256", "planarUnit", "heightUnit", "minimumVolumeUnit" })
            Reject(p => p[field] = "foreign");
        Reject(p => p["connectivity"] = 8);
        Reject(p => p["windows"]![0]!["sites"]![0]!["designId"] = "R");
        Reject(p => p["windows"]![0]!["sites"]![0]!["columnCount"] = 14);
        Reject(p => p["minimumNeckHeight"] = 1);
        File.WriteAllText(Plan, original);
        var saved = File.ReadAllBytes(Delta);
        File.AppendAllText(Delta, " ");
        Assert.Throws<InvalidDataException>(Write);
        File.WriteAllBytes(Delta, saved);
        Write();
        var digest = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(digest, Hash(Report));
        Assert.Equal(saved, File.ReadAllBytes(Delta));
    }

    private void Write() => SeededComponentReport.Write(Plan, Grid, Recipe, Points, Delta, Report);

    private JsonNode Review()
    {
        Write();
        return JsonNode.Parse(File.ReadAllText(Report))!["windows"]![0]!;
    }

    private void Fixture(string shape)
    {
        const int w = 21, h = 11;
        var background = C3DHeightFieldSnapshot.CreateForVerification("saved", w, h, Enumerable.Repeat(100d, w * h).ToArray());
        var heights = background.Values.ToArray();
        void Fill(int left, int right, int top, int bottom, double z)
        {
            for (var row = top; row <= bottom; row++)
            for (var col = left; col <= right; col++)
                heights[row * w + col] = z;
        }
        Fill(2, 6, 3, 7, 110);
        if (shape == "missingExtra")
            Fill(9, 11, 1, 3, 110);
        else if (shape == "small")
        {
            Fill(15, 17, 4, 6, 110);
            Fill(7, 13, 3, 7, 92);
        }
        else
        {
            Fill(14, 18, 3, 7, shape == "weak" ? 103 : 110);
            if (shape != "narrow") Fill(7, 13, 4, 6, shape is "low" or "mixed" ? 103 : 104);
            if (shape is "mixed" or "narrow") Fill(7, 13, 5, 5, 108);
            if (shape == "gap") Fill(10, 10, 5, 5, 0);
        }
        var source = C3DHeightFieldSnapshot.CreateForVerification("source", w, h, heights);
        source.SaveC3D(Path.Combine(root, "current.C3D"));
        var delta = C3DHeightBackgroundSubtractionRule.EvaluateSignedDelta(new("subtract", source, background, "signed")).Output!;
        C3DSignedHeightDeltaArtifactStore.Save(Delta, delta);
        var descriptor = new ToolRecipeSource(source.EntityId, "input", "C3D", source.Unit, source.FrameId,
            "current.C3D", source.ByteLength, source.ContentSha256, w, h);
        var region = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, source.EntityId,
            source.FrameId, new("C3D", source.ContentSha256, w, h), new(0, 0, h, w), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.EntityId, region.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "synthetic", descriptor, [], [step], [region]));
        var points = new List<object> { new { id = "left", x = 4.5, y = 5.5 } };
        if (shape is not ("missingExtra" or "noData")) points.Add(new { id = "right", x = 16.5, y = 5.5 });
        if (shape == "ambiguous") points.Add(new { id = "duplicate", x = 15.5, y = 5.5 });
        if (shape == "third") points.Add(new { id = "third", x = 10.5, y = 5.5 });
        File.WriteAllText(Points, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256 = source.ContentSha256, frameId = source.FrameId,
            coordinateConvention = "pixel-edge", points
        }));
        File.WriteAllText(Grid, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = source.ContentSha256, frameId = source.FrameId,
            coordinateConvention = "pixel-edge", observationKind = "points", observationsSha256 = Hash(Points),
            rows = 1, columns = 2, originX = 4.5, originY = 5.5, pitchX = 12, pitchY = 12, angleDegrees = 0, radius = 2,
            sites = new[] { new { id = "L", row = 0, column = 0, omitted = false }, new { id = "R", row = 0, column = 1, omitted = false } },
            noDataIds = shape == "noData" ? new[] { "R" } : Array.Empty<string>()
        }));
        var sites = new[] { "L", "R" }.Select(id =>
            new { designId = id, row = 3, column = id == "L" ? 2 : 14, rowCount = 5, columnCount = 5 });
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, gridPlanSha256 = Hash(Grid), deltaSha256 = Hash(Delta), deltaContentSha256 = delta.ContentSha256,
            backgroundSha256 = background.ContentSha256, deltaOutputEntityId = delta.OutputEntityId,
            planarUnit = "px", heightUnit = source.Unit, minimumVolumeUnit = "raw-height*px^2", connectivity = 4,
            detectionHeight = 2, minimumNeckHeight = 4, minimumNeckWidthPx = 3, minimumVolume = 100,
            windows = new[] { new { id = "pair", row = 0, column = 0, rowCount = h, columnCount = w, sites } }
        }));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
