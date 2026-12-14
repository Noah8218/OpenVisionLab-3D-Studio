using System.IO;
using System.Text.Json;
using System.Threading;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class ToolRecipeValidationSetVerification
{
    private static string GetReportDirectory(string reportPath) =>
        Path.GetDirectoryName(Path.GetFullPath(reportPath))!;

    public static bool Verify(string reportPath, out string summary)
        => VerifyWithStageObserver(reportPath, out summary, null);

    internal static bool VerifyWithStageObserver(
        string reportPath, out string summary, Action<string>? stageCompleted)
    {
        var lines = new List<string> { "Validation Set ordered graph verification" };
        var passed = 0;
        var total = 0;
        var artifactRoot = Path.Combine(
            GetReportDirectory(reportPath),
            "validation-set-fixture");

        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition) passed++;
        }

        static string DevelopmentFingerprint(
            ToolRecipeThresholdCandidateReport report) =>
            JsonSerializer.Serialize(new
            {
                report.DevelopmentSampleCount,
                report.Candidates,
                report.Warnings,
                report.EvidenceWarnings
            });

        try
        {
            Directory.CreateDirectory(artifactRoot);
            var taughtPath = Path.Combine(artifactRoot, "taught.C3D");
            var passPath = Path.Combine(artifactRoot, "sample-pass.C3D");
            var failPath = Path.Combine(artifactRoot, "sample-fail.C3D");
            var mismatchPath = Path.Combine(artifactRoot, "sample-grid-mismatch.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.validation", 4, 4,
                [10, 11, 12, 13, 11, 12, 13, 14, 12, 13, 14, 15, 13, 14, 15, 16]).SaveC3D(taughtPath);
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.validation", 4, 4,
                [9, 10, 11, 12, 10, 11, 12, 13, 11, 12, 13, 14, 12, 13, 14, 15]).SaveC3D(passPath);
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.validation", 4, 4,
                [10, 11, 12, 13, 11, 12, 13, 14, 32, 33, 34, 35, 33, 34, 35, 36]).SaveC3D(failPath);
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.validation", 3, 3,
                [10, 11, 12, 11, 12, 13, 12, 13, 14]).SaveC3D(mismatchPath);

            var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(taughtPath);
            var sourceInfo = new FileInfo(taughtPath);
            var source = new ToolRecipeSource(
                "source.validation",
                "Validation taught source",
                "C3D",
                "model",
                "frame.c3d-grid-index",
                taughtPath,
                sourceInfo.Length,
                binding.ContentSha256,
                binding.GridWidth,
                binding.GridHeight);
            var referenceSelection = new ToolRecipeSelection(
                "selection.validation.reference-roi",
                "Validation Reference ROI",
                ToolRecipeSelectionKinds.GridRectangle,
                source.Id,
                source.FrameId,
                binding,
                new ToolRecipeGridRectangle(0, 0, 2, 4),
                null,
                null);
            var measurementSelection = new ToolRecipeSelection(
                "selection.validation.measurement-roi",
                "Validation Measurement ROI",
                ToolRecipeSelectionKinds.GridRectangle,
                source.Id,
                source.FrameId,
                binding,
                new ToolRecipeGridRectangle(2, 0, 2, 4),
                null,
                null);
            var step = new ToolRecipeStep(
                "step.validation.measurement",
                "thickness",
                "Dual-surface Thickness",
                3,
                [source.Id, referenceSelection.Id, measurementSelection.Id],
                "result.validation.measurement",
                [
                    new ToolRecipeParameter("MinimumThickness", "0"),
                    new ToolRecipeParameter("MaximumThickness", "10"),
                    new ToolRecipeParameter("MinimumValidSampleCount", "1")
                ]);
            var document = new ToolRecipeDocument(
                ToolRecipeDocument.CurrentSchemaVersion,
                "Validation Set fixture",
                source,
                [],
                [step],
                [referenceSelection, measurementSelection]);
            var recipePath = Path.Combine(artifactRoot, "validation-set-fixture.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(recipePath, document);

            Check(
                "supported contract is explicit",
                ToolRecipeValidationSetExecution.CanExecute(document, out var capability),
                capability);

            stageCompleted?.Invoke("validation-first-check");
            var originalPath = document.Source.Path;
            var originalHash = document.Source.ContentSha256;
            var result = ToolRecipeValidationSetExecution.Execute(
                document,
                [passPath, failPath, mismatchPath]);
            Check(
                "all selected samples complete",
                result.Samples.Count == 3,
                result.Message);
            Check(
                "passing sample remains Pass",
                result.Samples[0].Status == ResultStatus.Pass,
                $"{result.Samples[0].Status} | {result.Samples[0].Message}");
            Check(
                "out-of-tolerance sample is Fail",
                result.Samples[1].Status == ResultStatus.Fail,
                $"{result.Samples[1].Status} | {result.Samples[1].Steps.Single().Evidence}");
            Check(
                "grid mismatch fails closed",
                result.Samples[2].Status == ResultStatus.Error
                && result.Samples[2].Message.Contains("Grid mismatch", StringComparison.Ordinal),
                $"{result.Samples[2].Status} | {result.Samples[2].Message}");
            Check(
                "failure does not stop later evidence",
                result.Samples[2].Order == 3,
                string.Join(",", result.Samples.Select(sample => $"{sample.Order}:{sample.Status}")));
            Check(
                "aggregate preserves failure and error",
                result.Status == ResultStatus.Error,
                result.Status.ToString());
            Check(
                "authored recipe is not mutated",
                string.Equals(document.Source.Path, originalPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(document.Source.ContentSha256, originalHash, StringComparison.OrdinalIgnoreCase),
                $"{document.Source.Path} | {document.Source.ContentSha256}");

            VerifySourceSuitability(document, passPath, artifactRoot, Check);
            VerifyPinnedValidation(document, passPath, failPath, artifactRoot, Check);
            VerifyRegionEvidenceUsesActualCapturedHash(document, passPath, failPath, artifactRoot, Check);
            VerifyCalibratedReplay(document, passPath, artifactRoot, Check);
            VerifyThicknessReferenceCoverage(document, artifactRoot, Check);

            var malformedPath = Path.Combine(artifactRoot, "sample-truncated.C3D");
            var missingPath = Path.Combine(artifactRoot, $"sample-missing-{Guid.NewGuid():N}.C3D");
            File.WriteAllBytes(malformedPath, [0x43, 0x33, 0x44]);
            var loadFailureResult = ToolRecipeValidationSetExecution.Execute(
                document, [malformedPath, missingPath, passPath]);
            Check(
                "failed-load samples retain controlled Error evidence without a captured source hash",
                loadFailureResult.Samples.Select(sample => sample.Status)
                    .SequenceEqual([ResultStatus.Error, ResultStatus.Error, ResultStatus.Pass])
                && loadFailureResult.Samples.Take(2).All(sample =>
                    sample.SourceContentSha256.Length == 0 && sample.Steps.Count == 0
                    && !string.IsNullOrWhiteSpace(sample.Message))
                && loadFailureResult.Samples[2].SourceContentSha256.Length == 64,
                string.Join(";", loadFailureResult.Samples.Select(sample =>
                    $"{sample.Order}:{sample.Status}:hash={sample.SourceContentSha256.Length}:steps={sample.Steps.Count}:{sample.Message}")));
            using (var loadFailureWorkbench = new ToolWorkbenchViewModel(
                       Path.Combine(artifactRoot, "recent-load-failure-validation.json")))
            {
                if (!loadFailureWorkbench.TryOpenTeachingRecipe(recipePath, out var loadFailureOpenMessage))
                    throw new InvalidDataException(loadFailureOpenMessage);
                loadFailureWorkbench.SetValidationSetSources([malformedPath, missingPath, passPath]);
                loadFailureWorkbench.RunValidationSetAsync().GetAwaiter().GetResult();
                Check(
                    "Workbench projects malformed and missing sample errors without suppressing later valid evidence",
                    loadFailureWorkbench.ValidationSetSamples.Select(sample => sample.Status)
                        .SequenceEqual(["Error", "Error", "Pass"])
                    && loadFailureWorkbench.ValidationSetErrorCount == 2
                    && loadFailureWorkbench.ValidationSetPassCount == 1
                    && loadFailureWorkbench.ValidationSetSamples.Take(2).All(sample =>
                        sample.Steps.Count == 0 && !string.IsNullOrWhiteSpace(sample.Message))
                    && string.IsNullOrEmpty(loadFailureWorkbench.ValidationSetRunNoticeText)
                    && !loadFailureWorkbench.IsValidationSetRunning,
                    $"{loadFailureWorkbench.ValidationSetSummary};rows={string.Join(",", loadFailureWorkbench.ValidationSetSamples.Select(sample => sample.Status))}");
                loadFailureWorkbench.SetValidationSetSources([passPath, failPath]);
                SetRole(loadFailureWorkbench, passPath, ToolRecipeValidationSampleRole.Good);
                SetRole(loadFailureWorkbench, failPath, ToolRecipeValidationSampleRole.Bad);
                Check(
                    "replacing failed-load sources stages pending samples without implicit execution or teaching mutation",
                    loadFailureWorkbench.ValidationSetSamples.Count == 2
                    && loadFailureWorkbench.ValidationSetSamples.All(sample => sample.Status == "Pending")
                    && !loadFailureWorkbench.HasValidationEvidence
                    && !loadFailureWorkbench.HasValidationThresholdCandidates
                    && !loadFailureWorkbench.IsValidationSetRunning
                    && !loadFailureWorkbench.IsSelectedStepPreviewRunning
                    && !loadFailureWorkbench.IsDirty
                    && loadFailureWorkbench.Source.Path == originalPath,
                    $"rows={string.Join(",", loadFailureWorkbench.ValidationSetSamples.Select(sample => sample.Status))};dirty={loadFailureWorkbench.IsDirty};source={loadFailureWorkbench.Source.Path}");
                loadFailureWorkbench.RunValidationSetAsync().GetAwaiter().GetResult();
                Check(
                    "explicit valid-set rerun recovers after malformed and missing samples",
                    loadFailureWorkbench.ValidationSetPassCount == 1
                    && loadFailureWorkbench.ValidationSetFailCount == 1
                    && loadFailureWorkbench.ValidationSetErrorCount == 0
                    && loadFailureWorkbench.HasValidationThresholdCandidates
                    && !loadFailureWorkbench.IsDirty
                    && !loadFailureWorkbench.IsSelectedStepPreviewRunning
                    && loadFailureWorkbench.Source.Path == originalPath,
                    $"{loadFailureWorkbench.ValidationSetSummary};candidates={loadFailureWorkbench.ValidationThresholdCandidates.Count}");
            }

            var changedPath = Path.Combine(artifactRoot, "sample-changed-after-execution.C3D");
            File.Copy(passPath, changedPath, overwrite: true);
            var capturedResult = ToolRecipeValidationSetExecution.Execute(document, [changedPath]);
            File.AppendAllText(changedPath, "changed after execution");
            Check(
                "completion analysis still rejects a changed source with a captured hash",
                capturedResult.Samples.Single().SourceContentSha256.Length == 64
                && CompletionAnalysisRejectsSourceIdentity(document, capturedResult),
                capturedResult.Samples.Single().SourceContentSha256);
            Check(
                "completion analysis still checks captured hashes on Error samples without steps",
                CompletionAnalysisRejectsSourceIdentity(document, capturedResult with
                {
                    Samples = [capturedResult.Samples.Single() with
                    {
                        Status = ResultStatus.Error, Steps = [], Execution = null
                    }]
                }),
                "Changed source remains rejected even when the captured row is Error with no steps.");
            foreach (var status in new[] { ResultStatus.Pass, ResultStatus.Error })
            {
                Check(
                    $"completion analysis rejects an unhashed {status} sample with {(status == ResultStatus.Pass ? "no" : "executed")} step evidence",
                    CompletionAnalysisRejectsSourceIdentity(document, result with
                    {
                        Samples = [result.Samples[0] with
                        {
                            SourceContentSha256 = string.Empty, Status = status,
                            Steps = status == ResultStatus.Pass ? [] : result.Samples[0].Steps,
                            Execution = null
                        }]
                    }),
                    $"status={status};steps={(status == ResultStatus.Pass ? 0 : result.Samples[0].Steps.Count)};hash=empty");
            }

            var labeledResult = ToolRecipeValidationSetExecution.Execute(
                document,
                [
                    new ToolRecipeValidationSampleInput(
                        passPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        failPath,
                        ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleInput(
                        taughtPath,
                        ToolRecipeValidationSampleRole.HeldOut) { Expectation = ToolRecipeValidationExpectation.Ok, Usage = ToolRecipeValidationUsage.HeldOut }
                ]);
            var labeledEvidence =
                ToolRecipeLabeledEvidenceAnalyzer.Analyze(
                    document,
                    labeledResult);
            Check(
                "Good Bad Held-out roles survive ordered execution",
                labeledResult.Samples.Select(sample => sample.Role)
                    .SequenceEqual(
                    [
                        ToolRecipeValidationSampleRole.Good,
                        ToolRecipeValidationSampleRole.Bad,
                        ToolRecipeValidationSampleRole.HeldOut
                    ]),
                string.Join(
                    ",",
                    labeledResult.Samples.Select(sample => sample.Role)));
            Check(
                "labeled evidence reports all three role counts",
                labeledEvidence.GoodSampleCount == 1
                && labeledEvidence.BadSampleCount == 1
                && labeledEvidence.HeldOutSampleCount == 1
                && labeledEvidence.Warnings.Count == 0,
                labeledEvidence.Message);
            var stepDistribution = labeledEvidence.Distributions.FirstOrDefault(
                distribution =>
                    distribution.Scope == ToolRecipeEvidenceScope.StepMetric
                    && distribution.OwnerId == step.Id
                    && distribution.MetricName == "Mean");
            Check(
                "per-step metric distribution is reproducible by role",
                stepDistribution is not null
                && stepDistribution.RoleStatistics.All(
                    statistics => statistics.ValueCount == 1),
                stepDistribution is null
                    ? "missing"
                    : string.Join(
                        ";",
                        stepDistribution.RoleStatistics.Select(
                            statistics =>
                                $"{statistics.Role}:{statistics.Mean:R}")));
            Check(
                "per-region raw-height distributions cover both ROIs",
                labeledEvidence.Distributions.Count(distribution =>
                    distribution.Scope == ToolRecipeEvidenceScope.RegionMetric
                    && distribution.MetricName == "Mean raw height") == 2,
                string.Join(
                    ",",
                    labeledEvidence.Distributions
                        .Where(distribution =>
                            distribution.Scope
                            == ToolRecipeEvidenceScope.RegionMetric)
                        .Select(distribution => distribution.OwnerId)
                        .Distinct()));
            Check(
                "Held-out statistics are visible but excluded from development",
                stepDistribution?.RoleStatistics.Single(statistics =>
                    statistics.Role
                    == ToolRecipeValidationSampleRole.HeldOut) is
                    {
                        ValueCount: 1,
                        IncludedInDevelopment: false
                    }
                && stepDistribution.RoleStatistics.Where(statistics =>
                        statistics.Role
                        != ToolRecipeValidationSampleRole.HeldOut)
                    .All(statistics => statistics.IncludedInDevelopment),
                stepDistribution is null
                    ? "missing"
                    : string.Join(
                        ",",
                        stepDistribution.RoleStatistics.Select(
                            statistics =>
                                $"{statistics.Role}:included={statistics.IncludedInDevelopment}")));

            var roleDefinition = new ToolRecipeValidationSetDefinition(
                ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                document.Name,
                document.Source.ContentSha256!,
                labeledResult.Samples.Select(sample =>
                    new ToolRecipeValidationSampleDefinition(
                        sample.Order,
                        sample.SourcePath,
                        sample.Role)).ToArray());
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(
                recipePath,
                roleDefinition);
            var reopenedRoles =
                ToolRecipeValidationSetDefinitionStore.LoadForRecipe(recipePath);
            Check(
                "role manifest save and reopen preserves paths and roles",
                reopenedRoles?.Samples.Select(sample => sample.Role)
                    .SequenceEqual(roleDefinition.Samples.Select(sample => sample.Role))
                == true
                && reopenedRoles.Samples.All(sample =>
                    Path.IsPathFullyQualified(sample.SourcePath)),
                ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath));

            var thresholdGoodLowPath =
                Path.Combine(artifactRoot, "threshold-good-low.C3D");
            var thresholdGoodHighPath =
                Path.Combine(artifactRoot, "threshold-good-high.C3D");
            var thresholdBadLowPath =
                Path.Combine(artifactRoot, "threshold-bad-low.C3D");
            var thresholdBadHighPath =
                Path.Combine(artifactRoot, "threshold-bad-high.C3D");
            var thresholdHeldOutPath =
                Path.Combine(artifactRoot, "threshold-held-out.C3D");
            var thresholdAlternateHeldOutPath =
                Path.Combine(artifactRoot, "threshold-held-out-extreme.C3D");
            CreateThicknessFixture(thresholdGoodLowPath, 2);
            CreateThicknessFixture(thresholdGoodHighPath, 4);
            CreateThicknessFixture(thresholdBadLowPath, -10);
            CreateThicknessFixture(thresholdBadHighPath, 20);
            CreateThicknessFixture(thresholdHeldOutPath, 3);
            CreateThicknessFixture(thresholdAlternateHeldOutPath, 1_000_000);
            var thresholdResult = ToolRecipeValidationSetExecution.Execute(
                document,
                [
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodLowPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodHighPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdBadLowPath,
                        ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleInput(
                        thresholdBadHighPath,
                        ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleInput(
                        thresholdHeldOutPath,
                        ToolRecipeValidationSampleRole.HeldOut) { Expectation = ToolRecipeValidationExpectation.Ok, Usage = ToolRecipeValidationUsage.HeldOut }
                ]);
            Check(
                "threshold fixture executes two Good two Bad and one Held-out sample",
                thresholdResult.Samples.Count == 5
                && thresholdResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.Good
                    && sample.Status == ResultStatus.Pass) == 2
                && thresholdResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.Bad
                    && sample.Status == ResultStatus.Fail) == 2
                && thresholdResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.HeldOut
                    && sample.Status == ResultStatus.Pass) == 1,
                string.Join(
                    ",",
                    thresholdResult.Samples.Select(sample =>
                        $"{sample.Role}:{sample.Status}")));
            var thresholdReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    thresholdResult);
            var thresholdHeldOutIdentity = thresholdResult.Samples.Single(
                sample =>
                    sample.Role == ToolRecipeValidationSampleRole.HeldOut)
                .SourceContentSha256;
            var thresholdRecipePath = Path.Combine(
                artifactRoot,
                "threshold-candidate-fixture.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(thresholdRecipePath, document);
            var staleThresholdCorrectionPath =
                ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(
                    thresholdRecipePath);
            if (File.Exists(staleThresholdCorrectionPath))
            {
                File.Delete(staleThresholdCorrectionPath);
            }
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(
                thresholdRecipePath,
                new ToolRecipeValidationSetDefinition(
                    ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                    document.Name,
                    document.Source.ContentSha256!,
                    thresholdResult.Samples.Select(sample =>
                        new ToolRecipeValidationSampleDefinition(
                            sample.Order,
                            sample.SourcePath,
                            sample.Role)).ToArray()));
            Check(
                "candidate report uses four development samples and excludes one Held-out",
                thresholdReport.Status == ResultStatus.Pass
                && thresholdReport.DevelopmentSampleCount == 4
                && thresholdReport.HeldOutSampleCount == 1
                && thresholdReport.Candidates.Count > 0
                && thresholdReport.EvidenceWarnings.Count == 0,
                thresholdReport.Message);
            var missingBadResult = ToolRecipeValidationSetExecution.Execute(
                document,
                [
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodLowPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdHeldOutPath,
                        ToolRecipeValidationSampleRole.HeldOut) { Expectation = ToolRecipeValidationExpectation.Ok, Usage = ToolRecipeValidationUsage.HeldOut }
                ]);
            var missingBadReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    missingBadResult);
            Check(
                "missing class and insufficient repeat evidence emit typed exact-identity warnings",
                missingBadReport.Status == ResultStatus.Warning
                && missingBadReport.Candidates.Count == 0
                && missingBadReport.EvidenceWarnings.Any(warning =>
                    warning.Kind
                    == ToolRecipeThresholdEvidenceWarningKind.MissingBadSamples)
                && missingBadReport.EvidenceWarnings.Any(warning =>
                    warning.Kind
                    == ToolRecipeThresholdEvidenceWarningKind
                        .InsufficientGoodSamples)
                && missingBadReport.EvidenceWarnings.All(warning =>
                    warning.DevelopmentSampleIdentities.All(identity =>
                        !string.Equals(
                            identity,
                            thresholdHeldOutIdentity,
                            StringComparison.Ordinal))),
                missingBadReport.Message);
            var imbalancedResult = ToolRecipeValidationSetExecution.Execute(
                document,
                [
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodLowPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodHighPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdBadLowPath,
                        ToolRecipeValidationSampleRole.Bad)
                ]);
            var imbalancedReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    imbalancedResult);
            Check(
                "imbalanced class counts are visible without suppressing deterministic candidates",
                imbalancedReport.Status == ResultStatus.Warning
                && imbalancedReport.Candidates.Count > 0
                && imbalancedReport.EvidenceWarnings.Any(warning =>
                    warning.Kind
                    == ToolRecipeThresholdEvidenceWarningKind
                        .ImbalancedSamples
                    && warning.GoodSampleCount == 2
                    && warning.BadSampleCount == 1)
                && imbalancedReport.EvidenceWarnings.Any(warning =>
                    warning.Kind
                    == ToolRecipeThresholdEvidenceWarningKind
                        .InsufficientBadSamples),
                imbalancedReport.Message);
            var overlapBadLowPath =
                Path.Combine(artifactRoot, "threshold-overlap-bad-low.C3D");
            var overlapBadHighPath =
                Path.Combine(artifactRoot, "threshold-overlap-bad-high.C3D");
            CreateThicknessFixture(overlapBadLowPath, 3);
            CreateThicknessFixture(overlapBadHighPath, 5);
            var overlapResult = ToolRecipeValidationSetExecution.Execute(
                document,
                [
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodLowPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        thresholdGoodHighPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        overlapBadLowPath,
                        ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleInput(
                        overlapBadHighPath,
                        ToolRecipeValidationSampleRole.Bad)
                ]);
            var overlapReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    overlapResult);
            Check(
                "inseparable Good Bad distributions emit a typed overlap warning",
                overlapReport.Status == ResultStatus.Warning
                && overlapReport.EvidenceWarnings.Any(warning =>
                    warning.Scope == ToolRecipeEvidenceScope.StepMetric
                    && warning.OwnerId == step.Id
                    && warning.MetricName == "Mean"
                    && warning.Kind
                    == ToolRecipeThresholdEvidenceWarningKind
                        .OverlappingDistributions),
                overlapReport.Message);
            var meanCandidates = thresholdReport.Candidates.Where(candidate =>
                    candidate.Scope == ToolRecipeEvidenceScope.StepMetric
                    && candidate.OwnerId == step.Id
                    && candidate.MetricName == "Mean")
                .ToArray();
            var rangeCandidate = meanCandidates.Single(candidate =>
                candidate.LimitKind
                == ToolRecipeThresholdLimitKind.Range);
            Check(
                "two-limit range candidate separates both Bad tails",
                Math.Abs(rangeCandidate.Minimum!.Value - 2) < 1e-9
                && Math.Abs(rangeCandidate.Maximum!.Value - 4) < 1e-9
                && rangeCandidate.GoodAcceptedCount == 2
                && rangeCandidate.BadRejectedCount == 2
                && rangeCandidate.ErrorCount == 0,
                $"{rangeCandidate.LimitsForVerification()} | correct={rangeCandidate.CorrectCount};errors={rangeCandidate.ErrorCount}");
            Check(
                "one-limit candidates expose the unavoidable opposite-tail error",
                meanCandidates.Where(candidate =>
                        candidate.LimitKind
                        is ToolRecipeThresholdLimitKind.Minimum
                        or ToolRecipeThresholdLimitKind.Maximum)
                    .All(candidate =>
                        candidate.ErrorCount == 1
                        && candidate.BadAcceptedCount == 1),
                string.Join(
                    ";",
                    meanCandidates.Where(candidate =>
                            candidate.LimitKind
                            is ToolRecipeThresholdLimitKind.Minimum
                            or ToolRecipeThresholdLimitKind.Maximum)
                        .Select(candidate =>
                        $"{candidate.LimitKind}:{candidate.ErrorCount}/{candidate.BadAcceptedCount}")));
            Check(
                "Held-out identity is recorded as excluded and never enters a candidate decision",
                thresholdReport.HeldOutSampleIdentities.SequenceEqual(
                    [$"5:{thresholdHeldOutIdentity}"])
                && thresholdReport.Candidates.All(candidate =>
                    candidate.Decisions.All(decision =>
                        decision.ExpectedRole
                        != ToolRecipeValidationSampleRole.HeldOut)),
                $"{string.Join(",", thresholdReport.HeldOutSampleIdentities)};heldOutDecision={thresholdReport.Candidates.Any(candidate => candidate.Decisions.Any(decision => decision.ExpectedRole == ToolRecipeValidationSampleRole.HeldOut))}");
            var developmentIdentities = thresholdResult.Samples
                .Where(sample =>
                    sample.Role != ToolRecipeValidationSampleRole.HeldOut)
                .Select(sample => sample.SourceContentSha256)
                .OrderBy(identity => identity, StringComparer.Ordinal)
                .ToArray();
            Check(
                "candidate error table carries every exact development sample ID",
                rangeCandidate.Decisions.Select(decision =>
                        decision.SampleIdentity)
                    .OrderBy(identity => identity, StringComparer.Ordinal)
                    .SequenceEqual(developmentIdentities),
                string.Join(
                    ",",
                    rangeCandidate.Decisions.Select(decision =>
                        $"{decision.SampleOrder}:{decision.Decision}:{decision.SampleIdentity[..12]}")));
            Check(
                "confusion counts reproduce from raw decisions",
                rangeCandidate.GoodAcceptedCount
                    == rangeCandidate.Decisions.Count(decision =>
                        decision.Decision
                        == ToolRecipeThresholdDecisionKind.CorrectGood)
                && rangeCandidate.GoodRejectedCount
                    == rangeCandidate.Decisions.Count(decision =>
                        decision.Decision
                        == ToolRecipeThresholdDecisionKind.FalseReject)
                && rangeCandidate.BadRejectedCount
                    == rangeCandidate.Decisions.Count(decision =>
                        decision.Decision
                        == ToolRecipeThresholdDecisionKind.CorrectBad)
                && rangeCandidate.BadAcceptedCount
                    == rangeCandidate.Decisions.Count(decision =>
                        decision.Decision
                        == ToolRecipeThresholdDecisionKind.FalseAccept),
                $"GA={rangeCandidate.GoodAcceptedCount};GR={rangeCandidate.GoodRejectedCount};BR={rangeCandidate.BadRejectedCount};BA={rangeCandidate.BadAcceptedCount}");
            var repeatedThresholdReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    thresholdResult);
            Check(
                "candidate IDs and ordering are deterministic",
                thresholdReport.Candidates.Select(candidate =>
                        candidate.CandidateId)
                    .SequenceEqual(
                        repeatedThresholdReport.Candidates.Select(candidate =>
                            candidate.CandidateId)),
                $"{thresholdReport.Candidates.Count} candidate(s)");
            var alternateHeldOutResult =
                ToolRecipeValidationSetExecution.Execute(
                    document,
                    [
                        new ToolRecipeValidationSampleInput(
                            thresholdGoodLowPath,
                            ToolRecipeValidationSampleRole.Good),
                        new ToolRecipeValidationSampleInput(
                            thresholdGoodHighPath,
                            ToolRecipeValidationSampleRole.Good),
                        new ToolRecipeValidationSampleInput(
                            thresholdBadLowPath,
                            ToolRecipeValidationSampleRole.Bad),
                        new ToolRecipeValidationSampleInput(
                            thresholdBadHighPath,
                            ToolRecipeValidationSampleRole.Bad),
                        new ToolRecipeValidationSampleInput(
                            thresholdAlternateHeldOutPath,
                            ToolRecipeValidationSampleRole.HeldOut)
                    ]);
            var alternateHeldOutReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    document,
                    alternateHeldOutResult);
            var heldOutIdentityChanged =
                !thresholdReport.HeldOutSampleIdentities.SequenceEqual(
                    alternateHeldOutReport.HeldOutSampleIdentities);
            var developmentFingerprintUnchanged = string.Equals(
                DevelopmentFingerprint(thresholdReport),
                DevelopmentFingerprint(alternateHeldOutReport),
                StringComparison.Ordinal);
            Check(
                "Held-out value and identity cannot affect candidate fingerprints",
                heldOutIdentityChanged
                && alternateHeldOutReport.DevelopmentSampleCount == 4
                && alternateHeldOutReport.HeldOutSampleCount == 1
                && developmentFingerprintUnchanged,
                $"heldOutIdentityChanged={heldOutIdentityChanged};developmentFingerprintUnchanged={developmentFingerprintUnchanged};candidates={alternateHeldOutReport.Candidates.Count}");
            var testLabelOnlyInputs = thresholdResult.Samples.Select(sample =>
                new ToolRecipeValidationSampleInput(sample.SourcePath, sample.Role)
                {
                    Expectation = sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut
                        ? ToolRecipeValidationExpectation.Ng : sample.EffectiveExpectation,
                    Usage = sample.EffectiveUsage,
                    ExpectedSourceSha256 = sample.SourceContentSha256
                }).ToArray();
            var testLabelOnlyResult = ToolRecipeValidationSetExecution.Execute(document, testLabelOnlyInputs);
            var testLabelOnlyReport = ToolRecipeThresholdCandidateAnalyzer.Analyze(document, testLabelOnlyResult);
            Check(
                "Test expectation-only OK-to-NG keeps all candidate settings and original verdicts",
                testLabelOnlyResult.Samples.Select(sample => (sample.Order, sample.SourcePath, sample.SourceContentSha256,
                        sample.Role, sample.EffectiveUsage, sample.Status))
                    .SequenceEqual(thresholdResult.Samples.Select(sample => (sample.Order, sample.SourcePath, sample.SourceContentSha256,
                        sample.Role, sample.EffectiveUsage, sample.Status)))
                && thresholdResult.Samples.Single(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut)
                    .EffectiveExpectation == ToolRecipeValidationExpectation.Ok
                && testLabelOnlyResult.Samples.Single(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut)
                    .EffectiveExpectation == ToolRecipeValidationExpectation.Ng
                && DevelopmentFingerprint(thresholdReport) == DevelopmentFingerprint(testLabelOnlyReport),
                $"Candidates={testLabelOnlyReport.Candidates.Count};Test={thresholdHeldOutIdentity};unchanged verdicts at the same source paths and order.");

            VerifyThresholdTestReplayGate(
                artifactRoot, document, thresholdResult, rangeCandidate.CandidateId,
                thresholdAlternateHeldOutPath, thresholdHeldOutPath, Check);

            Check(
                "range candidate maps to exact typed Thickness parameters",
                ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                    document,
                    rangeCandidate,
                    out var thresholdProposal,
                    out var thresholdMappingMessage)
                && thresholdProposal is
                {
                    Changes.Count: 2
                }
                && thresholdProposal.Changes.Select(change =>
                        change.ParameterName)
                    .SequenceEqual(
                    [
                        "MinimumThickness",
                        "MaximumThickness"
                    ])
                && thresholdProposal.Changes.Select(change =>
                        change.ProposedValue)
                    .SequenceEqual(["2", "4"]),
                thresholdMappingMessage);
            if (thresholdProposal is null)
            {
                throw new InvalidDataException(
                    "Controlled range candidate did not produce a proposal.");
            }
            var projectedThresholdDocument =
                ToolRecipeThresholdCandidateParameterMapper.ApplyProposal(
                    document,
                    thresholdProposal);
            Check(
                "proposal projection changes a copy and preserves the authored document",
                document.Steps.Single().Parameters.Single(parameter =>
                    parameter.Name == "MinimumThickness").Value == "0"
                && document.Steps.Single().Parameters.Single(parameter =>
                    parameter.Name == "MaximumThickness").Value == "10"
                && projectedThresholdDocument.Steps.Single().Parameters.Single(
                    parameter =>
                        parameter.Name == "MinimumThickness").Value == "2"
                && projectedThresholdDocument.Steps.Single().Parameters.Single(
                    parameter =>
                        parameter.Name == "MaximumThickness").Value == "4",
                $"original={document.Steps.Single().Parameters[0].Value}..{document.Steps.Single().Parameters[1].Value};projected={projectedThresholdDocument.Steps.Single().Parameters[0].Value}..{projectedThresholdDocument.Steps.Single().Parameters[1].Value}");
            var regionCandidate = thresholdReport.Candidates.First(candidate =>
                candidate.Scope == ToolRecipeEvidenceScope.RegionMetric);
            Check(
                "unmapped region candidate fails closed",
                !ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                    document,
                    regionCandidate,
                    out _,
                    out var unmappedRegionMessage),
                unmappedRegionMessage);
            Check(
                "threshold assistant publishes the exact Thickness Warpage and Completeness coverage matrix",
                ToolRecipeThresholdCandidateParameterMapper.SupportedMappings
                    .Select(mapping =>
                        $"{mapping.ToolId}|{mapping.MetricName}|{mapping.LimitKind}|{string.Join(",", mapping.ParameterNames)}")
                    .SequenceEqual(
                    [
                        "thickness|Mean|Minimum|MinimumThickness",
                        "thickness|Mean|Maximum|MaximumThickness",
                        "thickness|Mean|Range|MinimumThickness,MaximumThickness",
                        "warpage|PeakToValley|Maximum|MaximumPeakToValley",
                        "warpage|Rms|Maximum|MaximumRms",
                        "completeness-grid|Minimum finite coverage|Minimum|MinimumFiniteCoverageRatio",
                        "completeness-grid|Minimum reference-relative mean|Minimum|MinimumReferenceRelativeMeanRawHeight",
                        "completeness-grid|Maximum reference-relative mean|Maximum|MaximumReferenceRelativeMeanRawHeight"
                    ]),
                string.Join(
                    ";",
                    ToolRecipeThresholdCandidateParameterMapper
                        .SupportedMappings.Select(mapping =>
                            $"{mapping.ToolId}/{mapping.MetricName}/{mapping.LimitKind}")));
            var warpageStep = new ToolRecipeStep(
                "step.validation.warpage",
                "warpage",
                "Warpage",
                2,
                [source.Id, referenceSelection.Id],
                "result.validation.warpage",
                [
                    new ToolRecipeParameter("MaximumPeakToValley", "100"),
                    new ToolRecipeParameter("MaximumRms", "100"),
                    new ToolRecipeParameter("MinimumValidSampleCount", "3")
                ]);
            var warpageDocument = document with { Steps = [warpageStep] };
            var warpagePeakCandidate = CreateMappingCandidate(
                warpageStep,
                "PeakToValley",
                ToolRecipeThresholdLimitKind.Maximum,
                null,
                5);
            var warpageRmsCandidate = CreateMappingCandidate(
                warpageStep,
                "Rms",
                ToolRecipeThresholdLimitKind.Maximum,
                null,
                2);
            var warpagePeakMapped =
                ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                    warpageDocument,
                    warpagePeakCandidate,
                    out var warpagePeakProposal,
                    out var warpagePeakMessage);
            var warpageRmsMapped =
                ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                    warpageDocument,
                    warpageRmsCandidate,
                    out var warpageRmsProposal,
                    out var warpageRmsMessage);
            Check(
                "Warpage PeakToValley and Rms maximum candidates map to typed parameters",
                warpagePeakMapped
                && warpagePeakProposal?.Changes.Single() is
                {
                    ParameterName: "MaximumPeakToValley",
                    ProposedValue: "5"
                }
                && warpageRmsMapped
                && warpageRmsProposal?.Changes.Single() is
                {
                    ParameterName: "MaximumRms",
                    ProposedValue: "2"
                },
                $"{warpagePeakMessage} | {warpageRmsMessage}");
            var unsupportedWarpageMinimum = CreateMappingCandidate(
                warpageStep,
                "PeakToValley",
                ToolRecipeThresholdLimitKind.Minimum,
                1,
                null);
            Check(
                "unsupported Warpage minimum mapping fails closed",
                !ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                    warpageDocument,
                    unsupportedWarpageMinimum,
                    out _,
                    out var unsupportedWarpageMessage),
                unsupportedWarpageMessage);

            var completenessFixture =
                CompletenessValidationVerificationFixtureFactory.Create(
                    artifactRoot);
            var completenessDocument = completenessFixture.Document;
            var completenessStep = completenessDocument.Steps.Single();
            var completenessResult = ToolRecipeValidationSetExecution.Execute(
                completenessDocument,
                completenessFixture.Samples);
            Check(
                "Completeness fixture replays two Good two Bad and one Held-out with real Pass Fail evidence",
                completenessResult.Samples.Count == 5
                && completenessResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.Good
                    && sample.Status == ResultStatus.Pass) == 2
                && completenessResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.Bad
                    && sample.Status == ResultStatus.Fail) == 2
                && completenessResult.Samples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.HeldOut
                    && sample.Status == ResultStatus.Pass) == 1,
                string.Join(
                    ",",
                    completenessResult.Samples.Select(sample =>
                        $"{sample.Role}:{sample.Status}")));
            var completenessObservations =
                ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(
                    completenessDocument,
                    completenessResult);
            var completenessPolicyObservations = completenessObservations
                .Where(observation =>
                    observation.OwnerId == completenessStep.Id
                    && observation.MetricName is
                        C3DCompletenessMetricNames.MinimumFiniteCoverage
                        or C3DCompletenessMetricNames
                            .MinimumReferenceRelativeMean
                        or C3DCompletenessMetricNames
                            .MaximumReferenceRelativeMean)
                .ToArray();
            Check(
                "Completeness policy observations preserve one worst-cell locator per development sample and bound",
                completenessPolicyObservations.Length == completenessFixture.Samples.Count(sample =>
                    sample.Role is ToolRecipeValidationSampleRole.Good or ToolRecipeValidationSampleRole.Bad) * 3
                && completenessPolicyObservations.GroupBy(observation => (observation.SampleOrder, observation.MetricName)).All(group => group.Count() == 1)
                && completenessPolicyObservations.All(observation => observation.SampleOrder > 0
                    && observation.SampleOrder <= completenessFixture.Samples.Count
                    && completenessFixture.Samples[observation.SampleOrder - 1].Role is ToolRecipeValidationSampleRole.Good or ToolRecipeValidationSampleRole.Bad)
                && completenessPolicyObservations.All(observation =>
                    C3DCompletenessMetricNames.TryGetCellId(
                        $"{observation.EvidenceLocator} "
                        + C3DCompletenessMetricNames.FiniteCoverageSuffix,
                        C3DCompletenessMetricNames.FiniteCoverageSuffix,
                        out _)),
                string.Join(
                    ";",
                    completenessPolicyObservations.Select(observation =>
                        $"{observation.SampleOrder}:{observation.MetricName}:{observation.Value:R}@{observation.EvidenceLocator}")));
            var completenessThresholdReport =
                ToolRecipeThresholdCandidateAnalyzer.Analyze(
                    completenessDocument,
                    completenessResult);
            var completenessSupportedCandidates =
                completenessThresholdReport.Candidates
                    .Where(candidate =>
                        ToolRecipeThresholdCandidateParameterMapper
                            .SupportedMappings.Any(mapping =>
                                mapping.ToolId == completenessStep.ToolId
                                && mapping.MetricName == candidate.MetricName
                                && mapping.LimitKind == candidate.LimitKind))
                    .ToArray();
            Check(
                "Completeness assistant produces three exact zero-error supported candidates without Held-out leakage",
                completenessThresholdReport.ContractVersion == "2.1"
                && completenessThresholdReport.DevelopmentSampleCount == 4
                && completenessThresholdReport.HeldOutSampleCount == 1
                && completenessSupportedCandidates.Length == 3
                && completenessSupportedCandidates.All(candidate =>
                    candidate.ErrorCount == 0
                    && candidate.Decisions.Count == 4
                    && candidate.Decisions.All(decision =>
                        !string.IsNullOrWhiteSpace(
                            decision.EvidenceLocator)
                        && decision.ExpectedRole
                            != ToolRecipeValidationSampleRole.HeldOut)),
                string.Join(
                    ";",
                    completenessSupportedCandidates.Select(candidate =>
                        $"{candidate.MetricName}/{candidate.LimitKind}/{candidate.LimitsForVerification()}/errors={candidate.ErrorCount}")));
            var completenessProposals =
                completenessSupportedCandidates.Select(candidate =>
                {
                    var mapped =
                        ToolRecipeThresholdCandidateParameterMapper
                            .TryCreateProposal(
                                completenessDocument,
                                candidate,
                                out var proposal,
                                out var mapMessage);
                    return (Candidate: candidate, Mapped: mapped,
                        Proposal: proposal, Message: mapMessage);
                }).ToArray();
            Check(
                "Completeness candidates map only to the three authored typed policy parameters",
                completenessProposals.All(item =>
                    item.Mapped
                    && item.Proposal?.Changes.Count == 1)
                && completenessProposals.Select(item =>
                        item.Proposal!.Changes.Single().ParameterName)
                    .OrderBy(name => name, StringComparer.Ordinal)
                    .SequenceEqual(
                    [
                        "MaximumReferenceRelativeMeanRawHeight",
                        "MinimumFiniteCoverageRatio",
                        "MinimumReferenceRelativeMeanRawHeight"
                    ]),
                string.Join(
                    ";",
                    completenessProposals.Select(item =>
                        item.Message)));
            var completenessRecipePath = completenessFixture.RecipePath;
            using var completenessWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(
                    artifactRoot,
                    "recent-completeness-threshold.json"));
            var completenessCoverageCandidate =
                completenessSupportedCandidates.Single(candidate =>
                    candidate.MetricName
                    == C3DCompletenessMetricNames.MinimumFiniteCoverage);
            Check(
                "Completeness Workbench reopens the same labeled set and candidate",
                completenessWorkbench.TryOpenTeachingRecipe(
                    completenessRecipePath,
                    out var completenessOpenMessage)
                && RunThresholdWorkbench(
                    completenessWorkbench,
                    completenessCoverageCandidate.CandidateId),
                completenessOpenMessage);
            completenessWorkbench.SelectedValidationThresholdCandidate =
                completenessWorkbench.ValidationThresholdCandidates.Single(
                    candidate =>
                        candidate.CandidateId
                        == completenessCoverageCandidate.CandidateId);
            var completenessBeforeAssistantProposalSummary =
                completenessWorkbench.ValidationSetSummary;
            var completenessBeforeAssistantProposalDirty =
                completenessWorkbench.IsDirty;
            Check(
                "assistant reaches Propose after explicit analysis without an implicit proposal",
                completenessWorkbench.HasValidationThresholdAssistantAnalysis
                && completenessWorkbench.ValidationThresholdAssistantStage
                    == ValidationThresholdAssistantStage.Propose
                && !completenessWorkbench.HasValidationThresholdAssistantProposal
                && completenessWorkbench.ProposeValidationThresholdCandidateCommand
                    .CanExecute(null),
                $"stage={completenessWorkbench.ValidationThresholdAssistantStage};analysis={completenessWorkbench.HasValidationThresholdAssistantAnalysis};proposal={completenessWorkbench.HasValidationThresholdAssistantProposal}");
            completenessWorkbench.ProposeValidationThresholdCandidateCommand
                .Execute(null);
            Check(
                "Propose creates a transient draft proposal without recipe or execution mutation",
                completenessWorkbench.HasValidationThresholdAssistantProposal
                && completenessWorkbench.ValidationThresholdAssistantStage
                    == ValidationThresholdAssistantStage.Propose
                && !completenessWorkbench.IsValidationThresholdReviewActive
                && !completenessWorkbench.HasPendingStepParameterChanges
                && completenessWorkbench.IsDirty
                    == completenessBeforeAssistantProposalDirty
                && completenessWorkbench.ValidationSetSummary
                    == completenessBeforeAssistantProposalSummary,
                completenessWorkbench.ValidationThresholdCorrectionSummary);
            completenessWorkbench.CancelValidationThresholdReviewCommand
                .Execute(null);
            Check(
                "assistant Cancel clears a proposal and preserves the analyzed state",
                !completenessWorkbench.HasValidationThresholdAssistantProposal
                && completenessWorkbench.ValidationThresholdAssistantStage
                    == ValidationThresholdAssistantStage.Propose
                && !completenessWorkbench.IsValidationThresholdReviewActive
                && !completenessWorkbench.HasPendingStepParameterChanges
                && completenessWorkbench.IsDirty
                    == completenessBeforeAssistantProposalDirty
                && completenessWorkbench.ValidationSetSummary
                    == completenessBeforeAssistantProposalSummary,
                completenessWorkbench.ValidationThresholdCorrectionSummary);
            var completenessBeforeReview =
                completenessWorkbench.ValidationSetSummary;
            completenessWorkbench.ReviewValidationThresholdCandidateCommand
                .Execute(null);
            completenessWorkbench.CancelValidationThresholdReviewCommand
                .Execute(null);
            Check(
                "Completeness Review and Cancel leave recipe draft and execution unchanged",
                !completenessWorkbench.IsValidationThresholdReviewActive
                && !completenessWorkbench.HasPendingStepParameterChanges
                && !completenessWorkbench.IsDirty
                && completenessWorkbench.ValidationSetSummary
                    == completenessBeforeReview,
                completenessWorkbench.ValidationThresholdCorrectionSummary);
            var thresholdFacadeNotifications =
                new HashSet<string>(StringComparer.Ordinal);
            completenessWorkbench.PropertyChanged += (_, args) =>
            {
                if (!string.IsNullOrWhiteSpace(args.PropertyName))
                {
                    thresholdFacadeNotifications.Add(args.PropertyName);
                }
            };
            var thresholdReplayCommandRefreshCount = 0;
            completenessWorkbench.ReplayValidationThresholdHeldOutCommand
                .CanExecuteChanged += (_, _) =>
                    thresholdReplayCommandRefreshCount++;
            completenessWorkbench.ReviewValidationThresholdCandidateCommand
                .Execute(null);
            completenessWorkbench.ApplyValidationThresholdCandidateCommand
                .Execute(null);
            Check(
                "Completeness Apply changes only the mapped PropertyGrid draft",
                completenessWorkbench.IsValidationThresholdCandidateApplied
                && completenessWorkbench.HasPendingStepParameterChanges
                && completenessWorkbench.SelectedStepPropertyDraft
                    is CompletenessGridStepProperties
                    {
                        MinimumFiniteCoverageRatio: 1,
                        MinimumReferenceRelativeMeanRawHeight: 0,
                        MaximumReferenceRelativeMeanRawHeight: 6
                    }
                && completenessWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MinimumFiniteCoverageRatio").Value
                    != "1"
                && completenessWorkbench.ValidationSetSummary
                    == completenessBeforeReview,
                completenessWorkbench.StepParameterEditStatus);
            Check(
                "threshold workflow owner forwards facade state and command refresh notifications",
                thresholdFacadeNotifications.IsSupersetOf(
                [
                    nameof(ToolWorkbenchViewModel
                        .IsValidationThresholdReviewActive),
                    nameof(ToolWorkbenchViewModel
                        .IsValidationThresholdCandidateApplied),
                    nameof(ToolWorkbenchViewModel
                        .HasValidationThresholdAssistantProposal),
                    nameof(ToolWorkbenchViewModel
                        .ValidationThresholdAssistantStage),
                    nameof(ToolWorkbenchViewModel
                        .ValidationThresholdAssistantSummary)
                ])
                && thresholdReplayCommandRefreshCount > 0,
                $"properties={string.Join(',', thresholdFacadeNotifications.OrderBy(name => name, StringComparer.Ordinal))};replayRefresh={thresholdReplayCommandRefreshCount}");
            Check(
                "Completeness candidate locks Held-out until explicit development replay",
                completenessWorkbench
                    .RevalidateValidationThresholdCorrectionCommand.CanExecute(
                        null)
                && !completenessWorkbench
                    .ReplayValidationThresholdHeldOutCommand.CanExecute(null),
                completenessWorkbench.ValidationThresholdCorrectionSummary);
            completenessWorkbench
                .RevalidateValidationThresholdCorrectionAsync()
                .GetAwaiter().GetResult();
            Check(
                "Completeness development replay validates the projected candidate before Held-out",
                completenessWorkbench
                    .IsValidationThresholdDevelopmentValidated
                && completenessWorkbench
                    .ValidationThresholdDevelopmentSamples.Count == 8
                && completenessWorkbench
                    .ValidationThresholdDevelopmentSamples.All(sample =>
                        sample.Stage != "After"
                        || sample.ExpectedMatch == "Match")
                && completenessWorkbench
                    .ReplayValidationThresholdHeldOutCommand.CanExecute(null)
                && completenessWorkbench.ValidationThresholdHeldOutSamples
                    .Count == 0,
                completenessWorkbench.ValidationThresholdCorrectionSummary);
            completenessWorkbench.ReplayValidationThresholdHeldOutAsync()
                .GetAwaiter().GetResult();
            Check(
                "Completeness Held-out replay stays separate and carries exact sample identity",
                completenessWorkbench.ValidationThresholdHeldOutSamples.Count
                    == 1
                && completenessWorkbench.ValidationThresholdHeldOutSamples
                    .Single().SampleIdentity
                    == completenessResult.Samples.Single(sample =>
                        sample.Role
                        == ToolRecipeValidationSampleRole.HeldOut)
                        .SourceContentSha256
                && completenessWorkbench
                    .IsValidationThresholdDevelopmentValidated
                && completenessWorkbench
                    .ValidationThresholdDevelopmentSamples.Count == 8
                && completenessWorkbench
                    .SelectedValidationThresholdDecisions.All(
                    decision =>
                        !string.IsNullOrWhiteSpace(
                            decision.EvidenceLocator)),
                completenessWorkbench.ValidationThresholdCorrectionSummary);

            var projectedHeldOutResult =
                ToolRecipeValidationSetExecution.Execute(
                    projectedThresholdDocument,
                    [
                        new ToolRecipeValidationSampleInput(
                            thresholdHeldOutPath,
                            ToolRecipeValidationSampleRole.HeldOut)
                    ]);
            var thresholdCorrectionEvidence =
                ToolRecipeThresholdCorrectionEvidenceBuilder.Build(
                    projectedThresholdDocument,
                    thresholdProposal,
                    projectedHeldOutResult);
            Check(
                "projected replay executes Held-out only and records no development decision",
                projectedHeldOutResult.Samples.Count == 1
                && projectedHeldOutResult.Samples.Single().Role
                    == ToolRecipeValidationSampleRole.HeldOut
                && thresholdCorrectionEvidence.HeldOutSamples.Count == 1
                && thresholdCorrectionEvidence.Proposal.Candidate.Decisions
                    .All(decision =>
                        decision.ExpectedRole
                        != ToolRecipeValidationSampleRole.HeldOut),
                $"heldOut={thresholdCorrectionEvidence.HeldOutSamples.Count};developmentDecisions={thresholdCorrectionEvidence.Proposal.Candidate.Decisions.Count}");
            var thresholdEvidenceStoreRecipe = Path.Combine(
                artifactRoot,
                "threshold-evidence-store.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(
                thresholdEvidenceStoreRecipe,
                projectedThresholdDocument);
            ToolRecipeThresholdCorrectionEvidenceStore.SaveForRecipe(
                thresholdEvidenceStoreRecipe,
                thresholdCorrectionEvidence);
            var reopenedThresholdEvidence =
                ToolRecipeThresholdCorrectionEvidenceStore.LoadForRecipe(
                    thresholdEvidenceStoreRecipe);
            Check(
                "threshold correction evidence sidecar round-trips portable exact identities",
                reopenedThresholdEvidence is not null
                && reopenedThresholdEvidence.Proposal.CandidateId
                    == thresholdProposal.CandidateId
                && reopenedThresholdEvidence.HeldOutSamples.Single()
                    .SampleIdentity == thresholdHeldOutIdentity
                && Path.IsPathFullyQualified(
                    reopenedThresholdEvidence.HeldOutSamples.Single()
                        .SourcePath),
                ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(
                    thresholdEvidenceStoreRecipe));

            using var thresholdWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(
                    artifactRoot,
                    "recent-threshold-review.json"));
            Check(
                "threshold Workbench opens labeled fixture and regenerates the mapped candidate",
                thresholdWorkbench.TryOpenTeachingRecipe(
                    thresholdRecipePath,
                    out var thresholdWorkbenchOpenMessage)
                && RunThresholdWorkbench(
                    thresholdWorkbench,
                    rangeCandidate.CandidateId),
                thresholdWorkbenchOpenMessage);
            var thresholdWorkbenchCandidate =
                thresholdWorkbench.ValidationThresholdCandidates.Single(
                    candidate =>
                        candidate.CandidateId == rangeCandidate.CandidateId);
            thresholdWorkbench.SelectedValidationThresholdCandidate =
                thresholdWorkbenchCandidate;
            var beforeReviewDirty = thresholdWorkbench.IsDirty;
            var beforeReviewSummary =
                thresholdWorkbench.ValidationSetSummary;
            var beforeReviewMinimum = thresholdWorkbench.PipelineSteps.Single()
                .Parameters.Single(parameter =>
                    parameter.Name == "MinimumThickness").Value;
            thresholdWorkbench.ReviewValidationThresholdCandidateCommand
                .Execute(null);
            Check(
                "Review exposes typed before/proposed values without mutating recipe or execution",
                thresholdWorkbench.IsValidationThresholdReviewActive
                && thresholdWorkbench.ValidationThresholdParameterChanges.Count
                    == 2
                && thresholdWorkbench.IsDirty == beforeReviewDirty
                && !thresholdWorkbench.HasPendingStepParameterChanges
                && thresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MinimumThickness").Value
                    == beforeReviewMinimum
                && thresholdWorkbench.ValidationSetSummary
                    == beforeReviewSummary,
                thresholdWorkbench.ValidationThresholdCorrectionSummary);
            thresholdWorkbench.CancelValidationThresholdReviewCommand
                .Execute(null);
            Check(
                "Cancel closes Review and preserves recipe PropertyGrid and execution state",
                !thresholdWorkbench.IsValidationThresholdReviewActive
                && !thresholdWorkbench
                    .IsValidationThresholdCandidateApplied
                && !thresholdWorkbench.HasPendingStepParameterChanges
                && thresholdWorkbench.IsDirty == beforeReviewDirty
                && thresholdWorkbench.ValidationSetSummary
                    == beforeReviewSummary,
                thresholdWorkbench.ValidationThresholdCorrectionSummary);

            thresholdWorkbench.ReviewValidationThresholdCandidateCommand
                .Execute(null);
            thresholdWorkbench.ApplyValidationThresholdCandidateCommand
                .Execute(null);
            Check(
                "candidate Apply changes the typed PropertyGrid draft only",
                thresholdWorkbench.IsValidationThresholdCandidateApplied
                && thresholdWorkbench.HasPendingStepParameterChanges
                && thresholdWorkbench.SelectedStepPropertyDraft
                    is ThicknessStepProperties
                    {
                        MinimumThickness: 2,
                        MaximumThickness: 4
                    }
                && thresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MinimumThickness").Value == "0"
                && thresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MaximumThickness").Value == "10"
                && thresholdWorkbench.IsDirty == beforeReviewDirty,
                thresholdWorkbench.StepParameterEditStatus);
            thresholdWorkbench.ReplayValidationThresholdHeldOutAsync()
                .GetAwaiter().GetResult();
            Check(
                "explicit Held-out replay uses the projected draft and persists separate evidence",
                thresholdWorkbench.ValidationThresholdHeldOutSamples.Count == 1
                && thresholdWorkbench.ValidationThresholdHeldOutSamples.Single()
                    .SampleIdentity == thresholdHeldOutIdentity
                && thresholdWorkbench.ValidationSetSummary
                    == beforeReviewSummary
                && File.Exists(
                    ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(
                        thresholdRecipePath)),
                thresholdWorkbench.ValidationThresholdCorrectionSummary);
            Check(
                "normal PropertyGrid Apply remains separate and does not execute",
                thresholdWorkbench.TryApplySelectedStepParameterDraft(
                    out var thresholdDraftApplyMessage)
                && !thresholdWorkbench.HasPendingStepParameterChanges
                && thresholdWorkbench.IsDirty
                && thresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MinimumThickness").Value == "2"
                && thresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MaximumThickness").Value == "4"
                && thresholdWorkbench.ValidationSetSummary
                    == beforeReviewSummary,
                thresholdDraftApplyMessage);
            VerifyFailedHeldOutPreservesEvidence(thresholdWorkbench, thresholdRecipePath, thresholdHeldOutPath,
                thresholdAlternateHeldOutPath, artifactRoot, Check);
            var thresholdAppliedRecipePath = Path.Combine(
                artifactRoot,
                "threshold-applied.ov3d-recipe.json");
            Check(
                "saved threshold recipe owns both role and correction sidecars",
                thresholdWorkbench.TrySaveTeachingRecipe(
                    thresholdAppliedRecipePath,
                    out var thresholdSaveMessage)
                && File.Exists(
                    ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(
                        thresholdAppliedRecipePath))
                && File.Exists(
                    ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(
                        thresholdAppliedRecipePath)),
                thresholdSaveMessage);
            using var reopenedThresholdWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(
                    artifactRoot,
                    "recent-threshold-reopened.json"));
            Check(
                "reopen restores committed limits and durable Held-out evidence without execution",
                reopenedThresholdWorkbench.TryOpenTeachingRecipe(
                    thresholdAppliedRecipePath,
                    out var thresholdReopenMessage)
                && reopenedThresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MinimumThickness").Value == "2"
                && reopenedThresholdWorkbench.PipelineSteps.Single()
                    .Parameters.Single(parameter =>
                        parameter.Name == "MaximumThickness").Value == "4"
                && reopenedThresholdWorkbench
                    .ValidationThresholdHeldOutSamples.Count == 1
                 && reopenedThresholdWorkbench.ValidationSetSamples.All(
                     sample => sample.Status == "Pending")
                 && reopenedThresholdWorkbench.ValidationThresholdAssistantStage
                     == ValidationThresholdAssistantStage.Analyze,
                 thresholdReopenMessage);

            var failedDraftDocument = document with
            {
                Name = "Threshold manual correction fixture",
                Steps =
                [
                    document.Steps.Single() with
                    {
                        Parameters = document.Steps.Single().Parameters.Select(
                            parameter => parameter.Name == "MaximumThickness"
                                ? parameter with { Value = "20" }
                                : parameter).ToArray()
                    }
                ]
            };
            var failedDraftRecipePath = Path.Combine(
                artifactRoot,
                "threshold-manual-correction-fixture.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(
                failedDraftRecipePath,
                failedDraftDocument);
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(
                failedDraftRecipePath,
                new ToolRecipeValidationSetDefinition(
                    ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                    failedDraftDocument.Name,
                    failedDraftDocument.Source.ContentSha256!,
                    thresholdResult.Samples.Select(sample =>
                        new ToolRecipeValidationSampleDefinition(
                            sample.Order,
                            sample.SourcePath,
                            sample.Role)).ToArray()));
            using var manualWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(
                    artifactRoot,
                    "recent-threshold-manual-correction.json"));
            Check(
                "failed threshold draft fixture preserves one genuine false accept before correction",
                manualWorkbench.TryOpenTeachingRecipe(
                    failedDraftRecipePath,
                    out var manualOpenMessage)
                && RunThresholdWorkbench(
                    manualWorkbench,
                    rangeCandidate.CandidateId)
                && manualWorkbench.ValidationSetSamples.Count(sample =>
                    sample.Role == ToolRecipeValidationSampleRole.Bad
                    && sample.Status == "Pass") == 1,
                manualOpenMessage);
            manualWorkbench.SelectedValidationThresholdCandidate =
                manualWorkbench.ValidationThresholdCandidates.Single(
                    candidate =>
                        candidate.CandidateId == rangeCandidate.CandidateId);
            var manualBeforeSummary = manualWorkbench.ValidationSetSummary;
            manualWorkbench.ReviewValidationThresholdCandidateCommand.Execute(
                null);
            manualWorkbench.ApplyValidationThresholdCandidateCommand.Execute(
                null);
            var manualDraft =
                (ThicknessStepProperties)manualWorkbench
                    .SelectedStepPropertyDraft!;
            manualDraft.MinimumThickness = 1.5;
            manualDraft.MaximumThickness = 4.5;
            manualWorkbench.MarkSelectedStepParameterDraftDirty();
            Check(
                "operator changes the suggested draft and commits through ordinary PropertyGrid Apply",
                manualWorkbench.TryApplySelectedStepParameterDraft(
                    out var manualApplyMessage)
                && manualWorkbench
                    .IsValidationThresholdManualCorrectionCommitted
                && !manualWorkbench
                    .IsValidationThresholdDevelopmentValidated
                && manualWorkbench.PipelineSteps.Single().Parameters.Single(
                    parameter =>
                        parameter.Name == "MinimumThickness").Value == "1.5"
                && manualWorkbench.PipelineSteps.Single().Parameters.Single(
                    parameter =>
                        parameter.Name == "MaximumThickness").Value == "4.5"
                && manualWorkbench.ValidationSetSummary
                    == manualBeforeSummary
                && manualWorkbench
                    .ValidationThresholdDevelopmentSamples.Count == 0
                && manualWorkbench.ValidationThresholdHeldOutSamples.Count
                    == 0,
                manualApplyMessage);
            Check(
                "manual correction locks Held-out until explicit development revalidation",
                manualWorkbench
                    .RevalidateValidationThresholdCorrectionCommand.CanExecute(
                        null)
                && !manualWorkbench
                    .ReplayValidationThresholdHeldOutCommand.CanExecute(null),
                manualWorkbench.ValidationThresholdCorrectionSummary);
            manualWorkbench.RevalidateValidationThresholdCorrectionAsync()
                .GetAwaiter().GetResult();
            Check(
                "explicit development revalidation records one before mismatch and zero after",
                manualWorkbench.IsValidationThresholdDevelopmentValidated
                && manualWorkbench.ValidationThresholdDevelopmentSamples.Count
                    == 8
                && manualWorkbench.ValidationThresholdDevelopmentSamples.Count(
                    sample =>
                        sample.Stage == "Before"
                        && sample.ExpectedMatch == "Mismatch") == 1
                && manualWorkbench.ValidationThresholdDevelopmentSamples.All(
                    sample =>
                        sample.Stage != "After"
                        || sample.ExpectedMatch == "Match")
                && manualWorkbench.ValidationThresholdHeldOutSamples.Count
                    == 0
                && manualWorkbench.ValidationSetSummary
                    == manualBeforeSummary,
                manualWorkbench.ValidationThresholdCorrectionSummary);
            Check(
                "Held-out replay unlocks only after corrected development evidence passes",
                manualWorkbench.ReplayValidationThresholdHeldOutCommand
                    .CanExecute(null),
                manualWorkbench.ValidationThresholdCorrectionSummary);
            manualWorkbench.ReplayValidationThresholdHeldOutAsync()
                .GetAwaiter().GetResult();
            var manualEvidence =
                ToolRecipeThresholdCorrectionEvidenceStore.LoadForRecipe(
                    failedDraftRecipePath);
            Check(
                "separate Held-out replay persists exact before suggested manual after and Held-out evidence",
                manualEvidence?.ManualCorrection is
                {
                    BeforeMismatchCount: 1,
                    AfterMismatchCount: 0,
                    BeforeDevelopmentSamples.Count: 4,
                    AfterDevelopmentSamples.Count: 4,
                    ParameterChanges.Count: 2
                }
                && manualEvidence.ManualCorrection.ParameterChanges.Select(
                        change => change.ManualValue)
                    .SequenceEqual(["1.5", "4.5"])
                && manualEvidence.HeldOutSamples.Count == 1
                && manualEvidence.HeldOutSamples.Single().Status
                    == ResultStatus.Pass,
                manualWorkbench.ValidationThresholdCorrectionSummary);
            var savedManualRecipePath = Path.Combine(
                artifactRoot,
                "threshold-manual-correction-applied.ov3d-recipe.json");
            Check(
                "manual correction recipe save carries the durable evidence sidecar",
                manualWorkbench.TrySaveTeachingRecipe(
                    savedManualRecipePath,
                    out var manualSaveMessage)
                && File.Exists(
                    ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(
                        savedManualRecipePath)),
                manualSaveMessage);
            using var reopenedManualWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(
                    artifactRoot,
                    "recent-threshold-manual-reopen.json"));
            Check(
                "manual correction reopens without execution and distinguishes suggested from committed values",
                reopenedManualWorkbench.TryOpenTeachingRecipe(
                    savedManualRecipePath,
                    out var manualReopenMessage)
                && reopenedManualWorkbench
                    .IsValidationThresholdManualCorrectionCommitted
                && reopenedManualWorkbench
                    .ValidationThresholdParameterChanges.Select(change =>
                        change.ManualValue).SequenceEqual(["1.5", "4.5"])
                && reopenedManualWorkbench.ValidationSetSamples.All(sample =>
                    sample.Status == "Pending"),
                manualReopenMessage);

            var unsupported = document with
            {
                Steps =
                [
                    step with
                    {
                        ToolId = "roi-crop",
                        ToolName = "ROI / Crop",
                        MinimumInputCount = 1,
                        InputEntityIds = [source.Id],
                        Parameters = []
                    }
                ]
            };
            Check(
                "tool without an executable adapter is reported, not fabricated",
                !ToolRecipeValidationSetExecution.CanExecute(unsupported, out var unsupportedMessage)
                && !string.IsNullOrWhiteSpace(unsupportedMessage),
                unsupportedMessage);
            Check(
                "fixture recipe remains reopenable",
                ToolRecipeDocumentStore.Load(recipePath).Steps.Count == 1,
                recipePath);

            var graphPackage = Path.GetFullPath(Path.Combine(
                Environment.CurrentDirectory,
                "3D",
                "SyntheticValidation",
                "AffineInspectionPlateV1"));
            var graphRecipePath = Path.Combine(graphPackage, "inspection-recipe.ov3d-recipe.json");
            var graphSourcePath = Path.Combine(graphPackage, "source-affine-inspection-plate-v1.C3D");
            var graphDocument = ToolRecipeDocumentStore.Load(graphRecipePath);
            var graphIdentity = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(graphSourcePath);
            var graphSourceInfo = new FileInfo(graphSourcePath);
            var graphSource = C3DHeightFieldSnapshot.LoadVerified(
                graphSourcePath,
                graphDocument.Source.Id,
                graphDocument.Source.Unit,
                graphDocument.Source.FrameId,
                graphSourceInfo.Length,
                graphIdentity.ContentSha256,
                graphIdentity.GridWidth,
                graphIdentity.GridHeight);
            var graphPassPath = Path.Combine(artifactRoot, "graph-pass.C3D");
            File.Copy(graphSourcePath, graphPassPath, overwrite: true);

            var graphSelections = graphDocument.Selections
                ?? throw new InvalidDataException("Synthetic graph recipe requires authored selections.");
            var graphFailValues = graphSource.Values.ToArray();
            var thicknessStep = graphDocument.Steps.Single(candidate => candidate.ToolId == "thickness");
            var thicknessSelection = graphSelections.Single(candidate =>
                string.Equals(candidate.Id, thicknessStep.InputEntityIds[2], StringComparison.Ordinal));
            AddFinite(graphFailValues, graphSource.Width, thicknessSelection.GridRectangle!, 100);
            var graphFailPath = Path.Combine(artifactRoot, "graph-measurement-fail.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                graphDocument.Source.Id,
                graphSource.Width,
                graphSource.Height,
                graphFailValues).SaveC3D(graphFailPath);

            var graphErrorValues = graphSource.Values.ToArray();
            var firstEdgeStep = graphDocument.Steps.First(candidate => candidate.ToolId == "height-difference-edge");
            var firstEdgeSelection = graphSelections.Single(candidate =>
                string.Equals(candidate.Id, firstEdgeStep.InputEntityIds[1], StringComparison.Ordinal));
            Fill(graphErrorValues, graphSource.Width, firstEdgeSelection.GridRectangle!, double.NaN);
            var graphErrorPath = Path.Combine(artifactRoot, "graph-upstream-error.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                graphDocument.Source.Id,
                graphSource.Width,
                graphSource.Height,
                graphErrorValues).SaveC3D(graphErrorPath);

            Check(
                "full synthetic affine graph is executable",
                ToolRecipeValidationSetExecution.CanExecute(graphDocument, out var graphCapability),
                graphCapability);
            var graphOriginalPath = graphDocument.Source.Path;
            var graphOriginalHash = graphDocument.Source.ContentSha256;
            var graphResult = ToolRecipeValidationSetExecution.Execute(
                graphDocument,
                [graphPassPath, graphFailPath, graphErrorPath]);
            Check(
                "full graph validation completes Pass Fail Error samples",
                graphResult.Samples.Count == 3
                && graphResult.Samples[0].Status == ResultStatus.Pass
                && graphResult.Samples[1].Status == ResultStatus.Fail
                && graphResult.Samples[2].Status == ResultStatus.Error,
                string.Join(",", graphResult.Samples.Select(sample => $"{sample.Order}:{sample.Status}:{sample.Steps.Count}")));
            Check(
                "passing sample reaches every authored tool in order",
                graphResult.Samples[0].Steps.Count == graphDocument.Steps.Count
                && graphResult.Samples[0].Steps.Select(item => item.StepId)
                    .SequenceEqual(graphDocument.Steps.Select(item => item.Id)),
                $"{graphResult.Samples[0].Steps.Count}/{graphDocument.Steps.Count}");
            var affineExecution = graphResult.Samples[0].Execution!;
            var affineThickness = affineExecution.Steps.Single(item => item.StepId == thicknessStep.Id);
            var affineInput = affineExecution.Steps.Single(item => item.OutputEntityId == thicknessStep.InputEntityIds[0]);
            var affineCoverage = (affineThickness.RuntimeOutput as ToolRecipeHeightMeasurementOutput)?.ReferenceCoverage;
            Check("T-Q04 transformed Thickness uses its exact prepared input identity",
                affineCoverage is { InputKind: ThicknessReferenceCoverageInputKind.TransformedHeightField }
                && affineInput.RuntimeOutput is C3DTransformedHeightField
                && affineCoverage.InputEntityId == affineInput.OutputEntityId
                && affineCoverage.InputContentSha256 == affineInput.OutputContentSha256
                && affineCoverage.Zones.Count != 0,
                $"inputKind={affineCoverage?.InputKind} | inputSha256={affineCoverage?.InputContentSha256}");
            VerifyThrownStepStopsWithPriorEvidence(graphDocument, graphSource, graphPassPath, affineExecution, artifactRoot, Check);
            Check(
                "measurement failure preserves later ordered evidence",
                graphResult.Samples[1].Steps.Count == graphDocument.Steps.Count
                && graphResult.Samples[1].Steps[^1].StepId == graphDocument.Steps[^1].Id,
                $"{graphResult.Samples[1].Steps.Count}/{graphDocument.Steps.Count};last={graphResult.Samples[1].Steps.LastOrDefault()?.StepId}");
            Check(
                "upstream error stops dependent graph",
                graphResult.Samples[2].Steps.Count < graphDocument.Steps.Count
                && graphResult.Samples[2].Message.Contains("stopped ordered replay", StringComparison.Ordinal),
                $"{graphResult.Samples[2].Steps.Count}/{graphDocument.Steps.Count};{graphResult.Samples[2].Message}");
            Check(
                "full graph replay leaves authored recipe identity unchanged",
                string.Equals(graphDocument.Source.Path, graphOriginalPath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(graphDocument.Source.ContentSha256, graphOriginalHash, StringComparison.OrdinalIgnoreCase),
                $"{graphDocument.Source.Path} | {graphDocument.Source.ContentSha256}");

            using (var cancellation = new CancellationTokenSource())
            {
                cancellation.Cancel();
                var canceled = false;
                try
                {
                    ToolRecipeValidationSetExecution.Execute(
                        graphDocument,
                        [graphPassPath],
                        cancellation.Token);
                }
                catch (OperationCanceledException)
                {
                    canceled = true;
                }

                Check(
                    "pre-canceled replay exits without a partial result",
                    canceled,
                    canceled ? "OperationCanceledException" : "execution was not canceled");
            }

            var ownerStateChanges = 0;
            var executionOwner = new ToolWorkbenchValidationSetExecutionOwner(
                () => ownerStateChanges++);
            var ownerExecution = executionOwner.ExecuteAsync(
                graphDocument,
                [
                    new ToolRecipeValidationSampleInput(
                        graphPassPath,
                        ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleInput(
                        graphFailPath,
                        ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleInput(
                        graphErrorPath,
                        ToolRecipeValidationSampleRole.HeldOut)
                ],
                new Progress<ToolRecipeValidationProgress>());
            var ownerWasRunning = executionOwner.IsRunning;
            executionOwner.Cancel();
            var ownerCanceled = false;
            try
            {
                ownerExecution.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
                ownerCanceled = true;
            }
            Check(
                "execution owner cancels the active replay and restores idle state",
                ownerWasRunning
                && ownerCanceled
                && !executionOwner.IsRunning
                && ownerStateChanges == 2,
                $"running={ownerWasRunning};canceled={ownerCanceled};idle={!executionOwner.IsRunning};stateChanges={ownerStateChanges}");

            var disposalBoundary = VerifyProgressGateBoundary(graphDocument, graphPassPath,
                disposeWhileBlocked: true, stageCompleted, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
            var disposalOwner = disposalBoundary.Owner;
            var disposalStarted = disposalBoundary.Started;
            var disposalCanceled = disposalBoundary.Canceled;
            lines.Add("GATE-LIFETIME | disposal | " + disposalBoundary.Observation);
            Check(
                "execution owner disposal cancels the active replay idempotently",
                disposalStarted
                && disposalCanceled
                && disposalOwner.IsDisposed
                && !disposalOwner.IsRunning
                && !disposalOwner.CanStart,
                $"started={disposalStarted};canceled={disposalCanceled};disposed={disposalOwner.IsDisposed};running={disposalOwner.IsRunning};canStart={disposalOwner.CanStart}");

            var concurrentBoundary = VerifyProgressGateBoundary(graphDocument, graphPassPath,
                disposeWhileBlocked: false, stageCompleted, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10));
            var gatedOwner = concurrentBoundary.Owner;
            var progressStarted = concurrentBoundary.Started;
            var duplicateRejected = concurrentBoundary.DuplicateRejected;
            lines.Add("GATE-LIFETIME | concurrent | " + concurrentBoundary.Observation);
            Check(
                "validation execution owner rejects a concurrent replay without replacing cancellation state",
                progressStarted
                && duplicateRejected
                && !gatedOwner.IsRunning,
                $"progressStarted={progressStarted};duplicateRejected={duplicateRejected};idle={!gatedOwner.IsRunning}");

            var commandFailureCount = 0;
            var commandOwner = new ToolWorkbenchValidationSetExecutionOwner(() => { });
            var commandCompletion = new TaskCompletionSource<object?>(
                TaskCreationOptions.RunContinuationsAsynchronously);
            var commandStarted = commandOwner.TryStartCommand(
                () => commandCompletion.Task,
                _ => commandFailureCount++);
            var commandDuplicateAccepted = commandOwner.TryStartCommand(
                () => Task.CompletedTask,
                _ => commandFailureCount++);
            Check(
                "validation command owner admits one command and rejects a duplicate",
                commandStarted
                && !commandDuplicateAccepted
                && commandOwner.IsCommandRunning,
                $"started={commandStarted};duplicateAccepted={commandDuplicateAccepted};running={commandOwner.IsCommandRunning}");

            commandOwner.Dispose();
            commandCompletion.TrySetException(new InvalidOperationException("late validation command failure"));
            Task.Delay(25).GetAwaiter().GetResult();
            Check(
                "validation command owner suppresses late failure after disposal",
                commandOwner.IsDisposed
                && !commandOwner.IsCommandRunning
                && commandFailureCount == 0,
                $"disposed={commandOwner.IsDisposed};running={commandOwner.IsCommandRunning};failureCount={commandFailureCount}");

            var completedCommandOwner = new ToolWorkbenchValidationSetExecutionOwner(() => { });
            var completedCommandStarted = completedCommandOwner.TryStartCommand(
                () => Task.CompletedTask,
                _ => commandFailureCount++);
            SpinWait.SpinUntil(
                () => !completedCommandOwner.IsCommandRunning,
                TimeSpan.FromSeconds(1));
            var restartedCommand = completedCommandOwner.TryStartCommand(
                () => Task.CompletedTask,
                _ => commandFailureCount++);
            Check(
                "validation command owner releases and reuses a completed slot",
                completedCommandStarted
                && !completedCommandOwner.IsCommandRunning
                && restartedCommand
                && commandFailureCount == 0,
                $"started={completedCommandStarted};running={completedCommandOwner.IsCommandRunning};restarted={restartedCommand};failureCount={commandFailureCount}");
            completedCommandOwner.Dispose();

            using var workbench = new ToolWorkbenchViewModel(Path.Combine(artifactRoot, "recent-validation-set.json"));
            Check(
                "workbench reopens the full graph recipe",
                workbench.TryOpenTeachingRecipe(graphRecipePath, out var openMessage),
                openMessage);
            var workbenchSourcePath = workbench.Source.Path;
            Check(
                "current recipe input stages as one pending sample without execution",
                workbench.AddCurrentSourceToValidationSetCommand.CanExecute(null)
                && StageCurrentSource(workbench, graphSourcePath),
                $"count={workbench.ValidationSetAllCount};status={workbench.ValidationSetSamples.FirstOrDefault()?.Status};source={workbench.ValidationSetSamples.FirstOrDefault()?.SourcePath}");
            workbench.SetValidationSetSources([graphPassPath, graphFailPath, graphErrorPath]);
            SetRole(
                workbench,
                graphPassPath,
                ToolRecipeValidationSampleRole.Good);
            SetRole(
                workbench,
                graphFailPath,
                ToolRecipeValidationSampleRole.Bad);
            SetRole(
                workbench,
                graphErrorPath,
                ToolRecipeValidationSampleRole.HeldOut);
            Check(
                "role assignment is sidecar-only and keeps evidence collapsed",
                !workbench.IsDirty
                && workbench.IsValidationSetDefinitionDirty
                && workbench.HasUncommittedRecipeChanges
                && !workbench.IsValidationEvidenceExpanded
                && workbench.ValidationSetSamples.All(sample =>
                    sample.Status == "Pending")
                && !workbench.HasValidationSetIssues
                && workbench.IsSelectedValidationRoleHeldOut
                && !workbench.HasValidationEvidence
                && !workbench.HasValidationThresholdCandidates,
                $"recipeDirty={workbench.IsDirty};manifestDirty={workbench.IsValidationSetDefinitionDirty};unsaved={workbench.HasUncommittedRecipeChanges};expanded={workbench.IsValidationEvidenceExpanded};pending={workbench.ValidationSetSamples.Count(sample => sample.Status == "Pending")};issues={workbench.HasValidationSetIssues};heldOutSelected={workbench.IsSelectedValidationRoleHeldOut};evidence={workbench.HasValidationEvidence};candidates={workbench.HasValidationThresholdCandidates}");
            var workbenchRun = workbench.RunValidationSetAsync();
            var ownerRunningStateObserved = workbench.IsValidationSetRunning
                && workbench.CancelValidationSetCommand.CanExecute(null);
            workbenchRun.GetAwaiter().GetResult();
            Check(
                "workbench projects the execution owner's running and cancel state",
                ownerRunningStateObserved
                && !workbench.IsValidationSetRunning
                && !workbench.CancelValidationSetCommand.CanExecute(null),
                $"runningObserved={ownerRunningStateObserved};runningAfter={workbench.IsValidationSetRunning};cancelAfter={workbench.CancelValidationSetCommand.CanExecute(null)}");
            Check(
                "workbench exposes Pass Fail Error counts and selects the first issue",
                workbench.ValidationSetAllCount == 3
                && workbench.ValidationSetPassCount == 1
                && workbench.ValidationSetFailCount == 1
                && workbench.ValidationSetErrorCount == 1
                && workbench.HasValidationSetIssues
                && workbench.SelectedValidationSetSample?.Status == "Fail",
                $"{workbench.ValidationSetAllCount}/{workbench.ValidationSetPassCount}/{workbench.ValidationSetFailCount}/{workbench.ValidationSetErrorCount};issues={workbench.HasValidationSetIssues};selected={workbench.SelectedValidationSetSample?.Status}");
            Check(
                "selected failed step retains metric and overlay evidence",
                workbench.SelectedValidationSetStep is { Metrics.Count: > 0, Overlays.Count: > 0 },
                $"step={workbench.SelectedValidationSetStep?.ToolName};metrics={workbench.SelectedValidationSetStep?.Metrics.Count};overlays={workbench.SelectedValidationSetStep?.Overlays.Count}");
            using var navigationShell = new ShellMainWindowViewModel(
                recentRecipesPath: Path.Combine(
                    artifactRoot,
                    "recent-validation-teach-navigation.json"));
            Check(
                "failure navigation fixture opens the same authored graph",
                navigationShell.Workbench.TryOpenTeachingRecipe(
                    graphRecipePath,
                    out var navigationOpenMessage),
                navigationOpenMessage);
            navigationShell.Workbench.SelectedValidationSetSample =
                workbench.SelectedValidationSetSample;
            navigationShell.Workbench.SelectedValidationSetStep =
                workbench.SelectedValidationSetStep;
            navigationShell.SelectWorkspaceCommand.Execute(
                ShellWorkspaceMode.Inspect);
            var navigationDirtyBefore = navigationShell.Workbench.IsDirty;
            var navigationStepCountBefore =
                navigationShell.Workbench.PipelineSteps.Count;
            var navigationSourceBefore =
                navigationShell.Workbench.Source.Path;
            var navigationSummaryBefore =
                navigationShell.Workbench.ValidationSetSummary;
            var selectedFailureStepId =
                navigationShell.Workbench.SelectedValidationSetStep?.StepId;
            var canOpenFailureInTeach =
                navigationShell.OpenSelectedValidationIssueInTeachCommand
                    .CanExecute(null);
            navigationShell.OpenSelectedValidationIssueInTeachCommand
                .Execute(null);
            Check(
                "selected failure opens its owning step in Teach without edit or execution",
                canOpenFailureInTeach
                && navigationShell.IsTeachWorkspaceSelected
                && string.Equals(
                    navigationShell.Workbench.SelectedPipelineStep?.Id,
                    selectedFailureStepId,
                    StringComparison.OrdinalIgnoreCase)
                && navigationShell.Workbench.IsDirty == navigationDirtyBefore
                && navigationShell.Workbench.PipelineSteps.Count
                    == navigationStepCountBefore
                && string.Equals(
                    navigationShell.Workbench.Source.Path,
                    navigationSourceBefore,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    navigationShell.Workbench.ValidationSetSummary,
                    navigationSummaryBefore,
                    StringComparison.Ordinal)
                && !navigationShell.Workbench.IsValidationSetRunning
                && !navigationShell.Workbench.IsSelectedStepPreviewRunning,
                $"canOpen={canOpenFailureInTeach};stage={navigationShell.SelectedWorkspaceMode};selected={navigationShell.Workbench.SelectedPipelineStep?.Id};dirty={navigationDirtyBefore}->{navigationShell.Workbench.IsDirty};steps={navigationStepCountBefore}->{navigationShell.Workbench.PipelineSteps.Count};validationRunning={navigationShell.Workbench.IsValidationSetRunning};previewRunning={navigationShell.Workbench.IsSelectedStepPreviewRunning}");
            Check(
                "workbench exposes role counts and labeled distributions",
                workbench.ValidationSetGoodCount == 1
                && workbench.ValidationSetBadCount == 1
                && workbench.ValidationSetHeldOutCount == 1
                && workbench.ValidationEvidenceDistributions.Count > 0,
                $"{workbench.ValidationSetGoodCount}/{workbench.ValidationSetBadCount}/{workbench.ValidationSetHeldOutCount};distributions={workbench.ValidationEvidenceDistributions.Count}");
            Check(
                "full graph keeps validation evidence while rejecting an unsupported threshold workload",
                workbench.HasValidationThresholdAssistantAnalysis
                && !workbench.HasValidationThresholdCandidates
                && workbench.ValidationThresholdSummary.Contains("64 development metric groups", StringComparison.Ordinal)
                && workbench.ValidationEvidenceDistributions.Count > 0,
                $"candidates={workbench.ValidationThresholdCandidates.Count}; summary={workbench.ValidationThresholdSummary}; distributions={workbench.ValidationEvidenceDistributions.Count}");

            // Full ordered-graph validation stays above and below this block.
            // Candidate review uses the existing one-step fixture, whose16
            // groups are inside the retained64-group threshold-analysis limit.
            using var reviewWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(artifactRoot, "recent-threshold-review.json"));
            if (!reviewWorkbench.TryOpenTeachingRecipe(recipePath, out var thresholdOpenMessage))
                throw new InvalidDataException(thresholdOpenMessage);
            reviewWorkbench.SetValidationSetSources([passPath, failPath]);
            SetRole(reviewWorkbench, passPath, ToolRecipeValidationSampleRole.Good);
            SetRole(reviewWorkbench, failPath, ToolRecipeValidationSampleRole.Bad);
            reviewWorkbench.RunValidationSetAsync().GetAwaiter().GetResult();

            Check(
                "workbench exposes review-only candidates and exact sample decisions",
                reviewWorkbench.ValidationThresholdCandidates.Count >= 2
                && reviewWorkbench.SelectedValidationThresholdCandidate is not null
                && reviewWorkbench.SelectedValidationThresholdDecisions.Count == 2
                && !reviewWorkbench.IsValidationThresholdExpanded,
                $"candidates={reviewWorkbench.ValidationThresholdCandidates.Count};decisions={reviewWorkbench.SelectedValidationThresholdDecisions.Count};expanded={reviewWorkbench.IsValidationThresholdExpanded}");
            var beforeThresholdSelectionSource = reviewWorkbench.Source.Path;
            var beforeThresholdSelectionSummary =
                reviewWorkbench.ValidationSetSummary;
            var beforeThresholdSelectionDirty = reviewWorkbench.IsDirty;
            reviewWorkbench.SelectedValidationThresholdCandidate =
                reviewWorkbench.ValidationThresholdCandidates.Skip(1).First();
            Check(
                "candidate selection is view-only and does not execute or edit",
                string.Equals(
                    reviewWorkbench.Source.Path,
                    beforeThresholdSelectionSource,
                    StringComparison.OrdinalIgnoreCase)
                && reviewWorkbench.IsDirty == beforeThresholdSelectionDirty
                && string.Equals(
                    reviewWorkbench.ValidationSetSummary,
                    beforeThresholdSelectionSummary,
                    StringComparison.Ordinal)
                && reviewWorkbench.SelectedValidationThresholdDecisions.Count == 2,
                $"sourceSame={string.Equals(reviewWorkbench.Source.Path, beforeThresholdSelectionSource, StringComparison.OrdinalIgnoreCase)};dirty={beforeThresholdSelectionDirty}->{reviewWorkbench.IsDirty};summarySame={string.Equals(reviewWorkbench.ValidationSetSummary, beforeThresholdSelectionSummary, StringComparison.Ordinal)}");

            workbench.SetValidationSetFilterCommand.Execute("Fail");
            Check(
                "status filter reduces the visible sample list",
                workbench.ValidationSetSamples.Count == 1
                && workbench.ValidationSetSamples[0].Status == "Fail",
                $"{workbench.ValidationSetFilter};visible={workbench.ValidationSetSamples.Count}");
            workbench.SetValidationSetFilterCommand.Execute("All");
            workbench.NextValidationSetIssueCommand.Execute(null);
            var movedToError = workbench.SelectedValidationSetSample?.Status == "Error";
            workbench.PreviousValidationSetIssueCommand.Execute(null);
            Check(
                "issue navigation moves between Fail and Error",
                movedToError && workbench.SelectedValidationSetSample?.Status == "Fail",
                $"nextError={movedToError};previous={workbench.SelectedValidationSetSample?.Status}");

            var comparisonRequested = false;
            workbench.ValidationSetComparisonRequested += (_, _) => comparisonRequested = true;
            workbench.OpenValidationSetComparisonCommand.Execute(null);
            Check(
                "selected failure opens a read-only source comparison",
                comparisonRequested
                && string.Equals(workbench.CompareSlotAArtifactId, graphDocument.Source.Id, StringComparison.Ordinal)
                && workbench.GetCompareCandidate(workbench.CompareSlotBArtifactId)?.C3DPath == graphFailPath,
                $"requested={comparisonRequested};A={workbench.CompareSlotAArtifactId};B={workbench.CompareSlotBArtifactId}");
            Check(
                "analysis workflow leaves the authored source unchanged",
                string.Equals(workbench.Source.Path, workbenchSourcePath, StringComparison.OrdinalIgnoreCase)
                && string.Equals(workbench.Source.Path, graphSourcePath, StringComparison.OrdinalIgnoreCase),
                workbench.Source.Path);

            var savedGraphRecipe = Path.Combine(
                artifactRoot,
                "saved-labeled-validation.ov3d-recipe.json");
            Check(
                "workbench save writes a durable role sidecar",
                workbench.TrySaveTeachingRecipe(
                    savedGraphRecipe,
                    out var saveMessage)
                && File.Exists(
                    ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(
                        savedGraphRecipe)),
                saveMessage);
            using var reopenedWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(artifactRoot, "recent-reopened-validation-set.json"));
            Check(
                "workbench reopen restores roles without execution",
                reopenedWorkbench.TryOpenTeachingRecipe(
                    savedGraphRecipe,
                    out var reopenMessage)
                && reopenedWorkbench.ValidationSetSamples.Select(sample =>
                        sample.Role)
                    .SequenceEqual(
                    [
                        ToolRecipeValidationSampleRole.Good,
                        ToolRecipeValidationSampleRole.Bad,
                        ToolRecipeValidationSampleRole.HeldOut
                    ])
                && reopenedWorkbench.ValidationSetSamples.All(sample =>
                    sample.Status == "Pending")
                && !reopenedWorkbench.HasValidationEvidence
                && !reopenedWorkbench.HasValidationThresholdCandidates,
                reopenMessage);

            var hadValidationEvidenceBeforeDispose =
                workbench.HasValidationEvidence
                && !workbench.HasValidationThresholdCandidates;
            var hadThresholdWorkflowStateBeforeDispose =
                reviewWorkbench.HasValidationThresholdAssistantAnalysis
                && reviewWorkbench.HasValidationThresholdCandidates;
            workbench.Dispose();
            workbench.Dispose();
            reviewWorkbench.Dispose();
            reviewWorkbench.Dispose();
            navigationShell.Dispose();
            reopenedWorkbench.Dispose();
            Check(
                "workbench disposal releases Validation Set execution state idempotently",
                hadValidationEvidenceBeforeDispose
                && !workbench.HasValidationEvidence
                && !workbench.IsValidationSetRunning
                && !workbench.CancelValidationSetCommand.CanExecute(null)
                && !workbench.RunValidationSetCommand.CanExecute(null),
                $"before={hadValidationEvidenceBeforeDispose};running={workbench.IsValidationSetRunning};cancel={workbench.CancelValidationSetCommand.CanExecute(null)};run={workbench.RunValidationSetCommand.CanExecute(null)}");
            Check(
                "workbench disposal releases Validation Threshold workflow state idempotently",
                hadThresholdWorkflowStateBeforeDispose
                && !reviewWorkbench.HasValidationEvidence
                && !reviewWorkbench.HasValidationThresholdCandidates
                && !reviewWorkbench.HasValidationThresholdAssistantAnalysis
                && !reviewWorkbench.HasValidationThresholdAssistantProposal
                && !reviewWorkbench.HasValidationThresholdParameterChanges
                && !reviewWorkbench.HasValidationThresholdHeldOutEvidence
                && !reviewWorkbench.HasValidationThresholdDevelopmentEvidence
                && !reviewWorkbench.ProposeValidationThresholdCandidateCommand.CanExecute(null)
                && !reviewWorkbench.ReviewValidationThresholdCandidateCommand.CanExecute(null)
                && !reviewWorkbench.CancelValidationThresholdReviewCommand.CanExecute(null)
                && !reviewWorkbench.ApplyValidationThresholdCandidateCommand.CanExecute(null)
                && !reviewWorkbench.RevalidateValidationThresholdCorrectionCommand.CanExecute(null)
                && !reviewWorkbench.ReplayValidationThresholdHeldOutCommand.CanExecute(null),
                $"before={hadThresholdWorkflowStateBeforeDispose};evidence={reviewWorkbench.HasValidationEvidence};candidates={reviewWorkbench.HasValidationThresholdCandidates};analysis={reviewWorkbench.HasValidationThresholdAssistantAnalysis};proposal={reviewWorkbench.HasValidationThresholdAssistantProposal};parameterChanges={reviewWorkbench.HasValidationThresholdParameterChanges};heldOut={reviewWorkbench.HasValidationThresholdHeldOutEvidence};development={reviewWorkbench.HasValidationThresholdDevelopmentEvidence}");
        }
        catch (ValidationGateIncompleteException)
        {
            throw; // Retain outstanding tasks/events; no partial report or cleanup-success claim.
        }
        catch (Exception exception)
        {
            Check("unhandled verification exception", false, exception.ToString());
        }

        Directory.CreateDirectory(GetReportDirectory(reportPath));
        File.WriteAllLines(reportPath, lines);
        summary = $"Validation Set verification: {passed}/{total} passed | {Path.GetFullPath(reportPath)}";
        return total > 0 && passed == total;
    }

    internal sealed record ValidationGateObservation(
        bool Started, bool Released, bool OwnerDisposed, int TrackedTasks,
        int PendingTasks, bool EntryHandleClosed, bool ReleaseHandleClosed);

    internal sealed record ValidationGateResult(
        ToolWorkbenchValidationSetExecutionOwner Owner, bool Started,
        bool Canceled, bool DuplicateRejected, ValidationGateObservation Observation);

    private sealed class BlockingValidationProgress(
        ManualResetEventSlim entered, ManualResetEventSlim release,
        TimeSpan maximumWait) : IProgress<ToolRecipeValidationProgress>
    {
        public void Report(ToolRecipeValidationProgress value)
        {
            if (value.CompletedStatus is null)
            {
                entered.Set();
                if (!release.Wait(maximumWait))
                    throw new TimeoutException("Owned Validation Set progress gate was not released within its finite safety bound.");
            }
        }
    }

    internal sealed class ValidationGateIncompleteException : TimeoutException
    {
        private readonly ValidationGateState state;
        internal ValidationGateIncompleteException(ValidationGateState state, Exception? failure)
            : base("Validation Set gate tasks did not settle; retain owner, events and fixture, never report cleanup success.", failure)
        { this.state = state; Data["ValidationGateObservation"] = state.Observe(); }
        internal ValidationGateObservation Observation => state.Observe();
        internal bool TryObserveCleanup(TimeSpan timeout)
        {
            if (timeout <= TimeSpan.Zero) return false;
            Exception? failure = null;
            var settled = state.Finish(cancel: true, timeout, ref failure);
            Data["ValidationGateObservation"] = state.Observe();
            if (failure is not null) Data["LateCleanupFailure"] = failure;
            return settled && failure is null;
        }
    }

    internal sealed class ValidationGateState
    {
        internal readonly ToolWorkbenchValidationSetExecutionOwner Owner = new(() => { });
        internal readonly ManualResetEventSlim Entered = new();
        internal readonly ManualResetEventSlim Release = new();
        internal readonly List<Task> Tasks = [];
        internal readonly Microsoft.Win32.SafeHandles.SafeWaitHandle EntryHandle;
        internal readonly Microsoft.Win32.SafeHandles.SafeWaitHandle ReleaseHandle;
        internal Task? Primary;
        internal Task? ObservedDuplicateRejection;
        internal bool Started, Released, Canceled;
        internal ValidationGateState()
        { EntryHandle = Entered.WaitHandle.SafeWaitHandle; ReleaseHandle = Release.WaitHandle.SafeWaitHandle; }
        internal ValidationGateObservation Observe() => new(Started, Released, Owner.IsDisposed,
            Tasks.Count, Tasks.Count(task => !task.IsCompleted), EntryHandle.IsClosed, ReleaseHandle.IsClosed);
        internal bool Finish(bool cancel, TimeSpan timeout, ref Exception? failure)
        {
            // Release before any disposal/wait. An unexpected assertion or
            // callback must not strand the worker inside IProgress.Report.
            try { if (!Released) { Release.Set(); Released = true; } }
            catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            if (cancel)
            {
                try { Owner.Dispose(); }
                catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            foreach (var task in Tasks)
            {
                if (ReferenceEquals(task, ObservedDuplicateRejection) && task.IsCompleted) continue;
                var remaining = timeout - clock.Elapsed;
                if (!task.IsCompleted && remaining <= TimeSpan.Zero) continue;
                try { task.WaitAsync(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero).GetAwaiter().GetResult(); }
                catch (TimeoutException) when (!task.IsCompleted) { }
                catch (OperationCanceledException) when (ReferenceEquals(task, Primary) && cancel) { Canceled = true; }
                catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            }
            if (Tasks.Any(task => !task.IsCompleted))
            {
                // Cancellation is a request. Leave events alive until the
                // actual tracked work completes, preserving late observation.
                try { Owner.Dispose(); }
                catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
                return false;
            }
            try { Owner.Dispose(); }
            catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            try { if (!EntryHandle.IsClosed) Entered.Dispose(); }
            catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            try { if (!ReleaseHandle.IsClosed) Release.Dispose(); }
            catch (Exception exception) { failure = CombineGateFailure(failure, exception); }
            return EntryHandle.IsClosed && ReleaseHandle.IsClosed;
        }
    }

    private static Exception CombineGateFailure(Exception? first, Exception next) => first is null ? next
        : ReferenceEquals(first, next) ? first : new AggregateException("Validation Set gate work or cleanup failed.", first, next);

    internal static ValidationGateResult VerifyProgressGateBoundary(
        ToolRecipeDocument document, string sourcePath, bool disposeWhileBlocked,
        Action<string>? stageCompleted, TimeSpan entryTimeout, TimeSpan settleTimeout)
    {
        if (entryTimeout <= TimeSpan.Zero || settleTimeout <= TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(entryTimeout));
        var state = new ValidationGateState(); Exception? failure = null; bool duplicateRejected = false, settled = false;
        try
        {
            var progress = new BlockingValidationProgress(state.Entered, state.Release,
                entryTimeout + settleTimeout + TimeSpan.FromSeconds(5));
            var samples = new[] { new ToolRecipeValidationSampleInput(sourcePath, ToolRecipeValidationSampleRole.Good) };
            var primary = state.Owner.ExecuteAsync(document, samples, progress);
            state.Primary = primary; state.Tasks.Add(primary);
            state.Started = state.Entered.Wait(entryTimeout);
            if (state.Started) stageCompleted?.Invoke(disposeWhileBlocked ? "disposal-gate-entered" : "concurrent-gate-entered");
            if (disposeWhileBlocked)
            {
                state.Owner.Dispose();
                state.Owner.Dispose();
            }
            else if (state.Started)
            {
                var duplicate = state.Owner.ExecuteAsync(document, samples, new Progress<ToolRecipeValidationProgress>());
                state.Tasks.Add(duplicate);
                try { duplicate.WaitAsync(settleTimeout).GetAwaiter().GetResult(); }
                catch (InvalidOperationException)
                { duplicateRejected = true; state.ObservedDuplicateRejection = duplicate; }
            }
        }
        catch (Exception exception) { failure = exception; }
        finally
        {
            settled = state.Finish(disposeWhileBlocked || failure is not null, settleTimeout, ref failure);
        }
        if (!settled) throw new ValidationGateIncompleteException(state, failure);
        var observation = state.Observe();
        if (failure is not null)
        {
            failure.Data["ValidationGateObservation"] = observation;
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
        return new(state.Owner, state.Started, state.Canceled, duplicateRejected, observation);
    }


    private static void VerifySourceSuitability(
        ToolRecipeDocument document, string passPath, string artifactRoot, Action<string, bool, string> check)
    {
        var reference = document.Selections![0];
        var measurement = document.Selections![1];
        var source = document.Source;
        var passBinding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(passPath);
        foreach (var (label, staleBinding) in new[]
        {
            ("SHA-256", reference.SourceBinding with { ContentSha256 = passBinding.ContentSha256 }),
            ("grid", reference.SourceBinding with { GridWidth = reference.SourceBinding.GridWidth + 1 })
        })
        {
            var stale = document with { Selections = [reference with { SourceBinding = staleBinding }, measurement] };
            var ready = ToolRecipeValidationSetExecution.CanExecute(stale, out var message);
            var execution = ToolRecipeOrderedGraphExecution.Execute(stale, passPath);
            check($"T-Q01 stale raw teaching {label} is rejected before sample rebinding",
                ToolRecipeValidator.Validate(stale).IsValid && !ready
                && message.Contains("stale teaching binding", StringComparison.Ordinal)
                && message.Contains(reference.Id, StringComparison.Ordinal)
                && execution.Status == ResultStatus.Error && execution.Steps.Count == 0
                && execution.SourceContentSha256.Length == 0 && execution.ReboundDocument == stale,
                $"{execution.Status} | {message}");
        }

        var passSnapshot = C3DHeightFieldSnapshot.LoadVerified(
            passPath, source.Id, source.Unit, source.FrameId, new FileInfo(passPath).Length,
            passBinding.ContentSha256, passBinding.GridWidth, passBinding.GridHeight);
        var passQuality = C3DSourceQualityAnalyzer.Create(passSnapshot);
        foreach (var (label, inconsistentQuality) in new[]
        {
            ("frame", passQuality with { Coordinates = passQuality.Coordinates with { FrameId = "frame.other" } }),
            ("unit", passQuality with { Coordinates = passQuality.Coordinates with { Unit = "mm" } }),
            ("format", passQuality with { Source = passQuality.Source with { Format = "PLY" } }),
            ("coverage counts", passQuality with
            {
                Coverage = passQuality.Coverage with { ValidSampleCount = 15, MissingSampleCount = 1 }
            }),
            ("coverage ratios", passQuality with
            {
                Coverage = passQuality.Coverage with { ValidRatio = 0.75, MissingRatio = 0.25 }
            }),
            ("missing coverage", passQuality with { Coverage = null! }),
            ("missing source", passQuality with { Source = null! }),
            ("missing coordinates", passQuality with { Coordinates = null! })
        })
        {
            var execution = ToolRecipeOrderedGraphExecution.Execute(document, passPath, inconsistentQuality);
            check($"T-Q01 same-grid Source Quality with inconsistent {label} is rejected",
                execution.Status == ResultStatus.Error && execution.Steps.Count == 0
                && execution.Message.Contains("Existing Source Quality", StringComparison.Ordinal),
                $"{execution.Status} | {execution.Message}");
        }
        var acceptedQuality = ToolRecipeOrderedGraphExecution.Execute(document, passPath, passQuality);
        check("T-Q01 supplied matching Source Quality remains usable",
            acceptedQuality.Status == ResultStatus.Pass && acceptedQuality.SourceQuality == passQuality,
            $"{acceptedQuality.Status} | {acceptedQuality.Message}");

        var missingReferencePath = Path.Combine(artifactRoot, "sample-reference-missing.C3D");
        var values = passSnapshot.Values.ToArray();
        Fill(values, passSnapshot.Width, reference.GridRectangle!, double.NaN);
        C3DHeightFieldSnapshot.CreateForVerification(source.Id, 4, 4, values).SaveC3D(missingReferencePath);
        var recoveryPath = Path.Combine(artifactRoot, "sample-reference-recovery.C3D");
        CreateThicknessFixture(recoveryPath, thickness: 4);
        var replay = ToolRecipeValidationSetExecution.Execute(document, [passPath, missingReferencePath, recoveryPath]);
        var failed = replay.Samples[1];
        var failedStep = failed.Steps.Single();
        check("T-Q01 only the reference ROI is missing and the affected Thickness step returns Error without measurements",
            failed.Status == ResultStatus.Error && failedStep.Status == ResultStatus.Error
            && failed.Execution?.SourceQuality?.Coverage is { ValidSampleCount: 8, MissingSampleCount: 8 }
            && failed.Message.Contains("reference", StringComparison.OrdinalIgnoreCase)
            && failedStep.Metrics.All(metric => !double.IsFinite(metric.Value))
            && failedStep.ColorSnapshot is null,
            $"{failed.Status} | {failed.Message}");

        var recovered = replay.Samples[2];
        ToolRecipeOrderedRunVerification.VerifyValidationStepErrorRecord(failed, artifactRoot, check);
        var recoveredExecution = recovered.Execution!;
        var recoveryBinding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(recoveryPath);
        var recoveredMean = recovered.Steps.Single().Metrics.SingleOrDefault(metric => metric.Name == "Mean")?.Value;
        check("T-Q01 the next compatible sample returns its own identity and new Thickness value",
            recovered.Status == ResultStatus.Pass && recoveredMean is { } mean && Math.Abs(mean - 4) < 1e-9
            && recovered.SourceContentSha256 == recoveryBinding.ContentSha256
            && recovered.SourceContentSha256 != source.ContentSha256
            && recovered.SourceContentSha256 != failed.SourceContentSha256
            && recovered.SourceContentSha256 != replay.Samples[0].SourceContentSha256
            && recoveredExecution.ReboundDocument.Selections!.All(selection =>
                selection.SourceBinding.ContentSha256 == recovered.SourceContentSha256)
            && recoveredExecution.Steps.Single().OutputContentSha256 is { } outputHash
            && outputHash != failed.Execution!.Steps.Single().OutputContentSha256
            && outputHash != replay.Samples[0].Execution!.Steps.Single().OutputContentSha256,
            $"{recovered.Status} | mean {recoveredMean} | source SHA-256 {recovered.SourceContentSha256}");
    }

    private static void VerifyRegionEvidenceUsesActualCapturedHash(
        ToolRecipeDocument document, string passPath, string failPath, string artifactRoot, Action<string, bool, string> check)
    {
        var path = Path.Combine(artifactRoot, "region-evidence-unpinned-repeat.C3D");
        File.Copy(passPath, path, overwrite: true);
        var originalBytes = new FileInfo(path).Length;
        var captured = ToolRecipeValidationSetExecution.Execute(document, [path]);
        var originalSample = captured.Samples.Single();
        var original = ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(document, captured);
        var preservedSteps = original.Where(item => item.Scope == ToolRecipeEvidenceScope.StepMetric).ToArray();
        File.Copy(failPath, path, overwrite: true);
        var current = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(path);
        var reread = ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(document, captured);
        check("T-V01c unpinned execution cannot attribute a same-size replacement to its captured region evidence",
            originalSample.ExpectedSourceSha256 is null && originalSample.Status == ResultStatus.Pass
            && originalSample.SourceContentSha256 != current.ContentSha256 && originalBytes == new FileInfo(path).Length
            && original.Any(item => item.Scope == ToolRecipeEvidenceScope.RegionMetric)
            && preservedSteps.Length > 0 && reread.SequenceEqual(preservedSteps),
            $"captured={originalSample.SourceContentSha256};reread={current.ContentSha256};bytes={originalBytes};steps={preservedSteps.Length};regionsBefore={original.Count - preservedSteps.Length};regionsAfterReplacement={reread.Count(item => item.Scope == ToolRecipeEvidenceScope.RegionMetric)}");

        File.Copy(passPath, path, overwrite: true);
        var unidentified = ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(document,
            captured with { Samples = [originalSample with { SourceContentSha256 = string.Empty, Execution = null }] });
        check("T-V01c missing actual identity withholds reread region metrics and leaves captured step measurements",
            unidentified.Count == preservedSteps.Length && unidentified.All(item => item.Scope == ToolRecipeEvidenceScope.StepMetric)
            && unidentified.Select(item => item.Value).SequenceEqual(preservedSteps.Select(item => item.Value)),
            $"steps={unidentified.Count(item => item.Scope == ToolRecipeEvidenceScope.StepMetric)};regions={unidentified.Count(item => item.Scope == ToolRecipeEvidenceScope.RegionMetric)}");
    }

    private static void VerifyFailedHeldOutPreservesEvidence(ToolWorkbenchViewModel workbench, string recipePath, string heldOutPath,
        string replacementPath, string artifactRoot, Action<string, bool, string> check)
    {
        var evidencePath = ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(recipePath);
        var originalEvidence = File.ReadAllBytes(evidencePath);
        var originalRows = workbench.ValidationThresholdHeldOutSamples.ToArray();
        var originalSource = File.ReadAllBytes(heldOutPath);
        var savePath = Path.Combine(artifactRoot, "threshold-saved-after-refused-replay.ov3d-recipe.json");
        try
        {
            File.Copy(replacementPath, heldOutPath, overwrite: true);
            workbench.ReplayValidationThresholdHeldOutAsync().GetAwaiter().GetResult();
            var retainedRows = workbench.ValidationThresholdHeldOutSamples.SequenceEqual(originalRows);
            var retainedFile = File.ReadAllBytes(evidencePath).SequenceEqual(originalEvidence);
            check("T-V01c invalid Held-out evidence preserves the prior in-memory and saved replay",
                originalRows.Length == 1 && retainedRows && retainedFile
                && workbench.ValidationThresholdCorrectionSummary.StartsWith(OpenVisionLab.OpenVisionLanguageService.CurrentLanguage == OpenVisionLab.OpenVisionLanguage.Korean ? "Test 재검증 실패 · " : "Test replay failed · ", StringComparison.Ordinal),
                $"rowsPreserved={retainedRows};sidecarPreserved={retainedFile};{workbench.ValidationThresholdCorrectionSummary}");
            var saved = workbench.TrySaveTeachingRecipe(savePath, out var saveMessage);
            var savedEvidence = saved ? ToolRecipeThresholdCorrectionEvidenceStore.LoadForRecipe(savePath) : null;
            check("T-V01c ordinary recipe save can still persist the accepted replay while the replacement remains staged",
                saved && savedEvidence?.HeldOutSamples.Single().SampleIdentity == originalRows.Single().SampleIdentity,
                saveMessage);
        }
        finally
        {
            File.WriteAllBytes(heldOutPath, originalSource);
        }

        workbench.ReplayValidationThresholdHeldOutAsync().GetAwaiter().GetResult();
        check("T-V01c explicit Held-out replay recovers after restoring the pinned source bytes",
            workbench.ValidationThresholdHeldOutSamples.SequenceEqual(originalRows)
            && workbench.ValidationThresholdCorrectionSummary.StartsWith(OpenVisionLab.OpenVisionLanguageService.CurrentLanguage == OpenVisionLab.OpenVisionLanguage.Korean ? "Test 재검증 완료 · 임계값 초안 기준 · " : "Test replay complete · Draft thresholds only · ", StringComparison.Ordinal),
            workbench.ValidationThresholdCorrectionSummary);
    }

    private static void VerifyPinnedValidation(
        ToolRecipeDocument document, string passPath, string failPath, string artifactRoot, Action<string, bool, string> check)
    {
        var pinnedPath = Path.Combine(artifactRoot, "pinned-validation-sample.C3D");
        var alternatePath = Path.Combine(artifactRoot, "pinned-test-sample.C3D");
        File.Copy(passPath, pinnedPath, overwrite: true);
        File.Copy(failPath, alternatePath, overwrite: true);
        var originalSha = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(pinnedPath).ContentSha256;
        var alternateSha = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(alternatePath).ContentSha256;
        var recipePath = Path.Combine(artifactRoot, "pinned-validation.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, document);
        var adjustmentLineage = new ToolRecipeValidationSampleLineage("specimen-tuning", "lot-tuning");
        var testLineage = new ToolRecipeValidationSampleLineage("specimen-test", "lot-test");
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath, new ToolRecipeValidationSetDefinition(
            ToolRecipeValidationSetDefinition.CurrentSchemaVersion, document.Name, document.Source.ContentSha256!,
            [new ToolRecipeValidationSampleDefinition(1, pinnedPath, ToolRecipeValidationSampleRole.Good) { Lineage = adjustmentLineage },
                new ToolRecipeValidationSampleDefinition(2, alternatePath, ToolRecipeValidationSampleRole.HeldOut) { Lineage = testLineage }]));
        var manifestPath = ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath);
        var originalManifest = File.ReadAllBytes(manifestPath);
        using var workbench = new ToolWorkbenchViewModel(Path.Combine(artifactRoot, "pinned-validation-recent.json"));
        if (!workbench.TryOpenTeachingRecipe(recipePath, out var openMessage)) throw new InvalidDataException(openMessage);
        var wasUnpinned = workbench.ValidationSetSamples.All(sample => sample.ExpectedSourceSha256 is null && sample.Status == "Pending");
        ToolRecipeValidationSetResult? published = null;
        workbench.ValidationRunCompleted += (_, args) => published = args.Result;
        workbench.RunValidationSetAsync().GetAwaiter().GetResult();
        check("T-V01b explicit Workbench validation learns both verified Pass/Fail pins without write or dirty role state",
            wasUnpinned && !workbench.IsValidationSetDefinitionDirty && originalManifest.SequenceEqual(File.ReadAllBytes(manifestPath))
            && workbench.ValidationSetSamples[0] is { Status: "Pass", ExpectedSourceSha256: not null }
            && workbench.ValidationSetSamples[0].ExpectedSourceSha256 == originalSha
            && workbench.ValidationSetSamples[1] is { Status: "Fail", ExpectedSourceSha256: not null }
            && workbench.ValidationSetSamples[1].ExpectedSourceSha256 == alternateSha,
            $"learned={workbench.ValidationSetSamples[0].ExpectedSourceSha256};test={workbench.ValidationSetSamples[1].ExpectedSourceSha256};dirty={workbench.IsValidationSetDefinitionDirty}");

        File.Copy(failPath, pinnedPath, overwrite: true);
        workbench.RunValidationSetAsync().GetAwaiter().GetResult();
        var rejected = published?.Samples.FirstOrDefault();
        var mismatchAudit = published is null ? null : ToolRecipeValidationContentSeparation.Analyze(published);
        check("T-V01b replacement at the same path never calculates, repins, or enters threshold/content eligibility",
            rejected is { Status: ResultStatus.Error, Steps.Count: 0, SourceContentSha256.Length: 0 }
            && rejected.ExpectedSourceSha256 == originalSha && rejected.RejectedSourceSha256 == alternateSha
            && rejected.Execution?.SourceQuality is null && rejected.Message.Contains("content changed at the saved path", StringComparison.Ordinal)
            && workbench.ValidationSetSamples[0] is { Status: "Error", Steps.Count: 0 }
            && workbench.ValidationSetSamples[0].ExpectedSourceSha256 == originalSha
            && ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(document, published!).All(item => item.SampleOrder != 1)
            && ToolRecipeThresholdCandidateAnalyzer.Analyze(document, published!).DevelopmentSampleCount == 0
            && mismatchAudit is { EligibleForContentSeparatedEvaluation: false, SourceReplacementCount: 1, CrossSplitDuplicateHashCount: 0 },
            $"observed={rejected?.RejectedSourceSha256};stored={rejected?.ExpectedSourceSha256};status={rejected?.Status};reason={rejected?.Message}");

        File.Copy(passPath, pinnedPath, overwrite: true);
        workbench.RunValidationSetAsync().GetAwaiter().GetResult();
        var restored = published?.Samples.FirstOrDefault();
        var restoredAudit = published is null ? null : ToolRecipeValidationContentSeparation.Analyze(published);
        var savedRecipePath = Path.Combine(artifactRoot, "pinned-validation-saved.ov3d-recipe.json");
        var saved = workbench.TrySaveTeachingRecipe(savedRecipePath, out var saveMessage);
        var savedDefinition = saved ? ToolRecipeValidationSetDefinitionStore.LoadForRecipe(savedRecipePath) : null;
        check("T-V01b original bytes recover and explicit save persists the learned pins",
            restored is { Status: ResultStatus.Pass, RejectedSourceSha256: null }
            && restored.ExpectedSourceSha256 == originalSha && restored.SourceContentSha256 == originalSha
            && restoredAudit is { EligibleForContentSeparatedEvaluation: true, SourceReplacementCount: 0 }
            && savedDefinition?.Samples.Select(sample => sample.ExpectedSourceSha256).SequenceEqual([originalSha, alternateSha]) == true,
            $"status={restored?.Status};source={restored?.SourceContentSha256};save={saveMessage}");
        check("T-V02 Workbench explicit validation projects lineage and persists it with learned pins on save",
            published?.Samples.Select(sample => sample.Lineage).SequenceEqual([adjustmentLineage, testLineage]) == true
            && workbench.ValidationSetSamples.Select(row => row.Lineage).SequenceEqual([adjustmentLineage, testLineage])
            && savedDefinition?.Samples.Select(sample => sample.Lineage).SequenceEqual([adjustmentLineage, testLineage]) == true,
            $"adjustment={workbench.ValidationSetSamples[0].Lineage?.SpecimenId};test={workbench.ValidationSetSamples[1].Lineage?.SpecimenId}");

        var duplicatePath = Path.Combine(artifactRoot, "pinned-passing-test-copy.C3D");
        File.Copy(passPath, duplicatePath, overwrite: true);
        var duplicate = ToolRecipeValidationSetExecution.Execute(document,
            [new ToolRecipeValidationSampleInput(pinnedPath, ToolRecipeValidationSampleRole.Good) { ExpectedSourceSha256 = originalSha.ToLowerInvariant() },
                new ToolRecipeValidationSampleInput(duplicatePath, ToolRecipeValidationSampleRole.HeldOut) { ExpectedSourceSha256 = originalSha }]);
        var duplicateAudit = ToolRecipeValidationContentSeparation.Analyze(duplicate);
        check("T-V01b valid case-insensitive pins admit both measurements while identical content disqualifies the split",
            duplicate.Samples.Count == 2 && duplicate.Samples.All(sample => sample.Status == ResultStatus.Pass && !sample.HasSourceIdentityMismatch)
            && !duplicateAudit.EligibleForContentSeparatedEvaluation && duplicateAudit.SourceReplacementCount == 0
            && duplicateAudit.CrossSplitDuplicateHashCount == 1,
            $"status={duplicate.Status};crossSplitDuplicates={duplicateAudit.CrossSplitDuplicateHashCount}");
    }

    private static void VerifyCalibratedReplay(
        ToolRecipeDocument document, string passPath, string artifactRoot, Action<string, bool, string> check)
    {
        var source = document.Source;
        var taughtPath = source.Path!;
        var passBinding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(passPath);
        var calibration = HeightMeasurementEvidence.CalibratedPhysical(
            "sensor.validation", "calibration.validation", source.FrameId, "Isolated sample calibration evidence.");
        var authored = document with
        {
            Source = source with { Unit = "mm", SensorId = calibration.SensorId, MeasurementEvidence = calibration }
        };
        var recipePath = Path.Combine(artifactRoot, "calibrated-fixture.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, authored);
        var pinned = ToolRecipeDocumentStore.Load(recipePath);

        var sameSample = ToolRecipeOrderedGraphExecution.Execute(pinned, taughtPath);
        check("T-Q02 the pinned mm sample can publish its persisted calibration",
            sameSample.Status == ResultStatus.Pass && sameSample.SourceContentSha256 == source.ContentSha256
            && sameSample.SourceQuality?.EffectiveMeasurementEvidence == calibration
            && sameSample.Steps.Single().Result.Metrics.Any(metric => metric.Name == "Mean" && metric.Unit == "mm"),
            $"{sameSample.Status} | {sameSample.Message}");

        var refused = CheckRefusal("another SHA without a sample report", pinned, passPath, passBinding.ContentSha256,
            expectedReason: "pinned recipe source");
        var labeled = ToolRecipeValidationSetExecution.Execute(pinned,
        [
            new ToolRecipeValidationSampleInput(taughtPath, ToolRecipeValidationSampleRole.Good),
            new ToolRecipeValidationSampleInput(passPath, ToolRecipeValidationSampleRole.Bad)
        ]);
        var rejected = labeled.Samples[1];
        var observations = ToolRecipeLabeledEvidenceAnalyzer.CollectObservations(pinned, labeled);
        var regions = observations.Where(item => item.Scope == ToolRecipeEvidenceScope.RegionMetric).ToArray();
        var rejectedValues = ToolRecipeLabeledEvidenceAnalyzer.Analyze(pinned, labeled).Distributions
            .SelectMany(item => item.RoleStatistics)
            .Where(item => item.Role == ToolRecipeValidationSampleRole.Bad).Sum(item => item.ValueCount);
        var candidates = ToolRecipeThresholdCandidateAnalyzer.Analyze(pinned, labeled).Candidates;
        check("T-V01d a rejected calibrated sample retains its SHA without supplying ROI evidence or threshold candidates",
            rejected.Status == ResultStatus.Error && rejected.Steps.Count == 0 && rejected.SourceContentSha256 == passBinding.ContentSha256
            && rejected.Execution is { SourceQuality: null } && !rejected.HasConfirmedSourceIdentity
            && labeled.Samples[0].HasConfirmedSourceIdentity && regions.Length == 4
            && observations.All(item => item.SampleOrder == labeled.Samples[0].Order)
            && rejectedValues == 0 && candidates.Count == 0,
            $"acceptedRegions={regions.Count(item => item.Role == ToolRecipeValidationSampleRole.Good)};rejectedRegions={regions.Count(item => item.Role == ToolRecipeValidationSampleRole.Bad)};rejectedValues={rejectedValues};candidates={candidates.Count}");
        var unpinned = pinned with { Source = pinned.Source with { ContentSha256 = null } };
        CheckRefusal("missing pinned SHA without a sample report", unpinned, taughtPath, source.ContentSha256!,
            expectedReason: "pinned recipe source");
        CheckRefusal("calibrated raw-height even with pinned SHA",
            pinned with { Source = pinned.Source with { Unit = "  RaW-HeIgHt  " } },
            taughtPath, source.ContentSha256!, expectedReason: "raw-height");

        var passSnapshot = C3DHeightFieldSnapshot.LoadVerified(
            passPath, pinned.Source.Id, pinned.Source.Unit, pinned.Source.FrameId, new FileInfo(passPath).Length,
            passBinding.ContentSha256, passBinding.GridWidth, passBinding.GridHeight);
        var passQuality = C3DSourceQualityAnalyzer.Create(
            passSnapshot, measurementEvidence: calibration, sourceSensorId: calibration.SensorId);
        CheckRefusal("a report for the teaching sample on another SHA", pinned, passPath, passBinding.ContentSha256,
            sameSample.SourceQuality);
        foreach (var (label, wrongCalibration) in new[]
        {
            ("different sensor", calibration with { SensorId = "sensor.other" }),
            ("different calibration frame", calibration with { CalibrationFrameId = "frame.other" }),
            ("different calibration ID", calibration with { CalibrationId = "calibration.other" }),
            ("expired calibration", calibration with { ExpiresAtUtc = DateTimeOffset.UnixEpoch })
        })
        {
            CheckRefusal($"sample report with {label}", pinned, passPath, passBinding.ContentSha256,
                passQuality with { MeasurementEvidence = wrongCalibration });
        }
        CheckRefusal("expired authored calibration",
            pinned with { Source = pinned.Source with { MeasurementEvidence = calibration with { ExpiresAtUtc = DateTimeOffset.UnixEpoch } } },
            taughtPath, string.Empty, expectedReason: "expired");

        var recovered = ToolRecipeOrderedGraphExecution.Execute(pinned, passPath, passQuality);
        var unpinnedWithProof = ToolRecipeOrderedGraphExecution.Execute(unpinned, passPath, passQuality);
        check("T-Q02 a matching sample report allows recovery on another SHA with or without the teaching pin",
            recovered.Status == ResultStatus.Pass && unpinnedWithProof.Status == ResultStatus.Pass
            && recovered.SourceQuality == passQuality && unpinnedWithProof.SourceQuality == passQuality
            && recovered.SourceContentSha256 == passBinding.ContentSha256 && recovered.SourceContentSha256 != pinned.Source.ContentSha256
            && recovered.Steps.Single().OutputContentSha256 != sameSample.Steps.Single().OutputContentSha256
            && pinned.Source.Path == taughtPath && pinned.Source.ContentSha256 == source.ContentSha256
            && pinned.Source.MeasurementEvidence == calibration && pinned.Selections!.All(selection =>
                selection.SourceBinding.ContentSha256 == source.ContentSha256),
            $"{recovered.Status} | sample SHA-256 {recovered.SourceContentSha256}");

        var raw = pinned with
        {
            Source = source with { Unit = "raw-height", MeasurementEvidence = HeightMeasurementEvidence.RawHeight() }
        };
        var rawRepeat = ToolRecipeOrderedGraphExecution.Execute(raw, passPath);
        check("T-Q02 an uncalibrated raw-height repeat still runs on another SHA",
            rawRepeat.Status == ResultStatus.Pass && rawRepeat.SourceContentSha256 == passBinding.ContentSha256
            && rawRepeat.SourceQuality?.EffectiveMeasurementEvidence.State == HeightMeasurementEvidenceState.RawHeight
            && rawRepeat.Steps.Single().Result.Metrics.Any(metric => metric.Name == "Mean" && metric.Unit == "raw-height"),
            $"{rawRepeat.Status} | {rawRepeat.Message}");

        ToolRecipeOrderedRunVerification.VerifyCalibratedRunRecords(
            artifactRoot, recipePath, passPath, source, pinned, passBinding, calibration, labeled, refused, recovered, check);

        ToolRecipeOrderedGraphExecutionResult CheckRefusal(
            string label, ToolRecipeDocument recipe, string path, string expectedSha256,
            SourceQualityReport? quality = null, string expectedReason = "Existing Source Quality")
        {
            var failure = ToolRecipeOrderedGraphExecution.Execute(recipe, path, quality);
            check($"T-Q02 rejects {label} before measurement",
                failure.Status == ResultStatus.Error && failure.Steps.Count == 0 && failure.SourceQuality is null
                && failure.SourceContentSha256 == expectedSha256 && ReferenceEquals(failure.ReboundDocument, recipe)
                && failure.Message.Contains(expectedReason, StringComparison.OrdinalIgnoreCase),
                $"{failure.Status} | {failure.Message} | sample SHA-256 {failure.SourceContentSha256}");
            return failure;
        }
    }

    private static void VerifyThicknessReferenceCoverage(
        ToolRecipeDocument template, string artifactRoot, Action<string, bool, string> check)
    {
        var reference = new ToolRecipeGridRectangle(0, 0, 4, 4);
        var measurement = new ToolRecipeGridRectangle(4, 0, 2, 4);
        var checkerboard = Enumerable.Repeat(10.0, 16).Concat(Enumerable.Repeat(14.0, 8)).ToArray();
        var oneSide = (double[])checkerboard.Clone();
        var noReference = (double[])checkerboard.Clone();
        Fill(oneSide, 4, new ToolRecipeGridRectangle(0, 2, 4, 2), double.NaN);
        Fill(noReference, 4, reference, double.NaN);
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
        {
            if ((row + column) % 2 != 0) checkerboard[row * 4 + column] = double.NaN;
        }
        var taughtPath = SaveSample("reference-checkerboard", checkerboard);
        var taughtBinding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(taughtPath);
        var document = template with
        {
            Source = template.Source with
            {
                Path = taughtPath,
                ContentSha256 = taughtBinding.ContentSha256,
                ByteLength = new FileInfo(taughtPath).Length,
                GridWidth = taughtBinding.GridWidth,
                GridHeight = taughtBinding.GridHeight
            },
            Selections =
            [
                template.Selections![0] with { GridRectangle = reference, SourceBinding = taughtBinding },
                template.Selections![1] with { GridRectangle = measurement, SourceBinding = taughtBinding }
            ]
        };
        var recipePath = Path.Combine(artifactRoot, "reference-coverage.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, document);
        var checker = ToolRecipeOrderedGraphExecution.Execute(document, taughtPath);
        var sidePath = SaveSample("reference-one-side-missing", oneSide);
        var asymmetric = ToolRecipeOrderedGraphExecution.Execute(document, sidePath);
        var checkerOutput = Output(checker);
        var asymmetricOutput = Output(asymmetric);
        var checkerCoverage = checkerOutput.ReferenceCoverage!;
        var asymmetricCoverage = asymmetricOutput.ReferenceCoverage!;
        check("T-Q04 the same finite total has distinct reference coverage in four exact bounds",
            checkerCoverage.Zones.SequenceEqual([
                new(new(0, 0, 2, 2), 4, 2, 2), new(new(0, 2, 2, 2), 4, 2, 2),
                new(new(2, 0, 2, 2), 4, 2, 2), new(new(2, 2, 2, 2), 4, 2, 2)])
            && asymmetricCoverage.Zones.SequenceEqual([
                new(new(0, 0, 2, 2), 4, 4, 0), new(new(0, 2, 2, 2), 4, 0, 4),
                new(new(2, 0, 2, 2), 4, 4, 0), new(new(2, 2, 2, 2), 4, 0, 4)])
            && checkerCoverage.ReferenceRectangle == reference && asymmetricCoverage.ReferenceRectangle == reference,
            $"finite checkerboard={FiniteCounts(checkerCoverage)} | one-sided={FiniteCounts(asymmetricCoverage)}");
        check("T-Q04 coverage uses actual sample identity and leaves Thickness metrics and verdicts intact",
            checkerCoverage.InputKind == ThicknessReferenceCoverageInputKind.C3D
            && asymmetricCoverage.InputKind == ThicknessReferenceCoverageInputKind.C3D
            && checkerCoverage.InputEntityId == document.Source.Id && asymmetricCoverage.InputEntityId == document.Source.Id
            && checkerCoverage.InputContentSha256 == taughtBinding.ContentSha256
            && asymmetricCoverage.InputContentSha256 == ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sidePath).ContentSha256
            && checkerCoverage.InputContentSha256 != asymmetricCoverage.InputContentSha256
            && checker.Status == ResultStatus.Pass && asymmetric.Status == ResultStatus.Pass
            && checkerOutput.Result.Metrics.SequenceEqual(asymmetricOutput.Result.Metrics)
            && checkerOutput.Result.Metrics.Any(metric => metric.Name == "Mean" && metric.Value == 4)
            && checkerOutput.ContentSha256 == checker.Steps.Single().OutputContentSha256
            && asymmetricOutput.ContentSha256 == asymmetric.Steps.Single().OutputContentSha256,
            $"checkerboard={checker.Status}/{checkerOutput.ContentSha256} | one-sided={asymmetric.Status}/{asymmetricOutput.ContentSha256}");

        var missing = ToolRecipeOrderedGraphExecution.Execute(document, SaveSample("reference-empty", noReference));
        var missingOutput = Output(missing);
        check("T-Q04 an empty reference retains explicit coverage with its existing Thickness Error",
            missing.Status == ResultStatus.Error && missingOutput.Result.Metrics.All(metric => !double.IsFinite(metric.Value))
            && missingOutput.ReferenceCoverage?.Zones.All(zone => zone is { TotalCellCount: 4, FiniteCellCount: 0, MissingCellCount: 4 }) == true,
            $"{missing.Status} | {missing.Message}");

        var narrow = document with
        {
            Selections = [document.Selections[0] with { GridRectangle = new ToolRecipeGridRectangle(1, 1, 1, 3) }, document.Selections[1]]
        };
        var narrowCoverage = Output(ToolRecipeOrderedGraphExecution.Execute(narrow, taughtPath)).ReferenceCoverage!;
        check("T-Q04 narrow odd reference skips empty zones and assigns the remainder to the right",
            narrowCoverage.Zones.SequenceEqual([new(new(1, 1, 1, 1), 1, 1, 0), new(new(1, 2, 1, 2), 2, 1, 1)]),
            $"zones={narrowCoverage.Zones.Count} | finite={FiniteCounts(narrowCoverage)}");

        string SaveSample(string name, double[] values)
        {
            var path = Path.Combine(artifactRoot, name + ".C3D");
            C3DHeightFieldSnapshot.CreateForVerification(template.Source.Id, 4, 6, values).SaveC3D(path);
            return path;
        }

        static ToolRecipeHeightMeasurementOutput Output(ToolRecipeOrderedGraphExecutionResult execution) =>
            (ToolRecipeHeightMeasurementOutput)execution.Steps.Single().RuntimeOutput!;

        static string FiniteCounts(ThicknessReferenceCoverage coverage) =>
            string.Join(",", coverage.Zones.Select(zone => zone.FiniteCellCount));
    }

    private static void VerifyThrownStepStopsWithPriorEvidence(
        ToolRecipeDocument template, C3DHeightFieldSnapshot raw, string taughtPath,
        ToolRecipeOrderedGraphExecutionResult taught, string artifactRoot, Action<string, bool, string> check)
    {
        var a3Step = taught.Steps.Single(step => step.RuntimeOutput is C3DTransformedHeightField);
        var field = (C3DTransformedHeightField)a3Step.RuntimeOutput!;
        var target = field.Cells.Single(cell => cell.Row == field.RowCount / 2 && cell.Column == field.ColumnCount / 2);
        if (!target.HasValue) throw new InvalidDataException("The taught midpoint for the Point Pair regression fixture is missing.");
        var other = field.Cells.First(cell => cell.HasValue && Math.Abs(cell.SourceRow - target.SourceRow) > 3);
        var pair = new ToolRecipeSelection(
            "selection.q05.point-pair", "Q05 Point Pair", ToolRecipeSelectionKinds.PointSet,
            template.Source.Id, field.ReferenceFrameId, ToolRecipeSelectionSourceBindingVerifier.FromTransformedHeightField(field),
            null, [Point(target), Point(other)], null);
        var step = new ToolRecipeStep(
            "step.q05.point-pair", "point-pair-dimensions", "Point Pair Dimensions", 1,
            [field.OutputEntityId, pair.Id], "result.q05.point-pair",
            [new("ExpectedDistance", "1"), new("DistanceTolerance", "10000"),
                new("ExpectedPlanarWidth", "1"), new("PlanarWidthTolerance", "10000"),
                new("ExpectedElevationAngleDegrees", "0"), new("ElevationAngleToleranceDegrees", "180")]);
        var recipe = template with
        {
            Source = template.Source with { Path = taughtPath },
            Steps = [.. template.Steps.Take(a3Step.Order), step, .. template.Steps.Skip(a3Step.Order)],
            Selections = [.. template.Selections!, pair]
        };
        var recipePath = Path.Combine(artifactRoot, "point-pair-ordered-replay.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, recipe);
        var path = Path.Combine(artifactRoot, "point-pair-missing-from-repeat.C3D");
        var missing = raw.Values.ToArray();
        Fill(missing, raw.Width, new ToolRecipeGridRectangle(target.SourceRow - 1, target.SourceColumn - 1, 3, 3), double.NaN);
        C3DHeightFieldSnapshot.CreateForVerification(raw.EntityId, raw.Width, raw.Height, missing).SaveC3D(path);
        var sampleSha256 = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(path).ContentSha256;
        var ready = ToolRecipeOrderedGraphExecution.CanExecute(recipe, out var readiness);
        var failed = ToolRecipeOrderedGraphExecution.Execute(recipe, path);
        var attemptedCount = a3Step.Order + 1;
        check("T-Q05 a thrown Point Pair step retains prior steps, source identity and the attempted error step",
            ready && failed.Status == ResultStatus.Error && failed.SourceContentSha256 == sampleSha256
            && failed.SourceQuality?.Source.ContentSha256 == sampleSha256
            && failed.ReboundDocument.Source.ContentSha256 == sampleSha256
            && failed.Steps.Count == attemptedCount
            && failed.Steps.Select(result => result.StepId).SequenceEqual(recipe.Steps.Take(attemptedCount).Select(authored => authored.Id))
            && failed.Steps.Take(a3Step.Order).All(result => result.Result.Status == ResultStatus.Pass && result.OutputContentSha256 is not null)
            && failed.Steps[a3Step.Order - 1].RuntimeOutput is C3DTransformedHeightField retainedField
            && !retainedField.Cells[target.Row * field.ColumnCount + target.Column].HasValue
            && failed.Steps[^1] is { RuntimeOutput: null, OutputContentSha256: null, Result: { Status: ResultStatus.Error, Metrics.Count: 0, Overlays.Count: 0 } }
            && failed.Steps[^1].Result.Message.Contains(step.Id, StringComparison.Ordinal)
            && failed.Steps[^1].Result.Message.Contains("missing height cell", StringComparison.Ordinal)
            && failed.Message.Contains($"Step {attemptedCount}", StringComparison.Ordinal)
            && failed.Message.Contains(step.Id, StringComparison.Ordinal)
            && failed.Message.Contains("missing height cell", StringComparison.Ordinal),
            $"{readiness} | {failed.Status} steps={failed.Steps.Count} sourceSha256={failed.SourceContentSha256} | {failed.Message}");

        ToolRecipeOrderedRunVerification.VerifyPointPairErrorRecord(
            artifactRoot, recipePath, path, recipe, failed, sampleSha256, attemptedCount, check);

        var recovered = ToolRecipeOrderedGraphExecution.Execute(recipe, taughtPath);
        check("T-Q05 a valid sample runs the Point Pair and the step sequence omitted after the error",
            recovered.Status == ResultStatus.Pass && recovered.Steps.Count == recipe.Steps.Count
            && recovered.Steps[a3Step.Order] is { Result.Status: ResultStatus.Pass, OutputContentSha256: not null }
            && recovered.Steps[a3Step.Order].Result.Metrics.Count != 0
            && recovered.SourceContentSha256 == raw.ContentSha256 && recovered.SourceContentSha256 != sampleSha256,
            $"{recovered.Status} steps={recovered.Steps.Count} | {recovered.Message}");

        static ToolRecipeSelectionPoint Point(C3DTransformedHeightCell cell) =>
            new(new("grid-cell", cell.Row, cell.Column), new(cell.Column, cell.Height, cell.Row), cell.Height);
    }

    private static ToolRecipeThresholdCandidate CreateMappingCandidate(
        ToolRecipeStep step,
        string metricName,
        ToolRecipeThresholdLimitKind limitKind,
        double? minimum,
        double? maximum) =>
        new(
            $"mapping.{step.ToolId}.{metricName}.{limitKind}",
            ToolRecipeEvidenceScope.StepMetric,
            step.Id,
            step.ToolName,
            metricName,
            "raw-height",
            limitKind,
            minimum,
            maximum,
            2,
            0,
            2,
            0,
            []);

    private static bool CompletionAnalysisRejectsSourceIdentity(
        ToolRecipeDocument document, ToolRecipeValidationSetResult result)
    {
        var analyze = typeof(ToolWorkbenchValidationThresholdWorkflowOwner).GetMethod(
            "AnalyzeEvidenceAsync",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new MissingMethodException("Validation completion analysis seam is missing.");
        try
        {
            ((Task)analyze.Invoke(null, [document, result, CancellationToken.None])!)
                .GetAwaiter().GetResult();
            return false;
        }
        catch (InvalidOperationException exception) when (
            exception.Message == "Validation input changed during analysis.")
        {
            return true;
        }
    }

    private static bool RunThresholdWorkbench(
        ToolWorkbenchViewModel workbench,
        string candidateId)
    {
        workbench.RunValidationSetAsync().GetAwaiter().GetResult();
        return workbench.ValidationThresholdCandidates.Any(candidate =>
            candidate.CandidateId == candidateId);
    }

    private static void VerifyThresholdTestReplayGate(
        string root, ToolRecipeDocument document, ToolRecipeValidationSetResult result, string selectedCandidateId,
        string unassignedPath, string testPath, Action<string, bool, string> check)
    {
        var recipePath = Path.Combine(root, "threshold-replay-gate.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, document, out var recipeSha);
        var tuning = result.Samples.Where(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.Adjustment)
            .Select(sample => new ToolRecipeValidationSampleDefinition(sample.Order, sample.SourcePath, sample.Role)).ToArray();
        var unassigned = new ToolRecipeValidationSampleDefinition(tuning.Length + 1, unassignedPath, ToolRecipeValidationSampleRole.HeldOut)
        {
            Expectation = ToolRecipeValidationExpectation.Unset,
            Usage = ToolRecipeValidationUsage.Adjustment
        };
        var tuningPaths = tuning.Select(sample => sample.SourcePath).Append(unassignedPath).ToArray();
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath,
            new ToolRecipeValidationSetDefinition(ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                document.Name, document.Source.ContentSha256!, [.. tuning, unassigned]));
        var manifestPath = ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath);
        var manifestBytes = File.ReadAllBytes(manifestPath);
        using var workbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-threshold-replay-gate.json"));
        if (!workbench.TryOpenTeachingRecipe(recipePath, out var message))
        {
            check("Test replay eligibility opens the fixture", false, message);
            return;
        }

        var runCount = 0;
        workbench.ValidationRunCompleted += (_, _) => runCount++;
        var onlyTuning = ApplyAfterExplicitValidation();
        var firstState = workbench.ReplayValidationThresholdHeldOutCommand.CanExecute(null);
        var onlyTuningState = onlyTuning && !firstState && workbench.ValidationSetSamples.Any(sample =>
            sample.IsUnset && sample.IsAdjustment && sample.Role == ToolRecipeValidationSampleRole.HeldOut);
        workbench.DiscardSelectedStepParameterDraft();

        workbench.SetValidationSetSources([.. tuningPaths, testPath]);
        SetRole(workbench, testPath, ToolRecipeValidationSampleRole.Good);
        SetRole(workbench, testPath, ToolRecipeValidationSampleRole.HeldOut);
        var addDidNotExecute = runCount == 1 && workbench.ValidationSetSamples.Last().IsHeldOut;
        var withTest = ApplyAfterExplicitValidation();
        var addedState = workbench.ReplayValidationThresholdHeldOutCommand.CanExecute(null);
        workbench.DiscardSelectedStepParameterDraft();

        workbench.SetValidationSetSources(tuningPaths);
        var removeDidNotExecute = runCount == 2 && workbench.ValidationSetSamples.All(sample => !sample.IsHeldOut);
        var afterRemoval = ApplyAfterExplicitValidation();
        var removedState = workbench.ReplayValidationThresholdHeldOutCommand.CanExecute(null);
        workbench.DiscardSelectedStepParameterDraft();

        check("Test replay uses the same eligibility after Test addition and removal",
            onlyTuningState && addDidNotExecute && withTest && addedState && removeDidNotExecute && afterRemoval
                && !removedState && runCount == 3 && workbench.ValidationThresholdHeldOutSamples.Count == 0,
            $"TuningOnly={firstState};TestAdded={addedState};TestRemoved={removedState};"
                + $"runs={runCount};editsExecuted={!(addDidNotExecute && removeDidNotExecute)};applies={onlyTuning}/{withTest}/{afterRemoval}");

        workbench.SetValidationSetSources(tuning.Where(sample => sample.Role == ToolRecipeValidationSampleRole.Good)
            .Select(sample => sample.SourcePath).Append(unassignedPath));
        var singleClassDidNotExecute = runCount == 3;
        workbench.RunValidationSetAsync().GetAwaiter().GetResult();
        ToolRecipeDocumentStore.Load(recipePath, out var afterRecipeSha);
        check("single-class Workbench cannot apply and tied analysis only selects after an explicit Apply",
            singleClassDidNotExecute && runCount == 4 && workbench.ValidationThresholdCandidates.Count == 0
                && !workbench.ProposeValidationThresholdCandidateCommand.CanExecute(null)
                && !workbench.ApplyValidationThresholdCandidateCommand.CanExecute(null)
                && !workbench.IsValidationThresholdCandidateApplied && !workbench.HasPendingStepParameterChanges
                && recipeSha == afterRecipeSha && File.ReadAllBytes(manifestPath).SequenceEqual(manifestBytes)
                && !File.Exists(ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(recipePath)),
            $"runs={runCount};singleClassCandidates={workbench.ValidationThresholdCandidates.Count};"
                + $"recipeBytesPreserved={recipeSha == afterRecipeSha}");

        bool ApplyAfterExplicitValidation()
        {
            var countBefore = runCount;
            if (!RunThresholdWorkbench(workbench, selectedCandidateId))
            {
                return false;
            }

            var candidates = workbench.ValidationThresholdCandidates;
            var tied = candidates.GroupBy(candidate => candidate.ErrorCount).Any(group => group.Count() > 1);
            var noAutomaticAction = tied && runCount == countBefore + 1
                && !workbench.IsValidationThresholdCandidateApplied && !workbench.HasPendingStepParameterChanges
                && workbench.ValidationThresholdHeldOutSamples.Count == 0
                && workbench.PipelineSteps.Single().Parameters.Single(parameter => parameter.Name == "MinimumThickness").Value == "0";
            workbench.SelectedValidationThresholdCandidate = candidates.Single(candidate => candidate.CandidateId == selectedCandidateId);
            workbench.ReviewValidationThresholdCandidateCommand.Execute(null);
            workbench.ApplyValidationThresholdCandidateCommand.Execute(null);
            return noAutomaticAction && runCount == countBefore + 1
                && workbench.IsValidationThresholdCandidateApplied && workbench.HasPendingStepParameterChanges;
        }
    }

    private static bool StageCurrentSource(ToolWorkbenchViewModel workbench, string expectedSourcePath)
    {
        workbench.AddCurrentSourceToValidationSetCommand.Execute(null);
        return workbench.ValidationSetAllCount == 1
               && workbench.ValidationSetSamples.Count == 1
               && workbench.ValidationSetSamples[0].Status == "Pending"
               && string.Equals(
                   workbench.ValidationSetSamples[0].SourcePath,
                   expectedSourcePath,
                   StringComparison.OrdinalIgnoreCase);
    }

    private static void SetRole(
        ToolWorkbenchViewModel workbench,
        string path,
        ToolRecipeValidationSampleRole role)
    {
        workbench.SelectedValidationSetSample =
            workbench.ValidationSetSamples.First(sample => string.Equals(
                sample.SourcePath,
                path,
                StringComparison.OrdinalIgnoreCase));
        workbench.SetValidationSampleRoleCommand.Execute(role.ToString());
    }

    private static void AddFinite(
        double[] values,
        int width,
        ToolRecipeGridRectangle rectangle,
        double offset)
    {
        for (var row = rectangle.Row; row < rectangle.Row + rectangle.RowCount; row++)
        for (var column = rectangle.Column; column < rectangle.Column + rectangle.ColumnCount; column++)
        {
            var index = row * width + column;
            if (double.IsFinite(values[index])) values[index] += offset;
        }
    }

    private static void Fill(
        double[] values,
        int width,
        ToolRecipeGridRectangle rectangle,
        double value)
    {
        for (var row = rectangle.Row; row < rectangle.Row + rectangle.RowCount; row++)
        for (var column = rectangle.Column; column < rectangle.Column + rectangle.ColumnCount; column++)
            values[row * width + column] = value;
    }

    private static void CreateThicknessFixture(
        string path,
        double thickness)
    {
        var values = new double[16];
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
        {
            var plane = 10 + 0.5 * row + 0.25 * column;
            values[row * 4 + column] =
                row < 2
                    ? plane
                    : plane + thickness;
        }

        C3DHeightFieldSnapshot.CreateForVerification(
            "source.validation",
            4,
            4,
            values).SaveC3D(path);
    }

}

internal static class ThresholdCandidateVerificationFormatting
{
    public static string LimitsForVerification(
        this ToolRecipeThresholdCandidate candidate) =>
        $"{candidate.Minimum?.ToString("R") ?? "-"}.."
        + $"{candidate.Maximum?.ToString("R") ?? "-"}";
}
