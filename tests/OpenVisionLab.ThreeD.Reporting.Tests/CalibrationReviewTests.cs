using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using Xunit;

namespace OpenVisionLab.ThreeD.Reporting.Tests;

public sealed class CalibrationReviewTests : IDisposable
{
    private readonly string _root = ReportingTestRoot.Create(nameof(CalibrationReviewTests));
    private string Manifest => Path.Combine(_root, "manifest.json");
    private string Report => Path.Combine(_root, "report.html");
    private const string Step = "private-step";

    public void Dispose() => ReportingTestRoot.DeleteBestEffort(_root);

    [Fact]
    public void TypedHistoryKeepsRecordedVerdictsAfterExpiryAndRejectsRewrittenEvidence()
    {
        var files = Fixture(archive: true);
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        var original = files.Records.Select(Hash).ToArray();
        var result = CalibrationReview.Load(Manifest, files with { Records = files.Records.Reverse().ToArray() });
        Assert.Equal(("private-frame", "private-sensor", "mm", Step), (result.FrameId, result.SensorId, result.Unit, result.StepId));
        Assert.True(result.Certificate is { PitchX: 0.02, PitchY: 0.04, ScaleZ: 0.001, SignX: 1, SignY: -1, SignZ: -1,
            OriginX: 0, OriginY: 0, OriginZ: 0 });
        Assert.Equal(4, result.Periods.Count);
        Assert.All(result.Periods, p => Assert.True(p is { AtInspection: true, AtReview: false }));
        Assert.Collection(result.Rows,
            first => Assert.True(first is { Overall: ResultStatus.Pass, Step: ResultStatus.Pass, Mean: 9, Lower: 0, Upper: 10 }),
            second => Assert.True(second is { Overall: ResultStatus.Fail, Step: ResultStatus.Fail, Mean: 11, CertificateInRange: true }));
        Assert.Equal(1.4142135623730951, Assert.Single(result.Points).StandardDeviation!.Value, 10);
        Assert.Equal(original, files.Records.Select(Hash).ToArray());
        Assert.False(File.Exists(Report));
        File.AppendAllText(files.Certificate!, " ");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Load(Manifest, files));
    }

    [Fact]
    public void TypedPlanSeparatesPointBoundsFromSavedDecisionsAndRetainsMissingRepeats()
    {
        var (plan, files) = PlanFixture();
        var json = JsonNode.Parse(File.ReadAllText(plan))!;
        json["points"]![0]!["criticalMultiplier"] = 2;
        json["points"]![1]!["standardUncertainty"] = 0.01;
        File.WriteAllText(plan, json.ToJsonString());
        var hash = CalibrationReview.FreezePlan(plan, files, Manifest);
        var inputs = files with { Records = [Acquire(files, "A1", 16), Acquire(files, "A2", 18), Acquire(files, "B1", 23)] };
        var result = CalibrationReview.LoadPlan(Manifest, hash, plan, inputs);
        Assert.NotNull(result.FrozenAtUtc);
        Assert.Contains(result.Rows, r => r is { Level: "L2", Position: "P2", Step: ResultStatus.Fail, InRange: true });
        Assert.Contains(result.Rows, r => r is { Level: "L1", Position: "P1", Step: ResultStatus.Pass, InRange: false });
        Assert.Collection(result.Points,
            first => Assert.True(first is { MeanBias: -3, MaximumAbsoluteError: 4, StandardError: 1, LowerBound: -5, UpperBound: -1 }),
            second => Assert.True(second is { Recorded: 1, Expected: 2, Hold: "Incomplete", MeanBias: null, StandardDeviation: null }));
        Assert.False(File.Exists(Report));
        File.AppendAllText(plan, " ");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.LoadPlan(Manifest, hash, plan, inputs));
    }

    [Fact]
    public void IndependentReferencesPinAcquisitionsAndKeepBothRecordedVerdicts()
    {
        var files = Fixture();
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        CalibrationReview.Write(Manifest, files with { Records = files.Records.Reverse().ToArray() }, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("합성 시험 자료", html);
        Assert.Contains("실측 공차 판정 보류", html);
        Assert.Contains("<th>Calibration 성적서</th><td>적용 기간 내</td><td>적용 기간 내</td>", html);
        Assert.DoesNotContain("<strong>만료</strong>", html);
        Assert.Contains("+, −, −", html);
        Assert.Contains("0.02 / 0.04 mm", html);
        Assert.Contains("표본 표준편차 1.414214 mm", html.Replace("<span title=\"1.4142135623730951\">", "").Replace("</span>", ""));
        Assert.Contains("독립", html);
        Assert.Contains(">OK</td>", html);
        Assert.Contains(">NG</strong>", html);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("json", html);
        Assert.DoesNotContain("유효", html);
        Assert.Throws<IOException>(() => CalibrationReview.Write(Manifest, files, Report));
        Assert.Equal(html, File.ReadAllText(Report));
    }

    [Fact]
    public void RawOrMissingEvidenceKeepsTheSavedResultWithoutConferringPhysicalAccuracy()
    {
        var files = Fixture();
        var single = new CalibrationReviewFiles(files.Recipe, [files.Records[0]]);
        CalibrationReview.WriteTemplate(Step, single, Manifest);
        CalibrationReview.Write(Manifest, single, Report);
        Assert.Contains("Calibration 성적서 필요", File.ReadAllText(Report));
        var raw = Fixture(true);
        var rawManifest = Path.Combine(_root, "raw-list.json");
        var rawReport = Path.Combine(_root, "raw.html");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, raw with { Certificate = files.Certificate }, rawManifest));
        CalibrationReview.WriteTemplate(Step, raw, rawManifest);
        CalibrationReview.Write(rawManifest, raw, rawReport);
        var html = File.ReadAllText(rawReport);
        Assert.Contains("원본 높이값 · Calibration 미적용", html);
        Assert.Contains("실제 치수 공차 미적용", html);
        Assert.DoesNotContain(" mm", html);
        Assert.Contains(">NG</strong>", html);
    }

    [Fact]
    public void MismatchedExpiredFutureOrReplayedEvidenceCannotBeBound()
    {
        var files = Fixture();
        var certificateOnly = files with { Reference = null, Budget = null };
        var referenceOnly = files with { Budget = null };
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, files with { Records = [files.Records[0], files.Records[0]] }, Manifest));
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, certificateOnly, Manifest));

        void Reject(CalibrationReviewFiles inputs, string path, Action<JsonNode> change)
        {
            var original = File.ReadAllText(path);
            var json = JsonNode.Parse(original)!;
            change(json);
            File.WriteAllText(path, json.ToJsonString());
            Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, inputs, Manifest));
            Assert.False(File.Exists(Manifest));
            File.WriteAllText(path, original);
        }

        var one = certificateOnly with { Records = [files.Records[0]] };
        foreach (var name in new[] { "frameId", "calibrationId", "sensorId" })
            Reject(one, files.Certificate!, node => node[name] = "foreign");
        foreach (var name in new[] { "pitchX", "pitchY", "scaleZ", "signX", "signY", "signZ" })
            Reject(one, files.Certificate!, node => node[name] = 0);
        Reject(one, files.Certificate!, node => node["unit"] = "µm");
        Reject(referenceOnly, files.Reference!, node => node["unit"] = "μm");
        Reject(files, files.Budget!, node => node["unit"] = "um");
        Reject(files, files.Records[0], node => node["Steps"]![0]!["Metrics"]!.AsArray()
            .Single(m => m!["Name"]!.GetValue<string>() == "Mean")!["Unit"] = "µm");
        Reject(one, files.Certificate!, node => node["expiresAtUtc"] = DateTimeOffset.UtcNow.AddDays(-1));
        var first = InspectionRunRecordJson.ReadEvidence(files.Records[0]).RecordedAtUtc;
        var last = InspectionRunRecordJson.ReadEvidence(files.Records[1]).RecordedAtUtc;
        Reject(one, files.Certificate!, node => node["validFromUtc"] = first.AddTicks(1));
        Reject(referenceOnly, files.Reference!, node => node["validFromUtc"] = first.AddTicks(1));
        Reject(referenceOnly, files.Reference!, node => node["expiresAtUtc"] = last);
        Reject(files, files.Budget!, node => node["expiresAtUtc"] = last);
        Reject(files, files.Records[1], node => node["RecordedAtUtc"] = DateTimeOffset.UtcNow.AddHours(1));
        Reject(referenceOnly, files.Reference!, node => node["acquisitions"]![1]!["sourceQualitySha256"] = new string('A', 64));
        Reject(referenceOnly, files.Reference!, node => node["acquisitions"]![1]!["sourceSha256"] = new string('A', 64));
        Reject(referenceOnly, files.Reference!, node => node["standardUncertainty"] = -1);
        Reject(files, files.Budget!, node => node["approvedAtUtc"] = DateTimeOffset.UtcNow);
        Reject(files, files.Budget!, node => node["lowerLimit"] = -1);
        Reject(files, files.Budget!, node => node["coverageFactor"] = 0);
        Reject(files, files.Budget!, node => node["correlation"] = "correlated");
        Reject(files, files.Records[0], node => node["Steps"]![0]!["SemanticFingerprint"] = new string('A', 64));
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        File.AppendAllText(files.Budget!, " ");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Write(Manifest, files, Report));
        Assert.False(File.Exists(Report));
    }

    [Fact]
    public void PinnedPreviousSdkHistoryKeepsVerdictsButCannotCreateANewManifest()
    {
        var files = PreviousSdkHistory();
        var original = files.Records.Select(Hash).ToArray();
        var result = CalibrationReview.Load(Manifest, files);
        Assert.Collection(result.Rows,
            first => Assert.True(first is { Step: ResultStatus.Pass, Mean: 9 }),
            second => Assert.True(second is { Step: ResultStatus.Fail, Mean: 11 }));
        CalibrationReview.Write(Manifest, files, Report);
        Assert.Contains("NG", File.ReadAllText(Report));
        Assert.Equal(original, files.Records.Select(Hash).ToArray());

        var output = Path.Combine(_root, "new.json");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, files, output));
        Assert.False(File.Exists(output));
        File.AppendAllText(files.Records[1], " ");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Load(Manifest, files));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void PinnedHistoryRejectsMixedSdkOrWrongFingerprint(bool mixed, bool wrongFingerprint)
    {
        var files = PreviousSdkHistory(mixed, wrongFingerprint);
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Load(Manifest, files));
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Write(Manifest, files, Report));
        Assert.False(File.Exists(Report));
    }

    private CalibrationReviewFiles PreviousSdkHistory(bool mixed = false, bool wrongFingerprint = false)
    {
        const string version = "3.6.0-dev.29";
        var files = Fixture(archive: true);
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        var manifest = JsonNode.Parse(File.ReadAllText(Manifest))!;
        for (var i = 0; i < (mixed ? 1 : files.Records.Count); i++)
        {
            var path = files.Records[i];
            var record = InspectionRunRecordJson.ReadEvidence(path);
            var recipe = ToolRecipeDocumentStore.LoadForInspectionReview(files.Recipe, record, out _);
            var step = Assert.Single(record.Steps!);
            var fingerprint = wrongFingerprint ? step.SemanticFingerprint! :
                ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    Assert.Single(recipe.Steps), record.Source.Sha256, record.Source.Unit,
                    recipe.Source.FrameId, recipe.Selections!, sdkVersion: version);
            var roi = Assert.IsType<InspectionAppliedMeasurementRoi>(step.AppliedMeasurementRoi);
            var legacy = step with
            {
                AlgorithmEvidence = step.AlgorithmEvidence! with { SdkPackageVersion = version },
                SemanticFingerprint = fingerprint,
                AppliedMeasurementRoi = roi with
                {
                    EvidenceSha256 = roi.ComputeDigest(step.Id, step.ToolId, step.OutputEntityId, fingerprint)
                }
            };
            InspectionRunRecordJson.Write(path, record with { Steps = [legacy] });
            // Re-pin each edited record so the negative cases exercise the SDK checks, not a stale file hash.
            manifest["records"]![i]!["recordSha256"] = Hash(path);
        }
        File.WriteAllText(Manifest, manifest.ToJsonString());
        return files;
    }

    [Fact]
    public void ExpiredHistoryCanBeReviewedButCannotAuthorizeAnotherInspection()
    {
        var files = Fixture(archive: true);
        var first = InspectionRunRecordJson.ReadEvidence(files.Records[0]);
        var recipe = ToolRecipeDocumentStore.LoadForInspectionReview(files.Recipe, first, out _);
        var expiry = recipe.Source.MeasurementEvidence!.ExpiresAtUtc!.Value;
        Assert.Throws<InvalidDataException>(() => ToolRecipeDocumentStore.Load(files.Recipe));
        Assert.False(ToolRecipeValidator.ValidateForStorage(recipe).IsValid);
        Assert.False(ToolRecipeValidator.ValidateForStepExecution(recipe, Step).IsValid);
        Assert.False(ToolRecipeOrderedGraphExecution.CanExecute(recipe, out var error));
        Assert.Contains("expired", error);

        var second = InspectionRunRecordJson.ReadEvidence(files.Records[1]);
        foreach (var time in new[] { expiry, expiry.AddTicks(1) })
        {
            InspectionRunRecordJson.Write(files.Records[1], second with { RecordedAtUtc = time });
            Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, files, Manifest));
            Assert.False(File.Exists(Manifest));
        }
        InspectionRunRecordJson.Write(files.Records[1], second);
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        CalibrationReview.Write(Manifest, files, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("검토 시각 (UTC)", html);
        Assert.Contains("과거 기록 검토 전용", html);
        foreach (var label in new[] { "Calibration 성적서", "기준 시편", "불확도 예산" })
            Assert.Contains($"<th>{label}</th><td>적용 기간 내</td><td><strong>만료</strong>", html);
        Assert.Contains("실측 공차 판정 보류", html);
        Assert.Contains(">NG</strong>", html);
        Assert.Contains(">OK</td>", html);
        Assert.Throws<InvalidDataException>(() => ToolRecipeDocumentStore.Load(files.Recipe));
    }

    [Fact]
    public void IndependentExpiryAndMicrometreAxesStayBoundToTheSuppliedDocuments()
    {
        var files = Fixture(unit: "µm");
        var certificate = JsonNode.Parse(File.ReadAllText(files.Certificate!))!;
        certificate["unit"] = "mm";
        File.WriteAllText(files.Certificate!, certificate.ToJsonString());
        var single = new CalibrationReviewFiles(files.Recipe, [files.Records[0]], files.Certificate);
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, single, Manifest));

        certificate["unit"] = "µm";
        certificate["signX"] = -1;
        certificate["signY"] = 1;
        certificate["originZ"] = -4;
        File.WriteAllText(files.Certificate!, certificate.ToJsonString());
        var reference = JsonNode.Parse(File.ReadAllText(files.Reference!))!;
        reference["certificateSha256"] = Hash(files.Certificate!);
        File.WriteAllText(files.Reference!, reference.ToJsonString());
        var budget = JsonNode.Parse(File.ReadAllText(files.Budget!))!;
        budget["referenceSha256"] = Hash(files.Reference!);
        budget["approvedAtUtc"] = InspectionRunRecordJson.ReadEvidence(files.Records[0]).RecordedAtUtc;
        budget["expiresAtUtc"] = InspectionRunRecordJson.ReadEvidence(files.Records[1]).RecordedAtUtc.AddTicks(1);
        File.WriteAllText(files.Budget!, budget.ToJsonString());
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        CalibrationReview.Write(Manifest, files, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("<th>불확도 예산</th><td>적용 기간 내</td><td><strong>만료</strong>", html);
        Assert.Contains("<th>기준 시편</th><td>적용 기간 내</td><td>적용 기간 내</td>", html);
        Assert.Contains("0.02 / 0.04 µm", html);
        Assert.Contains("0.001 µm / 원본 높이 단위", html);
        Assert.Contains("−, +, −", html);
        Assert.Contains("0, 0, -4 µm", html);
        Assert.DoesNotContain(" mm", html);
    }

    [Fact]
    public void AboveBudgetAndCorrelatedFieldsStayDescriptive()
    {
        var files = Fixture();
        var budget = JsonNode.Parse(File.ReadAllText(files.Budget!))!;
        budget["correlation"] = "correlated";
        budget["covariances"] = JsonSerializer.SerializeToNode(new
        {
            pitchCalibration = 0.0001, pitchDatum = 0, pitchRepeatability = 0,
            calibrationDatum = 0, calibrationRepeatability = 0, datumRepeatability = -0.0001
        });
        budget["maxReferenceUncertainty"] = 0.005;
        File.WriteAllText(files.Budget!, budget.ToJsonString());
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        CalibrationReview.Write(Manifest, files, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("기준 시편의 불확도 상한 초과", html);
        Assert.Contains("상관 · 공분산 단위 mm²", html);
        Assert.Contains("단위 환산·불확도 전파·판정 변경 없음", html);
        Assert.Contains(">NG</strong>", html);
    }

    [Theory]
    [InlineData(false, -1, "0.05612486", "0.1122497")]
    [InlineData(true, -1, "0.05310367", "0.1062073")]
    [InlineData(true, 1, "0.06115554", "0.1223111")]
    public void SignedSensitivityAndCovarianceUseOnlyTheFourBudgetComponents(bool correlated, int coefficient,
        string combined, string expanded)
    {
        var files = Fixture();
        var budget = PropagationBudget(files);
        budget["sensitivities"]!["calibration"] = coefficient;
        if (correlated)
        {
            budget["correlation"] = "correlated";
            budget["covariances"] = Covariances(.0001, .00003, .00002, -.00002, .00004, -.00001);
        }
        var html = Review(files, budget);
        Assert.Contains($">{combined}</span> mm", html);
        Assert.Contains($">{expanded}</span> mm", html);
        Assert.Contains("확장불확도 ±", html);
        Assert.Contains("두 한계 사이", html);
        Assert.Contains("구간 전체가 상한 초과", html);
        Assert.Contains("합성 계산에 따로 더하지 않습니다", html);
        Assert.DoesNotContain("95%", html);
        Assert.DoesNotContain("불확도 전파·판정 변경 없음", html);
        Assert.Contains("저장된 단계 판정\">OK", html);
        Assert.Contains("저장된 단계 판정\"><strong>NG", html);
        Assert.Contains("실측 공차 판정 보류", html);
        File.AppendAllText(files.Budget!, " ");
        var another = Path.Combine(_root, "changed.html");
        Assert.Throws<InvalidDataException>(() => CalibrationReview.Write(Manifest, files, another));
        Assert.False(File.Exists(another));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExpandedBoundsTouchBothLimitsWithoutChangingDecisions(bool correlated)
    {
        var files = Fixture(firstSample: 11, secondSample: 19);
        var budget = PropagationBudget(files);
        budget["standardUncertainties"] = Components(.5, correlated ? .5 : 0, 0, 0);
        budget["sensitivities"] = Components(1, -1, 0, 0);
        if (correlated)
        {
            budget["correlation"] = "correlated";
            budget["covariances"] = Covariances(.125, 0, 0, 0, 0, 0);
        }
        var html = Review(files, budget);
        Assert.Contains("합성 표준불확도 0.5 mm · 확장불확도 ±1 mm", html);
        Assert.Contains("확장불확도 구간\">0 ~ 2</td><td data-label=\"공차 경계\">하한 포함", html);
        Assert.Contains("확장불확도 구간\">8 ~ 10</td><td data-label=\"공차 경계\">상한 포함", html);
        Assert.DoesNotContain("<strong>NG</strong>", html);
    }

    [Theory]
    [InlineData("expiry", "검사 당시 Calibration 만료일 미기록")]
    [InlineData("reference", "기준 시편의 불확도 상한 초과")]
    [InlineData("range", "측정값이 Calibration 범위를 벗어남")]
    public void UnqualifiedEvidenceWithholdsTheIntervals(string reason, string message)
    {
        var files = Fixture(secondSample: reason == "range" ? 31 : 21, missingExpiry: reason == "expiry");
        var budget = PropagationBudget(files);
        if (reason == "reference") budget["maxReferenceUncertainty"] = .005;
        var html = Review(files, budget);
        Assert.All(CalibrationReview.Load(Manifest, files).Rows, row => Assert.Null(row.Interval));
        Assert.Contains("불확도 검토 보류 · " + message, html);
        Assert.DoesNotContain("합성 표준불확도", html);
        Assert.DoesNotContain("확장불확도 구간", html);
        Assert.Contains("<strong>NG</strong>", html);
    }

    [Fact]
    public void ImpossibleCovarianceOrUnspecifiedCoefficientsCannotBePinned()
    {
        var files = Fixture();
        var valid = PropagationBudget(files);
        void Reject(Action<JsonNode> change)
        {
            var invalid = valid.DeepClone();
            change(invalid);
            File.WriteAllText(files.Budget!, invalid.ToJsonString());
            Assert.Throws<InvalidDataException>(() => CalibrationReview.WriteTemplate(Step, files, Manifest));
            Assert.False(File.Exists(Manifest));
        }
        Reject(b => b["schemaVersion"] = 1);
        Reject(b => b["referenceTreatment"] = "add");
        Reject(b => b.AsObject().Remove("sensitivities"));
        Reject(b => b.AsObject().Remove("referenceTreatment"));
        Reject(b =>
        {
            b["correlation"] = "correlated";
            b["standardUncertainties"] = Components(1, 1, 1, 1);
            b["covariances"] = Covariances(.9, .9, 0, -.9, 0, 0);
        });
        Reject(b =>
        {
            b["correlation"] = "correlated";
            b["standardUncertainties"] = Components(0, 1, 1, 1);
            b["covariances"] = Covariances(.1, 0, 0, 0, 0, 0);
        });
        var missing = valid.DeepClone();
        missing["sensitivities"]!.AsObject().Remove("pitch");
        File.WriteAllText(files.Budget!, missing.ToJsonString());
        Assert.Throws<JsonException>(() => CalibrationReview.WriteTemplate(Step, files, Manifest));
        Assert.False(File.Exists(Manifest));
        Assert.Contains("확장불확도 ±", Review(files, valid));
    }

    private static JsonNode PropagationBudget(CalibrationReviewFiles files)
    {
        var budget = JsonNode.Parse(File.ReadAllText(files.Budget!))!;
        budget["schemaVersion"] = 2;
        budget["referenceTreatment"] = "eligibility-only";
        budget["sensitivities"] = Components(2, -1, .5, 1);
        return budget;
    }

    private static JsonNode Components(double pitch, double calibration, double datum, double repeatability) =>
        JsonSerializer.SerializeToNode(new { pitch, calibration, datum, repeatability })!;

    private static JsonNode Covariances(double pitchCalibration, double pitchDatum, double pitchRepeatability,
        double calibrationDatum, double calibrationRepeatability, double datumRepeatability) =>
        JsonSerializer.SerializeToNode(new { pitchCalibration, pitchDatum, pitchRepeatability,
            calibrationDatum, calibrationRepeatability, datumRepeatability })!;

    private string Review(CalibrationReviewFiles files, JsonNode budget)
    {
        File.WriteAllText(files.Budget!, budget.ToJsonString());
        CalibrationReview.WriteTemplate(Step, files, Manifest);
        CalibrationReview.Write(Manifest, files, Report);
        return File.ReadAllText(Report);
    }

    [Theory]
    [InlineData(9d)]
    [InlineData(11d)]
    public void PlannedReviewRejectsMeanOutsideRecordedExtremaAndRecovers(double changedMean)
    {
        var (plan, files) = PlanFixture();
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        var first = Acquire(files, "A1", 20);
        var second = Acquire(files, "A2", 22);
        var original = File.ReadAllBytes(first);
        var record = InspectionRunRecordJson.ReadEvidence(first);
        var step = Assert.Single(record.Steps!);
        Assert.Equal(10d, step.Metrics.Single(m => m.Name == "Minimum").Value);
        Assert.Equal(10d, step.Metrics.Single(m => m.Name == "Maximum").Value);
        var changed = step with
        {
            Metrics = step.Metrics.Select(m => m.Name == "Mean" ? m with { Value = changedMean } : m).ToArray()
        };
        InspectionRunRecordJson.Write(first, record with { Steps = [changed] });
        var inputs = files with { Records = [first, second] };
        Assert.Throws<InvalidDataException>(() => CalibrationReview.LoadPlan(Manifest, digest, plan, inputs));
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WritePlanReview(Manifest, digest, plan, inputs, Report));
        Assert.False(File.Exists(Report));

        File.WriteAllBytes(first, original);
        var restored = CalibrationReview.LoadPlan(Manifest, digest, plan, inputs);
        Assert.Contains(restored.Rows, r => r is { Mean: 10, Step: ResultStatus.Pass });
        Assert.Contains(restored.Rows, r => r is { Mean: 12, Step: ResultStatus.Fail });
        Assert.Equal(digest, Hash(Manifest));
    }

    [Fact]
    public void PlannedRepeatsUseNamedSlotsAndKeepRecordedVerdictsSeparateFromReferenceBounds()
    {
        var (plan, files) = PlanFixture();
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        Assert.Equal(Hash(Manifest), digest);
        var first = Acquire(files, "A1", 20);
        var second = Acquire(files, "A2", 22);
        var third = Acquire(files, "B1", 23);
        var partial = files with { Records = [third, second, first] };
        var original = Hash(second);
        CalibrationReview.WritePlanReview(Manifest, digest, plan, partial, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("기록 3 / 4건", html);
        Assert.DoesNotContain("평균 편향", html);
        Assert.DoesNotContain("편향 계산 보류", html);
        Assert.Contains("기록 2 / 2건 · 표본 표준편차", html);
        Assert.Contains("1.414214", html);
        Assert.Contains("기록 1 / 2건 · 반복 측정 필요", html);
        Assert.DoesNotContain("0.7071068", html);
        Assert.Contains("실측 공차 판정 보류", html);
        Assert.Contains("기준 불확도 미기록", html);
        Assert.Contains("기록 없음", html);
        Assert.Contains("범위 내</td><td data-label=\"단계 판정\">OK", html);
        Assert.Contains("범위 밖</strong></td><td data-label=\"단계 판정\"><strong>NG", html);
        Assert.Contains("보류</td><td data-label=\"단계 판정\"><strong>NG", html);
        Assert.DoesNotContain("private", html);
        Assert.DoesNotContain("C3D", html);
        Assert.DoesNotContain(digest, html);
        var full = files with { Records = [.. partial.Records, Acquire(files, "B2", 24)] };
        Assert.Throws<IOException>(() => CalibrationReview.WritePlanReview(Manifest, digest, plan, full, Report));
        Assert.Equal(html, File.ReadAllText(Report));
        var next = Path.Combine(_root, "full.html");
        CalibrationReview.WritePlanReview(Manifest, digest, plan, full, next);
        Assert.Contains("기록 4 / 4건", File.ReadAllText(next));
        Assert.Contains("0.7071068", File.ReadAllText(next));
        Assert.DoesNotContain("기록 없음", File.ReadAllText(next));
        Assert.Equal(original, Hash(second));
    }

    [Fact]
    public void FrozenMultipliersUseAllPlannedMeansIncludingNgAndReportSignedIntervalsPerPosition()
    {
        var (plan, files) = PlanFixture();
        var json = JsonNode.Parse(File.ReadAllText(plan))!;
        json["points"]![0]!["criticalMultiplier"] = 2;
        json["points"]![1]!["criticalMultiplier"] = 3;
        json["points"]![1]!["standardUncertainty"] = 0.01;
        var original = json.ToJsonString();
        File.WriteAllText(plan, original);
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        var first = Acquire(files, "A1", 16);
        var second = Acquire(files, "A2", 18);
        var third = Acquire(files, "B1", 22);
        var fourth = Acquire(files, "B2", 26);
        var partial = files with { Records = [third, second, first] };
        json["points"]![1]!["criticalMultiplier"] = 2;
        File.WriteAllText(plan, json.ToJsonString());
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WritePlanReview(Manifest, digest, plan, partial, Report));
        Assert.False(File.Exists(Report));
        File.WriteAllText(plan, original);
        CalibrationReview.WritePlanReview(Manifest, digest, plan, partial, Report);
        var html = File.ReadAllText(Report);
        // Errors -4, -2 against 10 mm. The incomplete second location contributes no estimate.
        Assert.Contains("평균 편향 -3 mm · 최대 절대오차 4 mm · 표준오차 1 mm", html);
        Assert.Contains("평균 편향 구간 -5 ~ -1 mm · 표준오차 배수 2", html);
        Assert.Contains("편향 계산 보류 · 반복 측정 필요", html);
        Assert.DoesNotContain("표준오차 배수 3", html);

        var full = files with { Records = [fourth, third, second, first] };
        var next = Path.Combine(_root, "full.html");
        CalibrationReview.WritePlanReview(Manifest, digest, plan, full, next);
        html = File.ReadAllText(next);
        // Errors -1, +3 against 13 mm. The second measurement also exceeds the study limit.
        Assert.Contains("평균 편향 1 mm · 최대 절대오차 3 mm · 표준오차 2 mm", html);
        Assert.Contains("평균 편향 구간 -5 ~ 7 mm · 표준오차 배수 3", html);
        Assert.Contains("범위 밖</strong></td><td data-label=\"단계 판정\"><strong>NG", html);
        Assert.Contains("실측 공차 판정 보류", html);
        Assert.Contains("기준 시편 불확도 미포함", html);
        Assert.DoesNotContain("편향 계산 보류", html);
        Assert.DoesNotContain("95%", html);
    }

    [Theory]
    [InlineData(null, 22, 2, "기준 불확도 미기록")]
    [InlineData(0.02, 22, 2, "기준 불확도 상한 초과")]
    [InlineData(0.01, 31, 2, "Calibration 범위 밖")]
    [InlineData(0.01, 24, double.MaxValue, "편향 계산 불가")]
    public void BiasRequiresQualifiedRepeatsAndFiniteInterval(double? uncertainty, int value, double multiplier, string reason)
    {
        var (plan, files) = PlanFixture();
        var json = JsonNode.Parse(File.ReadAllText(plan))!;
        json["points"]![0]!["standardUncertainty"] = uncertainty;
        json["points"]![0]!["criticalMultiplier"] = multiplier;
        File.WriteAllText(plan, json.ToJsonString());
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        var full = files with { Records = [Acquire(files, "A1", 20), Acquire(files, "A2", value)] };
        CalibrationReview.WritePlanReview(Manifest, digest, plan, full, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains(reason, html);
        Assert.DoesNotContain("평균 편향", html);
        Assert.DoesNotContain("NaN", html);
        Assert.Contains(">NG</strong>", html);
    }

    [Fact]
    public void PlanRejectsDriftOldRecordsReplayUnknownSlotsAndIncompatibleProvenance()
    {
        var (plan, files) = PlanFixture();
        var early = Acquire(files, "B2", 24);
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        var first = Acquire(files, "A1", 20);
        var second = Acquire(files, "A2", 22);
        void Reject(params string[] paths)
        {
            Assert.Throws<InvalidDataException>(() =>
                CalibrationReview.WritePlanReview(Manifest, digest, plan, files with { Records = paths }, Report));
            Assert.False(File.Exists(Report));
        }

        Reject(early);
        Reject(first, first);
        Reject(first, Acquire(files, "B1", 20));
        Reject(Acquire(files, "B1", 19));
        Reject(Acquire(files, "Unknown", 25));
        var record = InspectionRunRecordJson.ReadEvidence(second);
        var prior = InspectionRunRecordJson.ReadEvidence(first);
        var frozen = JsonNode.Parse(File.ReadAllText(Manifest))!["frozenAtUtc"]!.GetValue<DateTimeOffset>();
        foreach (var changed in new[]
        {
            record with { RecordedAtUtc = frozen },
            record with { RunId = prior.RunId },
            record with { Source = record.Source with { Path = prior.Source.Path } },
            record with { Recipe = record.Recipe with { Sha256 = new string('B', 64) } },
            record with { SourceQualityEvidence = InspectionRunSourceQualityEvidence.Unavailable("Missing") }
        })
        {
            InspectionRunRecordJson.Write(second, changed);
            Reject(first, second);
        }
        InspectionRunRecordJson.Write(second, record);
        foreach (var path in new[] { files.Recipe, files.Certificate!, plan, Manifest })
        {
            var bytes = File.ReadAllBytes(path);
            File.AppendAllText(path, " ");
            Reject(first);
            File.WriteAllBytes(path, bytes);
        }
        CalibrationReview.WritePlanReview(Manifest, digest, plan, files with { Records = [first, second] }, Report);
        Assert.Contains("기록 2 / 4건", File.ReadAllText(Report));
    }

    [Fact]
    public void InvalidPlansLeaveNoReceiptAndExcessReferenceUncertaintyHoldsTheComparison()
    {
        var (plan, files) = PlanFixture();
        var original = File.ReadAllText(plan);
        void Reject(Action<JsonNode> change)
        {
            var json = JsonNode.Parse(original)!;
            change(json);
            File.WriteAllText(plan, json.ToJsonString());
            Assert.Throws<InvalidDataException>(() => CalibrationReview.FreezePlan(plan, files, Manifest));
            Assert.False(File.Exists(Manifest));
        }

        Reject(j => j["upperLimit"] = 11);
        Reject(j => j["unit"] = "µm");
        Reject(j => j["expiresAtUtc"] = DateTimeOffset.UtcNow);
        Reject(j => j["points"]![0]!["position"] = " ");
        Reject(j => j["points"]![0]!["minimumAccepted"] = 11);
        Reject(j => j["points"]![0]!["maximumAccepted"] = 21);
        Reject(j => j["points"]![0]!["criticalMultiplier"] = 0);
        Reject(j => j["points"]![1]!["criticalMultiplier"] = -1);
        Reject(j => j["points"]![0]!["sourceFiles"]![0] = "../a.C3D");
        Reject(j => j["points"]![0]!["sourceFiles"]![0] = "b2.c3d");
        Reject(j => j["points"]![0]!["sourceFiles"]!.AsArray().RemoveAt(0));
        Reject(j => j["points"]![1]!["level"] = "L1");
        Reject(j => j["points"]![1] = j["points"]![0]!.DeepClone());

        var valid = JsonNode.Parse(original)!;
        valid["maxReferenceUncertainty"] = 0.005;
        File.WriteAllText(plan, valid.ToJsonString());
        var digest = CalibrationReview.FreezePlan(plan, files, Manifest);
        CalibrationReview.WritePlanReview(Manifest, digest, plan, files with { Records = [Acquire(files, "A1", 20)] }, Report);
        var html = File.ReadAllText(Report);
        Assert.Contains("기준 불확도 상한 초과", html);
        Assert.Contains("<th>허용 범위 내 여부</th>", html);
        Assert.DoesNotContain(">범위 내</td>", html);
        Assert.Contains(">OK</td>", html);
    }

    [Fact]
    public void ExpectedCalibrationRejectsRehashedAxisDriftBeforeFreezeAndPreservesOriginalPlan()
    {
        var (path, files) = PlanFixture();
        var certificate = files.Certificate!;
        var original = File.ReadAllBytes(certificate);
        var plan = JsonNode.Parse(File.ReadAllText(path))!;
        plan["expectedCalibration"] = JsonSerializer.SerializeToNode(new
        {
            evidenceId = "independent-drawing-A", sensorId = "private-sensor", calibrationId = "private-calibration",
            frameId = "private-frame", unit = "mm", pitchX = 0.02, pitchY = 0.04, scaleZ = 0.001,
            signX = 1, signY = -1, signZ = -1, originX = 0, originY = 0, originZ = 0
        });
        var valid = plan.ToJsonString();
        void Freeze() => CalibrationReview.FreezePlan(path, files, Manifest);
        void RejectCertificate(Action<JsonNode> edit)
        {
            var changed = JsonNode.Parse(original)!;
            edit(changed);
            File.WriteAllText(certificate, changed.ToJsonString());
            plan["certificateSha256"] = Hash(certificate);
            File.WriteAllText(path, plan.ToJsonString());
            Assert.Throws<InvalidDataException>(Freeze);
            Assert.False(File.Exists(Manifest));
        }

        RejectCertificate(c => { c["pitchX"] = 0.04; c["pitchY"] = 0.02; });
        RejectCertificate(c => c["scaleZ"] = 1);
        RejectCertificate(c => c["signX"] = -1);
        RejectCertificate(c => c["signY"] = 1);
        RejectCertificate(c => c["signZ"] = 1);
        foreach (var key in new[] { "originX", "originY", "originZ" }) RejectCertificate(c => c[key] = 1);
        File.WriteAllBytes(certificate, original);
        foreach (var key in new[] { "sensorId", "calibrationId", "frameId", "unit", "evidenceId" })
        {
            var changed = JsonNode.Parse(valid)!;
            changed["expectedCalibration"]![key] = key == "evidenceId" ? "private-calibration" : key == "unit" ? "µm" : "foreign";
            File.WriteAllText(path, changed.ToJsonString());
            Assert.Throws<InvalidDataException>(Freeze);
        }
        var incomplete = JsonNode.Parse(valid)!;
        incomplete["expectedCalibration"]!.AsObject().Remove("originY");
        File.WriteAllText(path, incomplete.ToJsonString());
        Assert.Throws<JsonException>(Freeze);
        File.WriteAllText(path, valid);
        var receipt = CalibrationReview.FreezePlan(path, files, Manifest);
        var recorded = files with { Records = [Acquire(files, "A1", 20), Acquire(files, "A2", 22)] };
        var altered = JsonNode.Parse(valid)!.AsObject();
        altered.Remove("expectedCalibration");
        File.WriteAllText(path, altered.ToJsonString());
        Assert.Throws<InvalidDataException>(() => CalibrationReview.WritePlanReview(Manifest, receipt, path, recorded, Report));
        Assert.False(File.Exists(Report));
        File.WriteAllText(path, valid);
        CalibrationReview.WritePlanReview(Manifest, receipt, path, recorded, Report);
        Assert.Contains("기록 2 / 4건", File.ReadAllText(Report));
        Assert.Equal(original, File.ReadAllBytes(certificate));
        Assert.Equal(valid, File.ReadAllText(path));
    }

    private (string Plan, CalibrationReviewFiles Files) PlanFixture()
    {
        var source = Fixture();
        var path = Path.Combine(_root, "plan.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, recipeSha256 = Hash(source.Recipe), certificateSha256 = Hash(source.Certificate!),
            stepId = Step, unit = "mm", validFromUtc = DateTimeOffset.UtcNow.AddDays(-1), expiresAtUtc = DateTimeOffset.UtcNow.AddDays(2),
            lowerLimit = 0, upperLimit = 10, maxReferenceUncertainty = 0.01,
            points = new[]
            {
                new { level = "L1", position = "P1", thickness = 10, standardUncertainty = (double?)0.01,
                    minimumAccepted = 9, maximumAccepted = 10, sourceFiles = new[] { "A1.C3D", "A2.C3D" } },
                new { level = "L2", position = "P2", thickness = 13, standardUncertainty = (double?)null,
                    minimumAccepted = 12, maximumAccepted = 14, sourceFiles = new[] { "B1.C3D", "B2.C3D" } }
            }
        }));
        return (path, new(source.Recipe, [], source.Certificate));
    }

    private string Acquire(CalibrationReviewFiles files, string name, int value)
    {
        var recipe = ToolRecipeDocumentStore.Load(files.Recipe);
        var path = Path.Combine(_root, name + ".C3D");
        var snapshot = Sample(value, recipe.Source.Unit, recipe.Source.FrameId);
        snapshot.SaveC3D(path);
        var quality = C3DSourceQualityAnalyzer.Create(snapshot, measurementEvidence: recipe.Source.MeasurementEvidence,
            sourceSensorId: recipe.Source.SensorId);
        var graph = ToolRecipeOrderedGraphExecution.Execute(recipe, path, quality);
        var identity = OrderedRunRecordIdentity.Create(files.Recipe, path) with { RunId = Guid.NewGuid().ToString("N") };
        var record = OrderedRunRecordFactory.Create(identity, recipe, graph, "NotCompared", new("private", null, null, null, null, null));
        InspectionRunRecordJson.Write(path + ".json", record);
        return path + ".json";
    }

    private static C3DHeightFieldSnapshot Sample(int value, string unit, string frame) =>
        C3DHeightFieldSnapshot.CreateForVerification("private-source", 4, 4,
            [10, 10, 10, 10, 10, 10, 10, 10, value, value, value, value, value, value, value, value], unit, frame);

    private CalibrationReviewFiles Fixture(bool raw = false, bool archive = false, string unit = "mm",
        int firstSample = 19, int secondSample = 21, bool missingExpiry = false)
    {
        var prefix = Path.Combine(_root, raw ? "raw-" : "physical-");
        if (raw) unit = "raw-height";
        const string frame = "private-frame";
        var sensor = raw ? null : "private-sensor";
        var now = DateTimeOffset.UtcNow;
        var from = now.AddDays(-10);
        var until = now.AddDays(10);
        var evidence = raw ? HeightMeasurementEvidence.RawHeight()
            : HeightMeasurementEvidence.CalibratedPhysical(sensor!, "private-calibration", frame, "Synthetic test", missingExpiry ? null : until);
        var source = Sample(firstSample, unit, frame);
        var taught = prefix + "a.C3D";
        source.SaveC3D(taught);
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, 4, 4);
        ToolRecipeSelection Selection(string id, int row) =>
            new(id, id, ToolRecipeSelectionKinds.GridRectangle, source.EntityId, frame, binding, new(row, 0, 2, 4), null, null);
        var recipe = new ToolRecipeDocument(ToolRecipeDocument.CurrentSchemaVersion, "private",
            new(source.EntityId, "private", "C3D", unit, frame, taught, source.ByteLength, source.ContentSha256, 4, 4,
                MeasurementEvidence: evidence, SensorId: sensor), [],
            [new(Step, "thickness", "private", 3, [source.EntityId, "ref", "meas"], "private-output",
                [new("MinimumThickness", "0"), new("MaximumThickness", "10"), new("MinimumValidSampleCount", "3")], new("ref", "meas"))],
            [Selection("ref", 0), Selection("meas", 2)]);
        var recipePath = prefix + "recipe.json";
        ToolRecipeDocumentStore.Save(recipePath, recipe, out var recipeSha256);
        // Model an archived set without changing the system clock or passing expired evidence into execution.
        if (archive)
        {
            until = now.AddHours(-1);
            var stored = JsonNode.Parse(File.ReadAllText(recipePath))!;
            stored["source"]!["measurementEvidence"]!["expiresAtUtc"] = until;
            File.WriteAllText(recipePath, stored.ToJsonString());
            recipeSha256 = Hash(recipePath);
        }
        var paths = new[] { prefix + "a.json", prefix + "b.json" };
        var acquisitions = new List<object>();
        for (var i = 0; i < 2; i++)
        {
            var path = i == 0 ? taught : prefix + "b.C3D";
            var snapshot = i == 0 ? source : Sample(secondSample, unit, frame);
            if (i != 0) snapshot.SaveC3D(path);
            var quality = C3DSourceQualityAnalyzer.Create(snapshot, measurementEvidence: evidence, sourceSensorId: sensor);
            var graph = ToolRecipeOrderedGraphExecution.Execute(recipe, path, quality);
            if (archive)
                graph = graph with { SourceQuality = quality with { MeasurementEvidence = evidence with { ExpiresAtUtc = until } } };
            var record = OrderedRunRecordFactory.Create(OrderedRunRecordIdentity.Create(recipePath, path, now.AddHours(i - 3)),
                recipe, graph, "NotCompared", new("private", null, null, null, null, null));
            InspectionRunRecordJson.Write(paths[i], record);
            acquisitions.Add(new { sourceSha256 = snapshot.ContentSha256, sourceQualitySha256 = record.SourceQualityEvidence!.SourceQualitySha256, position = "P1" });
            File.Delete(path);
        }
        if (raw) return new(recipePath, paths);

        var cert = prefix + "cert.json";
        var reference = prefix + "reference.json";
        var budget = prefix + "budget.json";
        File.WriteAllText(cert, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, origin = "synthetic", sensorId = sensor, calibrationId = evidence.CalibrationId, frameId = frame, unit,
            validFromUtc = from, expiresAtUtc = until, pitchX = 0.02, pitchY = 0.04, scaleZ = 0.001,
            signX = 1, signY = -1, signZ = -1, originX = 0, originY = 0, originZ = 0, minimumThickness = 0, maximumThickness = 20
        }));
        File.WriteAllText(reference, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, certificateSha256 = Hash(cert), recipeSha256, stepId = Step, unit, validFromUtc = from,
            expiresAtUtc = until, thickness = 10, standardUncertainty = 0.01, acquisitions
        }));
        File.WriteAllText(budget, JsonSerializer.Serialize(new
        {
            schemaVersion = 1, referenceSha256 = Hash(reference), unit, approvedAtUtc = from, expiresAtUtc = until,
            lowerLimit = 0, upperLimit = 10, maxReferenceUncertainty = 0.02, coverageFactor = 2,
            standardUncertainties = new { pitch = 0.02, calibration = 0.03, datum = 0.01, repeatability = 0.025 },
            correlation = "independent", covariances = (object?)null
        }));
        return new(recipePath, paths, cert, reference, budget);
    }

    private static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
}
