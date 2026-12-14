using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class SignedRegionReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(SignedRegionReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Sidecar => Path.Combine(root, "map.sdelta.json");
    private string Truth => Path.Combine(root, "truth.json");
    private string Report => Path.Combine(root, "report.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("Four", 8, 2)]
    [InlineData("Eight", 7, 1)]
    public void SignedComponentsPreserveZerosDepthAndSeparateUnobservedTruth(string connectivity, int count, int splits)
    {
        Fixture(connectivity);
        var inputs = new[] { Plan, Sidecar, Truth };
        var before = inputs.Select(Hash).ToArray();
        Write();
        var page = File.ReadAllText(Report);
        Assert.DoesNotContain(root, page);
        var data = JsonNode.Parse(page)!;
        Assert.Equal(count, data["objectCount"]!.GetValue<int>());
        Assert.Equal(count - 2, data["includedCount"]!.GetValue<int>());
        Assert.Equal(2, data["missingCount"]!.GetValue<int>());
        Assert.Equal(87, data["zeroDeltaSampleCount"]!.GetValue<int>());
        Assert.Equal("model²·raw-height", data["volumeUnit"]!.GetValue<string>());
        var objects = data["regions"]!.AsArray();
        var rise = objects.Single(r => r!["extreme"]!.GetValue<double>() == 5 && r["cellCount"]!.GetValue<int>() == 3)!;
        Assert.Equal("Positive", rise["sign"]!.GetValue<string>());
        Assert.Equal(18, rise["observedArea"]!.GetValue<double>());
        Assert.Equal(72, rise["observedSignedVolume"]!.GetValue<double>());
        Assert.Equal(8, rise["edges"]!.AsArray().Count);
        Assert.Equal(3, rise["extremeCell"]!["row"]!.GetValue<int>());
        Assert.Equal(2, rise["extremeCell"]!["column"]!.GetValue<int>());
        var pit = objects.Single(r => r!["extreme"]!.GetValue<double>() == -6)!;
        Assert.Equal("Negative", pit["sign"]!.GetValue<string>());
        Assert.Equal(-48, pit["observedSignedVolume"]!.GetValue<double>());
        Assert.Equal("Merged", pit["relation"]!.GetValue<string>());
        Assert.Equal(splits, data["comparison"]!["splitTruths"]!.GetValue<int>());
        Assert.Equal(1, data["comparison"]!["mergedRegions"]!.GetValue<int>());
        Assert.Equal(2, data["comparison"]!["unobservableTruths"]!.GetValue<int>());
        Assert.Equal(1, data["comparison"]!["excludedTruths"]!.GetValue<int>());
        Assert.Equal(0, data["comparison"]!["missedTruths"]!.GetValue<int>());
        Assert.Throws<IOException>(Write);
        Assert.Equal(before, inputs.Select(Hash).ToArray());
    }

    [Fact]
    public void MissingLabelsAndExplicitEmptyLabelsHaveDifferentMeaning()
    {
        Fixture();
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        plan["truthSha256"] = null;
        File.WriteAllText(Plan, plan.ToJsonString());
        Assert.Throws<InvalidDataException>(Write);
        SignedRegionReport.Write(Plan, Sidecar, null, Report);
        var data = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Null(data["comparison"]);
        Assert.Null(data["truth"]);
        var labels = JsonNode.Parse(File.ReadAllText(Truth))!;
        labels["objects"] = new JsonArray();
        File.WriteAllText(Truth, labels.ToJsonString());
        plan["truthSha256"] = Hash(Truth);
        File.WriteAllText(Plan, plan.ToJsonString());
        var empty = Path.Combine(root, "empty.json");
        SignedRegionReport.Write(Plan, Sidecar, Truth, empty);
        var reviewed = JsonNode.Parse(File.ReadAllText(empty))!;
        Assert.Equal(6, reviewed["comparison"]!["extraRegions"]!.GetValue<int>());
    }

    [Fact]
    public void RejectsThresholdIdentityAndTruthCorruptionAndRecovers()
    {
        Fixture();
        var plan = File.ReadAllText(Plan);
        var sidecar = File.ReadAllText(Sidecar);
        var labels = File.ReadAllText(Truth);
        void Reject(Action<JsonNode> edit, string? path = null)
        {
            path ??= Plan;
            var changed = JsonNode.Parse(File.ReadAllText(path))!;
            edit(changed);
            File.WriteAllText(path, changed.ToJsonString());
            if (path != Plan)
            {
                var rebound = JsonNode.Parse(plan)!;
                rebound[path == Sidecar ? "sidecarSha256" : "truthSha256"] = Hash(path);
                File.WriteAllText(Plan, rebound.ToJsonString());
            }
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
            File.WriteAllText(Plan, plan);
            File.WriteAllText(Sidecar, sidecar);
            File.WriteAllText(Truth, labels);
        }
        Reject(p => p["binding"]!["unit"] = "mm");
        Reject(p => p["binding"]!["backgroundContentSha256"] = new string('D',64));
        Reject(p => p["binding"]!["path"] = "another.sdelta.json");
        Reject(p => p["sidecarSha256"] = new string('D',64));
        Reject(p => p["truthSha256"] = new string('D',64));
        Reject(p => p["positiveThreshold"] = 0);
        Reject(p => p["negativeThreshold"] = 1);
        Reject(p => p["minimumCellCount"] = 0);
        Reject(p => p["pitchX"] = -1);
        Reject(p => p["pitchY"] = 0);
        Reject(p => p["connectivity"] = "16");
        Reject(s => s["values"]![22] = 8, Sidecar);
        Reject(l => l["artifactSha256"] = new string('D',64), Truth);
        Reject(l => l["objects"]![0]!["id"] = "rise", Truth);
        Reject(l => l["objects"]![0]!["cells"] = l["objects"]![1]!["cells"]!.DeepClone(), Truth);
        Reject(l => l["objects"]![0]!["cells"]![0]!["row"] = -1, Truth);
        Write();
        Assert.True(File.Exists(Report));
    }

    private void Write() => SignedRegionReport.Write(Plan, Sidecar, Truth, Report);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void Fixture(string connectivity = "Four")
    {
        var values = new double[100];
        values[8] = 4;
        values[22] = 3; values[23] = 4; values[32] = 5;
        values[24] = -2; values[25] = -6;
        values[50] = double.NaN; values[51] = 4;
        values[56] = 3; values[67] = 5;
        values[72] = -4; values[74] = -2;
        values[98] = double.NaN;
        var current = new string('A', 64);
        var background = new string('B', 64);
        var map = C3DSignedHeightDeltaArtifact.Create("delta", "output", "current", current, current, 408,
            "background", background, background, 408, "raw-height", "grid", 10, 10, 0, 0, values,
            98, 100, 98, 2, 87, 7, 4, "synthetic");
        C3DSignedHeightDeltaArtifactStore.Save(Sidecar, map);
        var binding = new ToolRecipeSignedDeltaSidecarReference("map.sdelta.json", map.StepId, map.OutputEntityId,
            map.ContentSha256, map.OutputContentSha256, map.CurrentSourceEntityId, current, current, map.BackgroundEntityId,
            background, background, map.Width, map.Height, 0, 0, map.Unit, map.FrameId);
        var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
        static object Label(string id, string sign, params (int row, int column)[] cells) =>
            new { id, sign, cells = cells.Select(c => new { c.row, c.column }) };
        var objects = new[]
        {
            Label("edge", "Positive", (0,8)), Label("rise", "Positive", (2,2), (2,3), (3,2)),
            Label("pit-a", "Negative", (2,4)), Label("pit-b", "Negative", (2,5)),
            Label("diagonal", "Positive", (5,6), (6,7)), Label("split", "Negative", (7,2), (7,3), (7,4)),
            Label("partial", "Positive", (5,0), (5,1)), Label("unknown", "Negative", (9,8))
        };
        File.WriteAllText(Truth, JsonSerializer.Serialize(new { schemaVersion = 1, artifactSha256 = map.ContentSha256, objects }, options));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, binding, sidecarSha256 = Hash(Sidecar), truthSha256 = Hash(Truth),
            planarUnit = "model", pitchX = 2, pitchY = 3, positiveThreshold = 3, negativeThreshold = -2,
            minimumCellCount = 1, connectivity
        }, options));
    }
}
