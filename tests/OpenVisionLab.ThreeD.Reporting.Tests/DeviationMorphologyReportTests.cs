using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class DeviationMorphologyReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(DeviationMorphologyReportTests));
    private string Plan => Path.Combine(root, "rules.json");
    private string Regions => Path.Combine(root, "regions.json");
    private string Sidecar => Path.Combine(root, "map.sdelta.json");
    private string Output => Path.Combine(root, "report.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("Dent", 1.5)]
    [InlineData("Bump", -1.5)]
    [InlineData("Scratch", 6)]
    public void SignedQuadraticsReportBendAndFootprint(string shape, double across)
    {
        Fixture(shape);
        var files = new[] { Plan, Regions, Sidecar };
        var before = files.Select(Hash).ToArray();
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.Equal("raw-height/model²", report["curvatureUnit"]!.GetValue<string>());
        Assert.Equal(Hash(Regions), report["regionPlanSha256"]!.GetValue<string>());
        var item = Assert.Single(report["items"]!.AsArray())!;
        Assert.Equal(shape, item["kind"]!.GetValue<string>());
        Assert.Equal("Classified", item["reason"]!.GetValue<string>());
        Assert.Equal(across, item["acrossCurvature"]!.GetValue<double>(), 6);
        Assert.Equal(shape == "Scratch" ? .24 : across, item["alongCurvature"]!.GetValue<double>(), 6);
        Assert.Throws<IOException>(Write);
        Assert.Equal(before, files.Select(Hash).ToArray());
    }

    [Theory]
    [InlineData("Mixed", 2)]
    [InlineData("Clipped", 1)]
    [InlineData("Missing", 1)]
    [InlineData("Flat", 1)]
    [InlineData("Clean", 0)]
    public void DoNotForceUnsupportedShapesIntoAClass(string scene, int count)
    {
        Fixture(scene);
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.Equal(count, report["objectCount"]!.GetValue<int>());
        Assert.Equal(count, report["unclassifiedCount"]!.GetValue<int>());
        foreach (var item in report["items"]!.AsArray())
        {
            Assert.Equal("Unclassified", item!["kind"]!.GetValue<string>());
            if (scene == "Mixed") Assert.Equal("MixedSign", item["reason"]!.GetValue<string>());
            if (scene is "Clipped" or "Missing") Assert.Equal("Excluded", item["reason"]!.GetValue<string>());
        }
    }

    [Fact]
    public void RejectsStaleOrLabelledInputsAndIncompatibleRulesBeforeWriting()
    {
        Fixture("Dent");
        var settings = File.ReadAllText(Plan);
        var segmentation = File.ReadAllText(Regions);
        void Reject(Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(settings)!;
            edit(node);
            File.WriteAllText(Plan, node.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Output));
        }
        Reject(n => n["regionPlanSha256"] = new string('0', 64));
        Reject(n => n["minimumScratchAspect"] = 1);
        Reject(n => n["minimumBend"] = -1);
        var labelled = JsonNode.Parse(segmentation)!;
        labelled["truthSha256"] = new string('C', 64);
        File.WriteAllText(Regions, labelled.ToJsonString());
        Reject(n => n["regionPlanSha256"] = Hash(Regions));
        File.WriteAllText(Regions, segmentation);
        File.WriteAllText(Plan, settings);
        Write();
        Assert.True(File.Exists(Output));
    }

    private void Write() => DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private string Reference(string? kind, double? area = null)
    {
        var path = Path.Combine(root, "truth.json");
        var binding = JsonNode.Parse(File.ReadAllText(Regions))!["binding"]!;
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, origin = "synthetic", evidenceId = "analytic",
            artifactSha256 = binding["contentSha256"]!.GetValue<string>(), planarUnit = "model", normalArea = area,
            objects = kind is null ? Array.Empty<object>() : [new { id = "target", kind, cells = new[] { new { row = 24, column = 32 } } }]
        }));
        return path;
    }

    [Theory]
    [InlineData("Scratch", "Scratch", 1)]
    [InlineData("Dent", "Dent", 1)]
    [InlineData("Bump", "Bump", 1)]
    [InlineData("Dent", "Scratch", 0)]
    [InlineData("Flat", "Dent", 0)]
    public void IndependentLabelsScoreAfterClassification(string scene, string expected, int correct)
    {
        Fixture(scene);
        var path = Reference(expected);
        DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output, path, Hash(path));
        var result = JsonNode.Parse(File.ReadAllText(Output))!;
        var cls = result["validation"]!["classes"]!.AsArray().Single(c => c!["kind"]!.GetValue<string>() == expected)!;
        Assert.Equal(correct, cls["correct"]!.GetValue<int>());
        Assert.Equal(correct, cls["recall"]!.GetValue<double>());
        if (correct == 0) Assert.Null(cls["precision"]);
        else Assert.Equal(1, cls["precision"]!.GetValue<double>());
        Assert.Null(result["validation"]!["falseCallsPerUnitArea"]);
        Assert.Equal(scene == "Flat" ? "Unclassified" : scene,
            result["classification"]!["items"]![0]!["kind"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("Clean", 0)]
    [InlineData("Dent", 1)]
    public void NormalAreaAndClassificationCountsRemainSeparate(string scene, int calls)
    {
        Fixture(scene);
        var path = Reference(null, 398.125);
        DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output, path, Hash(path));
        var result = JsonNode.Parse(File.ReadAllText(Output))!["validation"]!;
        Assert.Equal(calls / 398.125, result["falseCallsPerUnitArea"]!.GetValue<double>(), 10);
        Assert.All(result["classes"]!.AsArray(), c => Assert.Null(c!["recall"]));
    }

    [Fact]
    public void StaleReferencesAndArbitraryClassesNeverPublishMetrics()
    {
        Fixture("Dent");
        var path = Reference("Dent");
        var original = Hash(path);
        Reference("Other");
        Assert.Throws<InvalidDataException>(() => DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output, path, original));
        Assert.Throws<InvalidDataException>(() => DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output, path, Hash(path)));
        Reference("Dent", 1);
        Assert.Throws<InvalidDataException>(() => DeviationMorphologyReport.Write(Plan, Regions, Sidecar, Output, path, Hash(path)));
        Assert.False(File.Exists(Output));
    }

    private void Fixture(string shape)
    {
        const int width = 65, height = 49;
        var values = new double[width * height];
        for (var i = 0; i < values.Length; i++)
        {
            var x = (i % width - (shape == "Clipped" ? 1 : 32)) * .5;
            var y = (i / width - 24) * .25;
            var q = shape == "Scratch" ? x * x / 100 + y * y / 4 : (x * x + y * y) / 16;
            values[i] = shape switch
            {
                "Clean" => 0,
                "Missing" when x == 0 && y == 0 => double.NaN,
                "Mixed" => q <= 1 ? x < 0 ? 5 : -5 : 0,
                "Flat" => q <= 1 ? -6 : 0,
                _ => (shape == "Bump" ? 12 : -12) * Math.Max(0, 1 - q)
            };
        }
        var a = new string('A', 64);
        var b = new string('B', 64);
        var finite = values.Count(double.IsFinite);
        var map = C3DSignedHeightDeltaArtifact.Create("delta", "map", "current", a, a, 8 + values.Length * 4,
            "background", b, b, 8 + values.Length * 4, "raw-height", "grid", width, height, 0, 0, values,
            finite, values.Length, finite, values.Length - finite, values.Count(v => v == 0),
            values.Count(v => v > 0), values.Count(v => v < 0), "analytic morphology control");
        C3DSignedHeightDeltaArtifactStore.Save(Sidecar, map);
        var binding = new ToolRecipeSignedDeltaSidecarReference("map.sdelta.json", map.StepId, map.OutputEntityId,
            map.ContentSha256, map.OutputContentSha256, map.CurrentSourceEntityId, a, a, map.BackgroundEntityId,
            b, b, width, height, 0, 0, map.Unit, map.FrameId);
        File.WriteAllText(Regions, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, binding, sidecarSha256 = Hash(Sidecar), truthSha256 = (string?)null,
            planarUnit = "model", pitchX = .5, pitchY = .25, positiveThreshold = 2, negativeThreshold = -2,
            connectivity = "Eight", minimumCellCount = 5
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, regionPlanSha256 = Hash(Regions), maximumCompactAspect = 1.6, minimumScratchAspect = 3,
            minimumAbsoluteHeight = 4, minimumScratchLength = 12, minimumBend = .3
        }));
    }
}
