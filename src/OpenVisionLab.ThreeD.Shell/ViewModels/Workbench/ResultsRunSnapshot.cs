using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Viewer.Localization;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>Immutable display data from a saved run; never reloads or rejudges its measurements.</summary>
public sealed record ResultsRunSnapshot(
    string RunId,
    DateTimeOffset RecordedAt,
    string RecipeName,
    string RecipeVersion,
    string RecipeSha256,
    string SourcePath,
    string SourceEntityId,
    string SourceSha256,
    string Unit,
    string FrameId,
    ResultStatus Status,
    string Message,
    double ElapsedMilliseconds,
    int StepCount,
    int PassCount,
    int FailCount,
    int ErrorCount,
    IReadOnlyList<ResultsStoredMetric> Metrics,
    IReadOnlyList<ResultsStoredFailure> Failures)
{
    public bool HasRecordedFrame { get; init; }
    public string SourceName => Path.GetFileName(SourcePath);
    public string RecordedAtText => RecordedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.CurrentCulture);
    public string RecipeIdentity
    {
        get
        {
            if (string.IsNullOrWhiteSpace(RecipeName)) return "—";
            var name = OperatorFileDisplayName.FromPath(RecipeName);
            return string.IsNullOrWhiteSpace(name) ? "—" : name;
        }
    }
    // 오류 건수 라벨과 종합 판정은 화면 언어의 판정 라벨을 쓴다(영어 UI는 기존과 같은 Error · Pass).
    public string DecisionSummary =>
        $"OK {PassCount} · NG {FailCount} · {ThreeDLocalization.Shared.ResultStatusLabel(ResultStatus.Error)} {ErrorCount} · {ThreeDLocalization.Shared.ResultStatusLabel(Status)}";

    public static ResultsRunSnapshot? FromRecord(InspectionRunRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (!InspectionRunRecord.SupportsSchemaVersion(record.SchemaVersion)
            || record.Recipe is null || record.Source is null || record.Metrics is null
            || string.IsNullOrWhiteSpace(record.Source.Path)
            || record.Steps?.Any(step => step is null || step.Metrics is null) == true) return null;
        var metrics = record.Steps is { Count: > 0 } steps
            ? steps.SelectMany(step => step.Metrics.Select(metric => CreateMetric(
                step.Id, step.ToolName, step.SemanticFingerprint ?? record.Recipe.Sha256, step.Status, step.Message, metric))).ToArray()
            : record.Metrics.Select(metric => CreateMetric(
                record.Step?.Id ?? record.ToolName, record.ToolName, record.Recipe.Sha256, record.Status, record.Message, metric)).ToArray();
        var failures = record.Steps?.Where(step => step.Status is ResultStatus.Fail or ResultStatus.Error)
            .Select(step => ResultsStoredFailure.FromStep(step, record.Source))
            .ToArray() ?? [];
        if (failures.Length == 0 && record.Status is ResultStatus.Fail or ResultStatus.Error)
            failures = [new ResultsStoredFailure(record.ToolName, record.Status, record.Message, string.Empty)
            {
                StepId = record.Step?.Id ?? string.Empty
            }];
        var statuses = record.Steps is { Count: > 0 } savedSteps
            ? savedSteps.Select(step => step.Status).ToArray() : [record.Status];
        return new ResultsRunSnapshot(record.RunId, record.RecordedAtUtc, Path.GetFileName(record.Recipe.Path) ?? string.Empty,
            record.Recipe.Version, record.Recipe.Sha256, record.Source.Path, record.Source.EntityId,
            record.Source.Sha256, record.Source.Unit, record.Source.FrameId ?? record.Source.EntityId, record.Status,
            record.Message, record.ElapsedMilliseconds, record.Steps?.Count ?? (record.Step is null ? 0 : 1),
            statuses.Count(status => status == ResultStatus.Pass), statuses.Count(status => status == ResultStatus.Fail),
            statuses.Count(status => status == ResultStatus.Error),
            new ReadOnlyObservableCollection<ResultsStoredMetric>(new ObservableCollection<ResultsStoredMetric>(metrics)),
            new ReadOnlyObservableCollection<ResultsStoredFailure>(new ObservableCollection<ResultsStoredFailure>(failures)))
        { HasRecordedFrame = !string.IsNullOrWhiteSpace(record.Source.FrameId) };
    }

    private static ResultsStoredMetric CreateMetric(string stepId, string toolName, string identity,
        ResultStatus executionStatus, string executionMessage, InspectionRunMetric metric) =>
        new($"{stepId}\u001F{metric.Name}\u001F{metric.Kind}\u001F{metric.Unit}",
            stepId, toolName, metric.Name, metric.Kind, metric.Value, metric.Unit, metric.Status, executionStatus, identity)
        {
            HasUnconfiguredAcceptance = executionStatus == ResultStatus.NotRun
                && executionMessage == ToolRecipeStep.UnconfiguredAcceptanceMessage
        };
}

public sealed record ResultsStoredMetric(
    string Key, string StepId, string ToolName, string Name, MetricKind Kind, double Value,
    string Unit, ResultStatus? Status, ResultStatus ExecutionStatus, string SettingsIdentity)
{
    internal (string StepId, string Name, MetricKind Kind) MetricIdentity => (StepId, Name, Kind);
    public bool IsFinite => double.IsFinite(Value);
    internal bool HasUnconfiguredAcceptance { get; init; }
    internal bool HasError => Status == ResultStatus.Error || ExecutionStatus == ResultStatus.Error;
    internal bool IsMeasured => IsFinite && !HasError
        && (HasUnconfiguredAcceptance || (Status != ResultStatus.NotRun && ExecutionStatus != ResultStatus.NotRun));
    public string DisplayName => ViewerLocalization.Shared.LocalizeRuntimeText(Name, "MeasurementMetric");
    public string ValueText => IsFinite ? Value.ToString("0.##", CultureInfo.CurrentCulture) : "—";
    public string StatusText => Status?.ToString() ?? "—";
}

public sealed record FailureMetric(InspectionRunMetric Metric)
{
    public string Label => Metric.Name switch
    {
        "Minimum" => L("최소", "Minimum"),
        "Maximum" => L("최대", "Maximum"),
        "Range" => L("범위", "Range"),
        "Reference fit H RMS" => L("기준면 RMS", "Reference RMS"),
        "Reference sample count" => L("기준면 샘플 수", "Reference samples"),
        "ValidSampleCount" => L("사용 샘플 수", "Samples used"),
        "LowerLimit" => L("하한", "Lower limit"),
        "UpperLimit" => L("상한", "Upper limit"),
        "BelowLowerLimitCount" => L("하한 미달 수", "Below lower limit"),
        "AboveUpperLimitCount" => L("상한 초과 수", "Above upper limit"),
        "PeakToValley" => "PV",
        "MaximumPeakToValley" => L("PV 상한", "PV limit"),
        "Rms" => "RMS",
        "MaximumRms" => L("RMS 상한", "RMS limit"),
        _ => ViewerLocalization.Shared.LocalizeRuntimeText(Metric.Name, "MeasurementMetric")
    };

    public string DisplayValue => Metric.Unit == "count" ? Metric.Value.ToString("G", CultureInfo.CurrentCulture)
        : $"{Metric.Value:G} {Metric.Unit}".TrimEnd();

    public bool Failed => Metric.Status is ResultStatus.Fail or ResultStatus.Error;
    private static string L(string ko, string en) => OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? en : ko;
}

public sealed record ResultsStoredFailure(string ToolName, ResultStatus Status, string Message, string ValueText)
{
    public string Verdict => ThreeDLocalization.Shared.ResultStatusLabel(Status);
    public string StepId { get; init; } = string.Empty;
    public InspectionAppliedMeasurementRoi? Roi { get; init; }
    public IReadOnlyList<FailureMetric> Metrics { get; init; } = [];
    public int? StepNumber { get; init; }
    public string Title => StepNumber is { } number ? $"{number:00}  {ToolName}" : ToolName;
    public string Summary { get; init; } = ValueText;
    public string Location => Roi?.Rectangle is { } r
        ? $"X {r.Column}  Y {r.Row}  ·  {r.ColumnCount} × {r.RowCount}" : string.Empty;

    internal static ResultsStoredFailure FromStep(InspectionRunStepResult step, InspectionRunSource source)
    {
        // Keep the recorded precision: a rounded value can appear to be exactly on the acceptance limit.
        var all = string.Join(" · ", step.Metrics.Select(m => $"{m.Name} {m.Value:G} {m.Unit}".TrimEnd()));
        var primary = step.ToolId switch
        {
            "thickness" => Thickness(),
            "warpage" => string.Join(" · ", new[] { Value("PeakToValley", "PV", "MaximumPeakToValley"),
                Value("Rms", "RMS", "MaximumRms") }.Where(value => value.Length > 0)),
            _ => string.Empty
        };
        return new(step.ToolName, step.Status, step.Message, all)
        {
            StepId = step.Id,
            StepNumber = step.RecipeIndex + 1,
            Metrics = new ReadOnlyObservableCollection<FailureMetric>(
                new ObservableCollection<FailureMetric>(step.Metrics.Select(m => new FailureMetric(m)))),
            Roi = step.AppliedMeasurementRoi is { } roi && roi.Matches(step, source) ? roi : null,
            Summary = primary.Length > 0 ? primary : step.Message
        };

        string Thickness()
        {
            var mean = step.Metrics.FirstOrDefault(m => m.Name == "Mean");
            if (mean?.Status == ResultStatus.Fail) return Value("Mean", "Mean", "UpperLimit", "LowerLimit");
            var extremes = step.Metrics.Where(m => m.Status == ResultStatus.Fail && m.Name is "Minimum" or "Maximum")
                .Select(m => Value(m.Name, m.Name == "Minimum" ? "Min" : "Max", "UpperLimit", "LowerLimit"))
                .Where(text => text.Length > 0);
            var cause = string.Join(" · ", extremes);
            return cause.Length > 0 ? cause : Value("Mean", "Mean", "UpperLimit", "LowerLimit");
        }

        string Value(string name, string label, string upperName, string? lowerName = null)
        {
            InspectionRunMetric? Find(string key) => step.Metrics.FirstOrDefault(m =>
                m.Name == key && m.Unit == source.Unit && double.IsFinite(m.Value));
            if (Find(name) is not { } metric) return string.Empty;
            var lower = lowerName is null ? null : Find(lowerName);
            var upper = Find(upperName);
            var limits = (lower, upper) switch
            {
                (not null, not null) => $"  ({lower.Value:G} ~ {upper.Value:G})",
                (null, not null) => $"  (≤ {upper.Value:G})",
                (not null, null) => $"  (≥ {lower.Value:G})",
                _ => string.Empty
            };
            return $"{label} {metric.Value:G} {metric.Unit}{limits}";
        }
    }
}

public sealed record ResultsMeasurementOption(string Key, string DisplayName, string Unit)
{
    internal (string StepId, string Name, MetricKind Kind) MetricIdentity { get; init; }
}
public sealed record ResultsTrendPoint(RunRecordRecentItem Record, ResultsRunSnapshot Snapshot, ResultsStoredMetric Metric)
{
    internal int TrendIndex { get; init; }
    internal (string SettingsIdentity, string? FrameId, string Unit, string MetricKey) ComparisonGroup =>
        (Metric.SettingsIdentity, Snapshot.HasRecordedFrame && !string.IsNullOrWhiteSpace(Snapshot.FrameId) ? Snapshot.FrameId : null,
            Metric.Unit, Metric.Key);
    internal bool HasComparableIdentity => ComparisonGroup.FrameId is not null && !string.IsNullOrWhiteSpace(Metric.SettingsIdentity);
    internal bool CanJoinTo(ResultsTrendPoint other) =>
        Math.Abs(TrendIndex - other.TrendIndex) == 1 && HasComparableIdentity && ComparisonGroup == other.ComparisonGroup;

    public string RecordedAt => Snapshot.RecordedAtText;
    public string RecipeIdentity => Snapshot.RecipeIdentity;
    public string Value => Metric.ValueText;
    public string Unit => Metric.Unit;
    public string Status => Metric.StatusText;
    public string DisplayVerdict => Metric.Status switch
    {
        ResultStatus.Pass => "OK",
        ResultStatus.Fail => "NG",
        _ => "—"
    };
    public int ValueCount => 1;
    public int FailCount => Metric.Status == ResultStatus.Fail ? 1 : 0;
}

public sealed record ResultsMeasurementStatistics(string RecipeIdentity, string SettingsIdentity, string FrameId, string Unit,
    int ValueCount, double? Mean, double? Minimum, double? Maximum, double? SampleStandardDeviation, int FailCount, int ErrorCount)
{
    public bool ShowFrameInGroupLabel { get; init; }
    public int ExcludedCount { get; init; }
    public int TotalCount => ValueCount + ExcludedCount;
    internal int? GroupNumber { get; init; }
    public string GroupLabel
    {
        get
        {
            var label = ShowFrameInGroupLabel
                ? $"{(FrameId.Length == 0 ? "—" : FrameId)} · {RecipeIdentity}"
                : RecipeIdentity;
            return GroupNumber is { } number ? $"{label} · #{number}" : label;
        }
    }
    public string MeanText => Format(Mean);
    public string MinimumText => Format(Minimum);
    public string MaximumText => Format(Maximum);
    public string SigmaText => Format(SampleStandardDeviation);
    private static string Format(double? value) => value is { } number && double.IsFinite(number) ? number.ToString("0.##", CultureInfo.CurrentCulture) : "—";
}

public enum ResultsHistorySection
{
    Trend,
    Failures,
    Report
}
