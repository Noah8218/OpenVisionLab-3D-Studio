using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class GridIndexReportTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(GridIndexReportTests));
    private string Plan => Path.Combine(root, "plan.json");
    private string Recipe => Path.Combine(root, "recipe.json");
    private string Observations => Path.Combine(root, "observations.json");
    private string Source => Path.Combine(root, "source.C3D");
    private string Csv => Path.Combine(root, "positions.csv");
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void RotatedGridUsesStableIdsAndKeepsAmbiguousCandidatesUnassigned()
    {
        Fixture();
        var files = new[] { Plan, Recipe, Source, Observations };
        var hashes = files.Select(Hash).ToArray();
        Write();
        var rows = File.ReadAllLines(Csv).Skip(1).Select(line => line.Split(',')).ToArray();
        Assert.Equal(9, rows.Length);
        Assert.All(rows, row => Assert.Equal(17, row.Length));
        Assert.Equal(["Matched", "A", "0", "0", "4.5", "18.5", "obsA", "5.5", "18.5", "1", "0", "1", "px"], rows[0][..13]);
        Assert.Equal(hashes, rows[0][13..]);
        Assert.Equal(["Omitted", "B"], rows[1][..2]);
        Assert.Equal(["Missing", "C"], rows[2][..2]);
        Assert.Equal(["Ambiguous", "D"], rows[3][..2]);
        Assert.Equal(["Ambiguous", "D"], rows[4][..2]);
        Assert.Equal(["NoData", "E"], rows[5][..2]);
        Assert.Equal(["Matched", "F", "1", "2", "14.5", "4.5", "obsF"], rows[6][..7]);
        Assert.Equal("Extra", rows[7][0]);
        Assert.Equal("Extra", rows[8][0]);
        Assert.Equal(["half", "omitted"], rows[7..].Select(r => r[6]).Order().ToArray());
        Assert.Equal(6, rows.Select(r => r[6]).Where(id => id != "").Distinct().Count());
        var html = Path.Combine(root, "report.html");
        GridIndexReport.Write(Plan, Recipe, Observations, html);
        var page = File.ReadAllText(html);
        Assert.Contains("대응 2 · 누락 1 · 후보 중복 1 · 설계 공백 1 · 값 없음 1 · 여분 2", page);
        Assert.DoesNotContain(root, page);
        Assert.Throws<IOException>(Write);
        Assert.Equal(hashes, files.Select(Hash).ToArray());
    }

    [Fact]
    public void EmptyObservationSetKeepsNoDataAndDesignOmissionsDistinct()
    {
        Fixture();
        var data = JsonNode.Parse(File.ReadAllText(Observations))!;
        data["points"] = new JsonArray();
        SavePoints(data);
        Write();
        var states = File.ReadLines(Csv).Skip(1).Select(line => line.Split(',')[0]).ToArray();
        Assert.Equal(["Missing", "Omitted", "Missing", "Missing", "NoData", "Missing"], states);
    }

    [Fact]
    public void RejectsBadIdentityContradictoryCoverageUnsafeIdsAndHalfPitchThenRecovers()
    {
        Fixture();
        var plan = File.ReadAllText(Plan);
        var data = File.ReadAllText(Observations);
        void Reject(Action<JsonNode> edit, bool observation = false)
        {
            var copy = JsonNode.Parse(observation ? data : plan)!;
            edit(copy);
            if (observation) SavePoints(copy);
            else File.WriteAllText(Plan, copy.ToJsonString());
            Assert.Throws<InvalidDataException>(Write);
            Assert.False(File.Exists(Csv));
            File.WriteAllText(Plan, plan);
            File.WriteAllText(Observations, data);
        }
        foreach (var key in new[] { "recipeSha256", "sourceSha256", "observationsSha256", "frameId", "coordinateConvention" })
            Reject(p => p[key] = "foreign");
        Reject(p => p["radius"] = 3.5);
        Reject(p => p["originY"] = 2);
        Reject(p => p["sites"]![0]!["id"] = "a");
        Reject(p => p["sites"]![0]!["id"] = "=1+1");
        Reject(p => p["sites"]![0]!["column"] = 1);
        Reject(p => p["sites"]!.AsArray().RemoveAt(0));
        Reject(p => p["noDataIds"]![0] = "B");
        Reject(p => p["noDataIds"]![0] = "D");
        Reject(p => p["points"]![0]!["id"] = "@SUM()", true);
        Reject(p => p["points"]![0]!["id"] = "obsa", true);
        Reject(p => p["points"]![0]!["x"] = 25, true);
        Reject(p => p["sourceSha256"] = new string('C', 64), true);
        var bytes = File.ReadAllBytes(Source);
        var changed = bytes.ToArray();
        changed[^1] ^= 1;
        File.WriteAllBytes(Source, changed);
        Assert.Throws<InvalidDataException>(Write);
        File.WriteAllBytes(Source, bytes);
        Write();
        Assert.True(File.Exists(Csv));
    }

    [Fact]
    public void ConnectedRegionsRequireVerifiedRootAndExactCenterCoordinates()
    {
        Fixture();
        var source = ToolRecipeDocumentStore.Load(Recipe, out _).Source;
        void Region(double origin, string rootHash)
        {
            var region = new C3DConnectedRegionArtifactRegion(0, 18, 4, [new(18, 4)], 18, 4, 18, 4,
                new(1, 1, 4 + origin, 18 + origin, false, 0, new(18, 4, 18, 4, 4, 18, 5, 19)));
            var artifact = C3DConnectedRegionArtifact.Create("regions", "test", "derived", new string('D', 64), rootHash,
                new string('E', 64), source.Unit, source.FrameId, 24, 24, C3DConnectedRegionArtifact.FourConnectivity,
                origin, origin, 1, 1, "px2", [region]);
            C3DConnectedRegionArtifactStore.Save(Observations, artifact);
            BindObservations("connected-regions");
        }
        Region(0.5, new string('F', 64));
        Assert.Throws<InvalidDataException>(Write);
        Region(0, source.ContentSha256!);
        Assert.Throws<InvalidDataException>(Write);
        Region(0.5, source.ContentSha256!);
        var artifact = File.ReadAllText(Observations);
        var changed = JsonNode.Parse(artifact)!;
        changed["regions"]![0]!["metrics"]!["centerX"] = 7;
        File.WriteAllText(Observations, changed.ToJsonString());
        BindObservations("connected-regions");
        Assert.Throws<InvalidDataException>(Write);
        File.WriteAllText(Observations, artifact);
        BindObservations("connected-regions");
        Write();
        Assert.Contains("Matched,A,0,0,4.5,18.5,region-0,4.5,18.5,0,0,0,px", File.ReadAllText(Csv));
    }

    private void Write() => GridIndexReport.Write(Plan, Recipe, Observations, Csv);
    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private void SavePoints(JsonNode points)
    {
        File.WriteAllText(Observations, points.ToJsonString());
        BindObservations("points");
    }

    private void BindObservations(string kind)
    {
        var plan = JsonNode.Parse(File.ReadAllText(Plan))!;
        plan["observationKind"] = kind;
        plan["observationsSha256"] = Hash(Observations);
        File.WriteAllText(Plan, plan.ToJsonString());
    }

    private void Fixture()
    {
        var snapshot = C3DHeightFieldSnapshot.CreateForVerification("source", 24, 24, Enumerable.Repeat(10d, 576).ToArray());
        snapshot.SaveC3D(Source);
        var source = new ToolRecipeSource(snapshot.EntityId, "test", "C3D", snapshot.Unit, snapshot.FrameId,
            "source.C3D", snapshot.ByteLength, snapshot.ContentSha256, 24, 24);
        var roi = new ToolRecipeSelection("roi", "test", ToolRecipeSelectionKinds.GridRectangle, source.Id,
            source.FrameId, new("C3D", snapshot.ContentSha256, 24, 24), new(0, 0, 24, 24), null, null);
        var step = new ToolRecipeStep("step", "warpage", "test", 2, [source.Id, roi.Id], "output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "test", source, [], [step], [roi]));
        var sourceSha256 = snapshot.ContentSha256;
        var frameId = snapshot.FrameId;
        const string coordinateConvention = "pixel-edge";
        File.WriteAllText(Observations, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, sourceSha256, frameId, coordinateConvention,
            points = new[]
            {
                new { id = "obsF", x = 14.5, y = 4.5 }, new { id = "dupD", x = 14.5, y = 18.5 },
                new { id = "obsA", x = 5.5, y = 18.5 }, new { id = "half", x = 4.5, y = 15d },
                new { id = "omitted", x = 4.5, y = 11.5 }, new { id = "obsD", x = 14.5, y = 17.5 }
            }
        }));
        File.WriteAllText(Plan, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(Recipe), sourceSha256, frameId,
            observationsSha256 = Hash(Observations), observationKind = "points", coordinateConvention,
            rows = 2, columns = 3, originX = 4.5, originY = 18.5, pitchX = 7, pitchY = 10, angleDegrees = 90, radius = 1,
            sites = "ABCDEF".Select((id, i) => new { id = id.ToString(), row = i / 3, column = i % 3, omitted = id == 'B' }).Reverse(),
            noDataIds = new[] { "E" }
        }));
    }
}
