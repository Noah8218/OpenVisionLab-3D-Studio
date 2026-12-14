using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class MeshCoverageReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(MeshCoverageReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Nominal => Path.Combine(root, "nominal.stl");
    private string Actual => Path.Combine(root, "actual.stl");
    private string Output => Path.Combine(root, "report.json");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    private static void Square(string path, bool twoWalls, float storedNormal)
    {
        using var writer = new BinaryWriter(File.Create(path));
        writer.Write(new byte[80]);
        writer.Write(twoWalls ? 4 : 2);
        foreach (float z in twoWalls ? new[] { 0f, 5f } : new[] { 0f })
        {
            foreach (var vertices in new[] { new[] { 0f,0,z, 6,0,z, 6,6,z }, new[] { 0f,0,z, 6,6,z, 0,6,z } })
            {
                writer.Write(0f);
                writer.Write(0f);
                writer.Write(storedNormal);
                foreach (var value in vertices) writer.Write(value);
                writer.Write((ushort)0);
            }
        }
    }

    private void Prepare(bool nominalDouble, bool actualDouble, float normal = 1)
    {
        Square(Nominal, nominalDouble, 1);
        Square(Actual, actualDouble, normal);
        static object Bind(string path, string role) => new
        {
            role, sha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))),
            byteLength = new FileInfo(path).Length, frameId = "registered", unit = "mm"
        };
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, registrationId = "known", nominal = Bind(Nominal, "Nominal"), actual = Bind(Actual, "Actual"),
            maximumDistance = 0.5, maximumNormalAngleDegrees = 10, minimumBoundaryClearance = 0,
            minimumCoverageRatio = 0.9, unitLengthTolerance = 0.001, minimumAlignmentCosine = 0.99
        }));
    }

    private void Write() => MeshCoverageReport.Write(Plan, Nominal, Actual, Output);

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void SecondWallAppearsOnlyInItsOwnDirection(bool nominal, bool actual)
    {
        Prepare(nominal, actual);
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.Equal(nominal ? 36 : 0, report["missingArea"]!.GetValue<double>(), 10);
        Assert.Equal(actual ? 36 : 0, report["extraArea"]!.GetValue<double>(), 10);
        Assert.False(report["meetsMinimumCoverage"]!.GetValue<bool>());
        Assert.Throws<IOException>(Write);
    }

    [Fact]
    public void ReversedStoredNormalWithholdsSignedDistances()
    {
        Prepare(false, false, -1);
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Output))!;
        Assert.False(report["normalsAgree"]!.GetValue<bool>());
        Assert.All(report["actualToNominal"]!["probes"]!.AsArray(), p => Assert.Null(p!["signedDistance"]));
    }

    [Fact]
    public void MatchingLengthsCannotSubstituteForBoundGeometry()
    {
        Prepare(false, false);
        Square(Actual, false, -1);
        Assert.Throws<InvalidDataException>(Write);
        Assert.False(File.Exists(Output));
    }
}
