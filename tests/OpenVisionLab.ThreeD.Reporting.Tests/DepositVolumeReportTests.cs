using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class DepositVolumeReportTests : IDisposable
{
    private const int Size = 13;
    private readonly string root = ReportingTestRoot.Create(nameof(DepositVolumeReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Sidecar => Path.Combine(root, "map.sdelta.json");
    private string Report => Path.Combine(root, "report.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void CancellationDoesNotHidePositiveAndNegativeMaterialOrDetachedContamination()
    {
        var z = new double[Size * Size];
        z[6 * Size + 8] = 4;
        z[6 * Size + 6] = -4;
        z[6 * Size + 9] = 8;
        z[10 * Size + 10] = 2;
        z[7 * Size + 9] = 0.25;
        z[2 * Size + 2] = -2;
        Fixture(z);
        var result = Review();
        var pad = result["inside"]!;
        Assert.Equal(0, Value(pad, "netVolume"));
        Assert.Equal(3, Value(pad["positive"]!, "signedVolume"));
        Assert.Equal(-3, Value(pad["negative"]!, "signedVolume"));
        Assert.Equal(0.75, Value(pad["positive"]!, "area"));
        Assert.Equal(1, Value(pad["positive"]!, "offsetX"));
        Assert.Equal(-1.5, Value(result["outside"]!["negative"]!, "signedVolume"));
        Assert.Equal(7.6875, Value(result["outside"]!["positive"]!, "signedVolume"));
        Assert.Equal(6, Value(result["overflow"]!, "signedVolume"));
        Assert.Equal(1.5, Value(result["contamination"]!, "signedVolume"));
        Assert.False(result["overflowWithinLimit"]!.GetValue<bool>());
    }

    [Fact]
    public void ASteppedFrustumUsesPixelAreaOnlyOnceAndKeepsTheCenter()
    {
        var z = new double[Size * Size];
        for (var y = 4; y <= 8; y++)
        for (var x = 4; x <= 8; x++)
            z[y * Size + x] = x is > 4 and < 8 && y is > 4 and < 8 ? 3 : 1;
        Fixture(z);
        var result = Review();
        var deposit = result["inside"]!["positive"]!;
        Assert.Equal(32.25, Value(deposit, "signedVolume")); // 9 × 3 + 16 × 1 sample heights over 0.75 per pixel.
        Assert.Equal(18.75, Value(deposit, "area"));
        Assert.Equal(0, Value(deposit, "offsetDistance"), 10);
        Assert.Null(result["inside"]!["negative"]!["centroidX"]);
        Assert.True(result["overflowWithinLimit"]!.GetValue<bool>());
    }

    [Fact]
    public void CentroidIsWeightedByHeightAndAnIsolatedDepositDoesNotCountAsSpill()
    {
        var z = new double[Size * Size];
        z[5 * Size + 5] = 1;
        z[5 * Size + 7] = 3;
        z[7 * Size + 6] = 4;
        z[9 * Size + 9] = 2;
        Fixture(z);
        var result = Review();
        var deposit = result["inside"]!["positive"]!;
        Assert.Equal(6.75, Value(deposit, "centroidX"));
        Assert.Equal(6.5, Value(deposit, "centroidY"));
        Assert.Equal(0.125, Value(deposit, "offsetX"));
        Assert.Equal(0, Value(result["overflow"]!, "signedVolume"));
        Assert.Equal(1.5, Value(result["contamination"]!, "signedVolume"));
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("clipped")]
    [InlineData("unconfigured")]
    public void IncompleteEvidenceOrNoLimitKeepsObservedMaterialWithoutAnOverflowVerdict(string state)
    {
        var z = new double[Size * Size];
        z[6 * Size + 8] = 4;
        z[6 * Size + 9] = 8;
        if (state == "clipped")
            for (var x = 10; x < Size; x++) z[6 * Size + x] = 2;
        if (state == "missing") z[6 * Size + 6] = double.NaN;
        Fixture(z, state == "unconfigured" ? null : 5);
        var result = Review();
        Assert.Equal(state != "missing", result["completeCoverage"]!.GetValue<bool>());
        Assert.Equal(state == "clipped", result["touchesBorder"]!.GetValue<bool>());
        Assert.Equal(state == "missing" ? 0.75 : 0, Value(result["inside"]!, "missingArea"));
        Assert.Equal(3, Value(result["inside"]!["positive"]!, "signedVolume"));
        Assert.Null(result["overflowWithinLimit"]);
    }

    [Fact]
    public void StaleSidecarAndInvalidMaskCannotCreateAnOutputAndRecoveryDoesNotOverwrite()
    {
        Fixture(new double[Size * Size]);
        var original = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> change)
        {
            var plan = JsonNode.Parse(original)!;
            change(plan);
            File.WriteAllText(Plan, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Report));
        }

        Reject(p => p["binding"]!["frameId"] = "other");
        Reject(p => p["binding"]!["backgroundContentSha256"] = new string('A', 64));
        Reject(p => p["pitchX"] = 0);
        Reject(p => p["padCells"]!.AsArray().Add(p["padCells"]![0]!.DeepClone()));
        Reject(p => p["padCells"]![0]!["row"] = 0);
        Reject(p => p["designCenterX"] = 1);
        Reject(p => p["maximumOverflowVolume"] = -1);
        File.WriteAllText(Plan, original);
        var bytes = File.ReadAllBytes(Sidecar);
        File.AppendAllText(Sidecar, " ");
        Assert.Throws<InvalidDataException>(Write);
        File.WriteAllBytes(Sidecar, bytes);
        Write();
        var prior = Hash(Report);
        Assert.Throws<IOException>(Write);
        Assert.Equal(prior, Hash(Report));
        Assert.Equal(bytes, File.ReadAllBytes(Sidecar));
    }

    private void Write() => DepositVolumeReport.Write(Plan, Sidecar, Report);

    private JsonNode Review()
    {
        Write();
        var report = JsonNode.Parse(File.ReadAllText(Report))!;
        Assert.Equal("mm²·raw-height", report["volumeUnit"]!.GetValue<string>());
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        Assert.Equal(Hash(Sidecar), report["sidecarSha256"]!.GetValue<string>());
        return report;
    }

    private void Fixture(double[] values, double? maximumOverflowVolume = 5)
    {
        var current = new string('A', 64);
        var background = new string('B', 64);
        var finite = values.Count(double.IsFinite);
        var bytes = 8 + 4 * values.Length;
        var map = C3DSignedHeightDeltaArtifact.Create("delta", "output", "current", current, current, bytes,
            "background", background, background, bytes, "raw-height", "grid", Size, Size, 0, 0, values,
            finite, values.Length, finite, values.Length - finite, values.Count(z => z == 0), values.Count(z => z > 0),
            values.Count(z => z < 0), "synthetic");
        C3DSignedHeightDeltaArtifactStore.Save(Sidecar, map);
        var binding = new ToolRecipeSignedDeltaSidecarReference("map.sdelta.json", map.StepId, map.OutputEntityId,
            map.ContentSha256, map.OutputContentSha256, map.CurrentSourceEntityId, current, current, map.BackgroundEntityId,
            background, background, Size, Size, 0, 0, map.Unit, map.FrameId);
        var cells = from row in Enumerable.Range(4, 5) from column in Enumerable.Range(4, 5) select new { row, column };
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, binding, sidecarSha256 = Hash(Sidecar), planarUnit = "mm", pitchX = 0.5, pitchY = 1.5,
            window = new { row = 0, column = 0, rowCount = Size, columnCount = Size },
            padCells = cells, designCenterX = 6.5, designCenterY = 6.5, detectionHeight = 1, maximumOverflowVolume
        }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase }));
    }

    private static double Value(JsonNode item, string name) => item[name]!.GetValue<double>();
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
