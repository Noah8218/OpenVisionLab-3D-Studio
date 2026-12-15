using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

/// <summary>Compares separate, operator-supplied labels with recorded decisions. One group step identifies one object.</summary>
public static class ObjectValidationReport
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    public sealed record Manifest(int SchemaVersion, string RecipeSha256, string GroupId, string LabelOrigin, Site[] Objects, Sample[] Records);
    public sealed record Site(string StepId, string Name);
    public sealed record Sample(string RecordSha256, string SourceSha256, string Usage, string Lot, string Specimen,
        string? RootSourceSha256, Label[] Labels,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? FileExpected = null);
    public sealed record Label(string StepId, string Expected,
        [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Defect = null);
    private sealed record Run(string Hash, InspectionRunRecord Record, Dictionary<string, InspectionRunStepResult> Steps);
    private sealed record Reading(Sample Sample, string Name, int Number, string Expected, ResultStatus? Status,
        Measurement? Evidence, int Ordinal, string? Defect = null, PadSource? Source = null)
    {
        public bool Counted => Expected != "Unset" && Status is ResultStatus.Pass or ResultStatus.Fail;
        public bool Mismatch => (Expected, Status) is ("OK", ResultStatus.Fail) or ("NG", ResultStatus.Pass);
    }

    public sealed record PadCounts(int Total, int Judged, int Reject, int Good, int Escape, int Bad);

    public sealed record PadSource(string Path, string Sha256, string EntityId, string FrameId, int Width, int Height);

    public sealed record PadRow(string Usage, string Lot, string Specimen, string Name, string Expected, string Actual,
        string? Defect, double? Mean, double? Lower, double? Upper, int? X, int? Y, int? Width, int? Height, bool Recorded,
        PadSource? Source = null);

    public sealed record PadReview(string Origin, string? Withheld, int Width, int Height, string Unit,
        IReadOnlyList<PadRow> Rows, PadCounts Pads, PadCounts? Files);

    private sealed record Measurement(ToolRecipeGridRectangle? Roi, bool Recorded, double? Mean,
        double? Lower, double? Upper, double? Minimum, double? Maximum);

    public static PadReview Review(string labelPath, string recipePath, IReadOnlyList<string> paths)
    {
        var (manifest, source, rows, files, reason, _) = ReadReview(labelPath, recipePath, paths, null);
        static PadCounts Counts(List<Reading> readings)
        {
            var test = Summarize("Test", readings.Where(r => r.Sample.Usage == "Test"), false);
            var good = test.Reject.Denominator;
            var bad = test.Escape.Denominator;
            return new(test.Total, good + bad, test.Reject.Count, good, test.Escape.Count, bad);
        }
        var pads = rows.Select(row =>
        {
            var actual = row.Status switch
            {
                ResultStatus.Pass => "OK", ResultStatus.Fail => "NG", ResultStatus.Error => "Error",
                ResultStatus.Warning => "Warning", _ => "NotRun"
            };
            var m = row.Evidence;
            return new PadRow(row.Sample.Usage, row.Sample.Lot, row.Sample.Specimen, row.Name, row.Expected,
                actual, row.Defect, m?.Mean, m?.Lower, m?.Upper, m?.Roi?.Column, m?.Roi?.Row, m?.Roi?.ColumnCount,
                m?.Roi?.RowCount, m?.Recorded == true, row.Source);
        }).ToArray();
        return new(manifest.LabelOrigin, reason, source.GridWidth!.Value, source.GridHeight!.Value, source.Unit,
            Array.AsReadOnly(pads), Counts(rows), files.Count == 0 ? null : Counts(files));
    }

    // The editor never receives Run, Reading, decisions, measurements, or the current report.
    public sealed record LabelGroup(string Id, string Name, Site[] Sites, int[] Numbers);
    public sealed record LabelInput(string RecordSha256, string SourceSha256, string SourceName);
    public sealed record LabelInputs(string RecipeSha256, string? TeachingSha256, LabelGroup[] Groups, LabelInput[] Records);
    public sealed record LabelDraft(string Format, Manifest Labels, string CurrentRecord, string CurrentStep, bool IncludeFileLabels);
    private const string DraftFormat = "pad-label-draft/1";

    public static LabelInputs ReadLabelInputs(string recipePath, IReadOnlyList<string> paths)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        var groups = recipe.Steps.Select((step, index) => (step, number: index + 1))
            .Where(item => item.step.Group is not null)
            .GroupBy(item => item.step.Group!.Id, StringComparer.OrdinalIgnoreCase)
            .Where(group => IsEligible(recipe, group.Key, group.Select(item => item.step)))
            .Select(group => new LabelGroup(group.Key, group.First().step.Group!.Name,
                group.Select(item => new Site(item.step.Id, $"P{item.number}")).ToArray(),
                group.Select(item => item.number).ToArray())).ToArray();
        if (groups.Length == 0) throw new InvalidDataException("No direct Thickness group.");
        var inputs = ReadRuns(recipe, hash, paths).Select(run =>
            new LabelInput(run.Hash, run.Record.Source.Sha256, Path.GetFileName(run.Record.Source.Path))).ToArray();
        return new(hash, recipe.Source.ContentSha256, groups, inputs);
    }

    public static LabelDraft ReadDraft(string path)
    {
        var draft = JsonSerializer.Deserialize<LabelDraft>(File.ReadAllText(path), Options);
        if (draft is not { Format: DraftFormat }) throw new InvalidDataException("Not a pad label draft.");
        return draft;
    }

    public static void SaveLabels(string recipePath, IReadOnlyList<string> paths, LabelDraft draft, string output, bool final)
    {
        var labels = draft.Labels;
        if (final)
        {
            var (_, source, _, _, _, _) = ReadReview(labels, recipePath, paths, null);
            // Missing Tuning withholds rates, but does not invalidate independent Test labels.
            if (OverlapReason(labels.Records, source.ContentSha256) is { } reason)
                throw new InvalidDataException(reason);
            WriteNew(output, ".json", JsonSerializer.Serialize(labels, Options));
            return;
        }
        var inputs = ReadLabelInputs(recipePath, paths);
        if (inputs.RecipeSha256 != labels.RecipeSha256 || labels.Records.Length != inputs.Records.Length
            || !inputs.Records.Select(r => (r.RecordSha256, r.SourceSha256)).ToHashSet()
                .SetEquals(labels.Records.Select(r => (r.RecordSha256, r.SourceSha256))))
            throw new InvalidDataException("Draft inputs changed.");
        WriteNew(output, ".json", JsonSerializer.Serialize(draft with { Format = DraftFormat }, Options));
    }

    public static void WriteTemplate(string groupId, string recipePath, IReadOnlyList<string> paths, string output)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        var group = Group(recipe, groupId);
        var records = ReadRuns(recipe, hash, paths).Select(run =>
            new Sample(run.Hash, run.Record.Source.Sha256, "", "", "", null,
                group.Select(step => new Label(step.Id, "")).ToArray())).ToArray();
        var template = new Manifest(1, hash, groupId, "", group.Select(step => new Site(step.Id, "")).ToArray(), records);
        WriteNew(output, ".json", JsonSerializer.Serialize(template, Options));
    }

    public static void Write(string labelPath, string recipePath, IReadOnlyList<string> paths, string output) =>
        Write(labelPath, recipePath, paths, output, null);

    public static void Write(string labelPath, string recipePath, IReadOnlyList<string> paths, string output, string? checkpointPath) =>
        Write(labelPath, recipePath, paths, output, checkpointPath, independentTrials: false);

    public static void Write(string labelPath, string recipePath, IReadOnlyList<string> paths, string output,
        string? checkpointPath, bool independentTrials)
    {
        var (manifest, source, rows, files, reason, queue) = ReadReview(labelPath, recipePath, paths, checkpointPath);
        WriteNew(output, ".html", Render(manifest, rows, files, source.Unit, reason, queue, independentTrials));
    }

    private static (Manifest, ToolRecipeSource, List<Reading>, List<Reading>, string?, string?) ReadReview(
        string labelPath, string recipePath, IReadOnlyList<string> paths, string? checkpointPath)
    {
        var manifest = JsonSerializer.Deserialize<Manifest>(File.ReadAllText(labelPath), Options);
        return ReadReview(manifest, recipePath, paths, checkpointPath);
    }

    private static (Manifest, ToolRecipeSource, List<Reading>, List<Reading>, string?, string?) ReadReview(
        Manifest? manifest, string recipePath, IReadOnlyList<string> paths, string? checkpointPath)
    {
        var recipe = ToolRecipeDocumentStore.Load(recipePath, out var hash);
        if (manifest is null || manifest.SchemaVersion != 1 || manifest.RecipeSha256 != hash
            || manifest.LabelOrigin is not ("reference" or "synthetic") || manifest.Records.Length != paths.Count)
            throw new InvalidDataException("Incomplete object labels or wrong recipe.");

        var group = Group(recipe, manifest.GroupId);
        if (manifest.Objects.Length != group.Length || manifest.Objects.Any(site => site is null || !ValidName(site.Name))
            || manifest.Objects.Select(site => site.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != group.Length)
            throw new InvalidDataException("Object names must be unique.");
        var names = manifest.Objects.ToDictionary(site => site.StepId, site => site.Name);
        var runs = ReadRuns(recipe, hash, paths).ToDictionary(run => run.Hash);
        var queue = checkpointPath is null ? null : QueueSummary(checkpointPath, recipePath, hash, runs.Values);
        var specimens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var numbers = recipe.Steps.Select((s, i) => (s.Id, Number: i + 1)).ToDictionary(x => x.Id, x => x.Number);
        var rows = new List<Reading>();
        var files = new List<Reading>();
        bool fileLabels = manifest.Records.Any(sample => sample?.FileExpected is not null);
        foreach (var sample in manifest.Records)
        {
            if (sample is null || !runs.Remove(sample.RecordSha256, out var run) || sample.SourceSha256 != run.Record.Source.Sha256
                || sample.Usage is not ("Tuning" or "Test") || !ValidName(sample.Lot) || !ValidName(sample.Specimen)
                || !specimens.Add(sample.Specimen) || sample.Labels.Length != group.Length || sample.Labels.Any(label => label is null)
                || sample.RootSourceSha256 is not null && !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(sample.RootSourceSha256))
                throw new InvalidDataException("Incomplete, repeated or mismatched record.");

            // A file decision belongs to the saved inspection, independent of the selected pad group.
            if (fileLabels)
            {
                if (sample.FileExpected is not ("OK" or "NG" or "Unset"))
                    throw new InvalidDataException("Each record needs a file label or explicit Unset.");
                files.Add(new(sample, sample.Specimen, 0, sample.FileExpected, run.Record.Status, null, files.Count + 1));
            }
            if (sample.Labels.Any(label => label.Defect is { } defect && (label.Expected != "NG" || !ValidName(defect))))
                throw new InvalidDataException("Only an independently labelled NG object may specify a defect.");
            var source = run.Record.Source;
            var grid = run.Record.SourceQualityEvidence!.Report!.Grid!;
            var padSource = !string.IsNullOrWhiteSpace(source.Path) && source.FrameId is { Length: > 0 } frame && frame == recipe.Source.FrameId
                ? new PadSource(source.Path, source.Sha256, source.EntityId, frame, grid.Width, grid.Height)
                : null;
            var labels = sample.Labels.ToDictionary(item => item.StepId);
            foreach (var definition in group)
            {
                if (!names.TryGetValue(definition.Id, out var name) || !labels.TryGetValue(definition.Id, out var label)
                    || label.Expected is not ("OK" or "NG" or "Unset"))
                    throw new InvalidDataException("Each step needs exactly one explicit expectation.");

                run.Steps.TryGetValue(definition.Id, out var step);
                var status = Decision(recipe, run.Record, definition, step);
                var evidence = status is ResultStatus.Pass or ResultStatus.Fail
                    ? MeasurementEvidence(recipe, definition, step!) : null;
                rows.Add(new(sample, name, numbers[definition.Id], label.Expected, status, evidence, rows.Count + 1, label.Defect,
                    evidence?.Roi is null ? null : padSource));
            }
        }

        return (manifest, recipe.Source, rows, files, WithheldReason(manifest.Records, recipe.Source.ContentSha256), queue);
    }

    // An unfinished file has no labelled run. Keep queue counts separate from measured pads.
    private static string QueueSummary(string path, string recipePath, string hash, IEnumerable<Run> runs)
    {
        var records = runs.Select(run => run.Record).ToArray();
        var checkpoint = InspectionQueueOutcomes.Match(path, recipePath, hash, records);
        var errors = records.Count(record => record.Status == ResultStatus.Error);

        var pending = checkpoint.Files.Where(file => file.RunId is null).ToArray();
        int Count(InspectionQueuePendingState? state) => pending.Count(file => !file.RequiresReview && file.PendingState == state);
        return $"<section><h2>검사 목록 · 파일 {checkpoint.Files.Length}개</h2>"
            + $"<p>검사 기록 {checkpoint.Files.Length - pending.Length}개 · 이 중 오류 {errors}개</p>"
            + $"<p class=\"note\">기록 없음 {pending.Length}개 · 과검·미검 집계 제외<br>"
            + $"취소 {Count(InspectionQueuePendingState.Cancelled)} · 검사 전 {Count(InspectionQueuePendingState.Untested)}"
            + $" · 오류 {Count(InspectionQueuePendingState.Error)} · 상태 미확인 {Count(null)}"
            + $" · 재확인 필요 {pending.Count(file => file.RequiresReview)}</p></section>";
    }

    // Decision has already matched the source-specific fingerprint. Legacy fixed rectangles
    // are recipe-derived and must not be described as a recorded position or worst point.
    private static Measurement MeasurementEvidence(ToolRecipeDocument recipe, ToolRecipeStep definition, InspectionRunStepResult step)
    {
        var selection = recipe.Selections!.Single(s => s.Id == definition.InputEntityIds[2]);
        var source = recipe.Source;
        var binding = selection.SourceBinding;
        var roi = step.AppliedMeasurementRoi?.Rectangle;
        if (roi is null && selection.Kind == ToolRecipeSelectionKinds.GridRectangle && selection.RootSourceId == source.Id
            && selection.FrameId == source.FrameId && binding.Format == "C3D" && binding.GridWidth == source.GridWidth
            && binding.GridHeight == source.GridHeight && string.Equals(binding.ContentSha256, source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            && selection.GridRectangle is { Row: >= 0, Column: >= 0, RowCount: > 0, ColumnCount: > 0 } rect
            && (long)rect.Column + rect.ColumnCount <= binding.GridWidth && (long)rect.Row + rect.RowCount <= binding.GridHeight)
            roi = rect;

        double? Value(string name) => step.Metrics.Where(m => m.Name == name).ToArray() is [var m]
            && m.Unit == source.Unit && m.Kind == MetricKind.Deviation && double.IsFinite(m.Value) ? m.Value : null;
        return new(roi, step.AppliedMeasurementRoi is not null, Value("Mean"), Value("LowerLimit"), Value("UpperLimit"),
            Value("Minimum"), Value("Maximum"));
    }

    private static string FormatEvidence(Measurement? evidence, string sourceUnit)
    {
        if (evidence is null) return "—";
        var roi = evidence.Roi;
        var unit = sourceUnit == "raw-height" ? "" : " " + InspectionRunRecordReports.EvidenceUnit(sourceUnit);
        var location = roi is null ? "ROI 미기록" : $"X {roi.Column}, Y {roi.Row} · {roi.ColumnCount} × {roi.RowCount}";
        static string Value(double? value) => value is { } v
            ? FormattableString.Invariant($"<span title=\"{v:R}\">{v:G7}</span>") : "—";
        return $"<details><summary>{Value(evidence.Mean)}{unit}</summary>최소 {Value(evidence.Minimum)} · 최대 {Value(evidence.Maximum)}"
            + $"<br>허용 범위 {Value(evidence.Lower)} ~ {Value(evidence.Upper)}<br>측정 ROI · {location}</details>";
    }

    private static ToolRecipeStep[] Group(ToolRecipeDocument recipe, string id)
    {
        var group = recipe.Steps.Where(step => string.Equals(step.Group?.Id, id, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (group.Length == 0 || !IsEligible(recipe, id, group))
            throw new InvalidDataException("Expected a group of direct-source measurement steps.");
        return group;
    }

    private static bool IsEligible(ToolRecipeDocument recipe, string id, IEnumerable<ToolRecipeStep> steps) =>
        RunRecordHistoryAnalysis.ValidId(id) && recipe.Source.Format == "C3D"
        && ToolRecipeValidationSampleDefinition.IsValidSourceSha256(recipe.Source.ContentSha256)
        && steps.All(step => step.Group?.Id == id && step.ToolId == "thickness"
            && step.OutputEnabled && step.AcceptanceLimitsConfigured != false && step.InputEntityIds.Count == 3
            && step.InputEntityIds[0] == recipe.Source.Id);

    private static IEnumerable<Run> ReadRuns(ToolRecipeDocument recipe, string hash, IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) throw new InvalidDataException("At least one inspection record is required.");
        var runIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var record = InspectionRunRecordJson.ReadEvidence(path, out var recordHash);
            var steps = InspectionRunRecordReports.ValidateInspectionEvidence(record, recipe, hash);
            if (record.WorkflowKind != RunRecordWorkflowKind.Inspection || !runIds.Add(record.RunId)
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(record.Source.Sha256)
                || !sources.Add(record.Source.Sha256) || record.SourceQualityEvidence?.Report?.Grid is not { } size
                || size.Width != recipe.Source.GridWidth || size.Height != recipe.Source.GridHeight)
                throw new InvalidDataException("Duplicate or unconfirmed inspection source.");
            yield return new(recordHash, record, steps.ToDictionary(step => step.Id));
        }
    }

    private static ResultStatus? Decision(ToolRecipeDocument recipe, InspectionRunRecord record,
        ToolRecipeStep definition, InspectionRunStepResult? step)
    {
        if (step is null || step.Status is not (ResultStatus.Pass or ResultStatus.Fail)) return step?.Status;
        var rois = definition.InputEntityIds.Skip(1).Select(id => recipe.Selections?.SingleOrDefault(s => s.Id == id)
            ?? throw new InvalidDataException("Missing measurement ROI.")).ToArray();
        if (definition.Parameters is null || record.Status == ResultStatus.NotRun
            || step.AlgorithmEvidence is not { AlgorithmDefinitionVersion: ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                SdkPackageId: VisionSdkHeightMapInspection.PackageId, SdkPackageVersion: VisionSdkHeightMapInspection.PackageVersion }
            || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(step.OutputContentSha256)
            || step.SemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                definition, record.Source.Sha256, recipe.Source.Unit, recipe.Source.FrameId, rois)
            || step.Metrics.Where(m => string.Equals(m.Name, "Mean", StringComparison.OrdinalIgnoreCase)).ToArray() is not [var metric]
            || metric.Name != "Mean"
            || metric.Status != step.Status || metric.Kind != MetricKind.Deviation || metric.Unit != record.Source.Unit
            || !double.IsFinite(metric.Value))
            throw new InvalidDataException("Measurement decision does not match the inspection.");
        return step.Status;
    }

    // Only measured, independently labelled Test observations enter percentages. Never mix split identities.
    private static string? WithheldReason(Sample[] records, string? teaching)
    {
        if (!records.Any(r => r.Usage == "Tuning")) return "Tuning 시편 미등록";
        return OverlapReason(records, teaching);
    }

    private static string? OverlapReason(Sample[] records, string? teaching)
    {
        var lots = records.Where(r => r.Usage == "Tuning").Select(r => r.Lot).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (records.Any(r => r.Usage == "Test" && lots.Contains(r.Lot))) return "Tuning·Test 로트 중복";
        var roots = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { teaching! };
        foreach (var sample in records.OrderByDescending(r => r.Usage == "Tuning"))
        {
            var overlap = !roots.Add(sample.SourceSha256);
            if (sample.RootSourceSha256 is { } root && !root.Equals(sample.SourceSha256, StringComparison.OrdinalIgnoreCase))
                overlap |= !roots.Add(root);
            if (overlap && sample.Usage == "Test") return "원본 시편 중복";
        }
        return null;
    }

    public static bool ValidName(string value) => value.Length is > 0 and <= 48 && value.Trim() == value
        && value.All(c => char.IsLetterOrDigit(c) || " ._-()".Contains(c));

    private static void WriteNew(string path, string extension, string content)
    {
        if (!Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase) || File.Exists(path) || Directory.Exists(path))
            throw new IOException("A new output file is required.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        InspectionRunRecordReports.WriteAtomically(path, writer => writer.Write(content), overwrite: false);
    }

    private sealed record Rate(int Count, int Denominator, double? Fraction)
    {
        public string Text => Fraction is { } fraction
            ? $"{Count}/{Denominator} <b title=\"{fraction.ToString("R", CultureInfo.InvariantCulture)}\">{fraction.ToString("0.#####%", CultureInfo.InvariantCulture)}</b>"
            : Denominator > 0 ? $"{Count}/{Denominator}" : "—";
    }

    private sealed record Summary(string Name, int Total, int CorrectOk, int CorrectNg, Rate Reject, Rate Escape,
        int Unlabeled, int Errors, int Missing, int NotRun, int Warnings)
    {
        public int Judged => Reject.Denominator + Escape.Denominator;
        public int Excluded => Total - Judged;
        public string ExclusionReasons => string.Join(" · ", new[]
        {
            ("오류", Errors), ("미측정", Missing), ("미검사", NotRun), ("경고", Warnings)
        }.Where(item => item.Item2 > 0).Select(item => $"{item.Item1} {item.Item2}"));
        public string StatusCounts => $"오류 {Errors} · 미측정 {Missing} · 미검사 {NotRun} · 경고 {Warnings}";
    }

    private static Summary Summarize(string name, IEnumerable<Reading> rows, bool showRates)
    {
        var group = rows.ToArray();
        var counted = group.Where(r => r.Counted).ToArray();
        var observations = counted.Select((r, i) => new LabeledEvidenceStatisticsObservation(
            i.ToString(CultureInfo.InvariantCulture), r.Expected == "OK" ? LabeledEvidenceRole.Good : LabeledEvidenceRole.Bad,
            r.Mismatch ? 1d : 0d)).ToArray();
        var stats = observations.Length == 0 ? null : new LabeledEvidenceStatisticsTool().Execute(observations);
        if (stats is { Success: false }) throw new InvalidDataException("Inconsistent object statistics.");

        Rate Measure(string expected, LabeledEvidenceRole role)
        {
            var result = stats?.RoleStatistics.Single(item => item.Role == role);
            var n = counted.Count(r => r.Expected == expected);
            if (n > 0 && (result?.ValueCount != n || result.Mean is not { } mean || !double.IsFinite(mean)))
                throw new InvalidDataException("Incomplete object statistics.");
            return new(counted.Count(r => r.Expected == expected && r.Mismatch), n, showRates ? result?.Mean : null);
        }

        return new(name, group.Length, counted.Count(r => r.Expected == "OK" && !r.Mismatch),
            counted.Count(r => r.Expected == "NG" && !r.Mismatch), Measure("OK", LabeledEvidenceRole.Good), Measure("NG", LabeledEvidenceRole.Bad),
            // A missing label only excludes a result that otherwise had a decision.
            group.Count(r => r.Expected == "Unset" && r.Status is ResultStatus.Pass or ResultStatus.Fail),
            group.Count(r => r.Status == ResultStatus.Error), group.Count(r => r.Status is null),
            group.Count(r => r.Status == ResultStatus.NotRun), group.Count(r => r.Status == ResultStatus.Warning));
    }

    private static void AppendIntervals(StringBuilder html, IEnumerable<Reading> test)
    {
        var counted = test.Where(r => r.Counted).ToArray();
        if (counted.Length == 0) return;
        html.Append("<h3>과검률·미검률 · Wilson 95% 신뢰구간</h3>"
            + "<p>사용자 확인 · 각 로트와 개체에서 정답별로 시편이 서로 독립이고 오판 확률이 같다고 가정합니다.</p>"
            + "<p class=\"note\">로트 간 합산 제외 · 같은 시편의 여러 개체가 한 분모에 들어가면 해당 로트의 구간은 표시하지 않습니다.</p>");
        var tool = new WilsonScoreIntervalTool();
        foreach (var lot in counted.GroupBy(r => r.Sample.Lot, StringComparer.OrdinalIgnoreCase))
        {
            html.Append($"<h3>로트 {WebUtility.HtmlEncode(lot.Key)}</h3>"
                + "<div><table><thead><tr><th>개체</th><th>과검 / 정답 OK</th><th>미검 / 정답 NG</th></tr></thead><tbody>");
            Row("로트 전체", lot);
            foreach (var site in lot.GroupBy(r => r.Name))
                Row(WebUtility.HtmlEncode(site.Key), site);
            html.Append("</tbody></table></div>");
        }

        void Row(string label, IEnumerable<Reading> group)
        {
            var rows = group.ToArray();
            html.Append($"<tr><td>{label}</td><td>{Interval(rows, "OK")}</td><td>{Interval(rows, "NG")}</td></tr>");
        }

        string Interval(Reading[] rows, string expected)
        {
            var trials = rows.Where(r => r.Expected == expected).ToArray();
            if (trials.Length == 0) return "—";
            var events = trials.Count(r => r.Mismatch);
            var counts = $"{events}/{trials.Length}<br>";
            if (trials.DistinctBy(r => r.Sample.Specimen, StringComparer.OrdinalIgnoreCase).Count() != trials.Length)
                return counts + "<span class=\"note\">동일 시편 포함</span>";

            const double twoSided95 = 1.959963984540054;
            var interval = tool.Execute(events, trials.Length, twoSided95);
            if (!interval.Success) throw new InvalidDataException($"Wilson interval unavailable: {interval.Status}.");
            return counts + FormattableString.Invariant(
                $"<span title=\"{interval.LowerBound:R} ~ {interval.UpperBound:R}\">{interval.LowerBound:0.##%} ~ {interval.UpperBound:0.##%}</span>");
        }
    }

    private static string Verdict(ResultStatus? status) => status switch
    {
        ResultStatus.Pass => "OK", ResultStatus.Fail => "NG", ResultStatus.Error => "오류",
        ResultStatus.NotRun => "미검사", ResultStatus.Warning => "경고", _ => "미측정"
    };

    private static void AppendIssues(StringBuilder html, string usage, Reading[] issues)
    {
        html.Append($"<nav id=\"issues-{usage}\" tabindex=\"-1\" class=\"review\" aria-label=\"{usage} 문제 목록\">"
            + $"<div class=\"review-title\"><h3>{usage} · 문제 목록</h3><output aria-live=\"polite\"></output><button type=\"button\" class=\"names\" aria-pressed=\"false\" hidden>전체 이름</button></div>"
            + "<div class=\"filters\" hidden>");
        void Chip(string key, string label, int count) =>
            html.Append($"<button type=\"button\" data-filter=\"{key}\">{label} {count}</button>");
        Chip("all", "전체", issues.Length);
        Chip("reject", "과검", issues.Count(r => r.Counted && r.Expected == "OK"));
        Chip("escape", "미검", issues.Count(r => r.Counted && r.Expected == "NG"));
        Chip("excluded", "제외", issues.Count(r => !r.Counted));
        html.Append("<input type=\"search\" placeholder=\"로트 · 시편 · 개체 · 결함\" aria-label=\"문제 목록 검색\">"
            + "<button type=\"button\" class=\"reset\">초기화</button></div>"
            + "<p class=\"empty note\" hidden>검색 결과 없음</p><ul class=\"issue-list\">");
        static string Name(string value)
        {
            var full = WebUtility.HtmlEncode(value);
            if (value.Length <= 18) return full;
            var brief = WebUtility.HtmlEncode(value[..6] + "…" + value[^6..]);
            return $"<span data-brief=\"{brief}\" title=\"{full}\">{full}</span>";
        }
        foreach (var row in issues)
        {
            var (key, label) = !row.Counted ? ("excluded", "제외")
                : row.Expected == "OK" ? ("reject", "과검") : ("escape", "미검");
            var expected = row.Expected == "Unset" ? "정답 미지정" : $"정답 {row.Expected}";
            var actual = row.Status is ResultStatus.Pass or ResultStatus.Fail ? $"판정 {Verdict(row.Status)}" : Verdict(row.Status);
            var defect = row.Defect is null ? "" : $" · {Name(row.Defect)}";
            html.Append($"<li data-kind=\"{key}\"><span>로트 {Name(row.Sample.Lot)}{defect}</span>"
                + $"<a href=\"#reading-{row.Ordinal}\">{Name(row.Sample.Specimen)} · {Name(row.Name)} · {label}</a>"
                + $"<span>{expected} · {actual}</span></li>");
        }
        html.Append("</ul></nav>");
    }

    // The script filters only the review list. All counts and linked evidence come from the recorded run.
    private const string ReviewScript = """
        for (const nav of document.querySelectorAll('nav.review')) {
          const tools = nav.querySelector('.filters');
          const search = tools.querySelector('input');
          const chips = [...tools.querySelectorAll('button[data-filter]')];
          const items = [...nav.querySelectorAll('li')];
          const terms = items.map(item => item.innerText.toLowerCase());
          const counter = nav.querySelector('output');
          const names = nav.querySelector('.names');
          const longNames = nav.querySelectorAll('[data-brief]');
          function showNames(full) {
            for (const name of longNames) name.textContent = full ? name.title : name.dataset.brief;
          }
          if (longNames.length) {
            names.hidden = false;
            showNames(false);
            names.onclick = () => {
              const full = names.getAttribute('aria-pressed') !== 'true';
              names.setAttribute('aria-pressed',String(full));
              showNames(full);
            };
            window.addEventListener('beforeprint', () => showNames(true));
            window.addEventListener('afterprint', () => showNames(names.getAttribute('aria-pressed') === 'true'));
          }
          const empty = nav.querySelector('.empty');
          let kind = 'all';
          let lastLink;
          nav.closest('section').querySelector('.jump').onclick = () => { lastLink = null; };
          function filter() {
            const words = search.value.trim().toLowerCase().split(/\s+/);
            let count = 0;
            items.forEach((item, i) => {
              item.hidden = (kind !== 'all' && kind !== item.dataset.kind)
                || !words.every(word => terms[i].includes(word));
              if (!item.hidden) count++;
            });
            for (const chip of chips) chip.setAttribute('aria-pressed', String(kind === chip.dataset.filter));
            counter.textContent = count + ' / ' + items.length + '건';
            counter.hidden = kind === 'all' && !search.value.trim();
            empty.hidden = count !== 0;
          }
          for (const chip of chips) chip.onclick = () => { kind = chip.dataset.filter; filter(); };
          search.oninput = filter;
          tools.querySelector('.reset').onclick = () => { kind = 'all'; search.value = ''; filter(); search.focus(); };
          nav.addEventListener('click', e => {
            const link = e.target.closest('a');
            if (link) lastLink = link;
          });
          function follow() {
            const node = document.getElementById(location.hash.slice(1));
            if (node === nav && lastLink && lastLink.getClientRects().length) {
              lastLink.focus({preventScroll:true});
              lastLink.scrollIntoView({block:'center'});
            } else if (node && node.matches('tr[id^="reading-"]') && node.closest('section') === nav.closest('section')) {
              const detail = node.querySelector('details');
              if (detail) detail.open = true;
              node.focus({preventScroll:true});
              node.scrollIntoView({block:'center'});
            }
          }
          tools.hidden = false;
          filter();
          window.addEventListener('hashchange', follow);
          follow();
        }
        """;

    private static string Render(Manifest manifest, List<Reading> rows, List<Reading> files, string unit, string? reason, string? queue, bool independentTrials)
    {
        var script = ReviewScript.Replace("\r\n", "\n");
        var digest = Convert.ToBase64String(SHA256.HashData(Encoding.UTF8.GetBytes(script)));
        var html = new StringBuilder("""
            <!doctype html><html lang="ko"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <meta http-equiv="Content-Security-Policy" content="default-src 'none';style-src 'unsafe-inline';script-src 'sha256-__SCRIPT_DIGEST__';base-uri 'none'">
            <title>개체별 검증</title><style>
            *{box-sizing:border-box}body{background:#f5f8fa;color:#183348;margin:auto;max-width:62rem;padding:clamp(.8rem,3vw,2rem);
            font:1rem/1.5 'Malgun Gothic',system-ui,sans-serif;word-break:keep-all;overflow-wrap:anywhere;font-variant-numeric:tabular-nums}
            header{border-top:4px solid #086c70;padding-top:1rem}h1,h2,h3,p{margin:.4rem 0}h1{font-size:1.65rem}h2{margin-top:2rem;font-size:1.25rem}
            h3{margin-top:1.25rem;font-size:1rem}table{width:100%;background:white;border-collapse:collapse;margin-top:.6rem}
            td,th{padding:.55rem;text-align:right;border-bottom:1px solid #c8d6de}th{background:#e1eaef}tr>:first-child{text-align:left}
            td:not(:first-child),thead th,b{white-space:nowrap}.issue{color:#9b310b;font-weight:700}.note{color:#455f70;font-size:.93rem}
            b{color:#086064}div{overflow:auto}summary{cursor:pointer}td.measure{white-space:normal}
            a{color:#045b75;display:inline-block;padding:.25rem}tr:target,nav:target{background:#fff1bf}
            :focus-visible{outline:2px solid #075f96;outline-offset:-2px}nav{margin:1rem 0}
            @media(max-width:42rem){.readings thead{position:absolute;width:1px;height:1px;overflow:hidden;clip-path:inset(50%)}
            .readings,.readings tbody{display:block}.readings tr{display:grid;grid-template-columns:repeat(3,minmax(0,1fr))}
            .readings td::before{content:attr(data-label);display:block;color:#455f70;font-size:.8rem}
            .readings td{white-space:normal;text-align:left}.readings .measure{grid-column:span 2}}
            @media(max-width:36rem){th,td{padding:.4rem .25rem;font-size:.86rem}td b{display:block}}
            .jump{font-size:.95rem;font-weight:700;color:#075955;background:#d9f1ec;border-radius:.4rem;padding:.5rem .8rem}
            nav.review{background:#fff;border:1px solid #bbced5;border-radius:.6rem;padding:1rem;margin:1.25rem 0;scroll-margin-top:1rem}
            .review:target{border-color:#0a736e}.review h3{margin:0}.review [hidden]{display:none}
            .filters,.review-title{display:flex;align-items:center;flex-wrap:wrap;gap:.4rem;overflow:visible}
            .review-title{justify-content:space-between;margin-bottom:.7rem}
            .review button,.filters input{border:1px solid #a8bec7;border-radius:.35rem;font:inherit;color:inherit;background:#fff;padding:.38rem .7rem}
            .review button{cursor:pointer}.review button:hover{background:#e8f4f3}
            .review [aria-pressed=true],.review [aria-pressed=true]:hover{color:white;background:#07615c;border-color:#07615c}
            .filters input{flex:1 1 14rem;min-width:0}.filters :focus-visible,.issue-list a:focus-visible{outline:3px solid #1674b7;outline-offset:1px}
            .issue-list{margin:.8rem 0 0;list-style:none;padding:0}
            .issue-list li{display:grid;grid-template-columns:minmax(0,2fr) minmax(0,3fr) minmax(0,2fr);gap:.5rem;align-items:center;padding:.55rem .2rem;border-top:1px solid #d6e3e7}
            .issue-list li:hover,.issue-list li:focus-within{background:#eef6f6}
            .issue-list a{font-weight:700}.issue-list li>span:last-child{text-align:right}
            li[data-kind=escape] a{color:#a2321c}li[data-kind=reject] a{color:#8b4d00}
            tr[id^=reading-]{scroll-margin-top:6rem}.readings tr:target{outline:2px solid #9a6410;outline-offset:-2px}
            @media(max-width:42rem){nav.review{padding:.7rem}.filters button{font-size:.84rem;padding:.42rem}
            .filters{display:grid;grid-template-columns:repeat(4,minmax(0,1fr))}
            .filters input{grid-column:span 3;width:100%}.issue-list li{grid-template-columns:1fr;gap:.15rem}
            .issue-list li>span,.issue-list a{padding:.18rem}.issue-list li>span:last-child{text-align:left}.issue-list li>span{font-size:.9rem}
            .readings .measure{grid-column:1/-1}.review-title button{font-size:.84rem}}
            .context{display:none}.readings tr:target .context{display:block;color:#485462;font-weight:400;font-size:.88rem}
            @media print{.filters,.names,.jump,.review output,.review .empty{display:none}.issue-list li[hidden]{display:grid}}
            </style></head><body><header><h1>개체별 검증</h1>
            """);
        html.Append($"<p>{(manifest.LabelOrigin == "synthetic" ? "예제 라벨" : "사용자 라벨")} · 시편 {manifest.Records.Length}개 · 개체 {rows.Count}개{(unit == "raw-height" ? " · 원본 단위" : "")}</p></header>");
        html.Replace("__SCRIPT_DIGEST__", digest);
        html.Append(queue);
        foreach (var split in rows.GroupBy(r => r.Sample.Usage).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var test = split.Key == "Test";
            var rates = test && reason is null;
            var all = Summarize(split.Key, split, rates);
            html.Append($"<section><h2>{split.Key} · 개체 {all.Total}개</h2>");
            SummaryLine(all);
            if (!rates)
                html.Append($"<p class=\"note\">과검률·미검률 계산 제외 · {(test ? reason : "Tuning")}</p>");
            var issues = split.Where(r => r.Mismatch || !r.Counted).ToArray();
            if (issues.Length > 0)
                html.Append($"<a class=\"jump\" href=\"#issues-{split.Key}\">문제 목록 {issues.Length}건</a>");
            Matrix("정답", all);
            LotTable(split);
            Table("개체", split.GroupBy(r => r.Name).Select(g => Summarize(g.Key, g, rates)));
            if (files.Count > 0)
            {
                var records = files.Where(f => f.Sample.Usage == split.Key).ToArray();
                var totals = Summarize(split.Key, records, rates);
                html.Append($"<h3>파일 판정 · {records.Length}개</h3>");
                SummaryLine(totals);
                Matrix("파일 정답", totals);
                LotTable(records);
            }
            if (split.Any(r => r.Defect is not null))
            {
                html.Append("<h3>결함별 미검</h3><div><table><thead><tr><th>결함</th><th>대상</th><th>검출</th><th>미검 / 정답 NG</th><th>제외 사유</th></tr></thead><tbody>");
                foreach (var defects in split.Where(r => r.Expected == "NG").GroupBy(r => r.Defect, StringComparer.OrdinalIgnoreCase))
                {
                    var stats = Summarize(defects.Key ?? "—", defects, rates);
                    html.Append($"<tr><td>{WebUtility.HtmlEncode(stats.Name)}</td><td>{stats.Total}</td><td>{stats.CorrectNg}</td>"
                        + $"<td>{stats.Escape.Text}</td><td class=\"measure\">{(stats.Excluded == 0 ? "—" : stats.ExclusionReasons)}</td></tr>");
                }
                html.Append("</tbody></table></div>");
            }
            if (independentTrials && rates) AppendIntervals(html, split);

            if (issues.Length > 0) AppendIssues(html, split.Key, issues);
            foreach (var sample in split.GroupBy(row => row.Sample))
            {
                html.Append($"<h3>{WebUtility.HtmlEncode(sample.Key.Lot)} · 시편 {WebUtility.HtmlEncode(sample.Key.Specimen)}</h3>"
                    + "<div><table class=\"readings\"><thead><tr><th>개체</th><th>단계</th><th>정답</th><th>판정</th><th>분류</th><th>평균 두께 · ROI</th></tr></thead><tbody>");
                foreach (var row in sample.OrderByDescending(r => r.Mismatch).ThenBy(r => r.Number))
                {
                    var verdict = Verdict(row.Status);
                    var context = row.Mismatch || !row.Counted
                        ? $"<span class=\"context\">{WebUtility.HtmlEncode(sample.Key.Lot)} · 시편 {WebUtility.HtmlEncode(sample.Key.Specimen)}"
                          + (row.Defect is null ? "" : $" · {WebUtility.HtmlEncode(row.Defect)}") + "</span>"
                        : "";
                    var category = !row.Counted ? "제외" : !row.Mismatch ? "일치" : row.Expected == "OK" ? "과검" : "미검";
                    var back = row.Mismatch || !row.Counted ? $"<a href=\"#issues-{split.Key}\">목록</a>" : "";
                    html.Append($"<tr id=\"reading-{row.Ordinal}\" tabindex=\"-1\"{(row.Mismatch ? " class=\"issue\"" : "")}>"
                        + $"<td data-label=\"개체\">{WebUtility.HtmlEncode(row.Name)}</td><td data-label=\"단계\">{row.Number}</td>"
                        + $"<td data-label=\"정답\">{(row.Expected == "Unset" ? "—" : row.Expected)}</td><td data-label=\"판정\">{verdict}</td>"
                        + $"<td data-label=\"분류\">{category} {back}</td><td class=\"measure\" data-label=\"평균 두께 · ROI\">{context}{FormatEvidence(row.Evidence, unit)}</td></tr>");
                }
                html.Append("</tbody></table></div>");
            }
            html.Append("</section>");

            void LotTable(IEnumerable<Reading> readings)
            {
                var lots = readings.GroupBy(r => r.Sample.Lot, StringComparer.OrdinalIgnoreCase)
                    .Select(g => Summarize(g.Key, g, rates)).ToArray();
                if (rates && lots.Length > 1)
                {
                    Worst(lots, "과검", s => s.Reject);
                    Worst(lots, "미검", s => s.Escape);
                }
                Table("로트", lots);
            }

            void Worst(Summary[] lots, string label, Func<Summary, Rate> rate)
            {
                if (lots.Count(lot => rate(lot).Denominator > 0) < 2) return;
                var peak = lots.Where(lot => rate(lot).Fraction is > 0).MaxBy(lot => rate(lot).Fraction);
                if (peak is null) return;
                var ties = lots.Where(lot => rate(lot).Fraction == rate(peak).Fraction);
                html.Append($"<p class=\"issue\">{label}률이 가장 높은 로트 · {string.Join(", ", ties.Select(lot => WebUtility.HtmlEncode(lot.Name)))}</p>");
            }
        }
        if (rows.Any(r => r.Mismatch || !r.Counted))
            html.Append("<script>").Append(script).Append("</script>");
        return html.Append("</body></html>").ToString();

        void SummaryLine(Summary totals)
        {
            html.Append($"<p>과검 {totals.Reject.Text} · 미검 {totals.Escape.Text}</p>"
                + $"<p>판정 {totals.Judged} · 제외 {totals.Excluded}</p>"
                + $"<p class=\"note\">정답 미지정 {totals.Unlabeled} · {totals.StatusCounts}</p>");
        }

        void Matrix(string label, Summary all)
        {
            html.Append($"<div><table><thead><tr><th>{label}</th><th>판정 OK</th><th>판정 NG</th><th>분모</th></tr></thead><tbody>"
                + $"<tr><td>OK</td><td>{all.CorrectOk}</td><td>{all.Reject.Count}</td><td>{all.Reject.Denominator}</td></tr>"
                + $"<tr><td>NG</td><td>{all.Escape.Count}</td><td>{all.CorrectNg}</td><td>{all.Escape.Denominator}</td></tr></tbody></table></div>");
        }

        void Table(string label, IEnumerable<Summary> groups)
        {
            html.Append($"<div><table><thead><tr><th>{label}</th><th>대상</th><th>판정</th><th>제외</th><th>과검 / 정답 OK</th><th>미검 / 정답 NG</th></tr></thead><tbody>");
            foreach (var group in groups)
                html.Append($"<tr><td>{WebUtility.HtmlEncode(group.Name)}</td><td>{group.Total}</td><td>{group.Judged}</td><td>{group.Excluded}</td><td>{group.Reject.Text}</td><td>{group.Escape.Text}</td></tr>");
            html.Append("</tbody></table></div>");
        }
    }
}
