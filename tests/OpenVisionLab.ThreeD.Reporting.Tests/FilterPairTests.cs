using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class FilterPairTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(FilterPairTests));
    private string Raw => Path.Combine(root, "raw.json");
    private string Median => Path.Combine(root, "median.json");
    private string Records => Path.Combine(root, "records");
    private string Labels => Path.Combine(root, "labels.json");
    private string Output => Path.Combine(root, "review.html");
    private void Create() => FilterPairReport.CreateTemplate(Records, Raw, Median, null, "height", Labels);
    private void Compare() => FilterPairReport.Compare(Records, Raw, Median, null, Labels, null, Output);
    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void BlindFormContainsOnlyOrderedSourceBindingsAndAcceptsVerifiedLabelsForBothSchemas(int schema)
    {
        Fixture(distinctFiles: true);
        Create();
        var form = Path.Combine(root, "blind.html");
        void CreateForm() => FilterPairReport.CreateTemplate(Records, Raw, Median, null, "height", form);
        CreateForm();
        var html = File.ReadAllText(form);
        const string tag = "<script type=\"application/json\" id=\"payload\">";
        var start = html.IndexOf(tag, StringComparison.Ordinal);
        Assert.True(start >= 0);
        start += tag.Length;
        var end = html.IndexOf("</script>", start, StringComparison.Ordinal);
        Assert.True(end > start);
        var payload = JsonNode.Parse(html[start..end])!.AsObject();
        Assert.Equal(new[] { "files", "height", "manifest", "metric", "teachingSha256", "unit", "width" },
            payload.Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(6, payload["width"]!.GetValue<int>());
        Assert.Equal(6, payload["height"]!.GetValue<int>());
        Assert.Equal("PeakToValley", payload["metric"]!.GetValue<string>());
        Assert.Equal("raw-height", payload["unit"]!.GetValue<string>());
        Assert.Equal(ToolRecipeDocumentStore.Load(Raw).Source.ContentSha256, payload["teachingSha256"]!.GetValue<string>());
        Assert.DoesNotContain("private", payload.ToJsonString());
        Assert.DoesNotContain(root, html);

        var manifest = payload["manifest"]!;
        Assert.True(JsonNode.DeepEquals(JsonNode.Parse(File.ReadAllText(Labels)), manifest));
        Assert.Equal(new[] { "recipeSha256", "samples", "schemaVersion", "stepId" },
            manifest.AsObject().Select(p => p.Key).Order(StringComparer.Ordinal));
        Assert.Equal(1, manifest["schemaVersion"]!.GetValue<int>());
        Assert.Equal("height", manifest["stepId"]!.GetValue<string>());
        Assert.Equal(new[] { Hash(Raw), Hash(Median) }, manifest["recipeSha256"]!.AsArray().Select(n => n!.GetValue<string>()));
        Assert.Equal(new[] { "Z-3.c3d", "M & 2.c3d", "A-1.c3d" }, payload["files"]!.AsArray().Select(n => n!.GetValue<string>()));
        var samples = manifest["samples"]!.AsArray();
        Assert.Equal(3, samples.Count);
        for (int i = 0; i < samples.Count; i++)
        {
            var id = "ABC"[i];
            var sample = samples[i]!.AsObject();
            Assert.Equal(new[] { "expected", "labelOrigin", "lot", "recordSha256", "size", "sourceSha256", "specimen", "verified" },
                sample.Select(p => p.Key).Order(StringComparer.Ordinal));
            Assert.Equal(new string(id, 64), sample["sourceSha256"]!.GetValue<string>());
            Assert.Equal(new[] { Hash(Path.Combine(Records, $"{id}-0.json")), Hash(Path.Combine(Records, $"{id}-1.json")) },
                sample["recordSha256"]!.AsArray().Select(n => n!.GetValue<string>()));
            Assert.False(sample["verified"]!.GetValue<bool>());
            Assert.Equal("Unset", sample["expected"]!.GetValue<string>());
            Assert.Equal("", sample["specimen"]!.GetValue<string>());
            Assert.Equal("", sample["lot"]!.GetValue<string>());
            Assert.Equal("", sample["labelOrigin"]!.GetValue<string>());
            Assert.Null(sample["size"]);
        }

        Assert.Throws<IOException>(CreateForm);
        Assert.Equal(html, File.ReadAllText(form));
        File.WriteAllText(Labels, manifest.ToJsonString());
        Assert.Throws<InvalidDataException>(Compare);
        Assert.False(File.Exists(Output));
        var verified = schema == 1 ? VerifyLabels() : SizeStudy();
        File.WriteAllText(Labels, verified.ToJsonString());
        Compare();
        Assert.True(File.Exists(Output));
        Assert.Equal(html, File.ReadAllText(form));

        static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    }

    [Fact]
    public void BlindFormRefusesAnIncompletePairAndCanBeCreatedAfterRecovery()
    {
        Fixture();
        var path = Path.Combine(Records, "B-1.json");
        var original = File.ReadAllBytes(path);
        void CreateForm() => FilterPairReport.CreateTemplate(Records, Raw, Median, null, "height", Output);
        File.Delete(path);
        Assert.Throws<InvalidDataException>(CreateForm);
        Assert.False(File.Exists(Output));
        File.WriteAllBytes(path, original);
        CreateForm();
        Assert.True(File.Exists(Output));
        Assert.Equal(original, File.ReadAllBytes(path));
    }

    [Fact]
    public void PairsByContentAndCountsLossFalseAlarmAndUnavailableWithoutExposingLabels()
    {
        Fixture();
        Create();
        Assert.Throws<InvalidDataException>(Compare);
        var labels = VerifyLabels();
        Compare();
        var html = File.ReadAllText(Output);
        Assert.Contains("돌기", html);
        Assert.Contains("폭 2셀", html);
        Assert.Contains("X 1, Y 3 · 값 있음", html);
        Assert.Contains("Median · 필터 후 미검 시편 <a href=\"#sample-1\">1</a>", html);
        Assert.Contains("<th>과검</th><th>미검</th><th>필터 후 미검</th>", html);
        Assert.Contains("Median · 과검 시편 <a href=\"#sample-2\">2</a>", html);
        Assert.Contains("Median · 판정 불가 시편 <a href=\"#sample-3\">3</a>", html);
        Assert.Contains("id=\"sample-1\" tabindex=\"-1\"", html);
        Assert.Contains("href=\"#summary\" aria-label=\"시편 1에서 요약으로\"", html);
        Assert.Contains("<th>Median</th><td><strong>1 / 1</strong></td><td><strong>1 / 1</strong></td><td><strong>1 / 1</strong></td><td>1 / 3</td>", html);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain(labels["samples"]![0]!["sourceSha256"]!.ToString(), html);
        Assert.Throws<IOException>(Compare);
        Assert.Equal(html, File.ReadAllText(Output));
    }

    [Fact]
    public void RejectsEditedLabelsMissingOrSubstitutedRecordsAndArbitraryPaths()
    {
        Fixture();
        Create();
        var plan = VerifyLabels();
        void Reject(Action<JsonNode> edit)
        {
            var copy = plan.DeepClone();
            edit(copy["samples"]![0]!);
            File.WriteAllText(Labels, copy.ToJsonString());
            Assert.Throws<InvalidDataException>(Compare);
            Assert.False(File.Exists(Output));
        }
        Reject(s => s["size"]!["widthCells"] = 0);
        Reject(s => s["size"]!["row"] = 6);
        Reject(s => s["verified"] = false);
        Reject(s => s["specimen"] = "private-1");
        Reject(s => s["recordSha256"]![1] = new string('F', 64));
        Reject(s => s["labelOrigin"] = "reference");
        var withPath = plan.DeepClone();
        withPath["path"] = "../untrusted.json";
        File.WriteAllText(Labels, withPath.ToJsonString());
        Assert.ThrowsAny<JsonException>(Compare);
        File.WriteAllText(Labels, plan.ToJsonString());
        var file = Path.Combine(Records, "A-1.json");
        File.AppendAllText(file, " ");
        Assert.Throws<InvalidDataException>(Compare);
        File.Delete(file);
        Assert.Throws<InvalidDataException>(Compare);
        Assert.False(File.Exists(Output));
    }

    [Fact]
    public void RejectsLimitsThatDifferEvenWithMatchingFilteredRecordHash()
    {
        Fixture(changedLimits: true);
        Assert.Throws<InvalidDataException>(Create);
        Assert.False(File.Exists(Labels));
    }

    [Fact]
    public void IndependentSizeStudyKeepsUnmeasuredSeparateAndDoesNotGradeTheProduct()
    {
        Fixture();
        Create();
        var plan = SizeStudy();
        File.WriteAllText(Labels, plan.ToJsonString());
        Compare();
        var html = File.ReadAllText(Output);
        Assert.Contains("Wilson 95%", html);
        Assert.Contains("구간 상한 초과", html);
        Assert.Contains("미측정 포함", html);
        Assert.Contains("평균 편향", html);
        Assert.Contains("현장 검출 한계와 불확실성 미확정", html);
        Assert.DoesNotContain("private-", html);
    }

    [Theory]
    [InlineData("independentTrials", false, "독립 시편 미확인")]
    [InlineData("independentTrials", true, "구간 상한 이내")]
    [InlineData("minimumLots", 3, "표본 부족")]
    public void SizeStudyRespectsIndependenceAndLotEvidence(string field, object value, string expected)
    {
        Fixture();
        Create();
        var plan = SizeStudy();
        var study = plan["detectionStudy"]!;
        study["maximumEscapeRate"] = 1;
        study[field] = JsonValue.Create(value);
        File.WriteAllText(Labels, plan.ToJsonString());
        Compare();
        var html = File.ReadAllText(Output);
        Assert.Contains(expected, html);
        if (value is false) Assert.DoesNotContain("Wilson 95%", html);
    }

    [Fact]
    public void SizeStudyRequiresExactMetricUnitBudgetAndAnIndependentReference()
    {
        Fixture();
        Create();
        var plan = SizeStudy();
        foreach (var bad in new[] { "metric", "unit", "minimumLots", "maximumEscapeRate", "criticalMultiplier", "referenceValue" })
        {
            var invalid = plan.DeepClone();
            if (bad == "referenceValue") invalid["samples"]![0]!.AsObject().Remove(bad);
            else if (bad is "metric" or "unit") invalid["detectionStudy"]![bad] = "wrong";
            else invalid["detectionStudy"]![bad] = -1;
            File.WriteAllText(Labels, invalid.ToJsonString());
            Assert.Throws<InvalidDataException>(Compare);
            Assert.False(File.Exists(Output));
        }
        File.WriteAllText(Labels, plan.ToJsonString());
        Compare();
        Assert.True(File.Exists(Output));
    }

    private JsonNode SizeStudy()
    {
        var plan = VerifyLabels();
        plan["schemaVersion"] = 2;
        plan["detectionStudy"] = JsonNode.Parse("""
            {"metric":"PeakToValley","unit":"raw-height","minimumLots":2,"minimumSpecimens":2,
             "independentTrials":true,"maximumEscapeRate":0.05,"maximumFalseRejectRate":0.05,"criticalMultiplier":2}
            """);
        var samples = plan["samples"]!.AsArray();
        for (int i = 0; i < samples.Count; i++)
        {
            var item = samples[i]!;
            item["expected"] = "NG";
            item["lot"] = i == 0 ? "private-first" : "private-second";
            item["referenceValue"] = 40;
            if (i != 0) item["size"] = samples[0]!["size"]!.DeepClone();
        }
        return plan;
    }

    private JsonNode VerifyLabels()
    {
        var plan = JsonNode.Parse(File.ReadAllText(Labels))!;
        var samples = plan["samples"]!.AsArray();
        for (int i = 0; i < samples.Count; i++)
        {
            var item = samples[i]!;
            item["specimen"] = $"private-{i}";
            item["lot"] = "private-<script>";
            item["labelOrigin"] = "synthetic";
            item["verified"] = true;
            item["expected"] = i == 0 ? "NG" : "OK";
            if (i == 0)
                item["size"] = JsonNode.Parse("""{"type":"bump","height":40,"widthCells":2,"angleDegrees":90,"column":1,"row":3,"missing":false}""");
        }
        File.WriteAllText(Labels, plan.ToJsonString());
        return plan;
    }

    [Fact]
    public void IndependentTrialsRejectReusedTeachingSource()
    {
        Fixture(reuseTeachingSource: true);
        Create();
        var plan = SizeStudy();
        File.WriteAllText(Labels, plan.ToJsonString());
        Assert.Contains("teaching source", Assert.Throws<InvalidDataException>(Compare).Message);
        Assert.False(File.Exists(Output));

        plan["detectionStudy"]!["independentTrials"] = false;
        File.WriteAllText(Labels, plan.ToJsonString());
        Compare();
        Assert.DoesNotContain("Wilson 95%", File.ReadAllText(Output));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void MedianCellReviewUsesOnlyTheSuppliedOriginalAndChecksChangedCount(bool wrongCount)
    {
        var values = Enumerable.Repeat(10d, 36).ToArray();
        values[3 * 6 + 1] = 50;
        var source = C3DHeightFieldSnapshot.CreateForVerification("private-source", 6, 6, values);
        Fixture(single: source);
        var original = Path.Combine(root, "relocated.c3d");
        source.SaveC3D(original);
        Assert.False(File.Exists(Path.Combine(root, "private.c3d")));
        if (wrongCount)
        {
            var path = Path.Combine(Records, "A-1.json");
            var record = JsonNode.Parse(File.ReadAllText(path))!;
            var count = record["Steps"]![0]!["Metrics"]![0]!["Value"]!;
            Assert.Equal(1d, count.GetValue<double>());
            count.ReplaceWith(2);
            File.WriteAllText(path, record.ToJsonString());
        }
        Create();
        VerifyLabels();
        void Locate() => FilterPairReport.Compare(Records, Raw, Median, null, Labels, original, Output);
        if (wrongCount)
        {
            Assert.Throws<InvalidDataException>(Locate);
            Assert.False(File.Exists(Output));
            return;
        }

        Locate();
        var html = File.ReadAllText(Output);
        Assert.Contains("X 1, Y 3", html);
        Assert.Contains("Z 50", html);
        Assert.Contains("Z 10", html);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("relocated", html);
        Assert.Equal(source.ContentSha256, Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(original))));
    }

    private void Fixture(bool changedLimits = false, bool reuseTeachingSource = false, bool distinctFiles = false,
        C3DHeightFieldSnapshot? single = null)
    {
        var source = single ?? C3DHeightFieldSnapshot.CreateForVerification("private-source", 6, 6, Enumerable.Repeat(10d, 36).ToArray());
        var path = Path.Combine(root, "private.c3d");
        source.SaveC3D(path);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, 6, 6);
        var roi = new ToolRecipeSelection("roi", "private", ToolRecipeSelectionKinds.GridRectangle, source.EntityId,
            source.FrameId, binding, new(0, 0, 6, 6), null, null);
        var filter = new ToolRecipeStep("filter", "filter", "private", 1, [source.EntityId], "smoothed",
            [new("Method", "Median"), new("KernelSize", "3"), new("MissingValuePolicy", "PreserveMask"), new("BoundaryPolicy", "AvailableNeighbors")]);
        for (var variant = 0; variant <= 1; variant++)
        {
            var raw = variant == 0;
            var step = new ToolRecipeStep("height", "warpage", "private", 2, [raw ? source.EntityId : filter.OutputEntityId, roi.Id], "height-output",
                [new("MaximumPeakToValley", !raw && changedLimits ? "25" : "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
            var selection = raw ? roi : roi with { SourceBinding = new("HeightField", new string('D', 64), 6, 6, filter.OutputEntityId,
                source.ContentSha256, source.Unit, source.FrameId) };
            var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
                new(source.EntityId, "private", "C3D", source.Unit, source.FrameId, path, source.ByteLength, source.ContentSha256, 6, 6),
                [], raw ? [step] : [filter, step], [selection]);
            ToolRecipeDocumentStore.Save(raw ? Raw : Median, recipe, out var recipeHash);
            var median = single is not null && !raw ? ToolRecipeFilterExecution.Execute(recipe, filter.Id) : null;
            foreach (char sample in single is not null ? "A" : distinctFiles ? "CAB" : "ABC")
            {
                var sourcePath = distinctFiles
                    ? Path.Combine(root, "private-samples", sample switch { 'A' => "Z-3.c3d", 'B' => "M & 2.c3d", _ => "A-1.c3d" })
                    : path;
                var hash = single is not null || reuseTeachingSource && sample == 'A' ? source.ContentSha256 : new string(sample, 64);
                var input = raw ? hash : median?.Output?.ContentSha256 ?? new string('D', 64);
                var changed = median?.Result.Metrics.Single(m => m.Name == "Changed sample count").Value ?? 4;
                var verdict = !raw && sample == 'C' ? ResultStatus.NotRun : (sample == 'A') == raw ? ResultStatus.Fail : ResultStatus.Pass;
                var result = new InspectionRunStepResult(variant, step.Id, step.ToolId, "private", step.InputEntityIds, step.OutputEntityId,
                    verdict, "private", 0, [new("PeakToValley", MetricKind.Deviation, verdict == ResultStatus.Fail ? 40 : 0, source.Unit, null)], [])
                {
                    OutputContentSha256 = new string('E', 64),
                    AlgorithmEvidence = new(ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                        VisionSdkHeightMapInspection.PackageId, VisionSdkHeightMapInspection.PackageVersion),
                    SemanticFingerprint = ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(step, input, source.Unit, source.FrameId, [selection])
                };
                var prep = new InspectionRunStepResult(0, filter.Id, filter.ToolId, "private", filter.InputEntityIds, filter.OutputEntityId,
                    ResultStatus.Pass, "private", 0, [new("Changed sample count", MetricKind.Count, changed, "count", null)], []) { OutputContentSha256 = input };
                InspectionRunRecordJson.Write(Path.Combine(Records, $"{sample}-{variant}.json"),
                    new(InspectionRunRecord.CurrentSchemaVersion, $"private-{sample}-{variant}", DateTimeOffset.UnixEpoch,
                        new("tool-recipe", recipe.SchemaVersion, "private", recipeHash),
                        new(source.EntityId, sourcePath, hash, source.ByteLength, source.Unit) { FrameId = source.FrameId },
                        "private", verdict, "private", 0, [], [], "private", new("private", null, null, null, null, null))
                    { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = raw ? [result] : [prep, result] });
            }
        }
        File.Delete(path);
    }
}
