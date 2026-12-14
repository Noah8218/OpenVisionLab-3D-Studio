using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;

namespace OpenVisionLab.ThreeD.Tools;

public sealed record ToolRecipeOrderedGraphStepResult(
    int Order,
    string StepId,
    string ToolId,
    string ToolName,
    string OutputEntityId,
    string? OutputContentSha256,
    ToolResult Result,
    string Evidence,
    C3DCompletenessGridMetricOutput? CompletenessGrid = null,
    string? LevelFrameContentSha256 = null,
    string? LevelFrameQualityContentSha256 = null,
    string? FrameChainContentSha256 = null,
    string? OutputSemanticFingerprint = null,
    C3DConnectedRegionGateOutput? ConnectedRegionGate = null,
    C3DSignedHeightDeltaArtifact? SignedDeltaBackgroundSubtraction = null)
{
    public ToolRecipeSemanticIdentityEvidence? SemanticIdentityEvidence { get; init; }
    public HeightMeasurementColorSnapshot? ColorSnapshot { get; init; }
    [JsonIgnore]
    public object? RuntimeOutput { get; init; }
    [JsonIgnore]
    public C3DOutlierCellMap? OutlierMask { get; init; }
    [JsonIgnore]
    public C3DNinePointSurfaceCompensationEvaluation? NinePointCompensation { get; init; }
    internal IReadOnlyList<HeightDifferenceEdgeScanlineDiagnostics>? Scanlines { get; init; }
}

public sealed record ToolRecipeSemanticIdentityEvidence(
    string AlgorithmDefinitionVersion,
    string SdkPackageId,
    string SdkPackageVersion);

public sealed record ToolRecipeOrderedGraphExecutionResult(
    ResultStatus Status,
    string Message,
    TimeSpan Duration,
    string SourceContentSha256,
    SourceQualityReport? SourceQuality,
    ToolRecipeDocument ReboundDocument,
    IReadOnlyList<ToolRecipeOrderedGraphStepResult> Steps)
{
    internal string? RejectedSourceSha256 { get; init; }
}

/// <summary>
/// Replays the currently executable typed recipe graph against one explicit
/// same-grid C3D sample. The authored document is immutable: raw-source and
/// generated A3 selection identities are rebound only in the returned
/// per-sample document.
/// </summary>
public static class ToolRecipeOrderedGraphExecution
{
    public static bool CanExecute(ToolRecipeDocument document, out string message)
    {
        ArgumentNullException.ThrowIfNull(document);
        var validation = ToolRecipeValidator.Validate(document);
        if (!validation.IsValid)
        {
            message = string.Join(" ", validation.Errors);
            return false;
        }
        if (document.Steps.FirstOrDefault(step => step.OutputEnabled && step.AcceptanceLimitsConfigured == false) is { } unconfigured)
        {
            message = $"Step '{unconfigured.ToolName}': Configure acceptance limits before ordered inspection.";
            return false;
        }
        if (!string.Equals(document.Source.Format, "C3D", StringComparison.OrdinalIgnoreCase))
        {
            message = "Ordered graph replay currently requires one recipe-bound C3D source.";
            return false;
        }
        if (document.Steps.Count == 0)
        {
            message = "Ordered graph replay requires at least one taught inspection step.";
            return false;
        }

        var unsupported = document.Steps.FirstOrDefault(step => !ToolRecipeOrderedGraphStepExecutor.IsSupported(step.ToolId));
        if (unsupported is not null)
        {
            message =
                $"Ordered graph replay does not support step '{unsupported.Id}' ({unsupported.ToolName}). "
                + "No executable typed adapter is registered for that tool.";
            return false;
        }

        var usedInputs = document.Steps.Where(step => step.OutputEnabled)
            .SelectMany(step => step.InputEntityIds)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var selection in document.Selections ?? [])
        {
            var binding = selection.SourceBinding;
            if (!usedInputs.Contains(selection.Id)
                || !string.Equals(selection.RootSourceId, document.Source.Id, StringComparison.OrdinalIgnoreCase)
                || !IsRawC3DBinding(binding))
            {
                continue;
            }

            // Match the authored teaching source before the binding is replaced with the sample identity.
            if ((document.Source.GridWidth is { } width && binding.GridWidth != width)
                || (document.Source.GridHeight is { } height && binding.GridHeight != height)
                || (!string.IsNullOrWhiteSpace(document.Source.ContentSha256)
                    && !string.Equals(binding.ContentSha256, document.Source.ContentSha256, StringComparison.OrdinalIgnoreCase)))
            {
                message = $"Raw C3D selection '{selection.Id}' has a stale teaching binding. Its grid or SHA-256 differs from the authored source. Re-teach the selection before ordered replay.";
                return false;
            }
        }

        message =
            $"Ready to replay {document.Steps.Count} authored typed step(s) in recipe order "
            + "against same-grid C3D samples.";
        return true;
    }

    public static ToolRecipeOrderedGraphExecutionResult Execute(
        ToolRecipeDocument document,
        string sourcePath,
        SourceQualityReport? existingSourceQuality = null,
        CancellationToken cancellationToken = default) =>
        Execute(document, sourcePath, existingSourceQuality, cancellationToken, expectedSourceSha256: null);

    public static ToolRecipeOrderedGraphExecutionResult ExecuteWithSectionEvidence(
        ToolRecipeDocument document, string sourcePath, CancellationToken cancellationToken = default) =>
        Execute(document, sourcePath, null, cancellationToken, expectedSourceSha256: null, captureSections: true);

    internal static ToolRecipeOrderedGraphExecutionResult Execute(
        ToolRecipeDocument document,
        string sourcePath,
        SourceQualityReport? existingSourceQuality,
        CancellationToken cancellationToken,
        string? expectedSourceSha256,
        bool captureSections = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        var stopwatch = Stopwatch.StartNew();
        if (expectedSourceSha256 is not null && !ToolRecipeValidationSampleDefinition.IsValidSourceSha256(expectedSourceSha256))
        {
            return Error(document, string.Empty, "Validation sample expectedSourceSha256 must contain exactly 64 hexadecimal characters.", stopwatch.Elapsed, []);
        }
        if (!CanExecute(document, out var capabilityMessage))
        {
            return Error(document, string.Empty, capabilityMessage, stopwatch.Elapsed, []);
        }

        SourceQualityReport? sourceQuality = null;
        var calibrated = document.Source.MeasurementEvidence?.State == HeightMeasurementEvidenceState.CalibratedPhysical;
        var verifiedSourceSha256 = string.Empty;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var path = Path.GetFullPath(sourcePath);
            if (!File.Exists(path)) throw new FileNotFoundException("Validation sample does not exist.", path);

            var identity = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(path);
            if (expectedSourceSha256 is not null
                && !string.Equals(expectedSourceSha256, identity.ContentSha256, StringComparison.OrdinalIgnoreCase))
            {
                stopwatch.Stop();
                return Error(document, string.Empty,
                    $"Validation sample content changed at the saved path. Expected SHA-256 {expectedSourceSha256}, found {identity.ContentSha256}.",
                    stopwatch.Elapsed, []) with { RejectedSourceSha256 = identity.ContentSha256 };
            }
            if (document.Source.GridWidth is not { } expectedWidth
                || document.Source.GridHeight is not { } expectedHeight)
            {
                throw new InvalidDataException("Recipe source grid identity is incomplete.");
            }
            if (identity.GridWidth != expectedWidth || identity.GridHeight != expectedHeight)
            {
                throw new InvalidDataException(
                    $"Grid mismatch. Recipe expects {expectedWidth} x {expectedHeight}; "
                    + $"sample is {identity.GridWidth} x {identity.GridHeight}.");
            }

            var file = new FileInfo(path);
            var snapshot = C3DHeightFieldSnapshot.LoadVerified(
                path,
                document.Source.Id,
                document.Source.Unit,
                document.Source.FrameId,
                file.Length,
                identity.ContentSha256,
                identity.GridWidth,
                identity.GridHeight);
            verifiedSourceSha256 = snapshot.ContentSha256;
            if (calibrated)
            {
                if (string.Equals(snapshot.Unit.Trim(), "raw-height", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("A raw-height source cannot be used with calibrated physical evidence.");
                }
                if (existingSourceQuality is null
                    && !string.Equals(document.Source.ContentSha256, verifiedSourceSha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException(
                        "Calibrated physical replay requires the pinned recipe source or matching Source Quality for this exact sample and calibration.");
                }
            }
            sourceQuality = existingSourceQuality is null
                ? C3DSourceQualityAnalyzer.Create(
                    snapshot,
                    measurementEvidence: document.Source.MeasurementEvidence,
                    sourceSensorId: document.Source.SensorId)
                : RequireCompatibleSourceQuality(
                    existingSourceQuality,
                    snapshot,
                    document.Source.MeasurementEvidence,
                    document.Source.SensorId);
            var rebound = RebindRawSource(document, path, snapshot);
            var artifacts = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase)
            {
                [rebound.Source.Id] = snapshot
            };
            var steps = new List<ToolRecipeOrderedGraphStepResult>(rebound.Steps.Count);

            for (var index = 0; index < rebound.Steps.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var step = rebound.Steps[index];
                ToolRecipeOrderedGraphStepExecution execution;
                if (!step.OutputEnabled)
                {
                    execution = new ToolRecipeOrderedGraphStepExecution(
                        new ToolResult(
                            step.ToolName,
                            ResultStatus.Warning,
                            $"Output '{step.OutputEntityId}' is disabled by recipe policy; the step was not executed and no artifact was created.",
                            TimeSpan.Zero,
                            [],
                            []),
                        null);
                }
                else
                {
                    var stepStarted = Stopwatch.GetTimestamp();
                    try
                    {
                        execution = ToolRecipeOrderedGraphStepExecutor.Execute(rebound, step, artifacts, cancellationToken, captureSections);
                    }
                    catch (Exception exception) when (IsControlledExecutionException(exception))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        execution = new ToolRecipeOrderedGraphStepExecution(
                            new ToolResult(step.ToolName, ResultStatus.Error, $"[{step.Id}] {exception.Message}",
                                Stopwatch.GetElapsedTime(stepStarted), [], []),
                            null);
                    }
                }
                var semanticFingerprint = (execution.Output as ToolRecipeHeightMeasurementOutput)?.SemanticFingerprint;
                if (step.ToolId == ToolRecipeNinePointSurfaceCompensationExecution.ToolId && execution.Output is C3DHeightFieldSnapshot compensated)
                {
                    semanticFingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join("\n",
                        ToolRecipeNinePointSurfaceCompensationExecution.Semantics,
                        VisionSdkHeightMapInspection.PackageId, VisionSdkHeightMapInspection.PackageVersion,
                        rebound.CreateStepExecutionContext(step.Id), compensated.ContentSha256))));
                }
                steps.Add(new ToolRecipeOrderedGraphStepResult(
                    index + 1,
                    step.Id,
                    step.ToolId,
                    step.ToolName,
                    step.OutputEntityId,
                    OutputContentSha256(execution.Output),
                    execution.Result,
                    Evidence(execution.Result, execution.Output),
                    execution.Output is ToolRecipeHeightMeasurementOutput measurement
                        ? measurement.CompletenessGrid
                        : null,
                    execution.LevelFrame?.ContentSha256,
                    execution.LevelFrameQuality?.ContentSha256,
                    execution.FrameChain?.ContentSha256,
                    semanticFingerprint,
                    execution.Output is ToolRecipeHeightMeasurementOutput gateMeasurement
                        ? gateMeasurement.ConnectedRegionGate
                        : null,
                    execution.SignedDeltaBackgroundSubtraction)
                {
                    RuntimeOutput = execution.Output,
                    Scanlines = execution.Scanlines,
                    OutlierMask = execution.OutlierMask,
                    NinePointCompensation = execution.NinePointCompensation,
                    ColorSnapshot = (execution.Output as ToolRecipeHeightMeasurementOutput)?.ColorSnapshot,
                    SemanticIdentityEvidence = execution.Output is ToolRecipeHeightMeasurementOutput
                    {
                        SemanticFingerprint: not null
                    }
                        ? new ToolRecipeSemanticIdentityEvidence(
                            ToolRecipeHeightMeasurementExecution.SemanticFingerprintAlgorithmVersion,
                            VisionSdkHeightMapInspection.PackageId,
                            VisionSdkHeightMapInspection.PackageVersion)
                        : step.ToolId == ToolRecipeNinePointSurfaceCompensationExecution.ToolId && semanticFingerprint is not null
                            ? new ToolRecipeSemanticIdentityEvidence(ToolRecipeNinePointSurfaceCompensationExecution.Semantics,
                                VisionSdkHeightMapInspection.PackageId, VisionSdkHeightMapInspection.PackageVersion)
                            : null
                });

                if (!step.OutputEnabled)
                {
                    var downstream = rebound.Steps
                        .Skip(index + 1)
                        .FirstOrDefault(candidate => candidate.InputEntityIds.Contains(
                            step.OutputEntityId,
                            StringComparer.OrdinalIgnoreCase));
                    if (downstream is not null)
                    {
                        stopwatch.Stop();
                        return Error(
                            rebound,
                            identity.ContentSha256,
                            $"Step {index + 1} '{step.ToolName}' is disabled and downstream step '{downstream.Id}' requires its non-existent output '{step.OutputEntityId}'.",
                            stopwatch.Elapsed,
                            steps,
                            sourceQuality);
                    }

                    continue;
                }

                if (execution.Output is not null)
                {
                    artifacts[step.OutputEntityId] = execution.Output;
                    if (execution.OutlierMask is not null)
                    {
                        artifacts[ToolRecipeOrderedGraphStepExecutor.GetOutlierMaskArtifactId(step.OutputEntityId)] = execution.OutlierMask;
                    }
                    if (execution.Output is C3DTransformedHeightField field)
                    {
                        rebound = RebindTransformedSelections(rebound, field);
                    }
                    else if (execution.Output is C3DHeightFieldSnapshot heightField
                        && !string.Equals(step.OutputEntityId, rebound.Source.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        rebound = RebindHeightFieldSelections(rebound, heightField);
                    }
                }

                if (execution.Result.Status is ResultStatus.Error or ResultStatus.NotRun
                    || execution.Output is null)
                {
                    stopwatch.Stop();
                    return Error(
                        rebound,
                        identity.ContentSha256,
                        $"Step {index + 1} '{step.ToolName}' stopped ordered replay: {execution.Result.Message}",
                        stopwatch.Elapsed,
                        steps,
                        sourceQuality);
                }
                if (execution.Output is C3DTransformedHeightField transformed
                    && !transformed.MeetsMinimumCoverage)
                {
                    stopwatch.Stop();
                    return Error(
                        rebound,
                        identity.ContentSha256,
                        $"Step {index + 1} '{step.ToolName}' did not meet its authored Publish coverage gate.",
                        stopwatch.Elapsed,
                        steps,
                        sourceQuality);
                }
            }

            stopwatch.Stop();
            var status = Aggregate(steps.Select(step => step.Result.Status));
            return new ToolRecipeOrderedGraphExecutionResult(
                status,
                $"Executed {steps.Count} authored typed step(s) in recipe order.",
                stopwatch.Elapsed,
                identity.ContentSha256,
                sourceQuality,
                rebound,
                steps);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (IsControlledExecutionException(exception))
        {
            stopwatch.Stop();
            return Error(
                document,
                calibrated && sourceQuality is null ? verifiedSourceSha256 : string.Empty,
                exception.Message,
                stopwatch.Elapsed,
                [],
                sourceQuality);
        }
    }

    private static bool IsControlledExecutionException(Exception exception) => exception is
        IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException
        or InvalidOperationException or NotSupportedException or OverflowException;

    private static SourceQualityReport RequireCompatibleSourceQuality(
        SourceQualityReport report,
        C3DHeightFieldSnapshot snapshot,
        HeightMeasurementEvidence? measurementEvidence,
        string? sourceSensorId)
    {
        var normalizedMeasurementEvidence = HeightMeasurementEvidence.Normalize(measurementEvidence);
        if (!normalizedMeasurementEvidence.TryValidate(
                snapshot.Unit,
                snapshot.FrameId,
                sourceSensorId,
                DateTimeOffset.UtcNow,
                out _))
        {
            throw new InvalidDataException(
                "Source measurement evidence is invalid or expired for the exact ordered-run source.");
        }

        if (!report.TryValidateGridDiagnostics(out _)
            || report.Source is not { } source
            || report.Grid is not { } grid
            || report.Coordinates is not { } coordinates
            || !string.Equals(source.Format, "C3D", StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                source.EntityId,
                snapshot.EntityId,
                StringComparison.OrdinalIgnoreCase)
            || source.ByteLength != snapshot.ByteLength
            || !string.Equals(
                source.ContentSha256,
                snapshot.ContentSha256,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                source.RootSourceSha256,
                snapshot.RootSourceSha256,
                StringComparison.OrdinalIgnoreCase)
            || grid.Width != snapshot.Width
            || grid.Height != snapshot.Height
            || grid.CellCount != snapshot.Values.Length
            || !C3DSourceQualityAnalyzer.MatchesCoverageCountsAndRatios(snapshot, report.Coverage)
            || !string.Equals(
                coordinates.Unit,
                snapshot.Unit,
                StringComparison.Ordinal)
            || !string.Equals(
                coordinates.FrameId,
                snapshot.FrameId,
                StringComparison.Ordinal)
            || report.EffectiveMeasurementEvidence
                != normalizedMeasurementEvidence)
        {
            throw new InvalidDataException(
                "Existing Source Quality does not match the exact ordered-run source identity, format, grid, coverage, unit, frame, or measurement evidence.");
        }

        return report;
    }

    private static bool IsRawC3DBinding(ToolRecipeSelectionSourceBinding binding) =>
        string.Equals(binding.Format, "C3D", StringComparison.OrdinalIgnoreCase)
        && string.IsNullOrWhiteSpace(binding.OwnerEntityId);

    private static ToolRecipeDocument RebindRawSource(
        ToolRecipeDocument document,
        string sourcePath,
        C3DHeightFieldSnapshot snapshot)
    {
        var selections = (document.Selections ?? [])
            .Select(selection =>
            {
                if (!string.Equals(selection.RootSourceId, document.Source.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return selection;
                }
                if ((string.Equals(selection.SourceBinding.Format, "TransformedHeightField", StringComparison.OrdinalIgnoreCase)
                     || string.Equals(selection.SourceBinding.Format, "HeightField", StringComparison.OrdinalIgnoreCase))
                    && !string.IsNullOrWhiteSpace(selection.SourceBinding.OwnerEntityId))
                {
                    return selection with
                    {
                        SourceBinding = selection.SourceBinding with
                        {
                            RootSourceContentSha256 = snapshot.ContentSha256
                        }
                    };
                }
                if (!IsRawC3DBinding(selection.SourceBinding))
                {
                    return selection;
                }

                var points = selection.Points?.Select(point =>
                {
                    var locator = point.Locator;
                    if (locator.Row < 0 || locator.Row >= snapshot.Height
                        || locator.Column < 0 || locator.Column >= snapshot.Width)
                    {
                        throw new InvalidDataException(
                            $"Selection '{selection.Id}' contains an out-of-grid point ({locator.Row}, {locator.Column}).");
                    }
                    var height = snapshot.Values.Span[locator.Row * snapshot.Width + locator.Column];
                    if (!double.IsFinite(height))
                    {
                        throw new InvalidDataException(
                            $"Selection '{selection.Id}' point ({locator.Row}, {locator.Column}) is missing in the validation sample.");
                    }
                    return point with
                    {
                        CapturedPosition = new ToolRecipeXyz(locator.Column, height, locator.Row),
                        RawHeight = height
                    };
                }).ToArray();

                return selection with
                {
                    SourceBinding = selection.SourceBinding with
                    {
                        ContentSha256 = snapshot.ContentSha256,
                        GridWidth = snapshot.Width,
                        GridHeight = snapshot.Height
                    },
                    Points = points
                };
            })
            .ToArray();

        return document with
        {
            Source = document.Source with
            {
                Path = sourcePath,
                ByteLength = snapshot.ByteLength,
                ContentSha256 = snapshot.ContentSha256,
                GridWidth = snapshot.Width,
                GridHeight = snapshot.Height
            },
            Selections = selections
        };
    }

    private static ToolRecipeDocument RebindTransformedSelections(
        ToolRecipeDocument document,
        C3DTransformedHeightField field)
    {
        var binding = ToolRecipeSelectionSourceBindingVerifier.FromTransformedHeightField(field);
        var selections = (document.Selections ?? [])
            .Select(selection =>
            {
                if (!string.Equals(selection.SourceBinding.Format, "TransformedHeightField", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(selection.SourceBinding.OwnerEntityId, field.OutputEntityId, StringComparison.OrdinalIgnoreCase))
                {
                    return selection;
                }
                return selection with
                {
                    FrameId = field.ReferenceFrameId,
                    SourceBinding = binding
                };
            })
            .ToArray();
        return document with { Selections = selections };
    }

    private static ToolRecipeDocument RebindHeightFieldSelections(
        ToolRecipeDocument document,
        C3DHeightFieldSnapshot field)
    {
        var binding = ToolRecipeSelectionSourceBindingVerifier.FromHeightField(field);
        var selections = (document.Selections ?? [])
            .Select(selection =>
            {
                if (!string.Equals(selection.SourceBinding.Format, "HeightField", StringComparison.Ordinal)
                    || !string.Equals(selection.SourceBinding.OwnerEntityId, field.EntityId, StringComparison.OrdinalIgnoreCase))
                {
                    return selection;
                }
                return selection with
                {
                    FrameId = field.FrameId,
                    SourceBinding = binding
                };
            })
            .ToArray();
        return document with { Selections = selections };
    }

    private static string Evidence(ToolResult result, object? output)
    {
        if (output is C3DPhysicalEdgeGapFlushResult physicalEdgeGapFlush)
        {
            return physicalEdgeGapFlush.EvidenceSummary;
        }
        if (output is ToolRecipeHeightMeasurementOutput measurement)
        {
            return measurement.EvidenceSummary;
        }
        if (result.Metrics.Count == 0) return result.Message;
        var metrics = string.Join(
            " | ",
            result.Metrics.Take(6).Select(metric =>
                $"{metric.Name}={metric.Value.ToString("G6", CultureInfo.InvariantCulture)} {metric.Unit}".TrimEnd()));
        return $"{result.Message} | {metrics}";
    }

    private static string? OutputContentSha256(object? output) => output switch
    {
        C3DHeightFieldSnapshot value => value.ContentSha256,
        C3DConnectedRegionArtifact value => value.ContentSha256,
        C3DSignedHeightDeltaArtifact value => value.ContentSha256,
        C3DGridDomainArtifact value => value.ContentSha256,
        C3DEditableRegionArtifact value => value.ContentSha256,
        C3DHeightDifferenceEdgePointSet value => value.ContentSha256,
        C3DPhysicalEdgeGapFlushResult value => value.ContentSha256,
        C3DTwoPointLineFeature value => value.ContentSha256,
        C3DThreePointPlaneFeature value => value.ContentSha256,
        C3DDatumPlaneDeviationFeature value => value.ContentSha256,
        C3DLineFeature value => value.ContentSha256,
        C3DLineIntersectionFeature value => value.ContentSha256,
        C3DLandmarkCorrespondenceSet value => value.ContentSha256,
        C3DAffineTransform3D value => value.ContentSha256,
        C3DTransformedPointCloud value => value.ContentSha256,
        C3DTransformedHeightField value => value.ContentSha256,
        ToolRecipeHeightMeasurementOutput value => value.ContentSha256,
        _ => null
    };

    private static ToolRecipeOrderedGraphExecutionResult Error(
        ToolRecipeDocument document,
        string sourceContentSha256,
        string message,
        TimeSpan duration,
        IReadOnlyList<ToolRecipeOrderedGraphStepResult> steps,
        SourceQualityReport? sourceQuality = null) =>
        new(
            ResultStatus.Error,
            message,
            duration,
            sourceContentSha256,
            sourceQuality,
            document,
            steps);

    public static bool MatchesCompletedStatus(ToolRecipeDocument recipe, IReadOnlyList<InspectionRunStepResult> steps, ResultStatus status) =>
        steps.Count > 0 && steps.Count == recipe.Steps.Count
        && steps.Select(step => step.RecipeIndex).Order().SequenceEqual(Enumerable.Range(0, steps.Count))
        && steps.All(step => recipe.Steps[step.RecipeIndex].OutputEnabled || step.Status == ResultStatus.Warning)
        && Aggregate(steps.Select(step => step.Status)) == status;

    private static ResultStatus Aggregate(IEnumerable<ResultStatus> statuses)
    {
        var values = statuses.ToArray();
        if (values.Contains(ResultStatus.Error) || values.Contains(ResultStatus.NotRun)) return ResultStatus.Error;
        if (values.Contains(ResultStatus.Fail)) return ResultStatus.Fail;
        if (values.Contains(ResultStatus.Warning)) return ResultStatus.Warning;
        return ResultStatus.Pass;
    }

}
