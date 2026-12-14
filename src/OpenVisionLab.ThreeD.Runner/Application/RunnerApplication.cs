using System.Globalization;
using System.Numerics;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class RunnerApplication
{
    internal static int RunRecipe(
        string recipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        try
        {
            var fullRecipePath = Path.GetFullPath(recipePath);
            var recipeType = ReadRecipeType(fullRecipePath);
            if (recipeType.Equals(NominalActualComparisonRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunNominalActualComparisonRecipe(
                    fullRecipePath,
                    reportPath,
                    expectedStatus,
                    compareContractPath,
                    runArtifacts);
            }

            if (recipeType.Equals(LazTwoPointMeasurementRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunLazTwoPointRecipe(fullRecipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);
            }

            if (recipeType.Equals(C3DThicknessRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunC3DThicknessRecipe(fullRecipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);
            }

            if (recipeType.Equals(C3DWarpageRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunC3DWarpageRecipe(fullRecipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);
            }

            if (recipeType.Equals(C3DPointPairDimensionsRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunC3DPointPairDimensionsRecipe(fullRecipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);
            }

            if (recipeType.Equals(C3DGapFlushRecipe.SupportedRecipeType, StringComparison.OrdinalIgnoreCase))
            {
                return RunC3DGapFlushRecipe(fullRecipePath, reportPath, expectedStatus, compareContractPath, runArtifacts);
            }

            var recipe = HeightDeviationRecipe.Load(fullRecipePath);
            var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
            if (!recipe.OutputEnabled)
            {
                return RunDisabledLegacyRecipe(
                    fullRecipePath,
                    reportPath,
                    expectedStatus,
                    runArtifacts,
                    recipe.RecipeType,
                    recipe.Version,
                    sourcePath,
                    recipe.Source.EntityId,
                    recipe.Source.Unit,
                    "C3D Height Deviation Rule");
            }

            var maxSampledPoints = new[]
            {
            recipe.RoiStep?.MaxSampledPoints ?? 0,
            recipe.PlaneFlatness is { Enabled: true } planeFlatnessStep ? planeFlatnessStep.MaxSampledPoints : 0,
            recipe.Volume is { Enabled: true } volumeStep ? volumeStep.MaxSampledPoints : 0
        }.Max();
            var grid = C3DHeightGrid.Load(sourcePath, maxSampledPoints);
            var heightDeviationResult = HeightDeviationRule.Evaluate(new HeightDeviationRuleInput(
                recipe.Source.EntityId,
                recipe.Source.Name,
                grid.Min,
                grid.Max,
                grid.Mean,
                grid.ValidSampleCount,
                recipe.Rule.PeakTolerance,
                recipe.Source.Unit));
            var roiStepResult = recipe.RoiStep is null
                ? null
                : EvaluateRoiStep(recipe.RoiStep, recipe.Transform ?? ModelTransform.Identity, grid);
            var planeFlatnessResult = recipe.PlaneFlatness is { Enabled: true } planeFlatness
                ? EvaluatePlaneFlatness(planeFlatness, recipe.Transform ?? ModelTransform.Identity, grid)
                : null;
            var volumeResult = recipe.Volume is { Enabled: true } volume
                ? EvaluateVolume(volume, recipe.Transform ?? ModelTransform.Identity, grid)
                : null;
            var crossSectionResult = recipe.CrossSection is { Enabled: true } crossSection
                ? EvaluateCrossSection(crossSection, recipe.Transform ?? ModelTransform.Identity, grid)
                : null;
            var result = crossSectionResult?.Result ?? volumeResult?.Result ?? planeFlatnessResult?.Result ?? heightDeviationResult;
            var runStep = crossSectionResult is not null
                ? new InspectionRunStep(recipe.CrossSection!.Id, recipe.CrossSection.SourceEntityId, [recipe.CrossSection.ReferenceId], [])
                : volumeResult is not null
                    ? new InspectionRunStep(recipe.Volume!.Id, recipe.Volume.SourceEntityId, [recipe.Volume.ReferenceId], [recipe.Volume.MeasurementId])
                    : planeFlatnessResult is not null
                        ? new InspectionRunStep(recipe.PlaneFlatness!.Id, recipe.PlaneFlatness.SourceEntityId, [recipe.PlaneFlatness.ReferenceId], [])
                        : null;

            WriteReport(reportPath, fullRecipePath, sourcePath, recipe, grid, result, roiStepResult, planeFlatnessResult, volumeResult, crossSectionResult);
            if (compareContractPath is not null)
            {
                if (crossSectionResult is not null)
                    CompareUiContract(compareContractPath, result, "Section width", "Raw-height range");
                else if (volumeResult is not null)
                    CompareUiContract(compareContractPath, result, "Above-plane volume", "Below-plane volume", "Signed net volume");
                else
                    CompareUiContract(compareContractPath, result);
            }

            RunRecordWriter.Write(
                runArtifacts,
                fullRecipePath,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                runStep,
                result,
                reportPath,
                compareContractPath);

            if (expectedStatus is not null
                && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || result.Status != status))
            {
                Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {result.Status}.");
                return 3;
            }

            Console.WriteLine($"{result.ToolName}: {result.Status}");
            return result.Status == ResultStatus.Error ? 4 : 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or JsonException or ArgumentOutOfRangeException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static int RunDisabledLegacyRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        RunArtifactOptions runArtifacts,
        string recipeType,
        string recipeVersion,
        string sourcePath,
        string sourceEntityId,
        string sourceUnit,
        string toolName)
    {
        var result = new ToolResult(
            toolName,
            ResultStatus.Warning,
            $"Output is disabled by recipe policy; '{recipeType}' was not executed and no result artifact was created.",
            TimeSpan.Zero,
            [],
            []);
        var fullReportPath = PrepareReportPath(reportPath);
        File.WriteAllLines(
            fullReportPath,
            [
                "OpenVisionLab 3D disabled-output Runner report",
                $"Recipe|{recipeType}|version={recipeVersion}|path={Path.GetFullPath(fullRecipePath)}",
                $"Source|{sourceEntityId}|path={sourcePath}|unit={sourceUnit}",
                "OutputPolicy|enabled=False|executed=False|artifactCreated=False",
                InspectionContractText.FormatToolResult(result, includePrefix: true),
                InspectionContractText.MetricsMarker,
                InspectionContractText.OverlaysMarker
            ]);

        RunRecordWriter.Write(
            runArtifacts,
            fullRecipePath,
            recipeType,
            recipeVersion,
            sourcePath,
            sourceEntityId,
            sourceUnit,
            step: null,
            result: result,
            runnerReportPath: fullReportPath,
            viewerContractPath: null);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {result.Status}.");
            return 3;
        }

        Console.WriteLine($"{result.ToolName}: {result.Status} | output disabled");
        return 0;
    }

    static int RunNominalActualComparisonRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = NominalActualComparisonRecipe.Load(fullRecipePath);
        var actualSourcePath = ResolveRecipePath(
            recipe.Step.ActualSource.Path,
            GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                actualSourcePath,
                recipe.Step.ActualSource.Id,
                recipe.Step.Unit,
                NominalActualComparisonContract.ToolName);
        }

        var input = recipe.ToInput(fullRecipePath);
        var result = new NominalActualComparisonExecutor()
            .ExecuteAsync(input, maximumDisplaySamples: 0)
            .GetAwaiter()
            .GetResult();
        var toolResult = NominalActualComparisonContract.CreateToolResult(result);
        var comparisonState = "NotCompared";
        try
        {
            if (compareContractPath is not null)
            {
                CompareNominalActualUiContract(compareContractPath, result);
                comparisonState = "Matched";
            }
        }
        catch (InvalidDataException exception)
        {
            WriteNominalActualReport(
                reportPath,
                fullRecipePath,
                recipe,
                result,
                $"Mismatch: {exception.Message}");
            throw;
        }

        WriteNominalActualReport(
            reportPath,
            fullRecipePath,
            recipe,
            result,
            comparisonState);
        var runStep = new InspectionRunStep(
            input.StepId,
            input.ActualSource.Id,
            [input.NominalSource.Id],
            [input.QuerySource.Id]);
        RunRecordWriter.Write(
            runArtifacts,
            fullRecipePath,
            recipe.RecipeType,
            recipe.Version,
            input.ActualSource.Path,
            input.ActualSource.Id,
            input.Unit,
            runStep,
            toolResult,
            reportPath,
            compareContractPath,
            result.AlignmentEvidence);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status)
                || result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {result.Status}.");
            return 3;
        }

        Console.WriteLine($"{toolResult.ToolName}: {toolResult.Status} | Viewer/Runner {comparisonState}");
        return toolResult.Status == ResultStatus.Error ? 4 : 0;
    }

    static int RunC3DThicknessRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = C3DThicknessRecipe.Load(fullRecipePath);
        var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                C3DThicknessRule.ToolName);
        }

        var grid = C3DHeightGrid.Load(sourcePath, maxRenderedPoints: 0);
        var evaluation = C3DThicknessRule.Evaluate(new C3DThicknessInput(
            recipe.Step.SourceEntityId,
            grid.Height,
            grid.Width,
            grid.ReadHeightMapValues(),
            recipe.Step.Roi,
            recipe.Step.Acceptance,
            recipe.Step.Unit,
            recipe.Step.FrameId,
            recipe.Step.MinimumValidSamples));

        WriteC3DThicknessReport(reportPath, fullRecipePath, sourcePath, recipe, grid, evaluation);
        if (compareContractPath is not null)
        {
            CompareUiContract(compareContractPath, evaluation.Result, "Mean", "Minimum", "Maximum", "Range");
        }

        var runStep = new InspectionRunStep(
            recipe.Step.Id,
            recipe.Step.SourceEntityId,
            [recipe.Step.RoiReferenceId],
            []);
        RunRecordWriter.Write(runArtifacts, fullRecipePath, recipe.RecipeType, recipe.Version, sourcePath,
            recipe.Source.EntityId, recipe.Source.Unit, runStep, evaluation.Result, reportPath, compareContractPath);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || evaluation.Result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {evaluation.Result.Status}.");
            return 3;
        }

        Console.WriteLine($"{evaluation.Result.ToolName}: {evaluation.Result.Status}");
        return evaluation.Result.Status == ResultStatus.Error ? 4 : 0;
    }

    static int RunC3DWarpageRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = C3DWarpageRecipe.Load(fullRecipePath);
        var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                C3DWarpageRule.ToolName);
        }

        var grid = C3DHeightGrid.Load(sourcePath, maxRenderedPoints: 0);
        var evaluation = C3DWarpageRule.Evaluate(new C3DWarpageInput(
            recipe.Step.SourceEntityId,
            grid.Height,
            grid.Width,
            grid.ReadHeightMapValues(),
            recipe.Step.Roi,
            recipe.Step.Acceptance,
            recipe.Step.Unit,
            recipe.Step.FrameId,
            recipe.Step.MinimumValidSamples));

        WriteC3DWarpageReport(reportPath, fullRecipePath, sourcePath, recipe, grid, evaluation);
        if (compareContractPath is not null)
        {
            CompareUiContract(compareContractPath, evaluation.Result, "PeakToValley", "Rms", "MinimumResidual", "MaximumResidual");
        }

        var runStep = new InspectionRunStep(
            recipe.Step.Id,
            recipe.Step.SourceEntityId,
            [recipe.Step.ReferenceId],
            []);
        RunRecordWriter.Write(runArtifacts, fullRecipePath, recipe.RecipeType, recipe.Version, sourcePath,
            recipe.Source.EntityId, recipe.Source.Unit, runStep, evaluation.Result, reportPath, compareContractPath);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || evaluation.Result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {evaluation.Result.Status}.");
            return 3;
        }

        Console.WriteLine($"{evaluation.Result.ToolName}: {evaluation.Result.Status}");
        return evaluation.Result.Status == ResultStatus.Error ? 4 : 0;
    }

    static int RunC3DPointPairDimensionsRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = C3DPointPairDimensionsRecipe.Load(fullRecipePath);
        var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                PointPairDimensionsRule.ToolName);
        }

        var grid = C3DHeightGrid.Load(sourcePath, maxRenderedPoints: 0);
        var first = grid.ReadPoint(recipe.Step.First.Row, recipe.Step.First.Column);
        var second = grid.ReadPoint(recipe.Step.Second.Row, recipe.Step.Second.Column);
        var transform = recipe.Transform ?? ModelTransform.Identity;
        var evaluation = PointPairDimensionsRule.Evaluate(new PointPairDimensionsInput(
            recipe.Step.SourceEntityId,
            transform.Apply(first.Position),
            transform.Apply(second.Position),
            first.RawValue,
            second.RawValue,
            recipe.Step.Acceptance,
            recipe.Step.Unit,
            recipe.Source.Unit));

        WritePointPairDimensionsReport(reportPath, fullRecipePath, sourcePath, recipe, grid, first, second, evaluation);
        if (compareContractPath is not null)
        {
            CompareUiContract(
                compareContractPath,
                evaluation.Result,
                "3D distance",
                "XZ planar width",
                "Elevation angle");
        }

        var runStep = new InspectionRunStep(
            recipe.Step.Id,
            recipe.Step.SourceEntityId,
            [recipe.Step.First.Id, recipe.Step.Second.Id],
            []);
        RunRecordWriter.Write(runArtifacts, fullRecipePath, recipe.RecipeType, recipe.Version, sourcePath,
            recipe.Source.EntityId, recipe.Source.Unit, runStep, evaluation.Result, reportPath, compareContractPath);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || evaluation.Result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {evaluation.Result.Status}.");
            return 3;
        }

        Console.WriteLine($"{evaluation.Result.ToolName}: {evaluation.Result.Status}");
        return evaluation.Result.Status == ResultStatus.Error ? 4 : 0;
    }

    static int RunC3DGapFlushRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = C3DGapFlushRecipe.Load(fullRecipePath);
        var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                GapFlushRule.ToolName);
        }

        var grid = C3DHeightGrid.Load(sourcePath, recipe.Step.MaxSampledPoints);
        var transform = recipe.Transform ?? ModelTransform.Identity;
        TryCalculateRoiStats(grid.Points, recipe.Step.LeftRegion, transform, out var left);
        TryCalculateRoiStats(grid.Points, recipe.Step.RightRegion, transform, out var right);
        var evaluation = GapFlushRule.Evaluate(new GapFlushInput(
            recipe.Step.SourceEntityId,
            recipe.Step.LeftRegion,
            recipe.Step.RightRegion,
            new GapFlushRegionStats(left.Count, left.RawMean, left.ModelYMean),
            new GapFlushRegionStats(right.Count, right.RawMean, right.ModelYMean),
            recipe.Step.Acceptance,
            recipe.Step.GapUnit,
            recipe.Step.FlushUnit));

        WriteGapFlushReport(reportPath, fullRecipePath, sourcePath, recipe, grid, evaluation);
        if (compareContractPath is not null)
        {
            CompareUiContract(compareContractPath, evaluation.Result, "Signed gap", "Signed flush");
        }

        var runStep = new InspectionRunStep(
            recipe.Step.Id,
            recipe.Step.SourceEntityId,
            [recipe.Step.LeftReferenceId, recipe.Step.RightReferenceId],
            []);
        RunRecordWriter.Write(runArtifacts, fullRecipePath, recipe.RecipeType, recipe.Version, sourcePath,
            recipe.Source.EntityId, recipe.Source.Unit, runStep, evaluation.Result, reportPath, compareContractPath);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || evaluation.Result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {evaluation.Result.Status}.");
            return 3;
        }

        Console.WriteLine($"{evaluation.Result.ToolName}: {evaluation.Result.Status}");
        return evaluation.Result.Status == ResultStatus.Error ? 4 : 0;
    }

    static int RunLazTwoPointRecipe(
        string fullRecipePath,
        string reportPath,
        string? expectedStatus,
        string? compareContractPath,
        RunArtifactOptions runArtifacts)
    {
        var recipe = LazTwoPointMeasurementRecipe.Load(fullRecipePath);
        var sourcePath = ResolveRecipePath(recipe.Source.Path, GetRecipeDirectory(fullRecipePath));
        if (!recipe.OutputEnabled)
        {
            return RunDisabledLegacyRecipe(
                fullRecipePath,
                reportPath,
                expectedStatus,
                runArtifacts,
                recipe.RecipeType,
                recipe.Version,
                sourcePath,
                recipe.Source.EntityId,
                recipe.Source.Unit,
                "LAZ/LAS Two Point Measurement");
        }

        var pointCloud = LazPointCloud.Load(sourcePath, recipe.Measurement.MaxSampledPoints);
        if (pointCloud.SampledPointView.Count < 2)
        {
            throw new InvalidDataException("LAZ/LAS two-point recipe requires at least two sampled points.");
        }

        var first = pointCloud.SampledPointView.MinBy(point => MapLazSourcePosition(point).X);
        var second = pointCloud.SampledPointView.MaxBy(point => MapLazSourcePosition(point).X);
        var result = CreateLazTwoPointResult(first, second, recipe.Measurement.HeightUnit, recipe.Source.EntityId, recipe.Acceptance);

        WriteLazTwoPointReport(reportPath, fullRecipePath, sourcePath, recipe, pointCloud, first, second, result);
        if (compareContractPath is not null)
        {
            CompareUiContract(compareContractPath, result);
        }

        RunRecordWriter.Write(runArtifacts, fullRecipePath, recipe.RecipeType, recipe.Version, sourcePath,
            recipe.Source.EntityId, recipe.Source.Unit, null, result, reportPath, compareContractPath);

        if (expectedStatus is not null
            && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status) || result.Status != status))
        {
            Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {result.Status}.");
            return 3;
        }

        Console.WriteLine($"{result.ToolName}: {result.Status}");
        return result.Status == ResultStatus.Error ? 4 : 0;
    }

    internal static int RunToolRecipe(
        string recipePath,
        string? requestedSourcePath,
        string reportPath,
        string? expectedStatus,
        RunArtifactOptions runArtifacts,
        bool statusExitCodes = false)
    {
        // 실제 리포트를 쓴 뒤(예: Run Record 저장 실패)에 발생한 오류가 그 리포트를 InputError로 덮어쓰지 않도록 기록한다.
        var reportWritten = false;
        try
        {
            var fullRecipePath = Path.GetFullPath(recipePath);
            var document = ToolRecipeDocumentStore.Load(fullRecipePath, out var loadedRecipeSha256);
            var recipeDirectory = GetRecipeDirectory(fullRecipePath);
            var sourcePath = string.IsNullOrWhiteSpace(requestedSourcePath)
                ? Path.IsPathFullyQualified(document.Source.Path)
                    ? Path.GetFullPath(document.Source.Path)
                    : Path.GetFullPath(Path.Combine(recipeDirectory, document.Source.Path))
                : Path.GetFullPath(requestedSourcePath);
            var execution = runArtifacts.SectionEvidencePath is null
                ? ToolRecipeOrderedGraphExecution.Execute(document, sourcePath)
                : ToolRecipeOrderedGraphExecution.ExecuteWithSectionEvidence(document, sourcePath);

            var fullReportPath = PrepareReportPath(reportPath);
            File.WriteAllLines(
                fullReportPath,
                [
                    $"OrderedToolRecipeReplay|{execution.Status}|steps={execution.Steps.Count}/{document.Steps.Count}|elapsedMs={execution.Duration.TotalMilliseconds:R}",
                    $"Recipe|path={fullRecipePath}|schema={document.SchemaVersion}|name={CleanReportValue(document.Name)}",
                    $"Source|path={sourcePath}|sha256={execution.SourceContentSha256}|unit={document.Source.Unit}|frame={document.Source.FrameId}",
                    // --source로 다른 부품을 넣어도 레시피는 그대로 실행된다(부품별 재사용). 다만 레시피를 가르친 입력과 같은 파일인지 보고서에서 구별할 수 있어야 한다.
                    DescribeRecipeSourceIdentity(document.Source.ContentSha256, execution.SourceContentSha256),
                    execution.SourceQuality is { } sourceQuality
                        ? $"SourceQuality|sha256={SourceQualityReportContentIdentity.CalculateSha256(sourceQuality)}|grid={sourceQuality.Grid.Width}x{sourceQuality.Grid.Height}|valid={sourceQuality.Coverage.ValidSampleCount}|missing={sourceQuality.Coverage.MissingSampleCount}|validRatio={sourceQuality.Coverage.ValidRatio:R}|missingRatio={sourceQuality.Coverage.MissingRatio:R}|maskSha256={sourceQuality.Coverage.InvalidCellMask.Sha256}|frame={sourceQuality.Coordinates.FrameId}|unit={sourceQuality.Coordinates.Unit}|provenance={CleanReportValue(sourceQuality.Provenance)}|channels={string.Join(";", sourceQuality.Channels.Select(channel => $"{channel.Channel}:{channel.State}:{CleanReportValue(channel.Evidence)}"))}|gridDiagnostics={FormatSourceQualityGridDiagnostics(sourceQuality)}"
                        : "SourceQuality|Unavailable|The ordered source could not be analyzed.",
                    $"Message|{CleanReportValue(execution.Message)}",
                    .. execution.Steps.Select(step =>
                        $"Step|order={step.Order}|id={step.StepId}|toolId={step.ToolId}|tool={CleanReportValue(step.ToolName)}"
                        + $"|inputs={string.Join(";", document.Steps[step.Order - 1].InputEntityIds)}|output={step.OutputEntityId}"
                        + $"|outputSha256={step.OutputContentSha256}|status={step.Result.Status}|elapsedMs={step.Result.Elapsed.TotalMilliseconds:R}"
                        + $"|levelFrameSha256={step.LevelFrameContentSha256}|levelFrameQualitySha256={step.LevelFrameQualityContentSha256}|frameChainSha256={step.FrameChainContentSha256}|metrics={step.Result.Metrics.Count}|overlays={step.Result.Overlays.Count}|message={CleanReportValue(step.Result.Message)}"
                        + (OpenVisionLab.ThreeD.Reporting.RunRecords.ToolResultFailureCause.Describe(step.Result) is { Length: > 0 } cause ? $"|cause={CleanReportValue(cause)}" : string.Empty)),
                    .. DescribeRegridInputs(execution),
                    .. execution.Steps.SelectMany(MeasurementMethodReport.Describe),
                    .. execution.Steps.SelectMany(DescribeReferenceCoverage)
                ]);
            reportWritten = true;

            if (File.Exists(sourcePath))
            {
                RunRecordWriter.WriteOrderedGraph(
                    runArtifacts,
                    fullRecipePath,
                    document,
                    sourcePath,
                    execution,
                    fullReportPath,
                    null,
                    loadedRecipeSha256);
            }

            if (expectedStatus is not null
                && (!Enum.TryParse<ResultStatus>(expectedStatus, true, out var status)
                    || execution.Status != status))
            {
                Console.Error.WriteLine($"Expected status {expectedStatus}, actual status {execution.Status}.");
                return 3;
            }

            Console.WriteLine($"Ordered Tool Recipe Replay: {execution.Status} ({execution.Steps.Count}/{document.Steps.Count} steps)");
            if (execution.Status == ResultStatus.Error)
            {
                return 4;
            }

            // 기본 종료 코드는 기존 호출자(검증 하네스, 스크립트)와의 호환을 위해 Fail도 0으로 유지한다.
            // 생산 라인 스크립트가 불량을 종료 코드로 받을 수 있도록 --status-exit-codes를 준 경우에만 Fail을 6으로 낸다.
            // --expect-status가 함께 있으면 기대와 일치한 시점에서 정상(0)으로 끝나, 불량을 기대하는 시험이 실패로 보이지 않는다.
            return statusExitCodes && expectedStatus is null && execution.Status == ResultStatus.Fail
                ? ToolRecipeFailExitCode
                : 0;
        }
        catch (Exception exception) when (exception is IOException
            or UnauthorizedAccessException
            or InvalidDataException
            or ArgumentException
            or InvalidOperationException
            or NotSupportedException
            or OverflowException)
        {
            Console.Error.WriteLine(exception.Message);
            if (!reportWritten)
            {
                WriteToolRecipeInputErrorReport(reportPath, recipePath, requestedSourcePath, exception.Message);
            }

            return 1;
        }
    }

    /// <summary>
    /// --status-exit-codes를 쓴 레시피 재생에서 Fail 판정이 반환하는 종료 코드.
    /// 3(기대 상태 불일치), 4(Error)와 겹치지 않는 값이다.
    /// </summary>
    internal const int ToolRecipeFailExitCode = 6;

    /// <summary>
    /// 레시피·입력을 읽지 못해 실행이 시작되지 못한 경우에도 지정한 리포트 경로에 사유를 남긴다.
    /// 이전 실행의 Pass 리포트가 그대로 남아 현재 실패를 가리지 않게 하려는 처리이며,
    /// 리포트 쓰기 자체가 실패해도 원래 오류와 종료 코드 1은 유지한다.
    /// </summary>
    static void WriteToolRecipeInputErrorReport(string requestedReportPath, string recipePath, string? sourcePath, string message)
    {
        try
        {
            var reportFullPath = Path.GetFullPath(requestedReportPath);
            // --report에 레시피나 입력 파일 경로를 잘못 준 경우 그 파일을 덮어쓰지 않는다.
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (string.Equals(reportFullPath, Path.GetFullPath(recipePath), comparison)
                || (!string.IsNullOrWhiteSpace(sourcePath)
                    && string.Equals(reportFullPath, Path.GetFullPath(sourcePath), comparison)))
            {
                Console.Error.WriteLine("Input error report was not written because --report names the recipe or source file.");
                return;
            }

            File.WriteAllLines(
                PrepareReportPath(requestedReportPath),
                [
                    "OrderedToolRecipeReplay|InputError|steps=0/0",
                    $"Recipe|path={CleanReportValue(recipePath)}",
                    $"Message|{CleanReportValue(message)}"
                ]);
        }
        catch (Exception reportException) when (reportException is IOException
            or UnauthorizedAccessException
            or ArgumentException
            or NotSupportedException)
        {
            Console.Error.WriteLine($"Input error report could not be written: {reportException.Message}");
        }
    }

    /// <summary>
    /// 레시피에 기록된 입력 SHA-256과 실제로 실행한 입력의 SHA-256을 비교한 보고서 줄을 만든다.
    /// 일치하지 않아도 실행은 막지 않는다. 같은 레시피를 다른 부품 파일에 적용하는 것이 --source의 용도이기 때문이다.
    /// </summary>
    internal static string DescribeRecipeSourceIdentity(string? recipePinnedSha256, string executedSha256)
    {
        if (string.IsNullOrWhiteSpace(recipePinnedSha256))
        {
            return $"RecipeSource|pinnedSha256=none|executedSha256={executedSha256}|match=unknown";
        }

        var match = string.Equals(recipePinnedSha256, executedSha256, StringComparison.OrdinalIgnoreCase);
        return $"RecipeSource|pinnedSha256={recipePinnedSha256}|executedSha256={executedSha256}|match={(match ? "true" : "false")}";
    }

    static string CleanReportValue(string value) =>
        value.Replace('|', '/').Replace('\r', ' ').Replace('\n', ' ');

    private static IEnumerable<string> DescribeRegridInputs(ToolRecipeOrderedGraphExecutionResult execution)
    {
        foreach (var step in execution.Steps)
        {
            if (step.RuntimeOutput is not C3DTransformedHeightField grid) continue;
            var source = execution.Steps.FirstOrDefault(s => s.Order < step.Order && s.OutputEntityId == execution.ReboundDocument.Steps[step.Order - 1].InputEntityIds[0]
                && s.OutputContentSha256 == grid.SourceContentSha256)?.RuntimeOutput as C3DTransformedPointCloud;
            var profile = grid.ReferenceGridProfile;
            yield return FormattableString.Invariant($"Regrid|order={step.Order}|profile={profile.ContentSha256}|origin={profile.Origin.X:R},{profile.Origin.Y:R},{profile.Origin.Z:R}|pitch={profile.PitchU:R},{profile.PitchV:R}|unit={CleanReportValue(profile.ReferenceUnit)}")
                + $"|assignment={C3DReferenceGridProfile.CellAssignment}|collisionPolicy={C3DReferenceGridProfile.CollisionPolicy}|holes={C3DReferenceGridProfile.HolePolicy}"
                + $"|sourcePoints={source?.Points.Count.ToString(CultureInfo.InvariantCulture) ?? "unknown"}|populated={grid.PopulatedCellCount}|missing={grid.MissingCellCount}|collisions={grid.CollisionCount}";
        }
    }

    private static IEnumerable<string> DescribeReferenceCoverage(ToolRecipeOrderedGraphStepResult step)
    {
        if (step.RuntimeOutput is not ToolRecipeHeightMeasurementOutput { ReferenceCoverage: { } coverage }) yield break;

        var sampleProvenance = coverage.InputKind switch
        {
            ThicknessReferenceCoverageInputKind.C3D => "external-interpolation-unknown",
            ThicknessReferenceCoverageInputKind.HeightField => "prepared-grid",
            ThicknessReferenceCoverageInputKind.TransformedHeightField => "nearest-source-no-hole-fill",
            _ => "unknown"
        };
        var missingProvenance = coverage.InputKind == ThicknessReferenceCoverageInputKind.C3D
            ? "raw-input-missing"
            : "processed-input-missing-may-include-exclusions";
        foreach (var zone in coverage.Zones)
        {
            yield return $"ReferenceCoverage|order={step.Order}|stepId={CleanReportValue(step.StepId)}"
                + $"|inputEntityId={CleanReportValue(coverage.InputEntityId)}|inputSha256={coverage.InputContentSha256}|inputKind={coverage.InputKind}"
                + $"|sampleProvenance={sampleProvenance}|missingProvenance={missingProvenance}|referenceRoi={FormatRectangle(coverage.ReferenceRectangle)}"
                + $"|zone={FormatRectangle(zone.Rectangle)}|total={zone.TotalCellCount}|finite={zone.FiniteCellCount}|missing={zone.MissingCellCount}";
        }

        static string FormatRectangle(ToolRecipeGridRectangle rectangle) =>
            $"{rectangle.Row},{rectangle.Column},{rectangle.RowCount},{rectangle.ColumnCount}";
    }

    static string FormatSourceQualityGridDiagnostics(
        SourceQualityReport report) =>
        report.GridDiagnostics is { } diagnostics
            ? JsonSerializer.Serialize(diagnostics)
            : string.Empty;

    internal static int RunLazProbe(string lazPath, string reportPath, int maxSampledPoints)
    {
        try
        {
            var pointCloud = LazPointCloud.Load(lazPath, maxSampledPoints);
            Directory.CreateDirectory(GetReportDirectory(reportPath));
            File.WriteAllLines(reportPath, [
                "LazPointCloudProbe",
            pointCloud.FormatContractLine(),
            $"Metadata|version={pointCloud.Metadata.Version}|rawPointFormat={pointCloud.Metadata.RawPointDataFormat}|recordLength={pointCloud.Metadata.PointDataRecordLength}|laszipVlr={pointCloud.Metadata.HasLaszipVlr}|pointOffset={pointCloud.Metadata.PointDataOffset}",
            $"Sample|first={(pointCloud.SampledPointView.Count == 0 ? "(none)" : FormatLazPoint(pointCloud.SampledPointView[0]))}"
            ]);
            Console.WriteLine(pointCloud.FormatContractLine());
            return pointCloud.BoundsMatch && pointCloud.HasRgb && pointCloud.SampledPointView.Count > 0 ? 0 : 5;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentOutOfRangeException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static int RunLazLoadPlan(string lazPath, string reportPath, int maxSampledPoints)
    {
        try
        {
            var metadata = LazPointCloudMetadata.Load(lazPath);
            var plan = LazPointCloudLoadPlan.Create(metadata, maxSampledPoints);
            Directory.CreateDirectory(GetReportDirectory(reportPath));
            File.WriteAllLines(reportPath, [
                "LazPointCloudLoadPlan",
                plan.FormatContractLine(),
                $"Summary|{plan.FormatSummary()}",
                $"EstimateScope|{LazPointCloudLoadPlan.EstimateScope}"
            ]);
            Console.WriteLine(plan.FormatContractLine());
            return plan.PointCount == metadata.PointCount
                && plan.SampledPointCount <= (ulong)plan.RequestedSampleLimit
                && plan.FullPointStreamDecodeRequired
                ? 0
                : 5;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static int RunStlStreamProbe(string stlPath, string unit, string reportPath)
    {
        try
        {
            ValidateReportUnit(unit);

            var summary = BinaryStlInspectionReader.Scan(stlPath);
            Directory.CreateDirectory(GetReportDirectory(reportPath));
            File.WriteAllLines(reportPath, [
                "BinaryStlInspectionProbe|Pass",
            $"Source|path={summary.SourcePath}|bytes={summary.SourceByteLength}|sha256={summary.SourceSha256}",
            $"Geometry|declaredTriangles={summary.DeclaredTriangleCount}|processedTriangles={summary.ProcessedTriangleCount}|expandedVertices={summary.ExpandedVertexCount}",
            $"Bounds|minimum={FormatStlVector(summary.BoundsMinimum)}|maximum={FormatStlVector(summary.BoundsMaximum)}|unit={unit}",
            "Frame|transform=identity|coordinates=source-stl|alignment=none",
            "Sampling|mode=none|renderDensity=independent|sourceTriangleOrder=preserved"
            ]);
            Console.WriteLine(
                $"Binary STL inspection probe: Pass ({summary.ProcessedTriangleCount:N0} triangles, {summary.SourceByteLength:N0} bytes)");
            return 0;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    internal static int RunMeshDeviationParity(
        string nominalStlPath,
        string measuredPlyPath,
        string cloudCompareUnsignedPlyPath,
        string cloudCompareSignedPlyPath,
        string unit,
        string reportPath,
        int? maxPoints)
    {
        try
        {
            ValidateReportUnit(unit);
            return MeshDeviationParityVerification.Run(
                nominalStlPath,
                measuredPlyPath,
                cloudCompareUnsignedPlyPath,
                cloudCompareSignedPlyPath,
                unit,
                reportPath,
                maxPoints);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    static void ValidateReportUnit(string unit)
    {
        if (unit.Length > 64 || unit.IndexOfAny(['|', '\r', '\n']) >= 0)
        {
            throw new InvalidDataException("--unit must be a single report-safe value of at most 64 characters.");
        }
    }

    internal static string? ReadOption(IReadOnlyList<string> args, string name)
    {
        for (var i = 0; i < args.Count - 1; i++)
        {
            if (args[i].Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return args[i + 1];
            }
        }

        return null;
    }

    internal static int? ReadIntOption(IReadOnlyList<string> args, string name)
    {
        var value = ReadOption(args, name);
        if (value is null)
        {
            return null;
        }

        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new InvalidDataException($"{name} must be an integer.");
    }

    static string ReadRecipeType(string path)
    {
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.TryGetProperty("recipeType", out var recipeType)
            ? recipeType.GetString() ?? throw new InvalidDataException($"Recipe type is empty: {path}")
            : throw new InvalidDataException($"Recipe type is missing: {path}");
    }

    static string ResolveRecipePath(string path, string recipeDirectory)
    {
        return Path.GetFullPath(Path.IsPathRooted(path)
            ? path
            : Path.Combine(recipeDirectory, path));
    }

    static string GetRecipeDirectory(string fullRecipePath) => Path.GetDirectoryName(fullRecipePath)!;

    static string GetReportDirectory(string reportPath) =>
        Path.GetDirectoryName(Path.GetFullPath(reportPath))!;

    static string PrepareReportPath(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullReportPath)!);
        return fullReportPath;
    }

    static void WriteReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        HeightDeviationRecipe recipe,
        C3DHeightGrid grid,
        ToolResult result,
        RoiStepReport? roiStepResult,
        PlaneFlatnessEvaluation? planeFlatnessResult,
        VolumeEvaluation? volumeResult,
        CrossSectionEvaluation? crossSectionResult)
    {
        var transform = recipe.Transform ?? ModelTransform.Identity;
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
    {
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
        $"HeightGrid|width={grid.Width}|height={grid.Height}|valid={grid.ValidSampleCount}|zero={grid.ZeroSampleCount}|min={grid.Min.ToString("F3", CultureInfo.InvariantCulture)}|max={grid.Max.ToString("F3", CultureInfo.InvariantCulture)}|mean={grid.Mean.ToString("F3", CultureInfo.InvariantCulture)}",
        InspectionContractText.FormatToolResult(result, includePrefix: true),
        "RecipeTransform",
        $"Transform|configured={recipe.Transform is not null}|tx={FormatNumber(transform.TranslateX)}|ty={FormatNumber(transform.TranslateY)}|tz={FormatNumber(transform.TranslateZ)}|rx={FormatNumber(transform.RotateXDegrees)}|ry={FormatNumber(transform.RotateYDegrees)}|rz={FormatNumber(transform.RotateZDegrees)}|scale={FormatNumber(transform.Scale)}",
        "RecipeRoiStep",
        recipe.RoiStep is null
            ? "RoiStep|configured=False"
            : $"RoiStep|configured=True|mode={recipe.RoiStep.Mode}|maxSampledPoints={recipe.RoiStep.MaxSampledPoints}|left={FormatRegion(recipe.RoiStep.Left)}|right={FormatRegion(recipe.RoiStep.Right)}",
    };

        if (recipe.PlaneFlatness is { } planeFlatness)
        {
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                planeFlatness.Id,
                PlaneFlatnessRule.ToolName,
                planeFlatness.SourceEntityId,
                planeFlatness.ReferenceId,
                planeFlatness.Enabled)));
            lines.Add($"PlaneFlatnessStep|configured=True|id={planeFlatness.Id}|source={planeFlatness.SourceEntityId}|reference={planeFlatness.ReferenceId}|enabled={planeFlatness.Enabled}|roi={FormatRegion(planeFlatness.ReferenceRegion)}|tolerance={FormatNumber(planeFlatness.Tolerance)}|unit={planeFlatness.Unit}|maxSampledPoints={planeFlatness.MaxSampledPoints}");
        }
        else
        {
            lines.Add("PlaneFlatnessStep|configured=False");
        }

        if (recipe.Volume is { } volume)
        {
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                volume.Id,
                VolumeRule.ToolName,
                volume.SourceEntityId,
                $"{volume.ReferenceId},{volume.MeasurementId}",
                volume.Enabled)));
            lines.Add($"VolumeStep|configured=True|id={volume.Id}|source={volume.SourceEntityId}|reference={volume.ReferenceId}|measurement={volume.MeasurementId}|referenceRegion={FormatRegion(volume.ReferenceRegion)}|measurementRegion={FormatRegion(volume.MeasurementRegion)}|expectedNet={FormatNumber(volume.ExpectedNetVolume)}|tolerance={FormatNumber(volume.Tolerance)}|unit={volume.Unit}|maxSampledPoints={volume.MaxSampledPoints}|enabled={volume.Enabled}");
        }
        else
        {
            lines.Add("VolumeStep|configured=False");
        }

        if (recipe.CrossSection is { } crossSection)
        {
            lines.Add(InspectionContractText.FormatInspectionStep(new InspectionStep(
                crossSection.Id,
                CrossSectionDimensionsRule.ToolName,
                crossSection.SourceEntityId,
                crossSection.ReferenceId,
                crossSection.Enabled)));
            lines.Add($"CrossSectionStep|configured=True|id={crossSection.Id}|source={crossSection.SourceEntityId}|reference={crossSection.ReferenceId}|row={crossSection.Row}|startColumn={crossSection.StartColumn}|endColumn={crossSection.EndColumn}|expectedWidth={FormatNumber(crossSection.ExpectedWidth)}|widthTolerance={FormatNumber(crossSection.WidthTolerance)}|expectedHeightRange={FormatNumber(crossSection.ExpectedHeightRange)}|heightTolerance={FormatNumber(crossSection.HeightTolerance)}|widthUnit={crossSection.WidthUnit}|heightUnit={crossSection.HeightUnit}|enabled={crossSection.Enabled}");
        }
        else
        {
            lines.Add("CrossSectionStep|configured=False");
        }

        lines.Add(InspectionContractText.MetricsMarker);

        lines.AddRange(result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        if (roiStepResult is not null)
        {
            lines.Add("RoiStepResult");
            lines.Add(
                $"RoiStepResult|leftCount={roiStepResult.LeftCount}|rightCount={roiStepResult.RightCount}|leftMeanRaw={FormatNumber(roiStepResult.LeftRawMean)}|rightMeanRaw={FormatNumber(roiStepResult.RightRawMean)}|heightDeltaRaw={FormatNumber(roiStepResult.RawHeightDelta)}|modelDeltaY={FormatNumber(roiStepResult.ModelHeightDelta)}");
        }

        if (planeFlatnessResult is not null)
        {
            lines.Add($"PlaneFlatness|status={planeFlatnessResult.Result.Status}|referenceSamples={planeFlatnessResult.ReferenceSampleCount}|measurementSamples={planeFlatnessResult.MeasurementSampleCount}|minimum={FormatNumber(planeFlatnessResult.MinimumSignedDistance)}|maximum={FormatNumber(planeFlatnessResult.MaximumSignedDistance)}|flatness={FormatNumber(planeFlatnessResult.Flatness)}|rms={FormatNumber(planeFlatnessResult.RootMeanSquareDistance)}|summary={InspectionContractText.Clean(planeFlatnessResult.Result.Message)}");
        }

        if (volumeResult is not null)
        {
            lines.Add($"Volume|status={volumeResult.Result.Status}|above={FormatNumber(volumeResult.AboveVolume)}|below={FormatNumber(volumeResult.BelowVolume)}|net={FormatNumber(volumeResult.NetVolume)}|referenceSamples={volumeResult.ReferenceSampleCount}|measurementSamples={volumeResult.MeasurementSampleCount}|summary={InspectionContractText.Clean(volumeResult.Result.Message)}");
        }

        if (crossSectionResult is not null)
        {
            lines.Add($"CrossSection|status={crossSectionResult.Result.Status}|width={FormatNumber(crossSectionResult.Width)}|heightRange={FormatNumber(crossSectionResult.HeightRange)}|rawMinimum={FormatNumber(crossSectionResult.RawMinimum)}|rawMaximum={FormatNumber(crossSectionResult.RawMaximum)}|validSamples={crossSectionResult.ValidSampleCount}|summary={InspectionContractText.Clean(crossSectionResult.Result.Message)}");
        }

        File.WriteAllLines(reportPath, lines);
    }

    static void WriteLazTwoPointReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        LazTwoPointMeasurementRecipe recipe,
        LazPointCloud pointCloud,
        LazPointCloudPoint first,
        LazPointCloudPoint second,
        ToolResult result)
    {
        var firstPosition = MapLazSourcePosition(first);
        var secondPosition = MapLazSourcePosition(second);
        var deltaX = secondPosition.X - firstPosition.X;
        var deltaY = secondPosition.Y - firstPosition.Y;
        var deltaZ = secondPosition.Z - firstPosition.Z;
        var distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY) + (deltaZ * deltaZ));
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
    {
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
        pointCloud.FormatContractLine(),
        InspectionContractText.FormatToolResult(result, includePrefix: true),
        $"MeasurementSelection|selection={recipe.Measurement.Selection}|maxSampledPoints={recipe.Measurement.MaxSampledPoints}|heightUnit={recipe.Measurement.HeightUnit}",
        $"Acceptance|expectedDistance={FormatNumber(recipe.Acceptance.ExpectedDistance)}|distanceTolerance={FormatNumber(recipe.Acceptance.DistanceTolerance)}|expectedHeightDelta={FormatNumber(recipe.Acceptance.ExpectedHeightDelta)}|heightDeltaTolerance={FormatNumber(recipe.Acceptance.HeightDeltaTolerance)}",
        $"TwoPointResult|distance={FormatNumber(distance)}|dx={FormatNumber(deltaX)}|dy={FormatNumber(deltaY)}|dz={FormatNumber(deltaZ)}|heightDeltaRaw={FormatNumber(deltaY)}|first={FormatLazPoint(first)}|second={FormatLazPoint(second)}",
        InspectionContractText.MetricsMarker
    };

        lines.AddRange(result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));

        File.WriteAllLines(reportPath, lines);
    }

    static void WriteC3DThicknessReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        C3DThicknessRecipe recipe,
        C3DHeightGrid grid,
        C3DThicknessEvaluation evaluation)
    {
        var step = recipe.Step;
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
    {
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
        $"HeightGrid|width={grid.Width}|height={grid.Height}|valid={grid.ValidSampleCount}|zero={grid.ZeroSampleCount}|min={FormatNumber(grid.Min)}|max={FormatNumber(grid.Max)}|mean={FormatNumber(grid.Mean)}",
        InspectionContractText.FormatInspectionStep(new InspectionStep(
            step.Id,
            C3DThicknessRule.ToolName,
            step.SourceEntityId,
            step.RoiReferenceId,
            step.Enabled)),
        $"C3DThicknessStep|configured=True|id={step.Id}|source={step.SourceEntityId}|reference={step.RoiReferenceId}|row={step.Roi.Row}|column={step.Roi.Column}|rowCount={step.Roi.RowCount}|columnCount={step.Roi.ColumnCount}|minimum={FormatNumber(step.Acceptance.MinimumThickness)}|maximum={FormatNumber(step.Acceptance.MaximumThickness)}|minimumValidSamples={step.MinimumValidSamples}|unit={step.Unit}|frame={step.FrameId}|enabled={step.Enabled}",
        InspectionContractText.FormatToolResult(evaluation.Result, includePrefix: true),
        $"C3DThickness|status={evaluation.Result.Status}|hasMeasurement={evaluation.HasMeasurement}|packageStatus={evaluation.PackageResultStatus}|packageError={evaluation.PackageErrorCode}|mean={FormatNumber(evaluation.Mean)}|minimum={FormatNumber(evaluation.Minimum)}|maximum={FormatNumber(evaluation.Maximum)}|range={FormatNumber(evaluation.Range)}|validSamples={evaluation.ValidSampleCount}|below={evaluation.BelowLowerLimitCount}|above={evaluation.AboveUpperLimitCount}",
        InspectionContractText.MetricsMarker
    };
        lines.AddRange(evaluation.Result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(evaluation.Result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        File.WriteAllLines(reportPath, lines);
    }

    static void WriteC3DWarpageReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        C3DWarpageRecipe recipe,
        C3DHeightGrid grid,
        C3DWarpageEvaluation evaluation)
    {
        var step = recipe.Step;
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
        {
            $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
            $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
            $"HeightGrid|width={grid.Width}|height={grid.Height}|valid={grid.ValidSampleCount}|zero={grid.ZeroSampleCount}|min={FormatNumber(grid.Min)}|max={FormatNumber(grid.Max)}|mean={FormatNumber(grid.Mean)}",
            InspectionContractText.FormatInspectionStep(new InspectionStep(
                step.Id,
                C3DWarpageRule.ToolName,
                step.SourceEntityId,
                step.ReferenceId,
                step.Enabled)),
            $"C3DWarpageStep|configured=True|id={step.Id}|source={step.SourceEntityId}|reference={step.ReferenceId}|referenceMode={step.ReferenceMode}|row={step.Roi.Row}|column={step.Roi.Column}|rowCount={step.Roi.RowCount}|columnCount={step.Roi.ColumnCount}|maximumPeakToValley={FormatNumber(step.Acceptance.MaximumPeakToValley)}|maximumRms={FormatNumber(step.Acceptance.MaximumRms ?? double.NaN)}|minimumValidSamples={step.MinimumValidSamples}|unit={step.Unit}|frame={step.FrameId}|enabled={step.Enabled}",
            InspectionContractText.FormatToolResult(evaluation.Result, includePrefix: true),
            $"C3DWarpage|status={evaluation.Result.Status}|hasMeasurement={evaluation.HasMeasurement}|packageStatus={evaluation.PackageResultStatus}|packageError={evaluation.PackageErrorCode}|peakToValley={FormatNumber(evaluation.PeakToValley)}|rms={FormatNumber(evaluation.Rms)}|minimumResidual={FormatNumber(evaluation.MinimumResidual)}|maximumResidual={FormatNumber(evaluation.MaximumResidual)}|planeSlopeX={FormatNumber(evaluation.PlaneSlopeX)}|planeSlopeY={FormatNumber(evaluation.PlaneSlopeY)}|planeIntercept={FormatNumber(evaluation.PlaneIntercept)}|validSamples={evaluation.ValidSampleCount}",
            InspectionContractText.MetricsMarker
        };
        lines.AddRange(evaluation.Result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(evaluation.Result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        File.WriteAllLines(reportPath, lines);
    }

    static void WritePointPairDimensionsReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        C3DPointPairDimensionsRecipe recipe,
        C3DHeightGrid grid,
        HeightGridPoint first,
        HeightGridPoint second,
        PointPairDimensionsEvaluation evaluation)
    {
        var transform = recipe.Transform ?? ModelTransform.Identity;
        var step = recipe.Step;
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
    {
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
        $"HeightGrid|width={grid.Width}|height={grid.Height}|valid={grid.ValidSampleCount}|zero={grid.ZeroSampleCount}|min={FormatNumber(grid.Min)}|max={FormatNumber(grid.Max)}|mean={FormatNumber(grid.Mean)}",
        "RecipeTransform",
        $"Transform|configured={recipe.Transform is not null}|tx={FormatNumber(transform.TranslateX)}|ty={FormatNumber(transform.TranslateY)}|tz={FormatNumber(transform.TranslateZ)}|rx={FormatNumber(transform.RotateXDegrees)}|ry={FormatNumber(transform.RotateYDegrees)}|rz={FormatNumber(transform.RotateZDegrees)}|scale={FormatNumber(transform.Scale)}",
        InspectionContractText.FormatInspectionStep(new InspectionStep(
            step.Id,
            PointPairDimensionsRule.ToolName,
            step.SourceEntityId,
            $"{step.First.Id},{step.Second.Id}",
            step.Enabled)),
        $"PointPairDimensionsStep|configured=True|id={step.Id}|source={step.SourceEntityId}|first={step.First.Id}@({step.First.Row},{step.First.Column})|second={step.Second.Id}@({step.Second.Row},{step.Second.Column})|enabled={step.Enabled}|expectedDistance={FormatNumber(step.Acceptance.ExpectedDistance)}|distanceTolerance={FormatNumber(step.Acceptance.DistanceTolerance)}|expectedWidth={FormatNumber(step.Acceptance.ExpectedWidth)}|widthTolerance={FormatNumber(step.Acceptance.WidthTolerance)}|expectedAngle={FormatNumber(step.Acceptance.ExpectedElevationAngleDegrees)}|angleTolerance={FormatNumber(step.Acceptance.ElevationAngleToleranceDegrees)}|unit={step.Unit}",
        InspectionContractText.FormatToolResult(evaluation.Result, includePrefix: true),
        $"PointPairDimensions|status={evaluation.Result.Status}|distance={FormatNumber(evaluation.Distance)}|width={FormatNumber(evaluation.PlanarWidth)}|angleDegrees={FormatNumber(evaluation.ElevationAngleDegrees)}|rawHeightDelta={FormatNumber(evaluation.RawHeightDelta)}|firstRaw={FormatNumber(first.RawValue)}|secondRaw={FormatNumber(second.RawValue)}",
        InspectionContractText.MetricsMarker
    };

        lines.AddRange(evaluation.Result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(evaluation.Result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        File.WriteAllLines(reportPath, lines);
    }

    static void WriteGapFlushReport(
        string reportPath,
        string recipePath,
        string sourcePath,
        C3DGapFlushRecipe recipe,
        C3DHeightGrid grid,
        GapFlushEvaluation evaluation)
    {
        var step = recipe.Step;
        var transform = recipe.Transform ?? ModelTransform.Identity;
        Directory.CreateDirectory(GetReportDirectory(reportPath));
        var lines = new List<string>
    {
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"Source|{recipe.Source.EntityId}|name={recipe.Source.Name}|path={sourcePath}|unit={recipe.Source.Unit}",
        $"HeightGrid|width={grid.Width}|height={grid.Height}|valid={grid.ValidSampleCount}|zero={grid.ZeroSampleCount}|min={FormatNumber(grid.Min)}|max={FormatNumber(grid.Max)}|mean={FormatNumber(grid.Mean)}",
        "RecipeTransform",
        $"Transform|configured={recipe.Transform is not null}|tx={FormatNumber(transform.TranslateX)}|ty={FormatNumber(transform.TranslateY)}|tz={FormatNumber(transform.TranslateZ)}|rx={FormatNumber(transform.RotateXDegrees)}|ry={FormatNumber(transform.RotateYDegrees)}|rz={FormatNumber(transform.RotateZDegrees)}|scale={FormatNumber(transform.Scale)}",
        InspectionContractText.FormatInspectionStep(new InspectionStep(
            step.Id,
            GapFlushRule.ToolName,
            step.SourceEntityId,
            $"{step.LeftReferenceId},{step.RightReferenceId}",
            step.Enabled)),
        $"GapFlushStep|configured=True|id={step.Id}|source={step.SourceEntityId}|leftReference={step.LeftReferenceId}|rightReference={step.RightReferenceId}|left={FormatRegion(step.LeftRegion)}|right={FormatRegion(step.RightRegion)}|expectedGap={FormatNumber(step.Acceptance.ExpectedGap)}|gapTolerance={FormatNumber(step.Acceptance.GapTolerance)}|expectedFlush={FormatNumber(step.Acceptance.ExpectedFlush)}|flushTolerance={FormatNumber(step.Acceptance.FlushTolerance)}|gapUnit={step.GapUnit}|flushUnit={step.FlushUnit}|maxSampledPoints={step.MaxSampledPoints}|enabled={step.Enabled}",
        InspectionContractText.FormatToolResult(evaluation.Result, includePrefix: true),
        $"GapFlush|status={evaluation.Result.Status}|gap={FormatNumber(evaluation.SignedGap)}|flush={FormatNumber(evaluation.SignedFlush)}|modelFlush={FormatNumber(evaluation.ModelFlush)}|leftCount={evaluation.LeftPointCount}|rightCount={evaluation.RightPointCount}",
        InspectionContractText.MetricsMarker
    };
        lines.AddRange(evaluation.Result.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(evaluation.Result.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));
        File.WriteAllLines(reportPath, lines);
    }

    static ToolResult CreateLazTwoPointResult(
        LazPointCloudPoint first,
        LazPointCloudPoint second,
        string heightUnit,
        string sourceEntityId,
        LazTwoPointMeasurementRecipeAcceptance acceptance)
    {
        var firstPosition = MapLazSourcePosition(first);
        var secondPosition = MapLazSourcePosition(second);
        var deltaX = secondPosition.X - firstPosition.X;
        var deltaY = secondPosition.Y - firstPosition.Y;
        var deltaZ = secondPosition.Z - firstPosition.Z;
        var distance = Math.Sqrt((deltaX * deltaX) + (deltaY * deltaY) + (deltaZ * deltaZ));
        var heightDelta = deltaY;
        var distanceStatus = IsWithinTolerance(distance, acceptance.ExpectedDistance, acceptance.DistanceTolerance)
            ? ResultStatus.Pass
            : ResultStatus.Fail;
        var heightStatus = IsWithinTolerance(heightDelta, acceptance.ExpectedHeightDelta, acceptance.HeightDeltaTolerance)
            ? ResultStatus.Pass
            : ResultStatus.Fail;
        var status = distanceStatus == ResultStatus.Pass && heightStatus == ResultStatus.Pass
            ? ResultStatus.Pass
            : ResultStatus.Fail;

        return new ToolResult(
            "LAZ/LAS Two Point Measurement",
            status,
            status == ResultStatus.Pass
                ? "Runner replay within configured tolerance; source point cloud is unchanged."
                : "Runner replay exceeds configured tolerance; source point cloud is unchanged.",
            TimeSpan.Zero,
            [
                new Metric("Distance", MetricKind.Length, distance, "model", distanceStatus),
            new Metric("Delta X", MetricKind.Length, deltaX, "model", ResultStatus.Pass),
            new Metric("Delta Y", MetricKind.Length, deltaY, "model", ResultStatus.Pass),
            new Metric("Delta Z", MetricKind.Length, deltaZ, "model", ResultStatus.Pass),
            new Metric("Source Z height delta", MetricKind.Length, heightDelta, heightUnit, heightStatus)
            ],
            [
                new Overlay("overlay.laz-two-point-line", OverlayKind.Polyline, "LAZ/LAS two-point distance line", distanceStatus, sourceEntityId),
            new Overlay("overlay.laz-two-point-height-marker", OverlayKind.Marker, "LAZ/LAS source-Z height delta marker", heightStatus, sourceEntityId)
            ]);
    }

    static PlaneFlatnessEvaluation EvaluatePlaneFlatness(
        HeightDeviationRecipePlaneFlatness step,
        ModelTransform transform,
        C3DHeightGrid grid)
    {
        var measurementSamples = grid.Points
            .Select(point => new HeightFieldPlaneSample(transform.Apply(point.Position), point.RawValue))
            .ToArray();
        var referenceSamples = measurementSamples
            .Where(sample => Contains(step.ReferenceRegion, sample.Position))
            .ToArray();
        return PlaneFlatnessRule.Evaluate(new PlaneFlatnessRuleInput(
            step.SourceEntityId,
            referenceSamples,
            measurementSamples,
            step.Tolerance,
            step.Unit));
    }

    static VolumeEvaluation EvaluateVolume(
        HeightDeviationRecipeVolume step,
        ModelTransform transform,
        C3DHeightGrid grid)
    {
        var samples = grid.Points
            .Select(point => new HeightFieldPlaneSample(transform.Apply(point.Position), point.RawValue))
            .ToArray();
        var referenceSamples = samples.Where(sample => Contains(step.ReferenceRegion, sample.Position)).ToArray();
        var measurementSamples = samples.Where(sample => Contains(step.MeasurementRegion, sample.Position)).ToArray();
        var spacing = grid.HorizontalScale * grid.PointStride * transform.Scale;
        return VolumeRule.Evaluate(new VolumeRuleInput(
            step.SourceEntityId,
            referenceSamples,
            measurementSamples,
            spacing * spacing,
            step.ExpectedNetVolume,
            step.Tolerance,
            step.Unit));
    }

    static CrossSectionEvaluation EvaluateCrossSection(
        HeightDeviationRecipeCrossSection step,
        ModelTransform transform,
        C3DHeightGrid grid)
    {
        var samples = grid.ReadRowRange(step.Row, step.StartColumn, step.EndColumn)
            .Select(point => new CrossSectionSample(point.Column, transform.Apply(point.Position), point.RawValue))
            .ToArray();
        return CrossSectionDimensionsRule.Evaluate(new CrossSectionDimensionsInput(
            step.SourceEntityId,
            step.Row,
            step.StartColumn,
            step.EndColumn,
            samples,
            step.ExpectedWidth,
            step.WidthTolerance,
            step.ExpectedHeightRange,
            step.HeightTolerance,
            step.WidthUnit,
            step.HeightUnit));
    }

    static bool Contains(HeightDeviationRecipeRoiRegion region, Vector3 point) =>
        point.X >= region.CenterX - region.HalfWidth
        && point.X <= region.CenterX + region.HalfWidth
        && point.Z >= region.CenterZ - region.HalfDepth
        && point.Z <= region.CenterZ + region.HalfDepth;

    static RoiStepReport EvaluateRoiStep(HeightDeviationRecipeRoiStep roiStep, ModelTransform transform, C3DHeightGrid grid)
    {
        if (!TryCalculateRoiStats(grid.Points, roiStep.Left, transform, out var left))
        {
            throw new InvalidDataException("ROI step found no C3D points in the left recipe region.");
        }

        if (!TryCalculateRoiStats(grid.Points, roiStep.Right, transform, out var right))
        {
            throw new InvalidDataException("ROI step found no C3D points in the right recipe region.");
        }

        return new RoiStepReport(
            left.Count,
            right.Count,
            left.RawMean,
            right.RawMean,
            right.RawMean - left.RawMean,
            right.ModelYMean - left.ModelYMean);
    }

    static bool TryCalculateRoiStats(
        IReadOnlyList<HeightGridPoint> points,
        HeightDeviationRecipeRoiRegion region,
        ModelTransform transform,
        out (int Count, double RawMean, double ModelYMean) stats)
    {
        var minX = region.CenterX - region.HalfWidth;
        var maxX = region.CenterX + region.HalfWidth;
        var minZ = region.CenterZ - region.HalfDepth;
        var maxZ = region.CenterZ + region.HalfDepth;
        var count = 0;
        var rawSum = 0.0;
        var ySum = 0.0;

        foreach (var point in points)
        {
            var position = transform.Apply(point.Position);
            if (position.X < minX || position.X > maxX || position.Z < minZ || position.Z > maxZ)
            {
                continue;
            }

            count++;
            rawSum += point.RawValue;
            ySum += position.Y;
        }

        if (count == 0)
        {
            stats = default;
            return false;
        }

        var inverse = 1.0 / count;
        stats = (count, rawSum * inverse, ySum * inverse);
        return true;
    }

    static string FormatRegion(HeightDeviationRecipeRoiRegion region) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"cx={region.CenterX:F3},cz={region.CenterZ:F3},halfWidth={region.HalfWidth:F3},halfDepth={region.HalfDepth:F3}");

    static string FormatNumber(double value) =>
        double.IsFinite(value) ? value.ToString("F3", CultureInfo.InvariantCulture) : "(pending)";

    static bool IsWithinTolerance(double actual, double expected, double tolerance) =>
        Math.Abs(actual - expected) <= tolerance;

    static (double X, double Y, double Z) MapLazSourcePosition(LazPointCloudPoint point)
    {
        var source = point.HasPreciseSourceCoordinate
            ? point.SourceCoordinate
            : new LazPointCloudSourceCoordinate(point.Position.X, point.Position.Y, point.Position.Z, 0);
        return (source.X, source.Z, source.Y);
    }

    static string FormatLazPoint(LazPointCloudPoint point) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"x={MapLazSourcePosition(point).X:G17},y={MapLazSourcePosition(point).Z:G17},z={MapLazSourcePosition(point).Y:G17},rgb={point.Red},{point.Green},{point.Blue}");

    static string FormatStlVector(Vector3 point) =>
        string.Create(CultureInfo.InvariantCulture, $"({point.X:G9},{point.Y:G9},{point.Z:G9})");

    static void WriteNominalActualReport(
        string reportPath,
        string recipePath,
        NominalActualComparisonRecipe recipe,
        NominalActualComparisonResult result,
        string viewerRunnerState)
    {
        var input = result.Input;
        var toolResult = NominalActualComparisonContract.CreateToolResult(result);
        var lines = new List<string>
    {
        "OpenVisionLab 3D nominal/actual Runner report",
        $"Recipe|{recipe.RecipeType}|version={recipe.Version}|path={Path.GetFullPath(recipePath)}",
        $"NominalActualRecipeStep|id={input.StepId}|direction={NominalActualComparisonInput.Direction}|sampling={NominalActualComparisonRecipe.FullQuerySampling}|unit={input.Unit}|frame={input.FrameId}|alignment={input.AlignmentId}|lowerTolerance={FormatPreciseNumber(input.LowerTolerance)}|upperTolerance={FormatPreciseNumber(input.UpperTolerance)}",
        $"NominalActualActualSource|id={input.ActualSource.Id}|path={input.ActualSource.Path}|bytes={input.ActualSource.ByteLength}|sha256={input.ActualSource.Sha256}",
        $"NominalActualNominalSource|id={input.NominalSource.Id}|path={input.NominalSource.Path}|bytes={input.NominalSource.ByteLength}|sha256={input.NominalSource.Sha256}",
        $"NominalActualQuerySource|id={input.QuerySource.Id}|path={input.QuerySource.Path}|bytes={input.QuerySource.ByteLength}|sha256={input.QuerySource.Sha256}",
        $"NominalActualInput|sourceFingerprint={input.SourceFingerprint}|executionFingerprint={input.ExecutionFingerprint}",
        "NominalActualCorrespondence|method=ClosestPoint|sign=LocalWinding|boundaryExclusion=False|maximumDistance=None|validCorrespondenceRatio=NotEvaluated|missingSurface=NotEvaluated|excessSurface=NotEvaluated",
        $"NominalActualResult|status={result.Status}|points={result.ComparedPointCount}|below={result.BelowLowerToleranceCount}|within={result.WithinToleranceCount}|above={result.AboveUpperToleranceCount}|out={result.OutOfToleranceCount}|directSign={result.DirectSignResolvedCount}|robustRecovered={result.RobustSignRecoveredCount}|fullQuery=True|message={InspectionContractText.Clean(result.Message)}",
        FormatNominalActualStatistics("NominalActualSignedStatistics", result.Signed, input.Unit),
        FormatNominalActualStatistics("NominalActualUnsignedStatistics", result.Unsigned, input.Unit),
        InspectionContractText.FormatInspectionStep(NominalActualComparisonContract.CreateInspectionStep(input)),
        InspectionContractText.FormatToolResult(toolResult, includePrefix: true),
        $"ViewerRunnerComparison|{viewerRunnerState}|contract={(viewerRunnerState == "NotCompared" ? InspectionContractText.Missing : "provided")}",
        InspectionContractText.MetricsMarker
    };
        if (result.AlignmentEvidence is { } alignment)
        {
            lines.Insert(7,
                $"NominalActualAlignmentEvidence|semantics={alignment.Semantics}|modelId={alignment.ModelArtifactId}|modelSha256={alignment.ModelContentSha256}|sceneId={alignment.SceneArtifactId}|sceneSha256={alignment.SceneContentSha256}|executionSha256={alignment.ExecutionContentSha256}|poseSha256={alignment.PoseResultContentSha256}|assessmentSha256={alignment.AssessmentContentSha256}|policySha256={alignment.PolicyContentSha256}|coverageSemantics={alignment.CoverageSemantics}|coverage={FormatPreciseNumber(alignment.CoverageRatio)}|minimumCoverage={FormatPreciseNumber(alignment.MinimumCoverageRatio)}|inlierRmse={FormatPreciseNumber(alignment.InlierRmse)}|maximumInlierRmse={FormatPreciseNumber(alignment.MaximumInlierRmse)}|unit={alignment.Unit}|sourceFrame={alignment.SourceFrameId}|targetFrame={alignment.TargetFrameId}");
        }
        lines.AddRange(toolResult.Metrics.Select(metric => InspectionContractText.FormatMetric(metric)));
        lines.Add(InspectionContractText.OverlaysMarker);
        lines.AddRange(toolResult.Overlays.Select(overlay => InspectionContractText.FormatOverlay(overlay)));

        Directory.CreateDirectory(GetReportDirectory(reportPath));
        File.WriteAllLines(reportPath, lines);
    }

    static void CompareNominalActualUiContract(
        string path,
        NominalActualComparisonResult result)
    {
        var lines = File.ReadAllLines(path);
        var input = result.Input;
        var inputFields = ReadContractFields(lines, "NominalActualInput");
        RequireContractValue(inputFields, "configured", "True", "input configured");
        RequireContractValue(inputFields, "step", input.StepId, "step ID");
        RequireContractValue(inputFields, "direction", NominalActualComparisonInput.Direction, "direction");
        RequireContractValue(inputFields, "unit", input.Unit, "unit");
        RequireContractValue(inputFields, "frame", input.FrameId, "frame");
        RequireContractValue(inputFields, "alignment", input.AlignmentId, "alignment");
        RequireContractValue(inputFields, "actualId", input.ActualSource.Id, "actual ID");
        RequireContractValue(inputFields, "actualSha256", input.ActualSource.Sha256, "actual SHA-256");
        RequireContractValue(inputFields, "nominalId", input.NominalSource.Id, "nominal ID");
        RequireContractValue(inputFields, "nominalSha256", input.NominalSource.Sha256, "nominal SHA-256");
        RequireContractValue(inputFields, "queryId", input.QuerySource.Id, "query ID");
        RequireContractValue(inputFields, "querySha256", input.QuerySource.Sha256, "query SHA-256");
        RequireContractValue(inputFields, "sourceFingerprint", input.SourceFingerprint, "source fingerprint");

        var viewModelFields = ReadContractFields(lines, "NominalActualViewModel");
        RequireContractValue(viewModelFields, "state", "Published", "ViewModel state");
        RequireContractValue(
            viewModelFields,
            "publishedFingerprint",
            input.ExecutionFingerprint,
            "published Preview fingerprint");

        var resultFields = ReadContractFields(lines, "NominalActualResult");
        RequireContractValue(resultFields, "available", "True", "result available");
        RequireContractValue(resultFields, "status", result.Status.ToString(), "status");
        RequireContractValue(resultFields, "executionFingerprint", input.ExecutionFingerprint, "execution fingerprint");
        RequireContractLong(resultFields, "points", result.ComparedPointCount);
        RequireContractLong(resultFields, "below", result.BelowLowerToleranceCount);
        RequireContractLong(resultFields, "within", result.WithinToleranceCount);
        RequireContractLong(resultFields, "above", result.AboveUpperToleranceCount);
        RequireContractLong(resultFields, "directSign", result.DirectSignResolvedCount);
        RequireContractLong(resultFields, "robustRecovered", result.RobustSignRecoveredCount);
        RequireContractValue(resultFields, "fullQuery", "True", "full-query sampling");

        CompareNominalActualStatistics(
            ReadContractFields(lines, "NominalActualSignedStatistics"),
            result.Signed,
            input.Unit,
            "signed");
        CompareNominalActualStatistics(
            ReadContractFields(lines, "NominalActualUnsignedStatistics"),
            result.Unsigned,
            input.Unit,
            "unsigned");

        var resultEntityFields = ReadContractFields(
            lines,
            NominalActualComparisonContract.ResultEntityId);
        RequireContractValue(resultEntityFields, "source", input.ActualSource.Id, "published result source");
        RequireContractValue(resultEntityFields, "status", result.Status.ToString(), "published result status");

        var resultLayerFields = ReadContractFields(
            lines,
            NominalActualComparisonContract.ResultLayerId);
        RequireContractValue(resultLayerFields, "visible", "True", "published result layer visibility");
        RequireContractValue(
            resultLayerFields,
            "entities",
            NominalActualComparisonContract.ResultEntityId,
            "published result layer entity");
    }

    static Dictionary<string, string> ReadContractFields(
        IReadOnlyList<string> lines,
        string prefix)
    {
        var line = lines.FirstOrDefault(item =>
            item.StartsWith(prefix + "|", StringComparison.Ordinal));
        if (line is null)
        {
            throw new InvalidDataException($"UI contract has no {prefix} line.");
        }

        return line.Split('|')
            .Skip(1)
            .Select(part => part.Split('=', 2))
            .Where(parts => parts.Length == 2)
            .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);
    }

    static void RequireContractValue(
        IReadOnlyDictionary<string, string> fields,
        string name,
        string expected,
        string label)
    {
        if (!fields.TryGetValue(name, out var actual)
            || !actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                $"Nominal/actual {label} mismatch. UI={actual ?? "(missing)"}, runner={expected}.");
        }
    }

    static void RequireContractLong(
        IReadOnlyDictionary<string, string> fields,
        string name,
        long expected)
    {
        if (!fields.TryGetValue(name, out var text)
            || !long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var actual)
            || actual != expected)
        {
            throw new InvalidDataException(
                $"Nominal/actual {name} mismatch. UI={text ?? "(missing)"}, runner={expected}.");
        }
    }

    static void CompareNominalActualStatistics(
        IReadOnlyDictionary<string, string> fields,
        NominalActualDeviationStatistics expected,
        string unit,
        string label)
    {
        RequireContractLong(fields, "count", expected.Count);
        RequireContractDouble(fields, "min", expected.Minimum, label);
        RequireContractDouble(fields, "max", expected.Maximum, label);
        RequireContractDouble(fields, "mean", expected.Mean, label);
        RequireContractDouble(fields, "stdPopulation", expected.StandardDeviationPopulation, label);
        RequireContractDouble(fields, "rms", expected.RootMeanSquare, label);
        RequireContractValue(fields, "unit", unit, $"{label} unit");
    }

    static void RequireContractDouble(
        IReadOnlyDictionary<string, string> fields,
        string name,
        double expected,
        string label)
    {
        if (!fields.TryGetValue(name, out var text)
            || !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var actual)
            || !double.IsFinite(actual)
            || !double.IsFinite(expected)
            || Math.Abs(actual - expected) > 1e-12)
        {
            throw new InvalidDataException(
                $"Nominal/actual {label} {name} mismatch. UI={text ?? "(missing)"}, runner={FormatPreciseNumber(expected)}.");
        }
    }

    static string FormatNominalActualStatistics(
        string label,
        NominalActualDeviationStatistics statistics,
        string unit) =>
        $"{label}|count={statistics.Count}|min={FormatPreciseNumber(statistics.Minimum)}|max={FormatPreciseNumber(statistics.Maximum)}|mean={FormatPreciseNumber(statistics.Mean)}|stdPopulation={FormatPreciseNumber(statistics.StandardDeviationPopulation)}|rms={FormatPreciseNumber(statistics.RootMeanSquare)}|unit={unit}";

    static string FormatPreciseNumber(double value) =>
        value.ToString("G17", CultureInfo.InvariantCulture);

    static void CompareUiContract(string path, ToolResult result, params string[] metricNames)
    {
        var lines = File.ReadAllLines(path);
        var toolResultLine = lines.FirstOrDefault(line => line.StartsWith($"{result.ToolName}|", StringComparison.Ordinal));
        if (toolResultLine is null)
        {
            throw new InvalidDataException($"UI contract has no {result.ToolName} result: {path}");
        }

        var parts = toolResultLine.Split('|');
        if (parts.Length < 2 || !parts[1].Equals(result.Status.ToString(), StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException($"UI status mismatch. UI={parts.ElementAtOrDefault(1) ?? "(missing)"}, runner={result.Status}.");
        }

        var metrics = metricNames.Length == 0
            ? [result.Metrics.First()]
            : metricNames.Select(name => result.Metrics.Single(metric => metric.Name == name)).ToArray();
        foreach (var runnerMetric in metrics)
        {
            var uiMetricLine = lines.FirstOrDefault(line => line.StartsWith($"{runnerMetric.Name}|", StringComparison.Ordinal));
            if (uiMetricLine is null)
            {
                throw new InvalidDataException($"UI contract has no {runnerMetric.Name} metric: {path}");
            }

            var uiMetric = ParseMetricValue(uiMetricLine);
            if (!double.IsFinite(uiMetric)
                || !double.IsFinite(runnerMetric.Value)
                || Math.Abs(uiMetric - runnerMetric.Value) > 0.001)
            {
                throw new InvalidDataException($"{runnerMetric.Name} mismatch. UI={uiMetric:F3}, runner={runnerMetric.Value:F3}.");
            }

            if (runnerMetric.Status is { } metricStatus)
            {
                var uiStatus = ParseMetricStatus(uiMetricLine);
                if (!uiStatus.Equals(metricStatus.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"{runnerMetric.Name} status mismatch. UI={uiStatus}, runner={metricStatus}.");
                }
            }
        }
    }

    static double ParseMetricValue(string line)
    {
        foreach (var part in line.Split('|'))
        {
            if (part.StartsWith("value=", StringComparison.Ordinal))
            {
                return double.Parse(part["value=".Length..], CultureInfo.InvariantCulture);
            }
        }

        throw new InvalidDataException($"Metric line has no value field: {line}");
    }

    static string ParseMetricStatus(string line)
    {
        foreach (var part in line.Split('|'))
        {
            if (part.StartsWith("status=", StringComparison.Ordinal))
            {
                return part["status=".Length..];
            }
        }

        throw new InvalidDataException($"Metric line has no status field: {line}");
    }

    public sealed record RoiStepReport(
        int LeftCount,
        int RightCount,
        double LeftRawMean,
        double RightRawMean,
        double RawHeightDelta,
        double ModelHeightDelta);
}
