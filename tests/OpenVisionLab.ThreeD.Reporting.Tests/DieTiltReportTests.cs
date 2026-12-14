using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class DieTiltReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(DieTiltReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Points => Path.Combine(root, "points.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData(false, 1, false)]
    [InlineData(true, 1, false)]
    [InlineData(false, -1, false)]
    [InlineData(true, 1, true)]
    public void BoardFrameRetainsSignedPlanePredictionsWithoutPoolingDieWarp(bool rotate, int sign, bool bowed)
    {
        Fixture(rotate, sign, bowed);
        var source = File.ReadAllBytes(Points);
        var hash = Convert.ToHexString(SHA256.HashData(source));
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal(hash, report["sourceSha256"]!.GetValue<string>());
        Assert.Equal("synthetic", report["origin"]!.GetValue<string>());
        Assert.Equal("mm", report["unit"]!.GetValue<string>());
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        Assert.Equal("Calculated", report["status"]!.GetValue<string>());
        Assert.Equal(0.125 * sign, report["slopeU"]!.GetValue<double>(), 10);
        Assert.Equal(-0.0625 * sign, report["slopeV"]!.GetValue<double>(), 10);
        Assert.Equal(7.125016348901798 * sign, report["tiltUDegrees"]!.GetValue<double>(), 10);
        Assert.Equal(-3.576334374997351 * sign, report["tiltVDegrees"]!.GetValue<double>(), 10);
        Assert.Equal(1, report["centerHeight"]!.GetValue<double>(), 10);
        var corners = report["corners"]!.AsArray();
        Assert.Equal(new[] { "U-V-", "U+V-", "U+V+", "U-V+" }, corners.Select(c => c!["position"]!.GetValue<string>()));
        double[] heights = sign == 1 ? [0.8125, 1.3125, 1.1875, 0.6875] : [1.1875, 0.6875, 0.8125, 1.3125];
        for (var i = 0; i < heights.Length; i++)
            Assert.Equal(heights[i], corners[i]!["signedHeight"]!.GetValue<double>(), 10);
        var die = report["die"]!;
        Assert.Equal(0, report["board"]!["peakToValley"]!.GetValue<double>(), 10);
        Assert.Equal(bowed ? 5d / 64 : 0, die["peakToValley"]!.GetValue<double>(), 10);
        Assert.Equal(bowed ? Math.Sqrt(20) / 192 : 0, die["rms"]!.GetValue<double>(), 10);
        var residuals = die["residuals"]!.AsArray();
        Assert.Equal("D4", residuals[4]!["pointId"]!.GetValue<string>());
        Assert.Equal(bowed ? 4d / 64 : 0, residuals[4]!["signedResidual"]!.GetValue<double>(), 10);
        Assert.Equal(bowed ? -1d / 64 : 0, residuals[8]!["signedResidual"]!.GetValue<double>(), 10);
        Assert.Equal(source, File.ReadAllBytes(Points));
    }

    [Fact]
    public void RejectsStalePointsAndInvalidDatumOrRoleAssignmentsBeforeRecovery()
    {
        Fixture();
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> change)
        {
            var plan = JsonNode.Parse(original)!;
            change(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }

        Reject(p => p["sourceSha256"] = new string('F', 64));
        Reject(p => p["sourceByteLength"] = 1);
        Reject(p => p["frameId"] = "other");
        Reject(p => p["unit"] = "um");
        Reject(p => p["sourceEntityId"] = "other");
        Reject(p => p["datumXId"] = "O");
        Reject(p => p["datumYId"] = "D2");
        Reject(p => p["boardPointIds"]![3] = "D0");
        Reject(p => p["diePointIds"]![0] = "D1");
        Reject(p => p["diePointIds"]![0] = "missing");
        Reject(p => p["halfHeight"] = 0);
        File.WriteAllText(Plan, original);
        File.AppendAllText(Points, " ");
        Assert.Throws<InvalidDataException>(Write);
        Fixture();
        Write();
        var prior = File.ReadAllBytes(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(prior, File.ReadAllBytes(Report));
    }

    [Fact]
    public void MissingZeroCoordinateOrUnqualifiedUnitsCannotBeInvented()
    {
        Fixture();
        var data = JsonNode.Parse(File.ReadAllText(Points))!;
        var origin = data["points"]!.AsArray().Single(p => p!["id"]!.GetValue<string>() == "O")!;
        Assert.True(origin.AsObject().Remove("z"));
        File.WriteAllText(Points, data.ToJsonString());
        SavePlan("mm");
        Assert.Throws<JsonException>(Write);
        Fixture(unit: "raw-height");
        Assert.Throws<InvalidDataException>(Write);
        Assert.False(File.Exists(Report));
    }

    private void Write() => DieTiltReport.Write(Plan, Points, Report);

    private void Fixture(bool rotate = false, int sign = 1, bool bowed = false, string unit = "mm")
    {
        var points = new List<object>();
        void Add(string id, double x, double y, double z)
        {
            // A cyclic permutation rotates the common board normal onto global X.
            if (rotate) (x, y, z) = (z + 3, x - 7, y + 22);
            points.Add(new { id, x, y, z });
        }

        Add("O", -4, -2, 0);
        Add("U", 4, -2, 0);
        Add("V", -4, 2, 0);
        Add("B", 4, 2, 0);
        for (var i = 0; i < 9; i++)
        {
            var x = 2 * (i % 3 - 1);
            var y = i / 3 - 1;
            var warp = i switch { 4 => 4, 0 or 2 or 6 or 8 => -1, _ => 0 };
            Add($"D{i}", x, y, 1 + sign * (x / 8d - y / 16d) + (bowed ? warp / 64d : 0));
        }
        File.WriteAllText(Points, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId = "sample", frameId = "frame", unit,
            coordinateConvention = "XYZ-right-handed", origin = "synthetic", points = points.AsEnumerable().Reverse()
        }));
        SavePlan(unit);
    }

    private void SavePlan(string unit)
    {
        var data = File.ReadAllBytes(Points);
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId = "sample", frameId = "frame", unit, sourceByteLength = data.Length,
            sourceSha256 = Convert.ToHexString(SHA256.HashData(data)),
            boardPointIds = new[] { "O", "U", "V", "B" }, diePointIds = Enumerable.Range(0, 9).Select(i => $"D{i}"),
            datumOriginId = "O", datumXId = "U", datumYId = "V", centerU = 4, centerV = 2, halfWidth = 2, halfHeight = 1
        }));
    }
}
