using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class RoundFeatureFitReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(RoundFeatureFitReportTests));
    private string Points => Path.Combine(root, "points.json");
    private string Plan => Path.Combine(root, "plan.json");
    private string Output => Path.Combine(root, "result.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData("Circle")]
    [InlineData("Sphere")]
    public void PlanOrderAndOutOfPlaneResidualsArePreserved(string model)
    {
        Fixture(model);
        var before = (Hash(Points), Hash(Plan));
        Write();
        var data = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.Equal("Fitted", data["status"]!.GetValue<string>());
        Assert.Equal(before.Item1, data["sourceSha256"]!.GetValue<string>());
        Assert.Equal(before.Item2, data["planSha256"]!.GetValue<string>());
        var fit = data["measurement"]!;
        Assert.Equal(5d, fit["radius"]!.GetValue<double>(), 8);
        Assert.Equal(7d, fit["center"]!["x"]!.GetValue<double>(), 8);
        Assert.Equal(-11d, fit["center"]!["y"]!.GetValue<double>(), 8);
        Assert.Equal(5d, fit["center"]!["z"]!.GetValue<double>(), 8);
        var points = fit["points"]!.AsArray();
        Assert.Equal("p0", points[0]!["pointId"]!.GetValue<string>());
        var extra = Assert.Single(points, p => !p!["inlier"]!.GetValue<bool>())!;
        Assert.Equal("off", extra["pointId"]!.GetValue<string>());
        if (model == "Circle")
        {
            Assert.Equal(1d, extra["residual"]!.GetValue<double>(), 8);
            Assert.Equal(45d, fit["maximumGapDegrees"]!.GetValue<double>(), 8);
            Assert.NotNull(fit["planeNormal"]);
        }
        else
        {
            Assert.True(fit["containsCenter"]!.GetValue<bool>());
            Assert.Null(fit["planeNormal"]);
            Assert.Null(fit["maximumGapDegrees"]);
        }
        Assert.Throws<IOException>(Write);
        Assert.Equal(before, (Hash(Points), Hash(Plan)));
    }

    [Theory]
    [InlineData("Circle", "short")]
    [InlineData("Sphere", "plane")]
    [InlineData("Circle", "concentric")]
    public void WeakOrCompetingModelsLeaveNoMeasurement(string model, string kind)
    {
        Fixture(model, kind);
        Write();
        var data = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.Null(data["measurement"]);
        Assert.Equal(kind switch
        {
            "concentric" => "Ambiguous",
            "short" => "InsufficientCoverage",
            _ => "DegenerateGeometry"
        }, data["status"]!.GetValue<string>());
    }

    [Fact]
    public void RejectsMissingCoverageSettingsAndMismatchedPointIdentityThenRecovers()
    {
        Fixture("Circle");
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var invalid = JsonNode.Parse(original)!;
            edit(invalid);
            File.WriteAllText(Plan, invalid.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Output));
        }
        Reject(p => p["unit"] = "raw-height");
        Reject(p => p["sourceByteLength"] = 1);
        Reject(p => p["sourceSha256"] = new string('F', 64));
        Reject(p => p["pointIds"]![0] = "p1");
        Reject(p => p["pointIds"]![0] = "foreign");
        Reject(p => p["model"] = "Sphere");
        Reject(p => p["maximumResidual"] = 0);
        Reject(p => p["maximumGapDegrees"] = 180);
        Reject(p => p["maximumGapDegrees"] = null);
        var missing = JsonNode.Parse(original)!;
        missing.AsObject().Remove("maximumGapDegrees");
        File.WriteAllText(Plan, missing.ToJsonString());
        Assert.Throws<JsonException>(Write);
        File.WriteAllText(Plan, original);
        Write();
        Assert.True(File.Exists(Output));
    }

    private void Write() => RoundFeatureFitReport.Write(Plan, Points, Output);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void Fixture(string model, string? kind = null)
    {
        const string sourceEntityId = "synthetic-round", frameId = "cartesian", unit = "mm";
        var points = new List<(string Id, double X, double Y, double Z)>();
        for (var i = 0; i < 8; i++)
        {
            var angle = kind == "short" ? i * Math.PI / 90 : i * Math.PI / 4;
            points.Add(($"p{i}", 7 + 5 * Math.Cos(angle), -11 + 5 * Math.Sin(angle), 5));
            if (kind == "concentric")
                points.Add(($"q{i}", 7 + 7 * Math.Cos(angle), -11 + 7 * Math.Sin(angle), 5));
        }
        if (kind is null)
        {
            if (model == "Sphere")
            {
                points.Add(("north", 7, -11, 10));
                points.Add(("south", 7, -11, 0));
            }
            points.Add(("off", 12, -11, 6));
        }
        File.WriteAllText(Points, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId, frameId, unit, coordinateConvention = "XYZ-right-handed", origin = "synthetic",
            points = points.AsEnumerable().Reverse().Select(p => new { id = p.Id, x = p.X, y = p.Y, z = p.Z })
        }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256 = Hash(Points), sourceByteLength = new FileInfo(Points).Length,
            sourceEntityId, frameId, unit, pointIds = points.Select(p => p.Id), model,
            minimumInlierCount = 8, maximumResidual = .02, maximumConditionNumber = 10000,
            minimumModelSeparation = .1, maximumGapDegrees = model == "Circle" ? 90d : (double?)null
        }));
    }
}
