using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class DefectMapReportTests : IDisposable
{
    private readonly string _root = ReportingTestRoot.Create(nameof(DefectMapReportTests));
    private string Layout => Path.Combine(_root, "layout.json");
    private string Record => Path.Combine(_root, "record.json");
    private string Recipe => Path.Combine(_root, "recipe.json");
    private string Report => Path.Combine(_root, "map.html");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void TemplatePinsOnlyRecordedIdentityAndRequiresExplicitOperatorChoices()
    {
        var completed = Fixture();
        Assert.Throws<InvalidDataException>(() => DefectMapReport.WriteTemplate("unknown", Record, Recipe, Layout));
        Assert.False(File.Exists(Layout));
        DefectMapReport.WriteTemplate("private-step", Record, Recipe, Layout);
        var original = File.ReadAllText(Layout);
        Assert.DoesNotContain("private", original);
        Assert.Throws<IOException>(() => DefectMapReport.WriteTemplate("private-step", Record, Recipe, Layout));
        Assert.Equal(original, File.ReadAllText(Layout));
        Assert.ThrowsAny<JsonException>(() => DefectMapReport.Write(Layout, Record, Recipe, Report));

        var draft = JsonNode.Parse(original)!;
        foreach (var name in new[] { "notch", "originCellId", "flipHorizontal" })
        {
            Assert.True(draft[name] is null || draft[name]!.ToString() == "");
            draft[name] = completed[name]!.DeepClone();
        }
        foreach (var cell in draft["cells"]!.AsArray())
        {
            var assigned = completed["cells"]!.AsArray().Single(s => JsonNode.DeepEquals(s!["cellId"], cell!["cellId"]));
            foreach (var name in new[] { "die", "pad", "band", "excluded", "partialDie" })
            {
                Assert.True(cell![name] is null || cell[name]!.ToString() == "");
                cell[name] = assigned![name]!.DeepClone();
            }
        }
        Assert.True(JsonNode.DeepEquals(completed, draft));
        var missingChoice = draft.DeepClone();
        missingChoice["cells"]![1]!["excluded"] = null;
        Assert.ThrowsAny<JsonException>(() => Export(missingChoice));
        var badMapping = draft.DeepClone();
        badMapping["cells"]![1]!["pad"] = "P1";
        Assert.Throws<InvalidDataException>(() => Export(badMapping));
        Assert.False(File.Exists(Report));
        Export(draft);
        Assert.Contains("원점 · 부분 NG", File.ReadAllText(Report));
    }

    [Theory]
    [InlineData("top", false, "1234")]
    [InlineData("none", true, "2143")]
    [InlineData("right", false, "2413")]
    [InlineData("right", true, "4231")]
    [InlineData("bottom", false, "4321")]
    [InlineData("left", false, "3142")]
    public void NativeRoisSurviveRotationAndFlip(string notch, bool flip, string order)
    {
        var layout = Fixture();
        layout["notch"] = notch;
        layout["flipHorizontal"] = flip;
        Export(layout);
        var html = File.ReadAllText(Report);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("<edge>", html);
        Assert.Contains("&lt;edge&gt;", html);
        Assert.Contains("원점 · 부분 NG", html);
        Assert.Contains("부분 OK · 부분 다이", html);
        Assert.Contains("<th>값 없음</th><th>제외</th>", html);
        Assert.Contains("<th>셀 판정</th><th>맵 표시</th>", html);
        Assert.Contains("<th>전체</th><td>—</td><td>2</td><td>1</td><td>2</td><td>1</td><td>1</td>", html);
        Assert.Contains("<th>반경 구간</th><td>inner</td><td>1</td><td>0</td>", html);
        Assert.Contains("<th>패드</th><td>P2</td><td>1</td><td>1</td>", html);
        Assert.Contains("<th>다이</th><td>D4</td><td>0</td><td>0</td><td>0</td><td>1</td>", html);

        string[] ids = ["r001.c001", "r001.c002", "r002.c001", "r002.c002"];
        string[] locations = ["X 0, Y 1", "X 2, Y 1", "X 0, Y 2", "X 2, Y 2"];
        var last = -1;
        foreach (var index in order.Select(c => c - '1'))
        {
            var id = ids[index];
            var position = html.IndexOf($"id=\"map-{id}\" href=\"#roi-{id}\"", StringComparison.Ordinal);
            Assert.True(position > last);
            last = position;
            var row = html.Split($"<tr id=\"roi-{id}\">")[1].Split("</tr>")[0];
            Assert.Contains($"href=\"#map-{id}\"", row);
            Assert.Contains(locations[index], row);
        }

        Assert.Throws<IOException>(() => Export(layout));
        Assert.Equal(html, File.ReadAllText(Report));
    }

    [Fact]
    public void RejectsStaleEvidenceAndAmbiguousSitesBeforeWritingAndRecovers()
    {
        var valid = Fixture();
        foreach (var field in new[] { "sourceSha256", "recipeSha256", "recordSha256", "notch", "originCellId" })
        {
            var changed = valid.DeepClone();
            changed[field] = "invalid";
            Assert.Throws<InvalidDataException>(() => Export(changed));
        }
        var duplicate = valid.DeepClone();
        duplicate["cells"]![0]!["cellId"] = "r001.c002";
        Assert.Throws<InvalidDataException>(() => Export(duplicate));
        var incomplete = valid.DeepClone();
        incomplete["cells"]!.AsArray().RemoveAt(3);
        Assert.Throws<InvalidDataException>(() => Export(incomplete));
        var swapped = valid.DeepClone();
        swapped["cells"]![0]!["die"] = "D3";
        Assert.Throws<InvalidDataException>(() => Export(swapped));
        Assert.False(File.Exists(Report));
        Export(valid);
        Assert.True(File.Exists(Report));
    }

    [Theory]
    [InlineData("roi")]
    [InlineData("decision")]
    [InlineData("frame")]
    [InlineData("grid-source")]
    [InlineData("wrong-recipe")]
    [InlineData("validation")]
    public void RebindingToEditedRecordDoesNotBypassEvidenceChecks(string change)
    {
        var layout = Fixture();
        var run = JsonNode.Parse(File.ReadAllText(Record))!;
        var grid = run["Steps"]![0]!["CompletenessGrid"]!;
        switch (change)
        {
            case "roi":
                grid["Cells"]![0]!["Region"]!["Column"] = 1;
                grid["CellOverlays"]![0]!["Region"]!["Column"] = 1;
                break;
            case "decision": grid["Cells"]![1]!["Decision"] = "Pass"; break;
            case "frame": grid["FrameId"] = "other"; break;
            case "grid-source": grid["InputContentSha256"] = new string('B', 64); break;
            case "wrong-recipe": run["Recipe"]!["Sha256"] = new string('C', 64); break;
            case "validation": run["WorkflowKind"] = "Validation"; break;
        }

        File.WriteAllText(Record, run.ToJsonString());
        layout["recordSha256"] = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Record)));
        Assert.Throws<InvalidDataException>(() => Export(layout));
        Assert.False(File.Exists(Report));
    }

    private void Export(JsonNode layout)
    {
        File.WriteAllText(Layout, layout.ToJsonString());
        DefectMapReport.Write(Layout, Record, Recipe, Report);
    }

    private JsonNode Fixture()
    {
        double[] values = [10, 10, 10, 10, 12, 12, 18, double.NaN, 11, 11, double.NaN, double.NaN];
        var source = C3DHeightFieldSnapshot.CreateForVerification("private-source", 4, 3, values);
        var sourcePath = Path.Combine(_root, "private.c3d");
        source.SaveC3D(sourcePath);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, 4, 3);
        ToolRecipeSelection Selection(string id, ToolRecipeGridRectangle roi) =>
            new(id, id, ToolRecipeSelectionKinds.GridRectangle, source.EntityId, source.FrameId, binding, roi, null, null);
        var reference = Selection("reference", new(0, 0, 1, 4));
        var inspection = Selection("inspect", new(1, 0, 2, 4));
        var profile = new C3DCompletenessGridProfile(2, 2, 2, 1, 2, 1, C3DCompletenessCellShape.GridRectangle);
        var policy = new C3DCompletenessPresencePolicy(0.5, -3, 3);
        var definition = new ToolRecipeStep("private-step", "completeness-grid", "Completeness Grid", 3,
            [source.EntityId, reference.Id, inspection.Id], "private-output",
            [.. profile.ToRecipeParameters(), .. policy.ToRecipeParameters()], new(reference.Id, inspection.Id));
        var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
            new(source.EntityId, "private", "C3D", source.Unit, source.FrameId, sourcePath, source.ByteLength, source.ContentSha256, 4, 3),
            [], [definition], [reference, inspection]);
        ToolRecipeDocumentStore.Save(Recipe, recipe, out var recipeHash);
        var grid = C3DCompletenessGridRule.Evaluate(new(definition.OutputEntityId, source.EntityId, source.EntityId,
            source.ContentSha256, source.Unit, source.FrameId, 4, 3, values, reference, inspection, profile, policy)).Output!;
        var step = new InspectionRunStepResult(0, definition.Id, definition.ToolId, definition.ToolName, definition.InputEntityIds,
            definition.OutputEntityId, grid.AggregateStatus, "private", 0, [], []) { CompletenessGrid = grid, OutputContentSha256 = grid.ContentSha256 };
        InspectionRunRecordJson.Write(Record, new(InspectionRunRecord.CurrentSchemaVersion, "private-run", DateTimeOffset.UnixEpoch,
            new("tool-recipe", recipe.SchemaVersion, "private", recipeHash),
            new(source.EntityId, sourcePath, source.ContentSha256, source.ByteLength, source.Unit) { FrameId = source.FrameId },
            "private", step.Status, "private", 0, [], [], "private", new("private", null, null, null, null, null))
        { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = [step] });
        File.Delete(sourcePath);
        return JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1, recordSha256 = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Record))),
            recipeSha256 = recipeHash, sourceSha256 = source.ContentSha256, recipeIndex = 0,
            notch = "top", originCellId = "r001.c002", flipHorizontal = false,
            cells = new[]
            {
                new { cellId = "r001.c001", die = "D1", pad = "P1", band = "inner", excluded = true, partialDie = false },
                new { cellId = "r001.c002", die = "D1", pad = "P2", band = "<edge>", excluded = false, partialDie = false },
                new { cellId = "r002.c001", die = "D3", pad = "P1", band = "inner", excluded = false, partialDie = true },
                new { cellId = "r002.c002", die = "D4", pad = "P2", band = "<edge>", excluded = false, partialDie = false }
            }
        })!;
    }
}
