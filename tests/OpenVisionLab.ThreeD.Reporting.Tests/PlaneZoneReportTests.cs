using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class PlaneZoneReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(PlaneZoneReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Points => Path.Combine(root, "points.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData(1)]
    [InlineData(-7)]
    public void SignedDatumAndFreeWidthRemainSeparateAndSupportsUseTheOrderedPointIds(int normalY)
    {
        // Existing asymmetric example: projection on (40,-10,3) has extrema -20 and +40.
        Fixture([(0, 2, 0), (1, 0, 0), (2, 4, 0), (0, 3, 4), (2, 5.5, 5)], normalY);
        var report = Review();
        var zone = report["minimumZone"]!;
        var datum = report["parallelism"]!;
        Assert.Equal(60 / Math.Sqrt(1709), zone["width"]!.GetValue<double>(), 11);
        Assert.Equal(5.5, datum["range"]!.GetValue<double>(), 11);
        Assert.Equal(normalY > 0 ? 0 : -5.5, datum["minimum"]!.GetValue<double>(), 11);
        Assert.Equal(normalY > 0 ? 5.5 : 0, datum["maximum"]!.GetValue<double>(), 11);
        var single = normalY > 0 ? "upperPointIds" : "lowerPointIds";
        var face = normalY > 0 ? "lowerPointIds" : "upperPointIds";
        Assert.Equal("P0", Assert.Single(zone[single]!.AsArray())!.GetValue<string>());
        Assert.Equal(new[] { "P1", "P2", "P4" }, zone[face]!.AsArray().Select(id => id!.GetValue<string>()));
        double[] y = [2, 0, 4, 3, 5.5];
        for (int i = 0; i < y.Length; i++)
        {
            var deviation = datum["deviations"]![i]!;
            Assert.Equal($"P{i}", deviation["pointId"]!.GetValue<string>());
            Assert.Equal(normalY > 0 ? y[i] : -y[i], deviation["signedDistance"]!.GetValue<double>(), 10);
        }
    }

    [Fact]
    public void RegularTetrahedronRequiresOpposingEdgesRatherThanOnlyFaceNormals()
    {
        Fixture([(1, 1, 1), (1, -1, -1), (-1, 1, -1), (-1, -1, 1)]);
        var zone = Review()["minimumZone"]!;
        Assert.Equal(2, zone["width"]!.GetValue<double>(), 10);
        Assert.Equal(2, zone["lowerPointIds"]!.AsArray().Count);
        Assert.Equal(2, zone["upperPointIds"]!.AsArray().Count);
    }

    [Fact]
    public void ThreeNoncollinearSamplesHaveZeroMinimumWidthButCanDepartFromTheDatum()
    {
        Fixture([(0, 0, 0), (1, 1, 0), (1, 0, 1)]);
        var report = Review();
        Assert.Equal(0, report["minimumZone"]!["width"]!.GetValue<double>());
        Assert.Equal(1, report["parallelism"]!["range"]!.GetValue<double>());
    }

    [Fact]
    public void InvalidSelectionsDatumAndSourceIdentityLeaveNoOutputAndRetrySafely()
    {
        Fixture([(0, 0, 0), (1, 1, 0), (1, 0, 1)]);
        var original = File.ReadAllBytes(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var plan = JsonNode.Parse(original)!;
            edit(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }
        Reject(plan => plan["sourceSha256"] = new string('A', 64));
        Reject(plan => plan["frameId"] = "other");
        Reject(plan => plan["unit"] = "um");
        Reject(plan => plan["pointIds"]![1] = "P0");
        Reject(plan => plan["pointIds"]![0] = "unknown");
        Reject(plan => plan["pointIds"]!.AsArray().RemoveAt(0));
        Reject(plan => plan["datumNormal"]!["y"] = 0);
        Reject(plan => plan["datumId"] = "");
        File.WriteAllBytes(Plan, original);
        Write();
        var before = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(before, Hash(Report));
    }

    [Fact]
    public void CollinearOrOversizedSetsAreNeverSilentlyReduced()
    {
        Fixture([(0, 0, 0), (1, 2, 3), (2, 4, 6)]);
        Assert.Throws<InvalidDataException>(Write);
        Fixture(Enumerable.Range(0, 33).Select(i => ((double)i, (double)(i % 3), (double)(i % 5))).ToArray());
        Assert.Throws<InvalidDataException>(Write);
        Assert.False(File.Exists(Report));
    }

    [Theory]
    [InlineData(1, 0)]
    [InlineData(1, 1)]
    [InlineData(-1, 1)]
    public void TiltedContactsPreserveAllTiedIdsAndReverseWithDatum(int sign, int lift)
    {
        Fixture([(0, 0, 0), (4, 3, 0), (0, 0, 2), (4, 3 + lift, 2)]);
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        plan["datumNormal"] = JsonSerializer.SerializeToNode(new { x = -3 * sign, y = 4 * sign, z = 0 });
        File.WriteAllText(Plan, plan.ToJsonString());
        var datum = Review()["parallelism"]!;
        var high = datum[sign > 0 ? "maximumPointIds" : "minimumPointIds"]!.AsArray();
        var low = datum[sign > 0 ? "minimumPointIds" : "maximumPointIds"]!.AsArray();
        Assert.Equal(0.8 * lift, datum["range"]!.GetValue<double>(), 12);
        Assert.Equal(lift == 0 ? 4 : 1, high.Count);
        Assert.Equal("P3", high.Last()!.GetValue<string>());
        Assert.Equal(lift == 0 ? 4 : 3, low.Count);
    }

    [Fact]
    public void MissingCornerCannotChangeTheDeclaredContactSet()
    {
        Fixture([(0, 0, 0), (4, 3, 0), (0, 0, 2)]);
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        plan["pointIds"]!.AsArray().Add("missing-corner");
        File.WriteAllText(Plan, plan.ToJsonString());
        Assert.Throws<InvalidDataException>(Write);
        Assert.False(File.Exists(Report));
    }

    private void Write() => PlaneZoneReport.Write(Plan, Points, Report);

    private JsonNode Review()
    {
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal(Hash(Points), report["sourceSha256"]!.GetValue<string>());
        Assert.Equal(Hash(Plan), report["planSha256"]!.GetValue<string>());
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        Assert.Equal("synthetic", report["origin"]!.GetValue<string>());
        Assert.Equal("mm", report["unit"]!.GetValue<string>());
        return report;
    }

    private void Fixture((double X, double Y, double Z)[] coordinates, int normalY = 1)
    {
        var points = coordinates.Select((p, i) => new { id = $"P{i}", x = p.X, y = p.Y, z = p.Z }).ToArray();
        File.WriteAllText(Points, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId = "sample", frameId = "frame", unit = "mm",
            coordinateConvention = "XYZ-right-handed", origin = "synthetic", points = points.Reverse()
        }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceEntityId = "sample", frameId = "frame", unit = "mm",
            sourceByteLength = new FileInfo(Points).Length, sourceSha256 = Hash(Points), pointIds = points.Select(p => p.id),
            datumId = "base", datumPoint = new { x = 0, y = 0, z = 0 }, datumNormal = new { x = 0, y = normalY, z = 0 }
        }));
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
