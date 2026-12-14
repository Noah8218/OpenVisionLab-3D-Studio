using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class GroupedMetricPlanTests : IDisposable
{
    private readonly string _root = ReportingTestRoot.Create(nameof(GroupedMetricPlanTests));
    private string Recipe => Path.Combine(_root, "private-recipe.json");
    private string First => Path.Combine(_root, "private-1.json");
    private string Second => Path.Combine(_root, "private-2.json");
    private string Plan => Path.Combine(_root, "plan.json");
    private string Report => Path.Combine(_root, "report.html");
    private string DerivedReport => Path.Combine(_root, "derived.json");

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void ValidZeroNegativeAndNgStayInTheirOwnRunWithoutReadingSourceOrRewritingInputs()
    {
        Fixture();
        var before = new[] { Recipe, First, Second }.Select(File.ReadAllText).ToArray();
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan);
        var plan = File.ReadAllText(Plan);
        Assert.Throws<IOException>(() => GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First, First], Report));
        Assert.False(File.Exists(Report));
        GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report);
        var html = File.ReadAllText(Report);
        var sections = html.Split("<section>");
        Assert.Equal(3, sections.Length);
        Assert.Contains("그룹별 두께 측정 결과 · 평균 두께", html);
        Assert.Contains("<th>측정 항목 판정</th><th>단계 판정</th>", html);
        Assert.Contains("최소 <strong>0</strong> · 최대 <strong>3</strong>", sections[1]);
        Assert.Contains("최소 <strong>-4</strong> · 최대 <strong>-1</strong>", sections[2]);
        Assert.Contains("<td>2</td><td>0</td><td><span class=\"ng\">NG</span>", sections[1]);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("pads", html);
        Assert.DoesNotContain("json", html);
        Assert.Throws<IOException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First], Report));
        Assert.Equal(html, File.ReadAllText(Report));
        Assert.Equal(plan, File.ReadAllText(Plan));
        Assert.Equal(before, new[] { Recipe, First, Second }.Select(File.ReadAllText).ToArray());
    }

    [Fact]
    public void OnlyRegisteredMeasurementsAndFixedReferencesAreAccepted()
    {
        Fixture();
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Create("pads", "Mean", Recipe, First, Plan));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Create("elsewhere", "thickness-mean", Recipe, First, Plan));
        Assert.False(File.Exists(Plan));
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan);
        var valid = File.ReadAllText(Plan);
        void Reject(Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(valid)!;
            edit(node);
            File.WriteAllText(Plan, node.ToJsonString());
            Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First], Report));
            Assert.False(File.Exists(Report));
        }
        Reject(n => n["formulaVersion"] = 2);
        Reject(n => n["groupId"] = "other");
        Reject(n => n["inputs"]![0]!["unit"] = "mm");
        Reject(n => n["inputs"]![0]!["toolId"] = "warpage");
        Reject(n => n["inputs"]![0]!["stepId"] = "private-step-1");
        Reject(n => n["inputs"]![1]!["id"] = "m1");
        Reject(n => n["inputs"]!.AsArray().RemoveAt(0));
        Reject(n => n["outputs"]![0]!["args"]![0] = "low");
        Reject(n => n["outputs"]![0]!["args"]![0] = "high");
        Reject(n => n["outputs"]![0]!["args"]!.AsArray().Add("m22"));
        foreach (var operation in new[] { "difference", "ratio", "sum", "min(a,b)", "file://private" })
            Reject(n => n["outputs"]![0]!["op"] = operation);
        foreach (var extra in new[] { "\"formulaVersion\":1,", "\"expression\":\"read()\", " })
        {
            File.WriteAllText(Plan, valid.Insert(1, extra));
            Assert.ThrowsAny<JsonException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First], Report));
        }
        Assert.False(File.Exists(Report));
    }

    [Fact]
    public void InvalidSecondRunBlocksPartialReportAndAValidRetryRecovers()
    {
        Fixture();
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan);
        var valid = File.ReadAllText(Second);
        void Reject(Action<JsonNode> edit)
        {
            var node = JsonNode.Parse(valid)!;
            edit(node);
            File.WriteAllText(Second, node.ToJsonString());
            Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report));
            Assert.False(File.Exists(Report));
        }
        Reject(r => r["Recipe"]!["Sha256"] = new string('D', 64));
        Reject(r => r["Source"]!["Sha256"] = new string('C', 64));
        Reject(r => r["WorkflowKind"] = "Validation");
        Reject(r => r["Steps"]!.AsArray().RemoveAt(1));
        Reject(r => r["Steps"]![0]!["Status"] = "Error");
        Reject(r => r["Steps"]![0]!["Status"] = "NotRun");
        Reject(r => r["Steps"]![0]!["SemanticFingerprint"] = new string('F', 64));
        Reject(r => r["Steps"]![0]!["AlgorithmEvidence"]!["SdkPackageVersion"] = "other");
        Reject(r => r["Steps"]![0]!["Metrics"]!.AsArray().Clear());
        Reject(r => r["Steps"]![0]!["Metrics"]!.AsArray().Add(r["Steps"]![0]!["Metrics"]![0]!.DeepClone()));
        Reject(r => r["Steps"]![0]!["Metrics"]![0]!["Unit"] = "µm");
        Reject(r => r["Steps"]![0]!["Metrics"]![0]!["Kind"] = "Count");
        Reject(r => r["Steps"]![0]!["Metrics"]![0]!["Value"] = "NaN");
        Reject(r => r["Steps"]![0]!["Metrics"]![0]!["Status"] = "NotRun");
        File.WriteAllText(Second, valid);
        GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report);
        Assert.True(File.Exists(Report));
    }

    [Fact]
    public void GroupDeviationUsesEachCenterAndKeepsTheOriginalDecisionsAndUpperLimit()
    {
        Fixture(deviation: true);
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan, 7);
        var before = new[] { Recipe, First, Second, Plan }.Select(File.ReadAllText).ToArray();
        var plan = JsonNode.Parse(before[^1])!;
        Assert.Equal(2, plan["formulaVersion"]!.GetValue<int>());
        Assert.Equal(7, plan["maximumSpread"]!.GetValue<double>());
        Assert.Equal("private-step-0", plan["inputs"]![0]!["stepId"]!.GetValue<string>());
        Assert.Equal(115, plan["inputs"]![1]!["limits"]!["lower"]!.GetValue<double>());
        GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report);
        var html = File.ReadAllText(Report);
        Assert.DoesNotContain("private", html);
        var sections = html.Split("<section>");
        Assert.Contains("검사 당시 전체 판정 OK", sections[1]);
        Assert.Contains("최소 <strong>104</strong> · 최대 <strong>116</strong>", sections[1]);
        Assert.Contains("그룹 편차 범위 <strong>8</strong> · 상한 7 · <span class=\"ng\">NG", sections[1]);
        Assert.Contains("최대 편차 m1 +4 · 최소 편차 m2 -4", sections[1]);
        Assert.Contains("<td>104</td><td>95</td><td>105</td><td>100</td><td>+4</td>", sections[1]);
        Assert.Contains("<td>116</td><td>115</td><td>125</td><td>120</td><td>-4</td>", sections[1]);
        Assert.Contains("검사 당시 전체 판정 <span class=\"ng\">NG", sections[2]);
        Assert.Contains("그룹 편차 범위 <strong>2</strong> · 상한 7 · OK", sections[2]);
        var equal = Path.Combine(_root, "equal.json");
        var equalReport = Path.Combine(_root, "equal.html");
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, equal, 8);
        GroupedMetricPlan.Review(equal, Recipe, [First], equalReport);
        Assert.Contains("그룹 편차 범위 <strong>8</strong> · 상한 8 · OK", File.ReadAllText(equalReport));
        Assert.Equal(before, new[] { Recipe, First, Second, Plan }.Select(File.ReadAllText).ToArray());
        Assert.Equal(html, File.ReadAllText(Report));
    }

    [Fact]
    public void GroupDeviationRejectsUnboundLimitsAndIncompleteRunsWithoutPartialOutput()
    {
        Fixture(deviation: true);
        foreach (var limit in new[] { 0, -1, double.PositiveInfinity, double.NaN })
            Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan, limit));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Create("pads", "thickness-maximum", Recipe, First, Plan, 7));
        Assert.False(File.Exists(Plan));
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, Plan, 7);
        void Reject(string path, Action<JsonNode> edit)
        {
            var original = File.ReadAllText(path);
            var edited = JsonNode.Parse(original)!;
            edit(edited);
            File.WriteAllText(path, edited.ToJsonString());
            Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report));
            Assert.False(File.Exists(Report));
            File.WriteAllText(path, original);
        }
        Reject(Plan, n => n["formulaVersion"] = 1);
        Reject(Plan, n => n["maximumSpread"] = 0);
        Reject(Plan, n => n.AsObject().Remove("maximumSpread"));
        Reject(Plan, n => n["inputs"]![0]!["limits"]!["upper"] = 108);
        Reject(Plan, n => n["outputs"]![2]!["args"]![0] = "m2");
        Reject(Plan, n => n["outputs"]!.AsArray().RemoveAt(2));
        Reject(Second, n => n["Steps"]![0]!["Metrics"]![1]!["Value"] = 118);
        Reject(Second, n => n["Steps"]![0]!["Metrics"]![2]!["Unit"] = "mm");
        Reject(Second, n => n["Steps"]![0]!["Metrics"]!.AsArray().RemoveAt(2));
        Reject(Second, n => n["Steps"]![0]!["Metrics"]!.AsArray().Add(n["Steps"]![0]!["Metrics"]![1]!.DeepClone()));
        Reject(Second, n => n["Steps"]![0]!["Metrics"]![0]!["Status"] = "Fail");
        Reject(Second, n => n["Steps"]!.AsArray().RemoveAt(1));
        GroupedMetricPlan.Review(Plan, Recipe, [First, Second], Report);
        Assert.Contains("최대 편차 m1 +4 · 최소 편차 m2 -4", File.ReadAllText(Report));
    }

    [Theory]
    [InlineData(false, 3d, 0d, 3d, 0.25)]
    [InlineData(true, -3d, 0d, -3d, 4d)]
    public void OrderedPairIsBoundToStableStepIdsAndEachRunKeepsItsOwnVerdict(
        bool reverse, double firstDifference, double firstRatio, double secondDifference, double secondRatio)
    {
        Fixture();
        var files = new[] { Recipe, First, Second };
        var before = files.Select(File.ReadAllText).ToArray();
        var left = reverse ? "private-step-1" : "private-step-0";
        var right = reverse ? "private-step-0" : "private-step-1";
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan, left, right);
        var document = JsonNode.Parse(File.ReadAllText(Plan))!;
        Assert.Equal(3, document["formulaVersion"]!.GetValue<int>());
        Assert.Equal(left, document["derived"]!["leftStepId"]!.GetValue<string>());
        GroupedMetricPlan.Review(Plan, Recipe, [First, Second], DerivedReport);
        var report = JsonNode.Parse(File.ReadAllText(DerivedReport))!;
        Assert.True(report["diagnosticOnly"]!.GetValue<bool>());
        var runs = report["runs"]!;
        Assert.Equal("Fail", runs[0]!["recordedStatus"]!.GetValue<string>());
        var first = runs[0]!["outputs"]!;
        var second = runs[1]!["outputs"]!;
        Assert.Equal(0, first[0]!["value"]!.GetValue<double>());
        Assert.Equal(3, first[1]!["value"]!.GetValue<double>());
        Assert.Equal(firstDifference, first[2]!["value"]!.GetValue<double>());
        Assert.Equal("raw-height", first[2]!["unit"]!.GetValue<string>());
        Assert.Equal("ratio", first[3]!["unit"]!.GetValue<string>());
        if (reverse)
            Assert.Equal(firstRatio, first[3]!["value"]!.GetValue<double>());
        else
        {
            Assert.Equal("ZeroDenominator", first[3]!["status"]!.GetValue<string>());
            Assert.Null(first[3]!["value"]);
        }
        Assert.Equal(secondDifference, second[2]!["value"]!.GetValue<double>());
        Assert.Equal(secondRatio, second[3]!["value"]!.GetValue<double>());
        Assert.Equal(before, files.Select(File.ReadAllText).ToArray());
        Assert.Throws<IOException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First], DerivedReport));
    }

    [Theory]
    [InlineData("absent")]
    [InlineData("Warning")]
    [InlineData("NotRun")]
    public void MissingOrUnavailableInputsWithholdOnlyAffectedCalculations(string condition)
    {
        Fixture();
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan, "private-step-0", "private-step-1");
        var record = JsonNode.Parse(File.ReadAllText(Second))!;
        var step = record["Steps"]![0]!;
        if (condition == "absent") step["Metrics"]!.AsArray().Clear();
        else
        {
            step["Status"] = condition;
            step["Metrics"]![0]!["Status"] = condition;
        }
        File.WriteAllText(Second, record.ToJsonString());
        GroupedMetricPlan.Review(Plan, Recipe, [Second], DerivedReport);
        var run = JsonNode.Parse(File.ReadAllText(DerivedReport))!["runs"]![0]!;
        Assert.Null(run["inputs"]![1]!["value"]);
        Assert.All(run["outputs"]!.AsArray(), output =>
        {
            Assert.Null(output!["value"]);
            Assert.Equal("MissingOperand", output["status"]!.GetValue<string>());
        });
        GroupedMetricPlan.Review(Plan, Recipe, [Second], Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("<span class=\"hold\">미측정</span>", html);
        Assert.DoesNotContain("분모 0", html);
        Assert.DoesNotContain("MissingOperand", html);
    }

    [Theory]
    [InlineData(false, "m1 − m2", "m1 ÷ m2")]
    [InlineData(true, "m2 − m1", "m2 ÷ m1")]
    public void HtmlAndJsonUseIdenticalValuesPreserveOrderAndKeepMissingDistinctFromZero(
        bool reverse, string difference, string ratio)
    {
        Fixture();
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan,
            reverse ? "private-step-1" : "private-step-0", reverse ? "private-step-0" : "private-step-1");
        var record = JsonNode.Parse(File.ReadAllText(Second))!;
        record["RunId"] = "B<script>&";
        record["Steps"]![0]!["Metrics"]![0]!["Value"] = -3;
        File.WriteAllText(Second, record.ToJsonString());
        GroupedMetricPlan.Review(Plan, Recipe, [Second, First], DerivedReport);
        GroupedMetricPlan.Review(Plan, Recipe, [Second, First], Report);
        using var json = JsonDocument.Parse(File.ReadAllText(DerivedReport));
        var html = File.ReadAllText(Report);
        var sections = html.Split("<tr class=\"data\">");
        Assert.Equal(3, sections.Length);
        Assert.Contains(difference, sections[0]);
        Assert.Contains(ratio, sections[0]);
        Assert.Contains("평균 두께 (원본 단위)", sections[0]);
        Assert.DoesNotContain("원본 단위", sections[1] + sections[2]);
        Assert.DoesNotContain("raw-height", html);
        Assert.Contains($"data-label=\"차이 · {difference}\"", sections[1]);
        Assert.Contains($"data-label=\"비율 · {ratio}\"", sections[1]);
        Assert.Contains("B&lt;script&gt;&amp;", sections[1]);
        Assert.Contains("private-1", sections[2]);
        Assert.Contains("m1 · private-step-0", sections[1]);
        Assert.Contains("m2 · private-step-1", sections[1]);
        Assert.Contains("<span class=\"ng\">NG</span>", sections[2]);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain(_root, html);
        Assert.DoesNotContain("recipeSha256", html);
        Assert.DoesNotContain("ZeroDenominator", html);
        Assert.Equal(!reverse, sections[2].Contains("분모 0", StringComparison.Ordinal));
        for (var i = 0; i < 2; i++)
        {
            var row = sections[i + 1].Split("</tr>")[0];
            foreach (var operation in json.RootElement.GetProperty("runs")[i].GetProperty("outputs").EnumerateArray())
            {
                var value = operation.GetProperty("value");
                if (value.ValueKind == JsonValueKind.Number)
                    Assert.Contains($">{value.GetRawText()}</td>", row);
            }
        }
        Assert.Throws<IOException>(() => GroupedMetricPlan.Review(Plan, Recipe, [First], Report));
        Assert.Equal(html, File.ReadAllText(Report));
    }

    [Fact]
    public void DerivedPlansRejectExpressionsCyclesUnitDriftAndStaleStepsBeforeRecovery()
    {
        Fixture();
        void Create(string right) =>
            GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan, "private-step-0", right);
        Assert.Throws<InvalidDataException>(() => Create("private-step-0"));
        Assert.Throws<InvalidDataException>(() => Create("deleted"));
        Create("private-step-1");
        void Reject(string path, Action<JsonNode> change)
        {
            var original = File.ReadAllBytes(path);
            var document = JsonNode.Parse(original)!;
            change(document);
            File.WriteAllText(path, document.ToJsonString());
            Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Review(Plan, Recipe, [Second], DerivedReport));
            Assert.False(File.Exists(DerivedReport));
            File.WriteAllBytes(path, original);
        }
        Reject(Plan, p => p["outputs"]![2]!["op"] = "custom");
        Reject(Plan, p => p["outputs"]![2]!["args"]![0] = "ratio");
        Reject(Plan, p => p["outputs"]![3]!["args"]![0] = "ratio");
        Reject(Plan, p => p["inputs"]![1]!["unit"] = "mm");
        Reject(Plan, p => p["derived"]!["rightStepId"] = "deleted");
        Reject(Plan, p => p["formulaVersion"] = 2);
        Reject(Plan, p => p["maximumSpread"] = 1);
        Reject(Second, r => r["Steps"]![0]!["Metrics"]![0]!["Unit"] = "mm");
        Reject(Second, r => r["Steps"]![0]!["SemanticFingerprint"] = new string('A', 64));
        Reject(Second, r => r["Steps"]!.AsArray().RemoveAt(0));
        GroupedMetricPlan.Review(Plan, Recipe, [Second], DerivedReport);
        Assert.Contains("Calculated", File.ReadAllText(DerivedReport));
    }

    [Fact]
    public void EmbeddedPairRequiresNewInspectionIdentityAndDetachesWithoutChangingItsSource()
    {
        Fixture(keepSource: true);
        var original = File.ReadAllBytes(Recipe);
        var embed = Path.Combine(_root, "saved.json");
        var detach = Path.Combine(_root, "detached.json");
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan, "private-step-1", "private-step-0");
        var pair = File.ReadAllBytes(Plan);
        GroupedMetricPlan.Embed(Plan, Recipe, embed);
        var saved = File.ReadAllBytes(embed);
        var recipe = ToolRecipeDocumentStore.Load(embed, out var recipeHash);
        var calculation = Assert.IsType<ToolRecipeGroupCalculation>(recipe.GroupCalculation);
        Assert.Equal(3, calculation.FormulaVersion);
        Assert.Equal("private-step-1", calculation.LeftStepId);
        Assert.Equal("private-step-0", calculation.RightStepId);
        Assert.Equal(recipe.Steps.Select(s => s.Id), calculation.StepIds);
        Assert.Equal("raw-height", calculation.Unit);
        Assert.Equal("private.c3d", recipe.Source.Path);
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.ReviewEmbedded(embed, [First], DerivedReport));
        Assert.False(File.Exists(DerivedReport));

        var sourcePath = Path.Combine(_root, recipe.Source.Path);
        var source = C3DHeightFieldSnapshot.LoadIdentified(sourcePath, recipe.Source.Id, recipe.Source.Unit, recipe.Source.FrameId);
        var graph = ToolRecipeOrderedGraphExecution.Execute(recipe, sourcePath, C3DSourceQualityAnalyzer.Create(source));
        var record = OrderedRunRecordFactory.Create(OrderedRunRecordIdentity.Create(embed, sourcePath),
            recipe, graph, "NotCompared", new("synthetic", null, null, null, null, null));
        var current = Path.Combine(_root, "current.json");
        InspectionRunRecordJson.Write(current, record);
        var companion = Path.Combine(_root, "recreated.json");
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", embed, current, companion, calculation.LeftStepId, calculation.RightStepId);
        var canonical = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(companion)));
        GroupedMetricPlan.ReviewEmbedded(embed, [current], DerivedReport);
        var report = JsonNode.Parse(File.ReadAllText(DerivedReport))!;
        Assert.Equal(recipeHash, report["recipeSha256"]!.GetValue<string>());
        Assert.Equal(canonical, report["planSha256"]!.GetValue<string>());
        Assert.Equal("ZeroDenominator", report["runs"]![0]!["outputs"]![3]!["status"]!.GetValue<string>());
        GroupedMetricPlan.ReviewEmbedded(embed, [current], Report);
        Assert.Contains("차이 · m2 − m1", File.ReadAllText(Report));
        Assert.Contains("분모 0", File.ReadAllText(Report));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Embed(companion, embed, detach));
        GroupedMetricPlan.Detach(embed, detach);
        Assert.Null(ToolRecipeDocumentStore.Load(detach).GroupCalculation);
        Assert.DoesNotContain("groupCalculation", File.ReadAllText(detach));
        Assert.Equal(original, File.ReadAllBytes(Recipe));
        Assert.Equal(pair, File.ReadAllBytes(Plan));
        Assert.Equal(saved, File.ReadAllBytes(embed));
        Assert.Throws<IOException>(() => GroupedMetricPlan.Detach(embed, detach));
    }

    [Fact]
    public void EmbeddingRejectsOlderVersionsChangesAndUnreviewedDestinationsBeforeRecovery()
    {
        Fixture(keepSource: true);
        var output = Path.Combine(_root, "new.json");
        var old = Path.Combine(_root, "extrema.json");
        GroupedMetricPlan.Create("pads", "thickness-mean", Recipe, First, old);
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Embed(old, Recipe, output));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Detach(Recipe, output));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.ReviewEmbedded(Recipe, [First], DerivedReport));
        GroupedMetricPlan.CreateDerived("pads", "thickness-mean", Recipe, First, Plan, "private-step-0", "private-step-1");
        void Embed() => GroupedMetricPlan.Embed(Plan, Recipe, output);
        var recipeBytes = File.ReadAllBytes(Recipe);
        var planBytes = File.ReadAllBytes(Plan);
        File.AppendAllText(Recipe, " ");
        Assert.Throws<InvalidDataException>(Embed);
        File.WriteAllBytes(Recipe, recipeBytes);
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Embed(Plan, Recipe, Path.Combine(_root, "elsewhere", "new.json")));
        Assert.Throws<InvalidDataException>(() => GroupedMetricPlan.Embed(Plan, Recipe, Path.Combine(_root, "run-record.json")));
        Assert.Throws<IOException>(() => GroupedMetricPlan.Embed(Plan, Recipe, Recipe));
        var edited = JsonNode.Parse(planBytes)!;
        edited["outputs"]![2]!["args"]![0] = "ratio";
        File.WriteAllText(Plan, edited.ToJsonString());
        Assert.Throws<InvalidDataException>(Embed);
        var text = File.ReadAllText(Plan);
        File.WriteAllText(Plan, "{\"formulaVersion\":3," + text[1..]);
        Assert.Throws<JsonException>(Embed);
        Assert.False(File.Exists(output));
        File.WriteAllBytes(Plan, planBytes);
        Embed();
        Assert.Throws<IOException>(Embed);
        Assert.Equal(recipeBytes, File.ReadAllBytes(Recipe));
    }

    private void Fixture(bool deviation = false, bool keepSource = false)
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification("private-source", 6, 6, Enumerable.Repeat(10d, 36).ToArray());
        var sourcePath = Path.Combine(_root, "private.c3d");
        source.SaveC3D(sourcePath);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, 6, 6);
        var rois = Enumerable.Range(0, 3).Select(i => new ToolRecipeSelection($"roi{i}", "private", ToolRecipeSelectionKinds.GridRectangle,
            source.EntityId, source.FrameId, binding, new(i * 2, 0, 2, 6), null, null)).ToArray();
        var steps = Enumerable.Range(0, 2).Select(i => new ToolRecipeStep($"private-step-{i}", "thickness", "private", 3,
            [source.EntityId, rois[0].Id, rois[i + 1].Id], $"private-output-{i}",
            [new("MinimumThickness", deviation ? i == 0 ? "95" : "115" : "1"),
             new("MaximumThickness", deviation ? i == 0 ? "105" : "125" : "5"), new("MinimumValidSampleCount", "3")],
            new(rois[0].Id, rois[i + 1].Id), Group: new("pads", "private"))).ToArray();
        var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
            new(source.EntityId, "private", "C3D", source.Unit, source.FrameId, keepSource ? "private.c3d" : sourcePath,
                source.ByteLength, source.ContentSha256, 6, 6),
            [], steps, rois);
        ToolRecipeDocumentStore.Save(Recipe, recipe, out var recipeHash);
        if (!keepSource) File.Delete(sourcePath);

        WriteRun(First, source.ContentSha256, deviation ? [104, 116] : [3, 0]);
        WriteRun(Second, new string('B', 64), deviation ? [106, 124] : [-1, -4]);
        void WriteRun(string path, string hash, double[] values)
        {
            var results = steps.Select((step, i) =>
            {
                var status = values[i] < 1 || deviation && values[i] == 106 ? ResultStatus.Fail : ResultStatus.Pass;
                var metrics = new List<InspectionRunMetric> { new("Mean", MetricKind.Deviation, values[i], source.Unit, status) };
                if (deviation)
                {
                    metrics.Add(new("LowerLimit", MetricKind.Deviation, i == 0 ? 95 : 115, source.Unit, null));
                    metrics.Add(new("UpperLimit", MetricKind.Deviation, i == 0 ? 105 : 125, source.Unit, null));
                }
                return new InspectionRunStepResult(i, step.Id, step.ToolId, step.ToolName, step.InputEntityIds,
                    step.OutputEntityId, status, "private", 0, metrics, [])
                {
                    OutputContentSha256 = new string('E', 64),
                    AlgorithmEvidence = new(ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                        VisionSdkHeightMapInspection.PackageId, VisionSdkHeightMapInspection.PackageVersion),
                    SemanticFingerprint = ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                        step, hash, source.Unit, source.FrameId, [rois[0], rois[i + 1]])
                };
            }).Reverse().ToArray();
            InspectionRunRecordJson.Write(path, new(InspectionRunRecord.CurrentSchemaVersion, Path.GetFileNameWithoutExtension(path), DateTimeOffset.UnixEpoch,
                new("tool-recipe", recipe.SchemaVersion, Recipe, recipeHash),
                new(source.EntityId, sourcePath, hash, source.ByteLength, source.Unit) { FrameId = source.FrameId },
                "private", deviation && path == First ? ResultStatus.Pass : ResultStatus.Fail, "private", 0, [], [], "private", new("private", null, null, null, null, null))
            { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = results });
        }
    }
}
