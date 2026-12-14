using System.Text.Json;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Reporting.RunRecords;

public sealed record RunRecordHistoryDetail(
    string RunRecordSha256, string RecipeSha256, string? LotId = null,
    RunRecordMetricConditions? Conditions = null, double? Value = null, string? Exclusion = null)
{
    [JsonIgnore] internal ResultStatus? StepStatus { get; init; }
    [JsonIgnore] internal ResultStatus? MetricStatus { get; init; }
}

public sealed record RunRecordMetricConditions(
    string RecipeSha256, RunRecordWorkflowKind Workflow, string ToolId, string OutputId,
    string? Fingerprint, InspectionRunAlgorithmEvidence? Algorithm, string? FrameId,
    string SourceUnit, string? SensorId, HeightMeasurementEvidence MeasurementEvidence,
    MetricKind Kind, string Unit, string? SeparateRun);

public sealed record RunRecordMetricGroup(
    string? LotId, RunRecordMetricConditions Conditions, string[] RunIds, int MeasuredCount,
    double? Minimum, double? Maximum, double? Mean, double? SampleStandardDeviation)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RunRecordMetricQuantiles? Quantiles { get; init; }
}

public sealed record RunRecordMetricQuantiles(
    double Q1, double Median, double Q3, double Range, int ExcludedPerTail,
    double LowerQuantile, double UpperQuantile, double Spread);

public sealed record RunRecordHistoryAnalysis(
    string? LotId, string? RecipeSha256, string? StepId, string? MetricName,
    int TargetCount, int? UnboundCount, int? MeasuredCount, int? ExcludedCount,
    RunRecordMetricGroup[] Groups)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? QuantileTailFraction { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? QuantileSemantics => QuantileTailFraction.HasValue ? EmpiricalQuantileTool.Semantics : null;

    internal sealed record Binding(string RunId, string RunRecordSha256, string LotId);
    private sealed record Manifest(Binding[] Records);

    private static readonly JsonSerializerOptions ManifestOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    };

    internal static bool ValidId(string? id) =>
        !string.IsNullOrWhiteSpace(id) && id == id.Trim() && !id.Any(char.IsControl);

    internal static Dictionary<string, Binding> ReadLots(string? path)
    {
        var lots = new Dictionary<string, Binding>(StringComparer.OrdinalIgnoreCase);
        if (path is null) return lots;

        using var stream = File.OpenRead(path);
        var manifest = JsonSerializer.Deserialize<Manifest>(stream, ManifestOptions);
        if (manifest is null || manifest.Records.Length == 0)
            throw new InvalidDataException("The lot manifest requires at least one record.");

        foreach (var item in manifest.Records)
        {
            if (item is null || !ValidId(item.RunId) || !ValidId(item.LotId)
                || !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(item.RunRecordSha256))
                throw new InvalidDataException("Each lot binding requires runId, runRecordSha256 and lotId.");

            if (!lots.TryAdd(item.RunId, item with { RunRecordSha256 = item.RunRecordSha256.ToUpperInvariant() }))
                throw new InvalidDataException($"Duplicate lot binding for '{item.RunId}'.");
        }
        return lots;
    }

    internal static RunRecordHistoryDetail Project(
        InspectionRunRecord record, string hash, RunRecordHistoryQueryOptions options)
    {
        var detail = new RunRecordHistoryDetail(hash, record.Recipe.Sha256.ToUpperInvariant());
        if (!ValidId(record.RunId)) throw new InvalidDataException("Invalid Run ID.");
        if (options.StepId is null) return detail;

        var steps = record.Steps?.Where(x => string.Equals(x.Id, options.StepId, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (steps is not [{ } step] || step.Id != options.StepId)
            return detail with { Exclusion = "MissingOrAmbiguousStep" };

        detail = detail with { StepStatus = step.Status };
        var metrics = step.Metrics.Where(x => string.Equals(x.Name, options.MetricName, StringComparison.OrdinalIgnoreCase)).ToArray();
        if (metrics is not [{ } metric] || metric.Name != options.MetricName || !Enum.IsDefined(metric.Kind))
            return detail with { Exclusion = "MissingOrAmbiguousMetric" };

        var source = record.Source;
        // Retain a single reading for incomplete legacy identities without pooling it across runs.
        var comparable = ToolRecipeValidationSampleDefinition.IsValidSourceSha256(detail.RecipeSha256)
            && ValidId(step.ToolId) && ValidId(step.OutputEntityId) && ValidId(source.FrameId)
            && ValidId(source.Unit) && (ValidId(metric.Unit) || metric.Kind is MetricKind.Count or MetricKind.Number)
            && step.SemanticFingerprint is not null && record.WorkflowKind != RunRecordWorkflowKind.Unknown;
        var conditions = new RunRecordMetricConditions(
            detail.RecipeSha256, record.WorkflowKind, step.ToolId, step.OutputEntityId,
            step.SemanticFingerprint?.ToUpperInvariant(), step.AlgorithmEvidence, source.FrameId,
            source.Unit, source.SensorId, source.EffectiveMeasurementEvidence,
            metric.Kind, metric.Unit, comparable ? null : record.RunId);
        detail = detail with { Conditions = conditions, MetricStatus = metric.Status };
        if (record.Status is ResultStatus.Error or ResultStatus.NotRun
            || !Enum.IsDefined(step.Status) || step.Status is ResultStatus.Error or ResultStatus.NotRun
            || metric.Status is { } status && (!Enum.IsDefined(status) || status is ResultStatus.Error or ResultStatus.NotRun))
            return detail with { Exclusion = "ErrorOrNotRun" };

        return double.IsFinite(metric.Value)
            ? detail with { Value = metric.Value }
            : detail with { Exclusion = "NonFinite" };
    }

    internal static RunRecordHistoryAnalysis Summarize(
        IReadOnlyList<RunRecordHistoryEntry> records, RunRecordHistoryQueryOptions options)
    {
        var groups = records.Where(x => x.Detail!.Conditions is not null)
            .GroupBy(x => (Lot: x.Detail!.LotId?.ToUpperInvariant(), Conditions: x.Detail.Conditions!))
            .Select(group =>
            {
                var values = group.Where(x => x.Detail!.Value.HasValue).Select(x => x.Detail!.Value!.Value).ToArray();
                var summary = values.Length == 0 ? null : new HeightDistributionStatisticsTool().Execute(values,
                    new HeightDistributionStatisticsOptions { BinCount = 1, ZeroIsMissing = false });
                var repeatability = values.Length < 2 ? null : new RepeatabilityStatisticsTool().Execute(values,
                    RepeatabilityNegativeVariancePolicy.ClampAnyNegative);
                var result = new RunRecordMetricGroup(group.First().Detail!.LotId, group.Key.Conditions,
                    group.Select(x => x.RunId).ToArray(), values.Length,
                    summary?.Success == true ? summary.Minimum : null,
                    summary?.Success == true ? summary.Maximum : null,
                    summary?.Success == true ? summary.Mean : null,
                    repeatability?.Success == true ? repeatability.SampleStandardDeviation : null);
                if (options.QuantileTailFraction is not { } tail || values.Length == 0 || group.Key.Conditions.SeparateRun is not null)
                    return result;
                var quantiles = new EmpiricalQuantileTool().Execute(values, tail);
                if (!quantiles.Success || quantiles.FiniteCount != values.Length)
                    throw new InvalidDataException($"History quantiles unavailable: {quantiles.Status}.");
                return result with
                {
                    Quantiles = new RunRecordMetricQuantiles(quantiles.Q1, quantiles.Median, quantiles.Q3, quantiles.Range,
                        quantiles.ExcludedPerTail, quantiles.LowerQuantile, quantiles.UpperQuantile, quantiles.Spread)
                };
            }).ToArray();
        int? measured = options.StepId is null ? null : records.Count(x => x.Detail!.Value.HasValue);
        return new RunRecordHistoryAnalysis(options.LotId, options.RecipeSha256, options.StepId, options.MetricName,
            records.Count, options.LotsPath is null ? null : records.Count(x => x.Detail!.LotId is null),
            measured, records.Count - measured, groups) { QuantileTailFraction = options.QuantileTailFraction };
    }
}
