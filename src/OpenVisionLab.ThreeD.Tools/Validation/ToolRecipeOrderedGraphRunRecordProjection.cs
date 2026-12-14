using OpenVisionLab.ThreeD.Core;

namespace OpenVisionLab.ThreeD.Tools;

/// <summary>
/// Projects one completed ordered graph execution into the shared Run Record
/// step contract. It does not execute or mutate the recipe.
/// </summary>
public static class ToolRecipeOrderedGraphRunRecordProjection
{
    public static IReadOnlyList<InspectionRunStepResult> Create(
        ToolRecipeDocument document,
        ToolRecipeOrderedGraphExecutionResult execution)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(execution);

        var selections = new Lazy<Dictionary<string, ToolRecipeSelection>>(
            () => (document.Selections ?? []).ToDictionary(s => s.Id));
        return execution.Steps.Select(step =>
        {
            var recipeIndex = step.Order - 1;
            if (recipeIndex < 0 || recipeIndex >= document.Steps.Count)
            {
                throw new InvalidDataException(
                    $"Ordered Run step {step.Order} is outside the recipe step range.");
            }

            var recipeStep = document.Steps[recipeIndex];
            if (!string.Equals(recipeStep.Id, step.StepId, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Ordered Run step {step.Order} identity mismatch: recipe '{recipeStep.Id}', execution '{step.StepId}'.");
            }

            return new InspectionRunStepResult(
                recipeIndex,
                recipeStep.Id,
                recipeStep.ToolId,
                step.Result.ToolName,
                recipeStep.InputEntityIds,
                recipeStep.OutputEntityId,
                step.Result.Status,
                step.Result.Message,
                step.Result.Elapsed.TotalMilliseconds,
                step.Result.Metrics
                    .Where(metric => double.IsFinite(metric.Value))
                    .Select(metric => new InspectionRunMetric(
                        metric.Name,
                        metric.Kind,
                        metric.Value,
                        metric.Unit,
                        metric.Status))
                    .ToArray(),
                step.Result.Overlays
                    .Select(overlay => new InspectionRunOverlay(
                        overlay.Id,
                        overlay.Kind,
                        overlay.Label,
                        overlay.Status,
                        overlay.SourceEntityId))
                    .ToArray())
            {
                OutputContentSha256 = step.OutputContentSha256,
                LevelFrameContentSha256 = step.LevelFrameContentSha256,
                LevelFrameQualityContentSha256 = step.LevelFrameQualityContentSha256,
                FrameChainContentSha256 = step.FrameChainContentSha256,
                SemanticFingerprint = step.OutputSemanticFingerprint,
                AppliedMeasurementRoi = ValidateAppliedRoi(step, recipeStep, execution.SourceContentSha256, selections),
                AlgorithmEvidence = step.SemanticIdentityEvidence is { } semanticEvidence
                    ? new InspectionRunAlgorithmEvidence(
                        semanticEvidence.AlgorithmDefinitionVersion,
                        semanticEvidence.SdkPackageId,
                        semanticEvidence.SdkPackageVersion)
                    : null,
                Timing = CreateToolTiming(step.Result.Elapsed.TotalMilliseconds),
                CompletenessGrid = ValidateCompletenessGrid(recipeStep, step),
                ConnectedRegionGate = ValidateConnectedRegionGate(recipeStep, step),
                SignedDeltaBackgroundSubtraction = ValidateSignedDeltaBackgroundSubtraction(recipeStep, step),
                SignedDeltaSidecar = ValidateSignedDeltaSidecar(recipeStep, step)
            };
        }).ToArray();
    }

    private static InspectionAppliedMeasurementRoi? ValidateAppliedRoi(
        ToolRecipeOrderedGraphStepResult step, ToolRecipeStep definition, string sourceHash,
        Lazy<Dictionary<string, ToolRecipeSelection>> selections)
    {
        if (step.RuntimeOutput is not ToolRecipeHeightMeasurementOutput { AppliedMeasurementRoi: { } roi })
            return null;

        // Verify the ordered selections and authored limits at publication. Reports never call a measurement tool.
        var inputs = definition.InputEntityIds.Skip(1).Select(id =>
            selections.Value.TryGetValue(id, out var value) ? value
                : throw new InvalidDataException("Missing measurement selection.")).ToArray();
        if (inputs.Length == 0 || inputs[^1].GridRectangle != roi.Rectangle || inputs[^1].Id != roi.SelectionId
            || roi.SourceSha256 != sourceHash || roi.SourceEntityId != definition.InputEntityIds[0]
            || step.SemanticIdentityEvidence is not { } algorithm
            || algorithm.SdkPackageId != VisionSdkHeightMapInspection.PackageId
            || step.OutputSemanticFingerprint != ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                definition, sourceHash, roi.Unit, roi.FrameId, inputs,
                algorithm.AlgorithmDefinitionVersion, algorithm.SdkPackageVersion))
            throw new InvalidDataException("Applied measurement region does not match the executed step.");
        return roi;
    }

    private static C3DCompletenessGridMetricOutput? ValidateCompletenessGrid(
        ToolRecipeStep recipeStep,
        ToolRecipeOrderedGraphStepResult step)
    {
        var output = step.CompletenessGrid;
        if (output is null)
        {
            if (string.Equals(
                    recipeStep.ToolId,
                    "completeness-grid",
                    StringComparison.Ordinal)
                && step.Result.Status is not (ResultStatus.Error or ResultStatus.NotRun))
            {
                throw new InvalidDataException(
                    $"Completeness output for successful step '{recipeStep.Id}' is missing.");
            }

            return null;
        }

        var cells = output.Cells ?? [];
        var valid = string.Equals(
                recipeStep.ToolId,
                "completeness-grid",
                StringComparison.Ordinal)
            && string.Equals(
                recipeStep.OutputEntityId,
                output.OutputEntityId,
                StringComparison.Ordinal)
            && string.Equals(
                step.OutputContentSha256,
                output.ContentSha256,
                StringComparison.OrdinalIgnoreCase)
            && !string.IsNullOrWhiteSpace(output.Unit)
            && !string.IsNullOrWhiteSpace(output.FrameId)
            && !string.IsNullOrWhiteSpace(output.ContentSha256)
            && double.IsFinite(output.ReferenceMeanRawHeight)
            && cells.Count == output.Profile.Rows * output.Profile.Columns
            && cells.Select(cell => cell.CellId)
                .Distinct(StringComparer.Ordinal).Count() == cells.Count
            && cells.All(cell =>
                !string.IsNullOrWhiteSpace(cell.CellId)
                && cell.GridRow >= 0
                && cell.GridColumn >= 0
                && cell.Region.Row >= 0
                && cell.Region.Column >= 0
                && cell.Region.RowCount > 0
                && cell.Region.ColumnCount > 0
                && cell.TotalCellCount > 0
                && cell.FiniteCellCount >= 0
                && cell.MissingCellCount >= 0
                && cell.FiniteCellCount + cell.MissingCellCount
                    == cell.TotalCellCount
                && double.IsFinite(cell.FiniteCoverageRatio)
                && cell.FiniteCoverageRatio is >= 0.0 and <= 1.0
                && (cell.MeanRawHeight is not { } mean || double.IsFinite(mean))
                && (cell.ReferenceRelativeMeanRawHeight is not { } relative
                    || double.IsFinite(relative))
                && (cell.Decision is null
                    || !string.IsNullOrWhiteSpace(cell.DecisionReason)));
        if (!valid)
        {
            throw new InvalidDataException(
                $"Completeness output for step '{recipeStep.Id}' is incomplete or incompatible with its ordered Run evidence.");
        }

        return output;
    }

    private static InspectionRunTiming CreateToolTiming(
        double elapsedMilliseconds) =>
        InspectionRunTiming.Available(
            InspectionRunTiming.StopwatchClock,
            elapsedMilliseconds,
            [
                new InspectionRunStageTiming(
                    InspectionRunTiming.ToolExecutionStage,
                    elapsedMilliseconds)
            ],
            "Existing ToolResult elapsed observation; no additional execution.");

    private static C3DSignedHeightDeltaArtifact? ValidateSignedDeltaBackgroundSubtraction(
        ToolRecipeStep recipeStep,
        ToolRecipeOrderedGraphStepResult step)
    {
        var output = step.SignedDeltaBackgroundSubtraction;
        if (output is null)
        {
            if (string.Equals(recipeStep.ToolId, C3DSignedHeightDeltaRecipePolicy.ToolId, StringComparison.Ordinal)
                && step.Result.Status is not (ResultStatus.Error or ResultStatus.NotRun))
            {
                throw new InvalidDataException(
                    $"Signed delta output for successful step '{recipeStep.Id}' is missing.");
            }

            return null;
        }

        if (step.Result.Status is ResultStatus.Error or ResultStatus.NotRun)
        {
            return null;
        }

        var valid = string.Equals(recipeStep.ToolId, C3DSignedHeightDeltaRecipePolicy.ToolId, StringComparison.Ordinal)
            && string.Equals(recipeStep.OutputEntityId, output.OutputEntityId, StringComparison.Ordinal)
            && string.Equals(step.OutputContentSha256, output.ContentSha256, StringComparison.OrdinalIgnoreCase)
            && output.TryValidate(out _)
            && string.Equals(recipeStep.InputEntityIds.ElementAtOrDefault(0), output.CurrentSourceEntityId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(recipeStep.Parameters?.SingleOrDefault(parameter => parameter.Name == C3DSignedHeightDeltaRecipePolicy.BackgroundEntityIdParameterName)?.Value, output.BackgroundEntityId, StringComparison.OrdinalIgnoreCase);
        if (!valid)
        {
            throw new InvalidDataException(
                $"Signed delta output for step '{recipeStep.Id}' is incomplete or incompatible with ordered Run evidence.");
        }

        return output;
    }

    private static ToolRecipeSignedDeltaSidecarReference? ValidateSignedDeltaSidecar(
        ToolRecipeStep recipeStep,
        ToolRecipeOrderedGraphStepResult step)
    {
        var reference = recipeStep.SignedDeltaSidecar;
        if (reference is null)
        {
            return null;
        }

        if (!reference.TryValidateContract(
                recipeStep.Id,
                recipeStep.ToolId,
                recipeStep.OutputEntityId,
                step.SignedDeltaBackgroundSubtraction,
                out var message))
        {
            throw new InvalidDataException(
                $"Signed-delta sidecar reference for step '{recipeStep.Id}' is invalid: {message}");
        }

        return reference;
    }

    private static C3DConnectedRegionGateOutput? ValidateConnectedRegionGate(
        ToolRecipeStep recipeStep,
        ToolRecipeOrderedGraphStepResult step)
    {
        var output = step.ConnectedRegionGate;
        if (output is null)
        {
            if (string.Equals(recipeStep.ToolId, "connected-region-gate", StringComparison.Ordinal)
                && step.Result.Status is not (ResultStatus.Error or ResultStatus.NotRun))
            {
                throw new InvalidDataException(
                    $"Connected Region Coverage/Height Gate output for successful step '{recipeStep.Id}' is missing.");
            }

            return null;
        }

        if (step.Result.Status is ResultStatus.Error or ResultStatus.NotRun)
        {
            return null;
        }

        var valid = string.Equals(recipeStep.ToolId, "connected-region-gate", StringComparison.Ordinal)
            && string.Equals(recipeStep.OutputEntityId, output.OutputEntityId, StringComparison.Ordinal)
            && string.Equals(step.OutputContentSha256, output.ContentSha256, StringComparison.OrdinalIgnoreCase)
            && output.TryValidate(out _)
            && string.Equals(recipeStep.InputEntityIds.ElementAtOrDefault(0), output.RawSourceEntityId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(recipeStep.InputEntityIds.ElementAtOrDefault(1), output.DetectionEntityId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(recipeStep.InputEntityIds.ElementAtOrDefault(2), output.RegionArtifactId, StringComparison.OrdinalIgnoreCase);
        if (!valid)
        {
            throw new InvalidDataException(
                $"Connected Region Coverage/Height Gate output for step '{recipeStep.Id}' is incomplete or incompatible with ordered Run evidence.");
        }

        return output;
    }
}
