using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class ProcessReviewTests : IDisposable
{
    private readonly string root = ReportingTestRoot.Create(nameof(ProcessReviewTests));
    private string Recipe => Path.Combine(root, "private-recipe.json");
    private string Baseline => Path.Combine(root, "before");
    private string Later => Path.Combine(root, "after");
    private string Plan => Path.Combine(root, "frozen.json");
    private string Report => Path.Combine(root, "report.html");
    private string Study => Path.Combine(root, "study.json");
    private string StudyReport => Path.Combine(root, "study-report.json");
    private readonly ToolRecipeStep measurement;
    private readonly ToolRecipeSelection roi;
    private readonly ToolRecipeSource source;
    private readonly string recipeHash;

    public ProcessReviewTests()
    {
        var original = C3DHeightFieldSnapshot.CreateForVerification("private-source", 6, 6, Enumerable.Repeat(10d, 36).ToArray());
        var path = Path.Combine(root, "private.c3d");
        original.SaveC3D(path);
        source = new(original.EntityId, "private", "C3D", original.Unit, original.FrameId, path, original.ByteLength, original.ContentSha256, 6, 6);
        roi = new("private-roi", "private", ToolRecipeSelectionKinds.GridRectangle, source.Id, source.FrameId,
            new("C3D", original.ContentSha256, 6, 6), new(0, 0, 6, 6), null, null);
        measurement = new("private-stage", "warpage", "private", 2, [source.Id, roi.Id], "private-output",
            [new("MaximumPeakToValley", "20"), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);
        ToolRecipeDocumentStore.Save(Recipe, new(ToolRecipeDocument.CurrentSchemaVersion, "private", source, [], [measurement], [roi]), out recipeHash);
        File.Delete(path);
    }

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(root);

    [Fact]
    public void RecordedTimeOrdersDistinctInputsAndExclusionsStayOutOfTheSummaries()
    {
        Record(Baseline, 'A', 12, 20, ResultStatus.Fail);
        Record(Baseline, 'C', 1, 0);
        Record(Baseline, 'B', 6, 900, ResultStatus.Error);
        Save(upper: 20, gap: 8);
        Record(Later, 'D', 30, 14);
        Record(Later, 'E', 34, 777, ResultStatus.NotRun);
        Record(Later, 'F', 35, 666, ResultStatus.Warning);
        Record(Later, '1', 36, null);
        var snapshot = File.ReadAllBytes(Plan);
        Compare();
        var html = File.ReadAllText(Report);
        Assert.Contains("2 / 3", html);
        Assert.Contains("1 / 4", html);
        Assert.Contains("단측 Cpu", html);
        Assert.Contains(">10</span>", html);
        Assert.Contains(">14.14214</span>", html);
        Assert.Contains(">14</span>", html);
        Assert.Contains("간격 초과", html);
        Assert.Contains("측정 항목 누락 또는 중복", html);
        Assert.Contains("검사 오류", html);
        Assert.Contains("NG", html);
        Assert.True(html.IndexOf("00:00:01", StringComparison.Ordinal) < html.IndexOf("00:00:12", StringComparison.Ordinal));
        foreach (var forbidden in new[] { "private", "Cpk", "900</span>", "777</span>", "666</span>", recipeHash })
            Assert.DoesNotContain(forbidden, html);
        Assert.Throws<IOException>(Compare);
        Assert.Equal(html, File.ReadAllText(Report));
        Assert.Equal(snapshot, File.ReadAllBytes(Plan));
    }

    [Theory]
    [InlineData(null, null, "검토용 규격 미입력")]
    [InlineData(1d, null, "단측 Cpl")]
    [InlineData(1d, 10d, "양측")]
    public void FlatOrSingleSampleWindowsNeverProduceCapabilityIndices(double? lower, double? upper, string expected)
    {
        Record(Baseline, 'A', 0, 5);
        Record(Baseline, 'B', 1, 5);
        Save(lower, upper);
        Record(Later, 'C', 2, 7);
        Compare();
        var html = File.ReadAllText(Report);
        Assert.Contains(expected, html);
        Assert.Contains("표본 표준편차 0", html);
        Assert.Contains("공정능력 해석 보류", html);
        Assert.Contains("공정능력지수와 관리한계를 계산하지 않음", html);
        Assert.Contains("간격 기준 미입력", html);
        Assert.DoesNotContain("Cpk", html);
    }

    [Fact]
    public void GapsNeverImplyZeroAndUnmeasuredWindowsRemainVisible()
    {
        Record(Baseline, 'A', 0, 2);
        Save();
        Record(Later, 'B', 1, 100, ResultStatus.Error);
        Compare();
        var html = File.ReadAllText(Report);
        Assert.Contains("측정 1건 · 표본 표준편차 계산 불가", html);
        Assert.Contains("0 / 1", html);
        Assert.DoesNotContain(">100</span>", html);
    }

    [Fact]
    public void BaselineBytesMembershipAndSpecCannotDrift()
    {
        var path = Record(Baseline, 'A', 3, 1);
        Save(upper: 20);
        Record(Later, 'B', 4, 2);
        var baseline = File.ReadAllText(Plan);
        var node = JsonNode.Parse(baseline)!;
        node["baseline"]!["upper"] = 40;
        File.WriteAllText(Plan, node.ToJsonString());
        Assert.Throws<InvalidDataException>(Compare);
        File.WriteAllText(Plan, baseline);
        var bytes = File.ReadAllBytes(path);
        File.AppendAllText(path, " ");
        Assert.Throws<InvalidDataException>(Compare);
        File.WriteAllBytes(path, bytes);
        Record(Baseline, 'C', 2, 7);
        Assert.Throws<InvalidDataException>(Compare);
        Assert.False(File.Exists(Report));
    }

    [Theory]
    [InlineData("run")]
    [InlineData("source")]
    [InlineData("time")]
    [InlineData("overlap")]
    [InlineData("unit")]
    [InlineData("recipe")]
    [InlineData("sensor")]
    [InlineData("fingerprint")]
    public void RefuseNonComparableOrReusedInputs(string conflict)
    {
        Record(Baseline, 'A', 10, 1);
        Save();
        Record(Later, 'B', conflict switch { "time" => 10, "overlap" => 5, _ => 11 }, 2, conflict: conflict);
        Assert.Throws<InvalidDataException>(Compare);
        Assert.False(File.Exists(Report));
    }

    [Theory]
    [InlineData("SampleStandardDeviation", 2d, 23d)]
    [InlineData("MeanMovingRange", 2d, 23d)]
    [InlineData("SampleStandardDeviation", null, 8d)]
    [InlineData("SampleStandardDeviation", 2d, null)]
    [InlineData("SampleStandardDeviation", null, null)]
    public void CapabilityUsesOnlyTheApprovedBaselineAndApplicableLimits(string method, double? lower, double? upper)
    {
        var approval = StudyFixture(lower, upper);
        approval["sigmaMethod"] = method;
        var report = Analyze(approval);
        Assert.Equal("Analyzed", report["status"]!.GetValue<string>());
        Assert.False(report["authenticatedApproval"]!.GetValue<bool>());
        Assert.Equal(11, report["mean"]!.GetValue<double>(), 10);
        Assert.Equal(Math.Sqrt(2), report["sampleStandardDeviation"]!.GetValue<double>(), 10);
        Assert.Equal(2.2, report["meanMovingRange"]!.GetValue<double>(), 10);
        var sigma = method == "SampleStandardDeviation" ? Math.Sqrt(2) : 2.2 / 1.128;
        Assert.Equal(sigma, report["sigma"]!.GetValue<double>(), 10);
        Assert.Equal(11 + 3 * 2.2 / 1.128, report["individualUpperLimit"]!.GetValue<double>(), 10);
        Assert.Equal(2.2 * 3.267, report["rangeUpperLimit"]!.GetValue<double>(), 10);
        if (lower.HasValue && upper.HasValue)
        {
            Assert.Equal(21 / (6 * sigma), report["cp"]!.GetValue<double>(), 10);
            Assert.Equal(9 / (3 * sigma), report["cpk"]!.GetValue<double>(), 10);
            Assert.Null(report["cpu"]);
            Assert.Null(report["cpl"]);
        }
        else
        {
            Assert.Null(report["cp"]);
            Assert.Null(report["cpk"]);
            if (upper.HasValue) Assert.Equal(-1 / sigma, report["cpu"]!.GetValue<double>(), 10);
            else Assert.Null(report["cpu"]);
            if (lower.HasValue) Assert.Equal(3 / sigma, report["cpl"]!.GetValue<double>(), 10);
            else Assert.Null(report["cpl"]);
        }
    }

    [Fact]
    public void FollowUpSignalsKeepTheRecordedVerdictAndBreakAtExclusionsAndGaps()
    {
        var report = Analyze(StudyFixture());
        var observations = report["observations"]!;
        Assert.Equal(1, observations[6]!["movingRange"]!.GetValue<double>());
        Assert.True(observations[7]!["beyondIndividualLimit"]!.GetValue<bool>());
        Assert.True(observations[7]!["beyondRangeLimit"]!.GetValue<bool>());
        Assert.Equal("Fail", observations[7]!["stepStatus"]!.GetValue<string>());
        Assert.Null(observations[8]!["value"]);
        Assert.Null(observations[8]!["movingRange"]);
        Assert.Null(observations[9]!["movingRange"]);
        Assert.True(observations[10]!["gapBefore"]!.GetValue<bool>());
        Assert.Null(observations[10]!["movingRange"]);
        Assert.True(observations[10]!["beyondIndividualLimit"]!.GetValue<bool>());
        Assert.Equal("Pass", observations[10]!["stepStatus"]!.GetValue<string>());
    }

    [Theory]
    [InlineData("normality", "Analyzed")]
    [InlineData("stability", "Held")]
    [InlineData("independence", "Held")]
    [InlineData("sameProcess", "Held")]
    [InlineData("sampleSuitability", "Held")]
    [InlineData("missingEvidence", "Held")]
    [InlineData("missingGap", "Held")]
    [InlineData("excluded", "Held")]
    [InlineData("small", "InsufficientBaseline")]
    [InlineData("flat", "ZeroSigma")]
    [InlineData("trend", "UnstableBaseline")]
    public void UnqualifiedSamplesNeverProduceCapability(string problem, string status)
    {
        var plan = StudyFixture(problem: problem);
        if (plan[problem] is JsonObject evidence) evidence["confirmed"] = false;
        if (problem == "missingEvidence") plan["sampleSuitability"]!["evidenceId"] = " ";
        if (problem == "small") plan["minimumBaselineCount"] = 7;
        var report = Analyze(plan);
        Assert.Equal(status, report["status"]!.GetValue<string>());
        foreach (var key in new[] { "cp", "cpk", "cpu", "cpl" }) Assert.Null(report[key]);
        if (problem == "normality")
        {
            Assert.Equal("NormalityNotEstablished", report["capabilityStatus"]!.GetValue<string>());
            Assert.NotNull(report["individualUpperLimit"]);
        }
        if (status == "Held") Assert.Null(report["individualUpperLimit"]);
    }

    [Fact]
    public void ApprovalMustMatchExactFilesAndPredateTheFirstFollowUp()
    {
        var approval = StudyFixture();
        void Reject(Action<JsonNode> change)
        {
            var copy = approval.DeepClone();
            change(copy);
            Assert.Throws<InvalidDataException>(() => Analyze(copy));
            Assert.False(File.Exists(StudyReport));
        }
        Reject(p => p["baselineSha256"] = new string('F', 64));
        Reject(p => p["approvedAtUtc"] = DateTimeOffset.UnixEpoch.AddSeconds(5));
        Reject(p => p["approvedAtUtc"] = DateTimeOffset.UnixEpoch.AddSeconds(6));
        Reject(p => p["expiresAtUtc"] = DateTimeOffset.UnixEpoch.AddSeconds(19));
        Reject(p => p["approvalId"] = "");
        Reject(p => p["chartMethod"] = "custom");
        Reject(p => p["d4"] = 3);
        Reject(p => p["sigmaMethod"] = "auto");
        File.WriteAllText(Study, approval.ToJsonString());
        var digest = Hash(Study);
        File.AppendAllText(Study, " ");
        Assert.Throws<InvalidDataException>(() => ProcessReview.CompareStudy(Plan, Baseline, Later, Recipe, Study, digest, StudyReport));
        var baseline = File.ReadAllBytes(Plan);
        File.AppendAllText(Plan, " ");
        Assert.Throws<InvalidDataException>(() => Analyze(approval));
        File.WriteAllBytes(Plan, baseline);
        Assert.Equal("Analyzed", Analyze(approval)["status"]!.GetValue<string>());
        var report = Hash(StudyReport);
        Assert.Throws<IOException>(() => Analyze(approval));
        Assert.Equal(report, Hash(StudyReport));
        Assert.Equal(baseline, File.ReadAllBytes(Plan));
    }

    private JsonNode StudyFixture(double? lower = 2, double? upper = 23, string? problem = null)
    {
        double[] control = [10, 12, 9, 13, 11, 11];
        for (int i = 0; i < control.Length; i++)
        {
            var value = problem == "flat" ? 10 : problem == "trend" ? 10 + i : control[i];
            Record(Baseline, "ABCDEF"[i], i, value, problem == "excluded" && i == 2 ? ResultStatus.Error : ResultStatus.Pass);
        }
        Save(lower, upper, problem == "missingGap" ? null : 2);
        Record(Later, '1', 6, 12);
        Record(Later, '2', 7, 21, ResultStatus.Fail);
        Record(Later, '3', 8, 999, ResultStatus.Error);
        Record(Later, '4', 9, 13);
        Record(Later, '5', 19, 19);
        static object Confirmed(string id) => new { confirmed = true, evidenceId = $"synthetic-{id}" };
        return JsonSerializer.SerializeToNode(new
        {
            schemaVersion = 1, baselineSha256 = Hash(Plan), origin = "synthetic", processId = "example",
            operatorId = "fixture", approvalId = "simulation", approvedAtUtc = DateTimeOffset.UnixEpoch.AddSeconds(5.5),
            expiresAtUtc = DateTimeOffset.UnixEpoch.AddMinutes(1), sameProcess = Confirmed("process"),
            independence = Confirmed("independence"), stability = Confirmed("stability"), normality = Confirmed("normal"),
            sampleSuitability = Confirmed("sample"), sigmaMethod = "SampleStandardDeviation", minimumBaselineCount = 6,
            chartMethod = "IMR2-NIST-v1", d2 = 1.128, d3 = 0, d4 = 3.267, k = 3, consecutiveSideCount = 8, monotonicTrendCount = 6
        })!;
    }

    private JsonNode Analyze(JsonNode study)
    {
        File.WriteAllText(Study, study.ToJsonString());
        ProcessReview.CompareStudy(Plan, Baseline, Later, Recipe, Study, Hash(Study), StudyReport);
        return JsonNode.Parse(File.ReadAllText(StudyReport))!;
    }

    private static string Hash(string path) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));

    private void Save(double? lower = null, double? upper = null, double? gap = null) =>
        ProcessReview.SaveBaseline(Baseline, Recipe, measurement.Id, "PeakToValley", lower, upper, gap, Plan);

    private void Compare() => ProcessReview.Compare(Plan, Baseline, Later, Recipe, Report);

    private string Record(string directory, char key, int second, double? value, ResultStatus status = ResultStatus.Pass, string? conflict = null)
    {
        var path = Path.Combine(directory, key.ToString(), "run-record.json");
        var hash = new string(conflict == "source" ? 'A' : key, 64);
        var metric = new InspectionRunMetric("PeakToValley", MetricKind.Deviation, value ?? 0, conflict == "unit" ? "mm" : source.Unit, null);
        var result = new InspectionRunStepResult(0, measurement.Id, measurement.ToolId, "private", measurement.InputEntityIds, measurement.OutputEntityId,
            status, "private", 0, value.HasValue ? [metric] : [], [])
        {
            OutputContentSha256 = new string('E', 64),
            AlgorithmEvidence = new(ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                VisionSdkHeightMapInspection.PackageId, VisionSdkHeightMapInspection.PackageVersion),
            SemanticFingerprint = conflict == "fingerprint" ? new string('F', 64)
                : ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(measurement, hash, source.Unit, source.FrameId, [roi])
        };
        InspectionRunRecordJson.Write(path, new(InspectionRunRecord.CurrentSchemaVersion, conflict == "run" ? "A" : key.ToString(),
            DateTimeOffset.UnixEpoch.AddSeconds(second),
            new("tool-recipe", ToolRecipeDocument.CurrentSchemaVersion, Recipe, conflict == "recipe" ? new string('F', 64) : recipeHash),
            new(source.Id, source.Path, hash, source.ByteLength!.Value, source.Unit)
                { FrameId = source.FrameId, SensorId = conflict == "sensor" ? "other" : null },
            "private", status, "private", 0, [], [], "private", new("private", null, null, null, null, null))
        { WorkflowKind = RunRecordWorkflowKind.Inspection, Steps = [result] });
        return path;
    }
}
