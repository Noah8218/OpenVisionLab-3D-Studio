using System.Diagnostics;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record ToolRecipeValidationStepResult(
    int Order,
    string StepId,
    string ToolName,
    ResultStatus Status,
    string Evidence,
    IReadOnlyList<Metric> Metrics,
    IReadOnlyList<Overlay> Overlays)
{
    // Display buffers stay in memory; the persisted validation contract contains numeric evidence, not rendered samples.
    [System.Text.Json.Serialization.JsonIgnore]
    public HeightMeasurementColorSnapshot? ColorSnapshot { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PhysicalEdgeGapFlushDiagnostics? PhysicalEdgeDiagnostics { get; init; }
}

public sealed record ToolRecipeValidationSampleResult(
    int Order,
    string SourcePath,
    string SourceContentSha256,
    ToolRecipeValidationSampleRole Role,
    ResultStatus Status,
    string Message,
    TimeSpan Duration,
    IReadOnlyList<ToolRecipeValidationStepResult> Steps)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public ToolRecipeOrderedGraphExecutionResult? Execution { get; init; }

    public ToolRecipeValidationExpectation? Expectation { get; init; }
    public ToolRecipeValidationUsage? Usage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedSourceSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolRecipeValidationSampleLineage? Lineage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? RejectedSourceSha256 { get; init; }

    [JsonIgnore]
    public bool HasSourceIdentityMismatch => RejectedSourceSha256 is not null;

    [JsonIgnore]
    public bool HasConfirmedSourceIdentity => ToolRecipeValidationSampleDefinition.IsValidSourceSha256(SourceContentSha256)
        && !HasSourceIdentityMismatch
        && string.Equals(Execution?.SourceQuality?.Source.ContentSha256, SourceContentSha256, StringComparison.OrdinalIgnoreCase);

    public string? GetVerifiedSourcePin() => Status is ResultStatus.Pass or ResultStatus.Fail && HasConfirmedSourceIdentity
        ? SourceContentSha256 : null;
    public ToolRecipeValidationExpectation EffectiveExpectation => ToolRecipeValidationSampleDefinition.ResolveExpectation(Role, Expectation);
    public ToolRecipeValidationUsage EffectiveUsage => ToolRecipeValidationSampleDefinition.ResolveUsage(Role, Usage);
}

public sealed record ToolRecipeValidationSetResult(
    ResultStatus Status,
    string Message,
    TimeSpan Duration,
    IReadOnlyList<ToolRecipeValidationSampleResult> Samples);

public sealed record ToolRecipeValidationProgress(
    int CompletedCount,
    int TotalCount,
    string CurrentSourcePath,
    ResultStatus? CompletedStatus);

public sealed record ToolRecipeValidationSampleInput(
    string SourcePath,
    ToolRecipeValidationSampleRole Role)
{
    public ToolRecipeValidationExpectation? Expectation { get; init; }
    public ToolRecipeValidationUsage? Usage { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ExpectedSourceSha256 { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public ToolRecipeValidationSampleLineage? Lineage { get; init; }
    public ToolRecipeValidationExpectation EffectiveExpectation => ToolRecipeValidationSampleDefinition.ResolveExpectation(Role, Expectation);
    public ToolRecipeValidationUsage EffectiveUsage => ToolRecipeValidationSampleDefinition.ResolveUsage(Role, Usage);
    public ToolRecipeValidationSampleRole DevelopmentRole => ToolRecipeValidationSampleDefinition.ResolveDevelopmentRole(EffectiveExpectation, EffectiveUsage);

    public static ToolRecipeValidationSampleInput FromDefinition(ToolRecipeValidationSampleDefinition sample) =>
        new(sample.SourcePath, sample.Role)
        { Expectation = sample.EffectiveExpectation, Usage = sample.EffectiveUsage, ExpectedSourceSha256 = sample.ExpectedSourceSha256, Lineage = sample.Lineage };
}

/// <summary>
/// Executes a taught recipe against an explicit, ordered set of same-grid C3D
/// samples without changing the authored recipe. Every sample goes through the
/// general ordered typed graph executor; unsupported tool IDs fail closed.
/// </summary>
public static class ToolRecipeValidationSetExecution
{
    public static bool CanExecute(ToolRecipeDocument document, out string message)
        => ToolRecipeOrderedGraphExecution.CanExecute(document, out message);

    public static ToolRecipeValidationSetResult Execute(
        ToolRecipeDocument document,
        IReadOnlyList<string> sourcePaths,
        CancellationToken cancellationToken = default,
        IProgress<ToolRecipeValidationProgress>? progress = null) =>
        Execute(
            document,
            sourcePaths
                .Select(path => new ToolRecipeValidationSampleInput(
                    path,
                    ToolRecipeValidationSampleRole.Good))
                .ToArray(),
            cancellationToken,
            progress);

    public static ToolRecipeValidationSetResult Execute(
        ToolRecipeDocument document,
        IReadOnlyList<ToolRecipeValidationSampleInput> sourceSamples,
        CancellationToken cancellationToken = default,
        IProgress<ToolRecipeValidationProgress>? progress = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(sourceSamples);

        var stopwatch = Stopwatch.StartNew();
        if (!CanExecute(document, out var capabilityMessage))
        {
            return new ToolRecipeValidationSetResult(
                ResultStatus.Error,
                capabilityMessage,
                stopwatch.Elapsed,
                []);
        }

        var normalizedSamples = sourceSamples
            .Where(sample => !string.IsNullOrWhiteSpace(sample.SourcePath))
            .Select(sample => sample with
            {
                SourcePath = Path.GetFullPath(sample.SourcePath),
                Lineage = sample.Lineage?.Normalize()
            })
            .ToArray();
        var conflictingRole = normalizedSamples
            .GroupBy(sample => sample.SourcePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Select(item => (item.EffectiveExpectation, item.EffectiveUsage)).Distinct().Count() > 1);
        if (conflictingRole is not null)
        {
            return new ToolRecipeValidationSetResult(
                ResultStatus.Error,
                $"Validation sample '{conflictingRole.Key}' has conflicting roles.",
                stopwatch.Elapsed,
                []);
        }
        var conflictingPin = normalizedSamples
            .GroupBy(sample => sample.SourcePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Select(item => item.ExpectedSourceSha256).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
        if (conflictingPin is not null)
        {
            return new ToolRecipeValidationSetResult(ResultStatus.Error,
                $"Validation sample '{conflictingPin.Key}' has conflicting expected SHA-256 identities.", stopwatch.Elapsed, []);
        }
        var conflictingLineage = normalizedSamples
            .GroupBy(sample => sample.SourcePath, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Skip(1).Any(item => !ToolRecipeValidationSampleLineage.IdentityEquals(item.Lineage, group.First().Lineage)));
        if (conflictingLineage is not null)
        {
            return new ToolRecipeValidationSetResult(ResultStatus.Error,
                $"Validation sample '{conflictingLineage.Key}' has conflicting lineage metadata.", stopwatch.Elapsed, []);
        }
        var orderedSamples = normalizedSamples
            .DistinctBy(sample => sample.SourcePath, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (orderedSamples.Length == 0)
        {
            return new ToolRecipeValidationSetResult(
                ResultStatus.Error,
                "Validation Set has no C3D samples.",
                stopwatch.Elapsed,
                []);
        }

        var samples = new List<ToolRecipeValidationSampleResult>(orderedSamples.Length);
        for (var sampleIndex = 0; sampleIndex < orderedSamples.Length; sampleIndex++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var sourceSample = orderedSamples[sampleIndex];
            var sourcePath = sourceSample.SourcePath;
            progress?.Report(new ToolRecipeValidationProgress(
                sampleIndex,
                orderedSamples.Length,
                sourcePath,
                null));
            var sample = ExecuteSample(
                document,
                sourceSample,
                sampleIndex + 1,
                cancellationToken) with
            {
                Expectation = sourceSample.EffectiveExpectation,
                Usage = sourceSample.EffectiveUsage,
                ExpectedSourceSha256 = sourceSample.ExpectedSourceSha256,
                Lineage = sourceSample.Lineage
            };
            samples.Add(sample);
            progress?.Report(new ToolRecipeValidationProgress(
                sampleIndex + 1,
                orderedSamples.Length,
                sourcePath,
                sample.Status));
        }

        stopwatch.Stop();
        var status = Aggregate(samples.Select(sample => sample.Status));
        var passCount = samples.Count(sample => sample.Status == ResultStatus.Pass);
        var failCount = samples.Count(sample => sample.Status == ResultStatus.Fail);
        var errorCount = samples.Count(sample => sample.Status == ResultStatus.Error);
        return new ToolRecipeValidationSetResult(
            status,
            $"{samples.Count} sample(s) completed | Pass {passCount} | Fail {failCount} | Error {errorCount}",
            stopwatch.Elapsed,
            samples);
    }

    private static ToolRecipeValidationSampleResult ExecuteSample(
        ToolRecipeDocument document,
        ToolRecipeValidationSampleInput sample,
        int order,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var execution = ToolRecipeOrderedGraphExecution.Execute(
                document,
                sample.SourcePath,
                existingSourceQuality: null,
                cancellationToken: cancellationToken,
                expectedSourceSha256: sample.ExpectedSourceSha256);
            var artifacts = execution.Steps.Any(step => step.ToolId == PhysicalEdgeGapFlushDiagnostics.ToolId)
                ? execution.Steps.ToDictionary(step => step.OutputEntityId, StringComparer.OrdinalIgnoreCase)
                : null;
            var steps = execution.Steps
                .Select(step =>
                {
                    var metrics = step.Result.Metrics.Where(metric => double.IsFinite(metric.Value)).ToArray();
                    var evidence = metrics.Length == step.Result.Metrics.Count ? step.Evidence : step.Result.Message;
                    return new ToolRecipeValidationStepResult(
                        step.Order,
                        step.StepId,
                        step.ToolName,
                        step.Result.Status,
                        evidence,
                        metrics,
                        step.Result.Overlays)
                    {
                        ColorSnapshot = step.ColorSnapshot,
                        PhysicalEdgeDiagnostics = step.ToolId == PhysicalEdgeGapFlushDiagnostics.ToolId
                            ? PhysicalEdgeGapFlushDiagnostics.Create(execution.SourceContentSha256, step, artifacts!)
                            : null
                    };
                })
                .ToArray();

            stopwatch.Stop();
            return new ToolRecipeValidationSampleResult(
                order,
                sample.SourcePath,
                execution.SourceContentSha256,
                sample.DevelopmentRole,
                execution.Status,
                execution.Message,
                stopwatch.Elapsed,
                steps) { Execution = execution, RejectedSourceSha256 = execution.RejectedSourceSha256 };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException
            or OverflowException)
        {
            stopwatch.Stop();
            return new ToolRecipeValidationSampleResult(
                order,
                sample.SourcePath,
                string.Empty,
                sample.DevelopmentRole,
                ResultStatus.Error,
                exception.Message,
                stopwatch.Elapsed,
                []);
        }
    }

    private static ResultStatus Aggregate(IEnumerable<ResultStatus> statuses)
    {
        var statusArray = statuses.ToArray();
        if (statusArray.Contains(ResultStatus.Error)) return ResultStatus.Error;
        if (statusArray.Contains(ResultStatus.Fail)) return ResultStatus.Fail;
        if (statusArray.Contains(ResultStatus.Warning)) return ResultStatus.Warning;
        return ResultStatus.Pass;
    }
}
