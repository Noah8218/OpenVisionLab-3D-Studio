using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class BumpContourReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(BumpContourReportTests));
    private string Plan => Path.Combine(root, "contour.json");
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Observations => Path.Combine(root, "observations.json");
    private string Grid => Path.Combine(root, "grid.json");
    private string Report => Path.Combine(root, "result.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("Circle", 10.2, 10.2)]
    [InlineData("Ellipse", 14.0, 8.0)]
    public void AnisotropicLevelSetKeepsPixelCentersAndPlanarDiametersSeparate(string model, double major, double minor)
    {
        Fixture(model);
        Write();
        var data = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal("px", data["coordinateUnit"]!.GetValue<string>());
        Assert.Equal("raw-height", data["heightUnit"]!.GetValue<string>());
        Assert.Equal("model", data["planarUnit"]!.GetValue<string>());
        Assert.Equal(Hash(Grid), data["gridPlanSha256"]!.GetValue<string>());
        Assert.Equal(Hash(Observations), data["observationsSha256"]!.GetValue<string>());
        var first = data["sites"]![0]!;
        Assert.Equal("A", first["designId"]!.GetValue<string>());
        Assert.Equal("left", first["observationId"]!.GetValue<string>());
        Assert.Equal("Measured", first["status"]!.GetValue<string>());
        var m = first["measurement"]!;
        Within("centerX", 26.5, .1);
        Within("centerY", 34.5, .1);
        Within("offsetX", .5, .05);
        Within("offsetY", 0, .05);
        Within("majorDiameter", major, .05);
        Within("minorDiameter", minor, .05);
        Within("nearestDistance", 28, .05);
        Assert.Equal("B", m["nearestId"]!.GetValue<string>());
        if (model == "Circle") Assert.Null(m["angleDegrees"]);
        else Within("angleDegrees", 30, .5);
        Assert.Throws<IOException>(Write);
        void Within(string key, double expected, double epsilon) =>
            Assert.InRange(m[key]!.GetValue<double>(), expected - epsilon, expected + epsilon);
    }

    [Theory]
    [InlineData("merge", "Merged")]
    [InlineData("extra", "Merged")]
    [InlineData("obscured", "InsufficientArc")]
    [InlineData("gap", "NoData")]
    [InlineData("below", "BelowLevel")]
    public void UnresolvedContoursNeverProduceDiameterOrNearestNeighbor(string fault, string reason)
    {
        Fixture("Circle", fault);
        Write();
        var data = JsonNode.Parse(File.ReadAllText(Report))!;
        var sites = data["sites"]!;
        Assert.Equal(reason, sites[0]!["status"]!.GetValue<string>());
        Assert.Null(sites[0]!["measurement"]);
        if (fault == "merge")
            Assert.Equal("Merged", sites[1]!["status"]!.GetValue<string>());
        else
        {
            Assert.Equal("Measured", sites[1]!["status"]!.GetValue<string>());
            Assert.Null(sites[1]!["measurement"]!["nearestId"]);
            Assert.Null(sites[1]!["measurement"]!["nearestDistance"]);
        }
        if (fault == "extra") Assert.Equal("extra", data["extras"]![0]!["id"]!.GetValue<string>());
    }

    [Fact]
    public void RequireExactGridIdentityUnitsModelAndCoverageThenRecover()
    {
        Fixture("Circle");
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var plan = JsonNode.Parse(original)!;
            edit(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }
        Reject(p => p["gridPlanSha256"] = new string('C', 64));
        Reject(p => p["frameId"] = "foreign");
        Reject(p => p["planarUnit"] = "px");
        Reject(p => p["pitchX"] = -1);
        Reject(p => p["heightUnit"] = "mm");
        Reject(p => p["model"] = "Auto");
        Reject(p => p["sites"]![1]!["observationId"] = "right");
        Reject(p => p["sites"]!.AsArray().RemoveAt(1));
        Reject(p => p["maximumAngularGapDegrees"] = 180);
        var partial = JsonNode.Parse(original)!;
        partial.AsObject().Remove("level");
        File.WriteAllText(Plan, partial.ToJsonString());
        Assert.Throws<JsonException>(Write);
        File.WriteAllText(Plan, original);
        Write();
        Assert.True(File.Exists(Report));
    }

    [Fact]
    public void OperatorReportUsesTheMeasuredRowsAndNeverReplacesAnExistingReport()
    {
        Fixture("Circle");
        var destination = Path.Combine(root, "sites.html");
        BumpContourReport.Write(Plan, Grid, Recipe, Observations, destination);
        var html = File.ReadAllText(destination);
        Assert.Contains("<h1>범프 윤곽</h1>", html);
        Assert.Contains("<strong>측정</strong>", html);
        Assert.DoesNotContain(root, html);
        Assert.DoesNotContain(Hash(Grid), html);
        Assert.Throws<IOException>(() => BumpContourReport.Write(Plan, Grid, Recipe, Observations, destination));
        Assert.Equal(html, File.ReadAllText(destination));
    }

    private void Write() => BumpContourReport.Write(Plan, Grid, Recipe, Observations, Report);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void Fixture(string model, string? fault = null)
    {
        const int width = 112, height = 68;
        var values = new double[width * height];
        for (var i = 0; i < values.Length; i++)
        {
            var column = i % width;
            var left = column < width / 2;
            var x = (column - (left ? 26 : 82)) * .5;
            var y = (i / width - 34) * .25;
            // Analytic cross section at H=100. +30 degrees counterclockwise in the physical XY image.
            var u = x * Math.Cos(Math.PI / 6) - y * Math.Sin(Math.PI / 6);
            var v = x * Math.Sin(Math.PI / 6) + y * Math.Cos(Math.PI / 6);
            var q = model == "Circle" ? (x * x + y * y) / (5.1 * 5.1) : u * u / 49 + v * v / 16;
            var z = Math.Max(10, 100 + 40 * (1 - q));
            if (fault == "merge" && column is >= 26 and <= 82 && y == 0) z = 115;
            if (left && fault == "obscured" && x > 1) z = 0;
            if (left && fault == "gap") z = 0;
            if (left && fault == "below") z = 10;
            values[i] = z;
        }
        var map = C3DHeightFieldSnapshot.CreateForVerification("bumps", width, height, values);
        map.SaveC3D(Path.Combine(root, "source.C3D"));
        var source = new ToolRecipeSource(map.EntityId, "input", "C3D", map.Unit, map.FrameId, "source.C3D",
            map.ByteLength, map.ContentSha256, width, height);
        var roi = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, map.EntityId,
            map.FrameId, new("C3D", map.ContentSha256, width, height), new(0, 0, height, width), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "test", source, [], [step], [roi]));
        var points = new List<object> { new { id = "right", x = 82.5, y = 34.5 }, new { id = "left", x = 26.5, y = 34.5 } };
        if (fault == "extra") points.Add(new { id = "extra", x = 31.5, y = 34.5 });
        File.WriteAllText(Observations, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256 = map.ContentSha256, frameId = map.FrameId, coordinateConvention = "pixel-edge", points
        }));
        File.WriteAllText(Grid, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = map.ContentSha256, frameId = map.FrameId,
            coordinateConvention = "pixel-edge", observationKind = "points", observationsSha256 = Hash(Observations),
            rows = 1, columns = 2, originX = 25.5, originY = 34.5, pitchX = 56, pitchY = 56, angleDegrees = 0, radius = 2,
            sites = new[] { new { id = "A", row = 0, column = 0, omitted = false }, new { id = "B", row = 0, column = 1, omitted = false } },
            noDataIds = Array.Empty<string>()
        }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, gridPlanSha256 = Hash(Grid), frameId = map.FrameId, heightUnit = map.Unit,
            planarUnit = "model", pitchX = .5, pitchY = .25, model, level = 100,
            maximumAngularGapDegrees = 60, minimumCrossings = 24, maximumFitError = .05,
            sites = new[] { new { designId = "B", observationId = "right" }, new { designId = "A", observationId = "left" } }
        }));
    }
}
