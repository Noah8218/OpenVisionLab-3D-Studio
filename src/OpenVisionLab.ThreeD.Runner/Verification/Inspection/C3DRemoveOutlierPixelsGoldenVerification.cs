using System.Text;
using System.Globalization;
using System.Security.Cryptography;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class C3DRemoveOutlierPixelsGoldenVerification
{
    public static int Run(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        var directory =
            Path.GetDirectoryName(fullReportPath) ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);

        var fixture = CreateFixture();
        var sourceValuesBefore = fixture.Values.ToArray();
        var fixturePath = Path.Combine(directory, "known-outlier-fixture.c3d");
        fixture.SaveC3D(fixturePath);
        var sourceBytesBefore = File.ReadAllBytes(fixturePath);
        var sourceSha256Before = Convert.ToHexString(SHA256.HashData(sourceBytesBefore));
        var direct = Evaluate(fixture);
        var repeated = Evaluate(fixture);
        var cases = new List<(string Name, bool Passed, string Evidence)>
        {
            Check(
                "known-outlier-count",
                direct.OutlierMask?.OutlierCellCount == 3,
                $"removed={direct.OutlierMask?.OutlierCellCount}"),
            Check(
                "coordinate-true-mask",
                IsOutlier(direct, 3, 3)
                && IsOutlier(direct, 8, 6)
                && IsOutlier(direct, 0, 4)
                && !IsOutlier(direct, 5, 5),
                $"mask={direct.OutlierMask?.Sha256}"),
            Check(
                "before-after-counts",
                direct.Output?.ValidCount == fixture.ValidCount - 3
                && direct.Output?.MissingCount == fixture.MissingCount + 3,
                $"beforeValid={fixture.ValidCount};beforeMissing={fixture.MissingCount};afterValid={direct.Output?.ValidCount};afterMissing={direct.Output?.MissingCount}"),
            Check(
                "source-immutable",
                fixture.ContentSha256 == sourceSha256Before
                && fixture.ContentSha256 == direct.Output?.RootSourceSha256
                && fixture.ValidCount == 119
                && fixture.MissingCount == 1
                && fixture.Values.Span.SequenceEqual(sourceValuesBefore),
                $"source={fixture.ContentSha256};root={direct.Output?.RootSourceSha256};valuesUnchanged={fixture.Values.Span.SequenceEqual(sourceValuesBefore)}"),
            Check(
                "deterministic-output-and-mask",
                direct.Output?.ContentSha256 == repeated.Output?.ContentSha256
                && direct.OutlierMask?.Sha256 == repeated.OutlierMask?.Sha256,
                $"output={direct.Output?.ContentSha256};mask={direct.OutlierMask?.Sha256}"),
            VerifyStrictThreshold(),
            VerifyInsufficientNeighbors(),
            VerifyInvalidThreshold()
        };

        var recipe = CreateRecipe(fixture, Path.GetFileName(fixturePath));
        var recipePath = Path.Combine(
            directory,
            "known-outlier-fixture.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, recipe);
        var adapter = ToolRecipeRemoveOutlierPixelsExecution.Execute(
            ToolRecipeDocumentStore.Load(recipePath),
            "step.remove-outliers.01",
            directory);
        var outputPath = Path.Combine(directory, "remove-outliers-output.c3d");
        adapter.Output?.SaveC3D(outputPath);
        var saved = File.Exists(outputPath)
            ? C3DHeightFieldSnapshot.LoadIdentified(
                outputPath,
                "saved.remove-outliers",
                fixture.Unit,
                fixture.FrameId)
            : null;
        var sourceBytesAfter = File.ReadAllBytes(fixturePath);
        var sourceSha256After = Convert.ToHexString(SHA256.HashData(sourceBytesAfter));
        var sourceFileUnchanged = sourceBytesBefore.LongLength == sourceBytesAfter.LongLength
            && string.Equals(sourceSha256Before, sourceSha256After, StringComparison.Ordinal)
            && sourceBytesBefore.SequenceEqual(sourceBytesAfter);
        var preprocessing = VerifyPreprocessingImpact(directory);
        cases.Add(
            Check(
                "recipe-adapter-parity-and-source-file-immutability",
                adapter.Result.Status == ResultStatus.Pass
                && adapter.Output is { } adapterOutput
                && adapterOutput.ContentSha256 == direct.Output?.ContentSha256
                && adapter.OutlierMask?.Sha256 == direct.OutlierMask?.Sha256
                && adapterOutput.RootSourceSha256 == sourceSha256Before
                && adapterOutput.ContentSha256.Length == 64
                && adapterOutput.IsDerived
                && !string.Equals(adapterOutput.EntityId, fixture.EntityId, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(Path.GetFullPath(outputPath), Path.GetFullPath(fixturePath), StringComparison.OrdinalIgnoreCase)
                && saved?.ContentSha256 == adapterOutput.ContentSha256
                && sourceFileUnchanged && preprocessing.Passed,
                $"status={adapter.Result.Status};sourceBefore={sourceSha256Before};sourceAfter={sourceSha256After};bytesBefore={sourceBytesBefore.LongLength};bytesAfter={sourceBytesAfter.LongLength};output={adapter.Output?.ContentSha256};outputEntity={adapter.Output?.EntityId};outputPath={outputPath};isDerived={adapter.Output?.IsDerived};root={adapter.Output?.RootSourceSha256};mask={adapter.OutlierMask?.Sha256};preprocessingImpact={preprocessing.Passed}"));

        cases.Add(VerifyRunnerReportAtomicity(directory, recipePath));

        var connectedRecipe = CreateConnectedRecipe(fixture, Path.GetFileName(fixturePath));
        var connectedCanExecute = ToolRecipeOrderedGraphExecution.CanExecute(
            connectedRecipe,
            out var connectedCapabilityMessage);
        var connectedRecipePath = Path.Combine(
            directory,
            "known-outlier-connected-region.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(connectedRecipePath, connectedRecipe);
        var connected = adapter.Output is { } filteredOutput
            && adapter.OutlierMask is { } filteredMask
            ? ToolRecipeConnectedRegionExecution.Execute(
                connectedRecipe,
                "step.connected-region.01",
                filteredOutput,
                filteredMask)
            : new C3DConnectedRegionEvaluation(
                new ToolResult(
                    "Connected Region",
                    ResultStatus.Error,
                    "Remove Outlier Pixels did not produce the required typed upstream artifacts.",
                    TimeSpan.Zero,
                    [],
                    []),
                null);
        var ordered = ToolRecipeOrderedGraphExecution.Execute(
            ToolRecipeDocumentStore.Load(connectedRecipePath),
            fixturePath);
        var orderedRepeated = ToolRecipeOrderedGraphExecution.Execute(
            ToolRecipeDocumentStore.Load(connectedRecipePath),
            fixturePath);
        var projection = ordered.Status is not ResultStatus.Error
            ? ToolRecipeOrderedGraphRunRecordProjection.Create(connectedRecipe, ordered)
            : Array.Empty<InspectionRunStepResult>();
        var connectedArtifactPath = Path.Combine(
            directory,
            "known-outlier-connected-region.artifact.json");
        if (connected.Output is { } connectedArtifact)
        {
            C3DConnectedRegionArtifactStore.Save(connectedArtifactPath, connectedArtifact);
        }
        var restoredConnectedArtifact = File.Exists(connectedArtifactPath)
            ? C3DConnectedRegionArtifactStore.Load(connectedArtifactPath)
            : null;
        cases.Add(
            Check(
                "connected-region-ordered-route-and-sidecar",
                connectedCanExecute
                && connected.Result.Status == ResultStatus.Pass
                && connected.Output is { } connectedOutput
                && ordered.Status == ResultStatus.Pass
                && ordered.Steps.Count == 2
                && ordered.Steps[0].Result.Status == ResultStatus.Pass
                && ordered.Steps[0].OutputContentSha256 == direct.Output?.ContentSha256
                && ordered.Steps[1].Result.Status == ResultStatus.Pass
                && ordered.Steps[1].OutputContentSha256 == connectedOutput.ContentSha256
                && orderedRepeated.Status == ResultStatus.Pass
                && orderedRepeated.Steps[1].OutputContentSha256 == ordered.Steps[1].OutputContentSha256
                && projection.Count == 2
                && projection[1].OutputContentSha256 == connectedOutput.ContentSha256
                && restoredConnectedArtifact?.ContentSha256 == connectedOutput.ContentSha256
                && restoredConnectedArtifact?.MaskContentSha256 == direct.OutlierMask?.Sha256
                && sourceFileUnchanged,
                $"canExecute={connectedCanExecute};capability={connectedCapabilityMessage};connectedStatus={connected.Result.Status};connected={connected.Output?.ContentSha256};ordered={ordered.Status};steps={ordered.Steps.Count};orderedOutput={ordered.Steps.LastOrDefault()?.OutputContentSha256};repeatedOutput={orderedRepeated.Steps.LastOrDefault()?.OutputContentSha256};projection={projection.Count};restored={restoredConnectedArtifact?.ContentSha256};mask={restoredConnectedArtifact?.MaskContentSha256};sourceUnchanged={sourceFileUnchanged}"));

        var passed = cases.Count(item => item.Passed);
        var lines = new List<string>
        {
            $"C3DRemoveOutlierPixelsGoldenVerification|{(passed == cases.Count ? "PASS" : "FAIL")}|cases={cases.Count}|passed={passed}|failed={cases.Count - passed}",
            "Contract|rule=LocalMedianAbsoluteDeviation|comparison=strict-greater-than|center=excluded|missing=PreserveMask|boundary=AvailableNeighbors|outlier=SetMissing|sourceMutation=false",
            $"Fixture|path={fixturePath}|recipe={recipePath}|width={fixture.Width}|height={fixture.Height}|valid={fixture.ValidCount}|missing={fixture.MissingCount}",
            $"SourceIdentity|path={fixturePath}|beforeBytes={sourceBytesBefore.LongLength}|afterBytes={sourceBytesAfter.LongLength}|beforeSha256={sourceSha256Before}|afterSha256={sourceSha256After}|unchanged={sourceFileUnchanged}",
            $"Expected|removed=3|outputValid={fixture.ValidCount - 3}|outputMissing={fixture.MissingCount + 3}",
            $"Output|path={outputPath}|entity={direct.Output?.EntityId}|isDerived={direct.Output?.IsDerived}|sha256={direct.Output?.ContentSha256}|rootSourceSha256={direct.Output?.RootSourceSha256}",
            $"Mask|sha256={direct.OutlierMask?.Sha256}|count={direct.OutlierMask?.OutlierCellCount}|encoding={C3DOutlierCellMap.Encoding}"
        };
        lines.AddRange(
            cases.Select(
                item =>
                    $"{item.Name}|{(item.Passed ? "PASS" : "FAIL")}|{item.Evidence}"));
        lines.AddRange(preprocessing.Lines);
        File.WriteAllLines(fullReportPath, lines);
        Console.WriteLine(
            $"Remove Outlier Pixels golden verification: {(passed == cases.Count ? "PASS" : "FAIL")} ({passed}/{cases.Count})");
        return passed == cases.Count ? 0 : 1;
    }

    private static (bool Passed, IReadOnlyList<string> Lines) VerifyPreprocessingImpact(string reportDirectory)
    {
        const int width = 17, height = 17, missingRow = 2, missingColumn = 2;
        const double background = 100d, amplitude = 40d, pvLimit = 20d;
        var directory = Path.Combine(reportDirectory, "preprocessing-impact");
        Directory.CreateDirectory(directory);
        var lines = new List<string>
        {
            "PreprocessingContract|fixture=synthetic|unit=raw-height|medianKernel=3|outlierWindow=3|outlierMinimumNeighbors=3|outlierDeviationStrictlyGreaterThan=20|outlierPolicy=SetMissing|warpagePvLimit=20|warpageRmsLimit=1000|originalMissing=row2,column2"
        };
        var scenarios = new[] { (Name: "clean", Size: 0, Offset: 0d), (Name: "noise-spike-1", Size: 1, Offset: amplitude) }
            .Concat(new[] { 1, 2, 3, 5 }.SelectMany(size => new[] { ($"bump-{size}", size, amplitude), ($"dent-{size}", size, -amplitude) }));
        var allPassed = true;
        string? spikeIdentity = null;
        foreach (var (name, size, offset) in scenarios)
        {
            var values = Enumerable.Repeat(background, width * height).ToArray();
            values[missingRow * width + missingColumn] = double.NaN;
            var first = (width - size) / 2;
            var feature = new List<int>();
            for (var row = first; row < first + size; row++)
            for (var column = first; column < first + size; column++)
            {
                var index = row * width + column;
                values[index] = background + offset;
                feature.Add(index);
            }

            var scenarioDirectory = Path.Combine(directory, name);
            Directory.CreateDirectory(scenarioDirectory);
            var sourcePath = Path.Combine(scenarioDirectory, "raw.c3d");
            var source = C3DHeightFieldSnapshot.CreateForVerification("source.preprocessing-impact", width, height, values);
            source.SaveC3D(sourcePath);
            var sourceBytesBefore = File.ReadAllBytes(sourcePath);
            var outlierRecipe = CreateRecipe(source, sourcePath);
            var medianStep = new ToolRecipeStep("step.median-impact", "filter", "Median Filter", 1,
                [source.EntityId], "derived.median-impact",
                [new("Method", "Median"), new("KernelSize", "3"), new("MissingValuePolicy", "PreserveMask"), new("BoundaryPolicy", "AvailableNeighbors")]);
            var preparation = outlierRecipe with { Steps = [medianStep, outlierRecipe.Steps[0]] };
            var prepared = ToolRecipeOrderedGraphExecution.Execute(preparation, sourcePath);
            if (prepared.Status != ResultStatus.Pass || prepared.Steps.Count != 2
                || prepared.Steps[0].RuntimeOutput is not C3DHeightFieldSnapshot taughtMedian
                || prepared.Steps[1].RuntimeOutput is not C3DHeightFieldSnapshot taughtOutlier)
            {
                lines.Add($"PreprocessingImpact|{name}|FAIL|could not author exact derived bindings: {prepared.Message}");
                allPassed = false;
                continue;
            }

            var rectangle = new ToolRecipeGridRectangle(0, 0, height, width);
            var rawSelection = new ToolRecipeSelection("selection.raw-impact", "Raw Warpage ROI", ToolRecipeSelectionKinds.GridRectangle,
                source.EntityId, source.FrameId, ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath), rectangle, null, null);
            var medianSelection = rawSelection with
            {
                Id = "selection.median-impact", Name = "Median Warpage ROI",
                SourceBinding = ToolRecipeSelectionSourceBindingVerifier.FromHeightField(taughtMedian)
            };
            var outlierSelection = rawSelection with
            {
                Id = "selection.outlier-impact", Name = "Outlier Warpage ROI",
                SourceBinding = ToolRecipeSelectionSourceBindingVerifier.FromHeightField(taughtOutlier)
            };
            var rawWarpage = Warpage("raw", source.EntityId, rawSelection.Id);
            var recipe = preparation with
            {
                Name = "Synthetic preprocessing impact at one Warpage limit",
                Steps = [.. preparation.Steps, rawWarpage, Warpage("median", taughtMedian.EntityId, medianSelection.Id),
                    Warpage("outlier", taughtOutlier.EntityId, outlierSelection.Id)],
                Selections = [rawSelection, medianSelection, outlierSelection]
            };
            var recipePath = Path.Combine(scenarioDirectory, "warpage-comparison.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(recipePath, recipe);
            var measured = ToolRecipeOrderedGraphExecution.Execute(ToolRecipeDocumentStore.Load(recipePath), sourcePath);
            var standaloneRaw = ToolRecipeOrderedGraphExecution.Execute(recipe with { Steps = [rawWarpage], Selections = [rawSelection] }, sourcePath);
            if (measured.Steps.Count != 5 || standaloneRaw.Steps.Count != 1
                || measured.Steps[0].RuntimeOutput is not C3DHeightFieldSnapshot median
                || measured.Steps[1].RuntimeOutput is not C3DHeightFieldSnapshot outlier
                || measured.Steps[1].OutlierMask is not { } mask
                || measured.Steps[2].RuntimeOutput is not ToolRecipeHeightMeasurementOutput rawResult
                || measured.Steps[3].RuntimeOutput is not ToolRecipeHeightMeasurementOutput medianResult
                || measured.Steps[4].RuntimeOutput is not ToolRecipeHeightMeasurementOutput outlierResult)
            {
                lines.Add($"PreprocessingImpact|{name}|FAIL|ordered replay status={measured.Status};steps={measured.Steps.Count};message={measured.Message}");
                allPassed = false;
                continue;
            }

            median.SaveC3D(Path.Combine(scenarioDirectory, "median.c3d"));
            outlier.SaveC3D(Path.Combine(scenarioDirectory, "outlier.c3d"));
            var rawPv = PeakToValley(rawResult);
            var medianPv = PeakToValley(medianResult);
            var outlierPv = PeakToValley(outlierResult);
            var medianRetained = feature.Count(index => median.Values.Span[index] == values[index]);
            var outlierRetained = feature.Count(index => outlier.Values.Span[index] == values[index]);
            var exclusions = Enumerable.Range(0, values.Length).Where(IsExcluded).ToArray();
            var sourceUnchanged = sourceBytesBefore.SequenceEqual(File.ReadAllBytes(sourcePath))
                && source.ContentSha256 == Convert.ToHexString(SHA256.HashData(sourceBytesBefore))
                && measured.SourceContentSha256 == source.ContentSha256
                && measured.ReboundDocument.Source.Id == source.EntityId && measured.ReboundDocument.Source.Path == sourcePath
                && median.IsDerived && outlier.IsDerived && median.RootSourceSha256 == source.ContentSha256
                && outlier.RootSourceSha256 == source.ContentSha256
                && rawResult.InputEntityId == source.EntityId && medianResult.InputEntityId == median.EntityId
                && outlierResult.InputEntityId == outlier.EntityId
                && standaloneRaw.Steps[0].OutputContentSha256 == rawResult.ContentSha256
                && standaloneRaw.Steps[0].Result.Metrics.SequenceEqual(rawResult.Result.Metrics);
            var correctMissing = median.MissingCount == source.MissingCount && source.MissingCount == 1
                && outlier.MissingCount == source.MissingCount + mask.OutlierCellCount
                && exclusions.Length == mask.OutlierCellCount && exclusions.All(feature.Contains)
                && Enumerable.Range(0, values.Length).All(index =>
                    double.IsNaN(median.Values.Span[index]) == double.IsNaN(values[index])
                    && double.IsNaN(outlier.Values.Span[index]) == (double.IsNaN(values[index]) || IsExcluded(index)));
            var expectsSuppression = size is 1 or 2;
            var rawStatus = size == 0 ? ResultStatus.Pass : ResultStatus.Fail;
            var derivedStatus = size <= 2 ? ResultStatus.Pass : ResultStatus.Fail;
            var correctDecision = rawResult.Result.Status == rawStatus && medianResult.Result.Status == derivedStatus
                && outlierResult.Result.Status == derivedStatus
                && (size == 0 ? Math.Abs(rawPv) < 1e-8 : rawPv > pvLimit)
                && (size <= 2 ? Math.Abs(medianPv) < 1e-8 && Math.Abs(outlierPv) < 1e-8 : medianPv > pvLimit && outlierPv > pvLimit)
                && (expectsSuppression ? medianRetained == 0 && outlierRetained == 0 && exclusions.Length == feature.Count
                    : size == 0 || medianRetained > 0 && outlierRetained > 0);
            var identity = $"{source.ContentSha256}/{median.ContentSha256}/{outlier.ContentSha256}/{mask.Sha256}";
            if (name == "noise-spike-1") spikeIdentity = identity;
            var identicalSite = name != "bump-1" || identity == spikeIdentity;
            var passed = sourceUnchanged && correctMissing && correctDecision && identicalSite;
            allPassed &= passed;
            lines.Add(FormattableString.Invariant(
                $"PreprocessingImpact|{name}|{(passed ? "PASS" : "FAIL")}|width={size}|height={size}|offset={offset:R}|rawPv={rawPv:R}|rawStatus={rawResult.Result.Status}|medianPv={medianPv:R}|medianStatus={medianResult.Result.Status}|medianRetained={medianRetained}/{feature.Count}|outlierPv={outlierPv:R}|outlierStatus={outlierResult.Result.Status}|outlierRetained={outlierRetained}/{feature.Count}|excludedRowColumn={string.Join(';', exclusions.Select(index => $"{index / width},{index % width}"))}|originalMissing={source.MissingCount}|medianMissing={median.MissingCount}|outlierMissing={outlier.MissingCount}|maskCount={mask.OutlierCellCount}|sourceUnchanged={sourceUnchanged}|missingPreserved={correctMissing}|identicalSite={identicalSite}|rawSha256={source.ContentSha256}|medianSha256={median.ContentSha256}|outlierSha256={outlier.ContentSha256}|maskSha256={mask.Sha256}"));

            bool IsExcluded(int index) => mask.TryIsOutlier(index % width, index / width, out var isOutlier) && isOutlier;
        }

        return (allPassed, lines);

        static ToolRecipeStep Warpage(string branch, string input, string selection) => new(
            $"step.warpage-{branch}", "warpage", $"Warpage ({branch})", 1, [input, selection], $"result.warpage-{branch}",
            [new("MaximumPeakToValley", pvLimit.ToString(CultureInfo.InvariantCulture)), new("MaximumRms", "1000"), new("MinimumValidSampleCount", "3")]);

        static double PeakToValley(ToolRecipeHeightMeasurementOutput output) =>
            output.Result.Metrics.Single(metric => metric.Name == "PeakToValley").Value;
    }

    private static C3DHeightFieldSnapshot CreateFixture()
    {
        const int width = 12;
        const int height = 10;
        var values = new double[width * height];
        for (var row = 0; row < height; row++)
        {
            for (var column = 0; column < width; column++)
            {
                values[row * width + column] = 100d + row * 0.5d + column * 0.2d;
            }
        }

        values[3 * width + 3] += 50d;
        values[6 * width + 8] -= 60d;
        values[4 * width] += 45d;
        values[5 * width + 5] = double.NaN;
        return C3DHeightFieldSnapshot.CreateForVerification(
            "source.known-outliers",
            width,
            height,
            values);
    }

    private static C3DRemoveOutlierPixelsEvaluation Evaluate(
        C3DHeightFieldSnapshot source) =>
        C3DRemoveOutlierPixelsRule.Evaluate(
            new C3DRemoveOutlierPixelsInput(
                "step.remove-outliers.01",
                source,
                "derived.outlier-removed.01",
                3,
                20d,
                3));

    private static bool IsOutlier(
        C3DRemoveOutlierPixelsEvaluation evaluation,
        int column,
        int row) =>
        evaluation.OutlierMask?.TryIsOutlier(column, row, out var outlier) == true
        && outlier;

    private static (string Name, bool Passed, string Evidence)
        VerifyStrictThreshold()
    {
        var values = Enumerable.Repeat(100d, 9).ToArray();
        values[4] = 120d;
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.strict-threshold",
            3,
            3,
            values);
        var evaluation = C3DRemoveOutlierPixelsRule.Evaluate(
            new C3DRemoveOutlierPixelsInput(
                "step.strict",
                source,
                "derived.strict",
                3,
                20d,
                3));
        return Check(
            "strict-threshold-retained",
            evaluation.OutlierMask?.OutlierCellCount == 0,
            $"removed={evaluation.OutlierMask?.OutlierCellCount}");
    }

    private static (string Name, bool Passed, string Evidence)
        VerifyInsufficientNeighbors()
    {
        var values = new[]
        {
            100d, double.NaN, double.NaN,
            double.NaN, 200d, double.NaN,
            double.NaN, double.NaN, 100d
        };
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.insufficient",
            3,
            3,
            values);
        var evaluation = C3DRemoveOutlierPixelsRule.Evaluate(
            new C3DRemoveOutlierPixelsInput(
                "step.insufficient",
                source,
                "derived.insufficient",
                3,
                20d,
                3));
        return Check(
            "insufficient-neighbors-retained",
            evaluation.OutlierMask?.OutlierCellCount == 0,
            $"removed={evaluation.OutlierMask?.OutlierCellCount}");
    }

    private static (string Name, bool Passed, string Evidence)
        VerifyInvalidThreshold()
    {
        var source = C3DHeightFieldSnapshot.CreateForVerification(
            "source.invalid-threshold",
            3,
            3,
            Enumerable.Repeat(100d, 9).ToArray());
        var evaluation = C3DRemoveOutlierPixelsRule.Evaluate(
            new C3DRemoveOutlierPixelsInput(
                "step.invalid",
                source,
                "derived.invalid",
                3,
                0d,
                3));
        return Check(
            "invalid-threshold-fails-closed",
            evaluation.Result.Status == ResultStatus.Error
            && evaluation.Output is null
            && evaluation.OutlierMask is null,
            $"status={evaluation.Result.Status};message={evaluation.Result.Message}");
    }

    private static (string Name, bool Passed, string Evidence) VerifyRunnerReportAtomicity(string directory, string recipePath)
    {
        var runnerOutputPath = Path.Combine(directory, "runner-remove-outliers-output.c3d");
        var runnerReportPath = Path.Combine(directory, "runner-remove-outliers-report.json");
        var firstExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(recipePath, "step.remove-outliers.01", runnerOutputPath, runnerReportPath);
        var firstBytes = File.ReadAllBytes(runnerReportPath);
        var firstOutputBytes = File.ReadAllBytes(runnerOutputPath);
        File.WriteAllText(runnerReportPath, "pre-existing-output", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var overwriteExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(recipePath, "step.remove-outliers.01", runnerOutputPath, runnerReportPath);
        var overwriteBytes = File.ReadAllBytes(runnerReportPath);
        var overwriteOutputBytes = File.ReadAllBytes(runnerOutputPath);
        var report = File.ReadAllText(runnerReportPath);
        var lockedPath = Path.Combine(directory, "runner-remove-outliers-locked.json");
        var lockedSentinel = Encoding.UTF8.GetBytes("locked-output");
        File.WriteAllBytes(lockedPath, lockedSentinel);
        int lockedExitCode;
        using (var lockedStream = new FileStream(lockedPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lockedExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(recipePath, "step.remove-outliers.01", runnerOutputPath, lockedPath);
        }
        var lockedPreserved = lockedSentinel.SequenceEqual(File.ReadAllBytes(lockedPath));
        var invalidParentMarker = Path.Combine(directory, "runner-remove-outliers-parent-file");
        File.WriteAllText(invalidParentMarker, "parent-marker", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var invalidParentReport = Path.Combine(invalidParentMarker, "report.json");
        var invalidParentExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(recipePath, "step.remove-outliers.01", runnerOutputPath, invalidParentReport);
        var invalidParentPreserved = File.ReadAllText(invalidParentMarker) == "parent-marker";
        var lockedArtifactPath = Path.Combine(directory, "runner-remove-outliers-locked-artifact.c3d");
        var lockedArtifactSentinel = Encoding.UTF8.GetBytes("locked-artifact");
        File.WriteAllBytes(lockedArtifactPath, lockedArtifactSentinel);
        int lockedArtifactExitCode;
        using (var lockedArtifactStream = new FileStream(lockedArtifactPath, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            lockedArtifactExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(
                recipePath,
                "step.remove-outliers.01",
                lockedArtifactPath,
                Path.Combine(directory, "locked-artifact-report.json"));
        }
        var lockedArtifactPreserved = lockedArtifactSentinel.SequenceEqual(File.ReadAllBytes(lockedArtifactPath));
        var invalidArtifactParentMarker = Path.Combine(directory, "runner-remove-outliers-artifact-parent-file");
        File.WriteAllText(invalidArtifactParentMarker, "artifact-parent-marker", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        var invalidArtifactExitCode = ToolRecipeRemoveOutlierPixelsRunnerExecution.Run(
            recipePath,
            "step.remove-outliers.01",
            Path.Combine(invalidArtifactParentMarker, "output.c3d"),
            Path.Combine(directory, "invalid-artifact-report.txt"));
        var invalidArtifactParentPreserved = File.ReadAllText(invalidArtifactParentMarker) == "artifact-parent-marker";
        var temporaryFilesRemain = Directory.GetFiles(directory, "*.tmp.*").Length != 0;
        var passed = firstExitCode == 0
            && overwriteExitCode == 0
            && firstBytes.Length > 0
            && overwriteBytes.Length > 0
            && firstOutputBytes.Length > 0
            && overwriteOutputBytes.Length > 0
            && firstOutputBytes.SequenceEqual(overwriteOutputBytes)
            && report.Contains("\"status\": \"Pass\"", StringComparison.Ordinal)
            && report.Contains("\"outlierMask\"", StringComparison.Ordinal)
            && !report.Contains("pre-existing-output", StringComparison.Ordinal)
            && !HasUtf8Bom(overwriteBytes)
            && lockedExitCode == 5
            && lockedPreserved
            && invalidParentExitCode == 5
            && invalidParentPreserved
            && lockedArtifactExitCode == 5
            && lockedArtifactPreserved
            && invalidArtifactExitCode == 5
            && invalidArtifactParentPreserved
            && !temporaryFilesRemain;
        return ("runner-report-atomicity", passed, $"firstExit={firstExitCode};overwriteExit={overwriteExitCode};lockedExit={lockedExitCode};lockedPreserved={lockedPreserved};invalidParentExit={invalidParentExitCode};invalidParentPreserved={invalidParentPreserved};lockedArtifactExit={lockedArtifactExitCode};lockedArtifactPreserved={lockedArtifactPreserved};invalidArtifactExit={invalidArtifactExitCode};invalidArtifactParentPreserved={invalidArtifactParentPreserved};firstReportBytes={firstBytes.Length};overwriteReportBytes={overwriteBytes.Length};artifactBytes={firstOutputBytes.Length}/{overwriteOutputBytes.Length};artifactStable={firstOutputBytes.SequenceEqual(overwriteOutputBytes)};sentinelPresent={report.Contains("pre-existing-output", StringComparison.Ordinal)};bom={HasUtf8Bom(overwriteBytes)};temporaryFilesRemain={temporaryFilesRemain};report={report.Replace(Environment.NewLine, ";")}");
    }

    private static bool HasUtf8Bom(byte[] bytes) => bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;

    private static ToolRecipeDocument CreateRecipe(
        C3DHeightFieldSnapshot source,
        string sourcePath) =>
        new(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Known Outlier Fixture",
            new ToolRecipeSource(
                Id: source.EntityId,
                Name: "Known Outlier Fixture",
                Format: "C3D",
                Unit: source.Unit,
                FrameId: source.FrameId,
                Path: sourcePath,
                ByteLength: source.ByteLength,
                ContentSha256: source.ContentSha256,
                GridWidth: source.Width,
                GridHeight: source.Height),
            [],
            [
                new ToolRecipeStep(
                    "step.remove-outliers.01",
                    "remove-outlier-pixels",
                    "Remove Outlier Pixels",
                    1,
                    [source.EntityId],
                    "derived.outlier-removed.01",
                    [
                        new("Rule", "LocalMedianAbsoluteDeviation"),
                        new("WindowSize", "3"),
                        new(
                            "MaximumAbsoluteDeviation",
                            20d.ToString("G17", CultureInfo.InvariantCulture)),
                        new("MinimumValidNeighbors", "3"),
                        new("MissingValuePolicy", "PreserveMask"),
                        new("BoundaryPolicy", "AvailableNeighbors"),
                        new("OutlierPolicy", "SetMissing")
                    ])
            ],
            []);

    private static ToolRecipeDocument CreateConnectedRecipe(
        C3DHeightFieldSnapshot source,
        string sourcePath)
    {
        var recipe = CreateRecipe(source, sourcePath);
        return recipe with
        {
            Name = "Known Outlier Connected Region Fixture",
            Steps = recipe.Steps
                .Concat(
                [
                    new ToolRecipeStep(
                        "step.connected-region.01",
                        "connected-region",
                        "Connected Region",
                        1,
                        ["derived.outlier-removed.01"],
                        "derived.connected-regions.01",
                        [
                            new("Connectivity", "Four"),
                            new("OriginX", "0"),
                            new("OriginY", "0"),
                            new("ColumnPitch", "1"),
                            new("RowPitch", "1"),
                            new("AreaUnit", "grid-unit^2")
                        ])
                ])
                .ToArray()
        };
    }

    private static (string Name, bool Passed, string Evidence) Check(
        string name,
        bool passed,
        string evidence) =>
        (name, passed, evidence);
}
