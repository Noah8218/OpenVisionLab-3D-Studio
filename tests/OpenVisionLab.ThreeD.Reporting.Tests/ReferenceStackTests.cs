using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ReferenceStackTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(ReferenceStackTests));
    private string Plan => Path.Combine(root, "tuning.json");
    private string Reference => Path.Combine(root, "frozen.json");
    private string Test => Path.Combine(root, "test.json");
    private string Output => Path.Combine(root, "compare.json");
    private string Pin => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Reference)));

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    private JsonObject Acquisition(string id, double[] values)
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(id, 3, 2, values);
        source.SaveC3D(Path.Combine(root, id + ".c3d"));
        return new JsonObject
        {
            ["role"] = id == "test" ? "Test" : "TuningOK", ["specimen"] = id, ["evidenceId"] = "ref-" + id,
            ["file"] = id + ".c3d", ["sha256"] = source.ContentSha256, ["byteLength"] = source.ByteLength,
            ["grid"] = JsonSerializer.SerializeToNode(new
            {
                frameId = source.FrameId, heightUnit = source.Unit, planarUnit = "mm", width = 3, height = 2,
                pitchX = 1, pitchY = 2, originX = 0, originY = 0, registrationId = "alignment"
            })
        };
    }

    private void Prepare()
    {
        var tuning = new[] { Acquisition("a", [10, 10, 0, 10, 12, 14]), Acquisition("b", [10, 11, 7, 10, 11, 14]),
            Acquisition("c", [900, 12, 0, 11, 10, 16]) };
        File.WriteAllText(Plan, JsonSerializer.Serialize(new { schemaVersion = 1, minimumSupport = 2, absoluteFloor = 2, multiplier = 3, tuning }));
        File.WriteAllText(Test, Acquisition("test", [13, 14, 7, 0, 9, 10]).ToJsonString());
        ReferenceStackReport.Freeze(Plan, Reference);
    }

    [Fact]
    public void MedianIgnoresGrossOutlierAndSupportIsSeparateFromMissingTest()
    {
        Prepare();
        var pin = Pin;
        ReferenceStackReport.Compare(Plan, Reference, pin, Test, Output);
        var rows = JsonNode.Parse(File.ReadAllText(Output))!["cells"]!.AsArray();
        Assert.Equal(3, rows[0]!["delta"]!.GetValue<int>());
        Assert.True(rows[0]!["outlier"]!.GetValue<bool>());
        Assert.False(rows[1]!["outlier"]!.GetValue<bool>());
        Assert.Equal(1, rows[2]!["support"]!.GetValue<int>());
        Assert.Null(rows[2]!["outlier"]);
        Assert.Null(rows[3]!["height"]);
        Assert.Null(rows[3]!["outlier"]);
        Assert.Equal(-4, rows[5]!["delta"]!.GetValue<int>());
        Assert.Throws<IOException>(() => ReferenceStackReport.Freeze(Plan, Reference));
        Assert.Equal(pin, Pin);
    }

    [Theory]
    [InlineData("specimen")]
    [InlineData("content")]
    [InlineData("registration")]
    [InlineData("reference")]
    [InlineData("policy")]
    public void ChangedInputOrTrainingLeakProducesNoTestReport(string reason)
    {
        Prepare();
        var probe = JsonNode.Parse(File.ReadAllText(Test))!;
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        switch (reason)
        {
            case "specimen": probe["specimen"] = "A"; break;
            case "content": probe["sha256"] = plan["tuning"]![0]!["sha256"]!.DeepClone(); probe["file"] = "a.c3d"; break;
            case "registration": probe["grid"]!["registrationId"] = "other"; break;
            case "reference": File.AppendAllText(Reference, " "); break;
            case "policy": plan["absoluteFloor"] = 10; File.WriteAllText(Plan, plan.ToJsonString()); break;
        }
        File.WriteAllText(Test, probe.ToJsonString());
        Assert.Throws<InvalidDataException>(() => ReferenceStackReport.Compare(Plan, Reference, Pin, Test, Output));
        Assert.False(File.Exists(Output));
    }
}
