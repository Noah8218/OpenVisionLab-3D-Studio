using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class BumpHeightReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(BumpHeightReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Grid => Path.Combine(root, "grid.json");
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Observations => Path.Combine(root, "points.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("sphere", "Apex", 5.004078108905305)]
    [InlineData("parabola", "Apex", 8)]
    [InlineData("cylinder", "FlatTop", 7)]
    [InlineData("flatCrown", "FlatTop", 6)]
    public void IndependentObservationAndGuardedAnnulusRecoverTheRequestedSurface(string shape, string mode, double expected)
    {
        Fixture(shape, mode);
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal(Hash(Grid), report["gridPlanSha256"]!.GetValue<string>());
        Assert.Equal("px", report["planarUnit"]!.GetValue<string>());
        Assert.Equal("raw-height", report["heightUnit"]!.GetValue<string>());
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        Assert.Equal("nearby", report["extras"]![0]!["id"]!.GetValue<string>());
        var site = report["sites"]![0]!;
        Assert.Equal("Matched", site["indexStatus"]!.GetValue<string>());
        Assert.Equal("Measured", site["status"]!.GetValue<string>());
        Assert.Equal("top", site["observationId"]!.GetValue<string>());
        Assert.Equal(9.5, site["designX"]!.GetValue<double>());
        Assert.Equal(10.5, site["observedX"]!.GetValue<double>());
        Assert.Equal(13, site["coreCount"]!.GetValue<int>());
        Assert.Equal(11, site["excludedNeighborCount"]!.GetValue<int>());
        Assert.Equal(77, site["ringCount"]!.GetValue<int>());
        Assert.Equal(100, site["referenceHeight"]!.GetValue<double>(), 9);
        // For the hemisphere the radial intercept is (15+8√24+4√23−4√21)/11, not the largest sample.
        Assert.Equal(expected, site["height"]!.GetValue<double>(), 5);
        if (mode == "FlatTop") Assert.Null(site["radialCoefficient"]);
        else Assert.True(site["radialCoefficient"]!.GetValue<double>() < 0);
    }

    [Theory]
    [InlineData("saturation", "SaturatedCore")]
    [InlineData("missing", "InsufficientCore")]
    [InlineData("sparse", "InsufficientRing")]
    [InlineData("overlap", "NeighborOverlap")]
    public void UnsupportedSitesHaveAReasonAndNeverAZeroHeight(string fault, string reason)
    {
        Fixture(fault, "FlatTop");
        Write();
        var site = JsonNode.Parse(File.ReadAllText(Report))!["sites"]![0]!;
        Assert.Equal(reason, site["status"]!.GetValue<string>());
        Assert.Null(site["height"]);
    }

    [Fact]
    public void APlanCannotSwitchItsObservationSiteUnitOrGeometryAndAValidRetryIsSafe()
    {
        Fixture("cylinder", "FlatTop");
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> change)
        {
            var plan = JsonNode.Parse(original)!;
            change(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }

        Reject(p => p["gridPlanSha256"] = new string('A', 64));
        Reject(p => p["heightUnit"] = "mm");
        Reject(p => p["planarUnit"] = "grid-index");
        Reject(p => p["sites"]![0]!["observationId"] = "nearby");
        Reject(p => p["sites"]![0]!["designId"] = "unknown");
        Reject(p => p["sites"]![0]!["mode"] = "Maximum");
        Reject(p => p["sites"]![0]!["ringInnerRadius"] = 2);
        Reject(p => p["sites"]!.AsArray().Clear());
        var incomplete = JsonNode.Parse(original)!;
        incomplete["sites"]![0]!.AsObject().Remove("saturationHeight");
        File.WriteAllText(Plan, incomplete.ToJsonString());
        Assert.Throws<JsonException>(Write);
        File.WriteAllText(Plan, original);
        Write();
        var digest = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(digest, Hash(Report));
    }

    [Fact]
    public void OperatorReportUsesTheMeasuredRowsAndNeverReplacesAnExistingReport()
    {
        Fixture("parabola", "Apex");
        var destination = Path.Combine(root, "sites.html");
        BumpHeightReport.Write(Plan, Grid, Recipe, Observations, destination);
        var html = File.ReadAllText(destination);
        Assert.Contains("<h1>범프 높이</h1>", html);
        Assert.Contains("<strong>측정</strong>", html);
        Assert.DoesNotContain(root, html);
        Assert.DoesNotContain(Hash(Grid), html);
        Assert.Throws<IOException>(() => BumpHeightReport.Write(Plan, Grid, Recipe, Observations, destination));
        Assert.Equal(html, File.ReadAllText(destination));
    }

    private void Write() => BumpHeightReport.Write(Plan, Grid, Recipe, Observations, Report);

    private void Fixture(string shape, string mode)
    {
        const int size = 24;
        var values = new double[size * size];
        for (var i = 0; i < values.Length; i++)
        {
            int x = i % size - 10, y = i / size - 10;
            int d2 = x * x + y * y;
            var top = shape switch
            {
                "sphere" => d2 <= 25 ? Math.Sqrt(25 - d2) : 0,
                "flatCrown" => d2 <= 25 ? Math.Min(6, Math.Sqrt(49 - d2)) : 0,
                "parabola" => d2 <= 16 ? 8 - d2 / 2d : 0,
                _ => d2 <= 9 ? 7 : 0
            };
            var z = 100 + x / 8d - y / 16d + top;
            if ((x - 8) * (x - 8) + y * y <= 9) z += 35;
            if (shape == "saturation" && d2 == 0) z = 160;
            if (shape == "sparse" && d2 is >= 36 and < 64 || shape == "missing" && d2 <= 1) z = 0;
            values[i] = z;
        }

        var map = C3DHeightFieldSnapshot.CreateForVerification("bumps", size, size, values);
        map.SaveC3D(Path.Combine(root, "source.C3D"));
        var source = new ToolRecipeSource(map.EntityId, "input", "C3D", map.Unit, map.FrameId, "source.C3D",
            map.ByteLength, map.ContentSha256, size, size);
        var region = new ToolRecipeSelection("whole", "area", ToolRecipeSelectionKinds.GridRectangle, map.EntityId,
            map.FrameId, new("C3D", map.ContentSha256, size, size), new(0, 0, size, size), null, null);
        var step = new ToolRecipeStep("stage", "warpage", "Warpage", 2, [source.Id, region.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "synthetic", source, [], [step], [region]));
        File.WriteAllText(Observations, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256 = map.ContentSha256, frameId = map.FrameId, coordinateConvention = "pixel-edge",
            points = new[] { new { id = "nearby", x = shape == "overlap" ? 13.5 : 18.5, y = 10.5 }, new { id = "top", x = 10.5, y = 10.5 } }
        }));
        File.WriteAllText(Grid, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256 = map.ContentSha256, frameId = map.FrameId,
            coordinateConvention = "pixel-edge", observationKind = "points", observationsSha256 = Hash(Observations),
            rows = 1, columns = 1, originX = 9.5, originY = 10.5, pitchX = 15, pitchY = 15, angleDegrees = 0, radius = 2,
            sites = new[] { new { id = "A", row = 0, column = 0, omitted = false } }, noDataIds = Array.Empty<string>()
        }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, gridPlanSha256 = Hash(Grid), heightUnit = map.Unit, planarUnit = "px",
            sites = new[] { new
            {
                designId = "A", observationId = "top", mode, coreRadius = 2, ringInnerRadius = 6, ringOuterRadius = 8,
                neighborRadius = 3, minimumCoreCount = 10, minimumRingCount = 40, saturationHeight = 160,
                maximumCoreRms = 0.05, maximumRingRms = 0.02
            } }
        }));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
