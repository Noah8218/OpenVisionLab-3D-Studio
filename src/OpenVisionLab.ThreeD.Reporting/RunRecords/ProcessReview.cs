using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Two disjoint, chronological windows of a single recorded measurement. Never changes the saved verdict.</summary>
public static class ProcessReview
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true, AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow, RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    private sealed record Baseline(int SchemaVersion, string RecipeSha256, string StepId, string Metric, string Unit,
        double? Lower, double? Upper, double? MaximumGapSeconds, string[] OrderedRecordSha256);
    private sealed record Snapshot(Baseline Baseline, string Sha256);
    private sealed record Row(RunRecordHistoryEntry Entry, string SourceHash, string? Sensor, HeightMeasurementEvidence Calibration,
        InspectionRunEnvironment? Environment);
    public sealed record Evidence(bool Confirmed, string? EvidenceId);
    public sealed record Study(int SchemaVersion, string BaselineSha256, string Origin, string ProcessId,
        string OperatorId, string ApprovalId, DateTimeOffset ApprovedAtUtc, DateTimeOffset ExpiresAtUtc,
        Evidence? SameProcess, Evidence? Independence, Evidence? Stability, Evidence? Normality, Evidence? SampleSuitability,
        string SigmaMethod, int MinimumBaselineCount, string ChartMethod, double D2, double D3, double D4, double K,
        int ConsecutiveSideCount, int MonotonicTrendCount);

    public static void SaveBaseline(string directory, string recipePath, string stepId, string metric,
        double? lower, double? upper, double? maximumGapSeconds, string output)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        var plan = new Baseline(1, hash, stepId, metric, recipe.Source.Unit, lower, upper, maximumGapSeconds, []);
        var rows = Read(directory, recipe, plan);
        RequireCompatible(rows);
        plan = plan with { OrderedRecordSha256 = Hashes(rows) };
        Write(output, ".json", JsonSerializer.Serialize(new Snapshot(plan, Digest(plan)), Options));
    }

    public static void Compare(string baselinePath, string original, string later, string recipePath, string output)
    {
        var (plan, before, after, series) = ReadWindows(baselinePath, original, later, recipePath);
        Write(output, ".html", Render(plan, before, after, series));
    }

    private static (Baseline Plan, Row[] Before, Row[] After, Row[] Series) ReadWindows(
        string baselinePath, string original, string later, string recipePath)
    {
        var snapshot = JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(baselinePath), Options);
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        if (snapshot?.Baseline is not { SchemaVersion: 1 } plan || snapshot.Sha256 != Digest(plan)
            || plan.RecipeSha256 != hash || plan.Unit != recipe.Source.Unit)
            throw new InvalidDataException("The frozen measurement or recipe changed.");

        var before = Read(original, recipe, plan);
        if (!Hashes(before).SequenceEqual(plan.OrderedRecordSha256))
            throw new InvalidDataException("The baseline records changed.");
        var after = Read(later, recipe, plan);
        Row[] series = [.. before, .. after];
        RequireCompatible(series);
        return (plan, before, after, series);
    }

    public sealed record Observation(int Index, string Phase, string RunRecordSha256, DateTimeOffset RecordedAtUtc,
        double? Value, bool GapBefore, string? Exclusion, string RecordedStatus, string? StepStatus, double? MovingRange,
        bool? BeyondIndividualLimit, bool? BeyondRangeLimit, bool? SideSignal, bool? TrendSignal);

    public sealed record StudyResult(int SchemaVersion, bool DiagnosticOnly, bool AuthenticatedApproval, string Semantics,
        string Sdk, string StudySha256, string BaselineSha256, Study Study, string RecipeSha256, string StepId,
        string Metric, string Unit, double? Lower, double? Upper, double? MaximumGapSeconds, int BaselineCount,
        int FollowUpCount, string Status, IReadOnlyList<string> Holds, string CapabilityStatus, double? Mean,
        double? SampleStandardDeviation, double? MeanMovingRange, double? Sigma, double? IndividualLowerLimit,
        double? IndividualUpperLimit, double? RangeLowerLimit, double? RangeUpperLimit, double? Cp, double? Cpk,
        double? Cpu, double? Cpl, IReadOnlyList<Observation> Observations);

    /// <summary>Offline study using an externally retained digest. IDs document supplied evidence, not authenticated signatures.</summary>
    public static void CompareStudy(string baselinePath, string original, string later, string recipePath,
        string studyPath, string expectedStudySha256, string output)
    {
        var report = LoadStudy(baselinePath, original, later, recipePath, studyPath, expectedStudySha256);
        Write(output, ".json", JsonSerializer.Serialize(report, Options));
    }

    public static StudyResult LoadStudy(string baselinePath, string original, string later, string recipePath,
        string studyPath, string expectedStudySha256)
    {
        using var studyFile = File.OpenRead(studyPath);
        var digest = Convert.ToHexString(SHA256.HashData(studyFile));
        if (!digest.Equals(expectedStudySha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The approved study changed.");
        studyFile.Position = 0;
        var study = JsonSerializer.Deserialize<Study>(studyFile, Options);
        using var baselineFile = File.OpenRead(baselinePath);
        var baselineHash = Convert.ToHexString(SHA256.HashData(baselineFile));
        if (study is not { SchemaVersion: 1, Origin: "synthetic" or "declared" }
            || !baselineHash.Equals(study.BaselineSha256, StringComparison.OrdinalIgnoreCase)
            || !RunRecordHistoryAnalysis.ValidId(study.ProcessId) || !RunRecordHistoryAnalysis.ValidId(study.OperatorId)
            || !RunRecordHistoryAnalysis.ValidId(study.ApprovalId)
            || study.ChartMethod != "IMR2-NIST-v1" || study.D2 != 1.128 || study.D3 != 0 || study.D4 != 3.267 || study.K != 3
            || study.MinimumBaselineCount < 2 || study.ConsecutiveSideCount < 2 || study.MonotonicTrendCount < 3)
            throw new InvalidDataException("Invalid study identity, baseline or I-MR rules.");

        var (plan, before, after, series) = ReadWindows(baselinePath, original, later, recipePath);
        if (study.ApprovedAtUtc.Offset != TimeSpan.Zero || study.ExpiresAtUtc.Offset != TimeSpan.Zero
            || study.ApprovedAtUtc <= before[^1].Entry.RecordedAtUtc || study.ApprovedAtUtc >= after[0].Entry.RecordedAtUtc
            || after[^1].Entry.RecordedAtUtc >= study.ExpiresAtUtc || after[^1].Entry.RecordedAtUtc > DateTimeOffset.UtcNow)
            throw new InvalidDataException("Study approval must follow the baseline and cover all later observations.");

        static bool Confirmed(Evidence? evidence) => evidence is { Confirmed: true }
            && RunRecordHistoryAnalysis.ValidId(evidence.EvidenceId);
        static double? Value(Row row) => row.Entry.Status is ResultStatus.Pass or ResultStatus.Fail
            ? row.Entry.Detail!.Value : null;
        bool Gap(int i) => i > 0 && plan.MaximumGapSeconds is { } max
            && (series[i].Entry.RecordedAtUtc - series[i - 1].Entry.RecordedAtUtc).TotalSeconds > max;
        var options = new ProcessStudyOptions
        {
            SigmaMethod = study.SigmaMethod switch
            {
                "SampleStandardDeviation" => ProcessSigmaMethod.SampleStandardDeviation,
                "MeanMovingRange" => ProcessSigmaMethod.MeanMovingRange,
                _ => throw new InvalidDataException("Unsupported sigma method.")
            },
            LowerSpecification = plan.Lower, UpperSpecification = plan.Upper,
            NormalityEstablished = Confirmed(study.Normality),
            MinimumBaselineCount = study.MinimumBaselineCount,
            D2 = study.D2, D3 = study.D3, D4 = study.D4, K = study.K,
            ConsecutiveSideCount = study.ConsecutiveSideCount, MonotonicTrendCount = study.MonotonicTrendCount
        };
        var holds = new List<string>();
        if (!Confirmed(study.SameProcess)) holds.Add("SameProcessNotEstablished");
        if (!Confirmed(study.Independence)) holds.Add("IndependenceNotEstablished");
        if (!Confirmed(study.Stability)) holds.Add("StabilityNotEstablished");
        if (!Confirmed(study.SampleSuitability)) holds.Add("SampleSuitabilityNotEstablished");
        if (plan.MaximumGapSeconds is null) holds.Add("MissingGapPolicy");
        if (before.Any(row => !Value(row).HasValue)) holds.Add("ExcludedBaselineObservation");
        if (Enumerable.Range(0, before.Length).Any(Gap)) holds.Add("BaselineGap");

        // Never compress the timeline. Null values and gaps interrupt consecutive observations.
        var result = holds.Count == 0 ? new ProcessStudyTool().Execute(
            before.Select(row => Value(row)!.Value).ToArray(), after.Select(Value).ToArray(),
            Enumerable.Range(before.Length, after.Length).Select(Gap).ToArray(), options) : null;
        var observations = result?.Observations.ToDictionary(o => o.Index);
        var timeline = series.Select((row, index) =>
        {
            var signal = observations?.GetValueOrDefault(index);
            var detail = row.Entry.Detail!;
            return new Observation(index, index < before.Length ? "Baseline" : "FollowUp", detail.RunRecordSha256,
                row.Entry.RecordedAtUtc, Value(row), Gap(index), detail.Exclusion, row.Entry.Status.ToString(),
                detail.StepStatus?.ToString(), signal?.MovingRange, signal?.BeyondIndividualLimit,
                signal?.BeyondRangeLimit, signal?.SideSignal, signal?.TrendSignal);
        }).ToArray();
        return new StudyResult(1, true, false, ProcessStudyTool.Semantics, VisionSdkHeightMapInspection.PackageVersion,
            digest, baselineHash, study, plan.RecipeSha256, plan.StepId, plan.Metric, plan.Unit, plan.Lower, plan.Upper,
            plan.MaximumGapSeconds, before.Length, after.Length, result?.Status.ToString() ?? "Held", holds.AsReadOnly(),
            result?.CapabilityStatus.ToString() ?? "Unavailable", Number(result?.Mean), Number(result?.SampleStandardDeviation),
            Number(result?.MeanMovingRange), Number(result?.Sigma), Number(result?.IndividualLowerLimit),
            Number(result?.IndividualUpperLimit), Number(result?.RangeLowerLimit), Number(result?.RangeUpperLimit),
            result?.Cp, result?.Cpk, result?.Cpu, result?.Cpl, Array.AsReadOnly(timeline));

        static double? Number(double? value) => value is { } x && double.IsFinite(x) ? x : null;
    }

    private static string Digest(Baseline plan) =>
        Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(plan, Options)));

    private static string[] Hashes(Row[] rows) => rows.Select(r => r.Entry.Detail!.RunRecordSha256).ToArray();

    private static Row[] Read(string directory, ToolRecipeDocument recipe, Baseline plan)
    {
        var options = new RunRecordHistoryQueryOptions { StepId = plan.StepId, MetricName = plan.Metric };
        options.Validate();
        var step = recipe.Steps.Single(s => s.Id == plan.StepId);
        if (recipe.Source.Format != "C3D" || step.InputEntityIds.FirstOrDefault() != recipe.Source.Id
            || (step.ToolId, plan.Metric) is not (("thickness", "Mean" or "Minimum" or "Maximum") or ("warpage", "PeakToValley" or "Rms"))
            || !ToolRecipeValidator.ValidateForStepExecution(recipe, step.Id).IsValid
            || new[] { plan.Lower, plan.Upper, plan.MaximumGapSeconds }.Any(x => x.HasValue && !double.IsFinite(x.Value))
            || plan.Lower >= plan.Upper || plan.MaximumGapSeconds <= 0)
            throw new InvalidDataException("Expected a direct measurement with valid optional review limits.");
        var selections = step.InputEntityIds.Skip(1).Select(id => recipe.Selections!.Single(s => s.Id == id)).ToArray();
        var rows = new List<Row>();
        var enumeration = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = false, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var file in Directory.EnumerateFiles(directory, "run-record.json", enumeration))
        {
            if (RunRecordHistoryQuery.IsTransientPath(directory, file))
                throw new InvalidDataException("Wait for staged history records to finish.");
            var record = InspectionRunRecordJson.ReadEvidence(file, out var hash);
            var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, plan.RecipeSha256);
            var source = record.Source;
            if (record.WorkflowKind != RunRecordWorkflowKind.Inspection || source.ByteLength <= 0
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(source.Sha256)
                || record.SourceQualityEvidence?.Report?.Grid is { } grid
                    && (grid.Width != recipe.Source.GridWidth || grid.Height != recipe.Source.GridHeight))
                throw new InvalidDataException("Missing or incompatible inspection source.");

            var result = steps.SingleOrDefault(s => s.Id == step.Id);
            var detail = RunRecordHistoryAnalysis.Project(record, hash, options);
            if (result?.Status is ResultStatus.Pass or ResultStatus.Fail)
            {
                if (result.AlgorithmEvidence is not { AlgorithmDefinitionVersion: ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                        SdkPackageId: VisionSdkHeightMapInspection.PackageId, SdkPackageVersion: VisionSdkHeightMapInspection.PackageVersion }
                    || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(result.OutputContentSha256)
                    || result.SemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                        step, source.Sha256, source.Unit, source.FrameId!, selections))
                    throw new InvalidDataException("The stored measurement fingerprint does not match its source and recipe.");
            }
            if (detail.Conditions is { } conditions && (conditions.Kind != MetricKind.Deviation || conditions.Unit != plan.Unit))
                throw new InvalidDataException("Metric type or unit changed.");
            if (result?.Status is not (ResultStatus.Pass or ResultStatus.Fail)
                || record.Status == ResultStatus.Warning || detail.MetricStatus == ResultStatus.Warning)
                detail = detail with { Value = null, Exclusion = detail.Exclusion ?? "Unavailable" };

            // Original fingerprints include each input SHA. Only the validated, comparable rows enter one summary.
            if (detail.Value.HasValue)
                detail = detail with { Conditions = detail.Conditions! with { Fingerprint = null } };
            else
                detail = detail with { Conditions = null };
            var entry = RunRecordHistoryQuery.CreateEntry(file, record) with { Detail = detail };
            rows.Add(new(entry, source.Sha256, source.SensorId, source.EffectiveMeasurementEvidence, record.ExecutionEnvironment));
        }

        if (rows.Count == 0) throw new InvalidDataException("No run-record.json files.");
        return rows.OrderBy(r => r.Entry.RecordedAtUtc).ToArray();
    }

    private static void RequireCompatible(Row[] rows)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var first = rows[0];
        DateTimeOffset? previous = null;
        foreach (var row in rows)
        {
            if (!ids.Add(row.Entry.RunId) || !sources.Add(row.SourceHash) || previous >= row.Entry.RecordedAtUtc
                || row.Sensor != first.Sensor || row.Calibration != first.Calibration || row.Environment != first.Environment
                || row.Entry.SchemaVersion != first.Entry.SchemaVersion)
                throw new InvalidDataException("Duplicate runs, overlapping windows or incompatible conditions.");
            previous = row.Entry.RecordedAtUtc;
        }
        if (rows.Where(r => r.Entry.Detail!.Value.HasValue).Select(r => r.Entry.Detail!.Conditions).Distinct().Count() > 1)
            throw new InvalidDataException("Incompatible measurement groups.");
    }

    private static string Render(Baseline plan, Row[] before, Row[] after, Row[] rows)
    {
        var options = new RunRecordHistoryQueryOptions { StepId = plan.StepId, MetricName = plan.Metric };
        RunRecordMetricGroup? Summary(Row[] items) =>
            RunRecordHistoryAnalysis.Summarize(items.Select(r => r.Entry).ToArray(), options).Groups.SingleOrDefault();
        var first = Summary(before);
        var second = Summary(after);
        var metric = plan.Metric switch
        {
            "Mean" => "평균 두께", "Minimum" => "최소 두께", "Maximum" => "최대 두께",
            "PeakToValley" => "휨 PV", _ => "휨 RMS"
        };
        var unit = plan.Unit switch { "mm" or "cm" or "m" or "um" or "µm" or "μm" or "raw-height" => plan.Unit, _ => "원본 단위" };
        var spec = (plan.Lower, plan.Upper) switch
        {
            (null, null) => "미입력",
            (null, _) => $"상한 {N(plan.Upper)} · 단측 Cpu",
            (_, null) => $"하한 {N(plan.Lower)} · 단측 Cpl",
            _ => $"하한 {N(plan.Lower)} · 상한 {N(plan.Upper)} · 양측"
        };
        bool HasGap(int i) => i > 0 && plan.MaximumGapSeconds is { } max
            && (rows[i].Entry.RecordedAtUtc - rows[i - 1].Entry.RecordedAtUtc).TotalSeconds > max;
        var gaps = plan.MaximumGapSeconds is null ? "간격 기준 미입력"
            : $"{N(plan.MaximumGapSeconds)}초 초과 {Enumerable.Range(0, rows.Length).Count(HasGap)}곳";
        var html = new StringBuilder($$"""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'unsafe-inline'; base-uri 'none'">
            <title>공정 기록 비교</title><style>
            body{max-width:900px;margin:2em auto;padding:0 1em;color:#182f3b;font:16px/1.55 'Malgun Gothic',sans-serif;word-break:keep-all}
            header{border-top:4px solid #00675e}h1{font-size:1.65em;margin:.6em 0}h2{font-size:1.16em;margin-top:1.7em}
            table{width:100%;border-collapse:collapse;font-variant-numeric:tabular-nums}th,td{padding:.42em .6em;border-bottom:1px solid #cfdade;text-align:right}
            th:first-child{text-align:left}thead,.start{background:#edf5f5}.start{border-top:2px solid #00675e}strong{color:#a33218}
            span[title]{white-space:nowrap}a{color:#00665d}details{margin-top:1em}summary{cursor:pointer}
            @media(max-width:620px){body{font-size:14px;padding:0 .8em}td,th{padding:.45em .13em;font-size:13px}time span{display:block;white-space:nowrap} }
            </style></head><body><header><h1>공정 기록 비교</h1>
            <p>{{metric}} ({{unit}}) · 검토용 규격 {{spec}}</p></header>
            <table><thead><tr><th>기록 통계</th><th><a href="#before">기준 기간</a></th><th><a href="#after">후속 기간</a></th></tr></thead><tbody>
            <tr><th>측정 / 전체</th><td>{{first?.MeasuredCount ?? 0}} / {{before.Length}}</td><td>{{second?.MeasuredCount ?? 0}} / {{after.Length}}</td></tr>
            <tr><th>평균</th><td>{{N(first?.Mean)}}</td><td>{{N(second?.Mean)}}</td></tr>
            <tr><th>최소</th><td>{{N(first?.Minimum)}}</td><td>{{N(second?.Minimum)}}</td></tr>
            <tr><th>최대</th><td>{{N(first?.Maximum)}}</td><td>{{N(second?.Maximum)}}</td></tr>
            <tr><th>표본 표준편차</th><td>{{N(first?.SampleStandardDeviation)}}</td><td>{{N(second?.SampleStandardDeviation)}}</td></tr>
            </tbody></table>
            <h2>공정능력 해석 보류</h2>
            <p>기준 기간 · {{Spread(first)}}<br>공정 안정성·독립성·분포·표본 적합성 미확인<br>공정 표준편차 계산법이 없어 공정능력지수와 관리한계를 계산하지 않음</p>
            <h2>시간순 검사 기록</h2>
            <p>{{gaps}} · 단계 판정은 검사 당시 기록</p>
            <table><thead><tr><th>기간</th><th>기록 시각 (UTC)</th><th>측정값</th><th>단계 판정</th></tr></thead><tbody>
            """);
        for (var i = 0; i < rows.Length; i++)
        {
            var entry = rows[i].Entry;
            var detail = entry.Detail!;
            var value = detail.Value.HasValue ? N(detail.Value) : Exclusion(entry.Status, detail);
            var stamp = entry.RecordedAtUtc.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.InvariantCulture);
            var time = entry.RecordedAtUtc.UtcDateTime;
            var displayTime = FormattableString.Invariant($"<time title='{stamp}'><span>{time:yyyy-MM-dd}</span> <span>{time:HH:mm:ss.FFF}</span></time>");
            var period = i < before.Length ? "기준" : "후속";
            var anchor = i == 0 ? "id=before" : i == before.Length ? "id=after class=start" : "";
            var gap = HasGap(i) ? "<br><strong>간격 초과</strong>" : "";
            html.Append($"<tr {anchor}><th>{period}</th><td>{displayTime}{gap}</td><td>{value}</td><td>{Verdict(detail.StepStatus)}</td></tr>");
        }
        return html.Append("</tbody></table></body></html>").ToString();
    }

    private static string N(double? value) => value is not { } x || !double.IsFinite(x) ? "—"
        : FormattableString.Invariant($"<span title=\"{x:R}\">{x:G7}</span>");

    private static string Spread(RunRecordMetricGroup? summary) => summary switch
    {
        null => "측정값 없음",
        { MeasuredCount: 1 } => "측정 1건 · 표본 표준편차 계산 불가",
        { SampleStandardDeviation: 0 } => "표본 표준편차 0",
        { SampleStandardDeviation: null } => "표본 표준편차 미정",
        _ => "표본 표준편차 사용"
    };

    private static string Verdict(ResultStatus? status) => status switch
    {
        ResultStatus.Pass => "OK", ResultStatus.Fail => "NG", ResultStatus.Warning => "경고",
        ResultStatus.Error => "오류", ResultStatus.NotRun => "미실행", _ => "기록 없음"
    };

    private static string Exclusion(ResultStatus status, RunRecordHistoryDetail detail) => detail.Exclusion switch
    {
        _ when status == ResultStatus.Error || detail.MetricStatus == ResultStatus.Error => "검사 오류",
        _ when status == ResultStatus.NotRun || detail.MetricStatus == ResultStatus.NotRun => "미실행",
        _ when status == ResultStatus.Warning || detail.MetricStatus == ResultStatus.Warning => "경고",
        "MissingOrAmbiguousStep" => "단계 누락·중복",
        "MissingOrAmbiguousMetric" => "측정 항목 누락 또는 중복",
        "NonFinite" => "측정값 오류",
        _ => "통계 제외"
    };

    private static void Write(string output, string extension, string text)
    {
        if (!Path.GetExtension(output).Equals(extension, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(output).Equals("run-record.json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Invalid output path.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        InspectionRunRecordReports.WriteAtomically(output, writer => writer.Write(text), overwrite: false);
    }
}
