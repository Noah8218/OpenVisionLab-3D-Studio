using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Tools;

internal static class ToolRecipeThresholdCorrectionRunnerVerification
{
    public static int Run(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        var directory =
            Path.GetDirectoryName(fullReportPath)
            ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);

        var lines = new List<string> { "Threshold Correction Runner report verification" };
        var passed = 0;
        var total = 0;

        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition)
            {
                passed++;
            }
        }

        try
        {
            var fixture = CreateFixture(directory);
            var runnerReportPath = Path.Combine(directory, "threshold-correction-runner.json");
            var firstExitCode = ToolRecipeThresholdCorrectionRunnerExecution.Run(
                fixture.RecipePath,
                fixture.CandidateId,
                runnerReportPath);
            var firstBytes = File.ReadAllBytes(runnerReportPath);
            var overwriteExitCode = ToolRecipeThresholdCorrectionRunnerExecution.Run(
                fixture.RecipePath,
                fixture.CandidateId,
                runnerReportPath);
            var overwriteBytes = File.ReadAllBytes(runnerReportPath);
            using var report = JsonDocument.Parse(overwriteBytes);
            var root = report.RootElement;
            var developmentSamples = root.GetProperty("developmentExecution").GetProperty("samples");
            var heldOutSamples = root.GetProperty("heldOutExecution").GetProperty("samples");
            var candidateReport = root.GetProperty("candidates");
            var candidates = candidateReport.GetProperty("candidates");
            var evidence = root.GetProperty("evidence");
            var separation = root.GetProperty("contentSeparation");
            var groupSeparation = root.GetProperty("groupSeparation");
            var overlap = VerifyOverlapDoesNotInfluenceCandidates(directory, fixture, root);
            var pin = VerifyHeldOutPinMismatch(directory, fixture);
            var outcomes = root.GetProperty("sampleOutcomes");
            var manual = VerifyManualOutcomeStages(directory, fixture);
            var missingReference = VerifyHeldOutMissingReference(directory, fixture);
            var temporaryFilesRemain = Directory.EnumerateFiles(
                    directory,
                    "threshold-correction-runner.json.tmp.*")
                .Any();

            Check(
                "automatic correction preserves existing report contract",
                firstExitCode == 0
                && overwriteExitCode == 0
                && root.GetProperty("schemaVersion").GetString() == "1.0"
                && developmentSamples.GetArrayLength() == 4
                && developmentSamples.EnumerateArray().All(sample => sample.GetProperty("effectiveUsage").GetString() == "Adjustment"
                    && sample.GetProperty("effectiveExpectation").GetString() is "Ok" or "Ng")
                && heldOutSamples.GetArrayLength() == 1
                && heldOutSamples[0].GetProperty("effectiveUsage").GetString() == "HeldOut"
                && heldOutSamples[0].GetProperty("effectiveExpectation").GetString() == "Ok"
                && candidates.GetArrayLength() > 0
                && evidence.GetProperty("heldOutSamples").GetArrayLength() == 1
                && separation.GetProperty("adjustmentSampleCount").GetInt32() == 4
                && separation.GetProperty("heldOutSampleCount").GetInt32() == 1
                && separation.GetProperty("crossSplitDuplicateHashCount").GetInt32() == 0
                && separation.GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean()
                && !separation.GetProperty("physicalIndependenceAssessed").GetBoolean()
                && groupSeparation.GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
                && groupSeparation.GetProperty("crossSplitGroupConflictCount").GetInt32() == 0
                && developmentSamples[0].GetProperty("lineage").GetProperty("lotId").GetString() == "lot-tuning"
                && heldOutSamples[0].GetProperty("lineage").GetProperty("lotId").GetString() == "lot-test"
                && !outcomes.TryGetProperty("correctedAdjustment", out _)
                && outcomes.GetProperty("beforeCorrectionAdjustment").GetProperty("overall").GetProperty("sampleCount").GetInt32() == 4
                && outcomes.GetProperty("correctedHeldOut").GetProperty("overall").GetProperty("okToPass").GetInt32() == 1
                && overlap && pin && manual && missingReference,
                $"firstExit={firstExitCode};overwriteExit={overwriteExitCode};development={developmentSamples.GetArrayLength()};heldOut={heldOutSamples.GetArrayLength()};candidates={candidates.GetArrayLength()};crossSplitDuplicates={separation.GetProperty("crossSplitDuplicateHashCount").GetInt32()};overlapDoesNotInfluenceCandidates={overlap};heldOutPinMismatch={pin};manualOutcomeStages={manual};missingReferenceReport={missingReference}");
            Check(
                "sensitivity references the original Tuning candidates and actual applied values",
                VerifySensitivity(root, fixture.RecipePath, fixture.CandidateId, "candidate", ["2", "4"]),
                root.GetProperty("sensitivity").GetRawText());
            Check(
                "Test expectation-only OK-to-NG flip preserves values, identity and all Tuning candidates",
                VerifyTestExpectationOnly(directory, fixture, root),
                "Same file bytes, roles, usage, order and paths; observed Pass remains Pass while Test expectation becomes Ng.");
            Check(
                "single-class and tied candidates cannot auto-select or change original files",
                VerifyExplicitSelection(directory, fixture),
                "Missing/unknown ID and single-class run rejected; explicit tied candidates produce their own mapped values.");
            VerifySensitivityHtml(directory, runnerReportPath, Check);
            Check(
                "overwrite is complete and UTF-8 has no BOM",
                firstBytes.Length > 0
                && overwriteBytes.Length > 0
                && root.ValueKind == JsonValueKind.Object
                && !HasUtf8Bom(overwriteBytes),
                $"firstBytes={firstBytes.Length};overwriteBytes={overwriteBytes.Length};bom={HasUtf8Bom(overwriteBytes)}");
            Check(
                "temporary report files are cleaned",
                !temporaryFilesRemain,
                $"temporaryFilesRemain={temporaryFilesRemain}");

            var lockedPath = Path.Combine(directory, "threshold-correction-locked.json");
            var lockedSentinel = Encoding.UTF8.GetBytes("pre-existing-locked-report");
            File.WriteAllBytes(lockedPath, lockedSentinel);
            var lockedExitCode = -1;
            using (var lockedStream = new FileStream(
                       lockedPath,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.Read))
            {
                lockedExitCode = ToolRecipeThresholdCorrectionRunnerExecution.Run(
                    fixture.RecipePath,
                    fixture.CandidateId,
                    lockedPath);
            }

            var invalidParent = Path.Combine(directory, "threshold-correction-parent-marker");
            File.WriteAllText(invalidParent, "parent-marker", new UTF8Encoding(false));
            var invalidParentReport = Path.Combine(invalidParent, "report.json");
            var invalidParentExitCode = ToolRecipeThresholdCorrectionRunnerExecution.Run(
                fixture.RecipePath,
                fixture.CandidateId,
                invalidParentReport);
            Check(
                "locked and invalid-parent failures preserve existing outputs",
                lockedExitCode == 1
                && File.ReadAllBytes(lockedPath).SequenceEqual(lockedSentinel)
                && invalidParentExitCode == 1
                && File.ReadAllText(invalidParent) == "parent-marker"
                && !Directory.EnumerateFiles(directory, "threshold-correction-locked.json.tmp.*").Any()
                && !Directory.EnumerateFiles(directory, "threshold-correction-parent-marker.tmp.*").Any(),
                $"lockedExit={lockedExitCode};invalidParentExit={invalidParentExitCode};lockedPreserved={File.ReadAllBytes(lockedPath).SequenceEqual(lockedSentinel)};invalidParentPreserved={File.ReadAllText(invalidParent) == "parent-marker"}");
        }
        catch (Exception exception)
        {
            Check("unhandled verification exception", false, exception.ToString());
        }

        File.WriteAllLines(fullReportPath, lines);
        Console.WriteLine($"Threshold Correction Runner verification: {passed}/{total} passed | {fullReportPath}");
        return total > 0 && passed == total ? 0 : 1;
    }

    private static bool VerifyHeldOutMissingReference(string directory, Fixture fixture)
    {
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var path = Path.Combine(directory, "threshold-correction-heldout-missing-reference.C3D");
        var values = Enumerable.Range(0, 16).Select(index => index < 8 ? double.NaN : 75d + index).ToArray();
        C3DHeightFieldSnapshot.CreateForVerification("source.validation.threshold-runner", 4, 4, values).SaveC3D(path);
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition with
        {
            Samples = definition.Samples.Select(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut
                ? sample with { SourcePath = path } : sample).ToArray()
        });
        try
        {
            var report = Path.Combine(directory, "threshold-correction-missing-reference.json");
            var exit = ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, fixture.CandidateId, report);
            using var json = JsonDocument.Parse(File.ReadAllBytes(report));
            var root = json.RootElement;
            var execution = root.GetProperty("heldOutExecution");
            var sample = execution.GetProperty("samples")[0];
            var step = sample.GetProperty("steps")[0];
            var evidence = root.GetProperty("evidence").GetProperty("heldOutSamples")[0];
            var outcomes = root.GetProperty("sampleOutcomes").GetProperty("correctedHeldOut").GetProperty("overall");
            return exit == 1 && execution.GetProperty("status").GetString() == "Error" && sample.GetProperty("status").GetString() == "Error"
                && step.GetProperty("status").GetString() == "Error" && step.GetProperty("metrics").GetArrayLength() == 0
                && evidence.GetProperty("status").GetString() == "Error" && evidence.GetProperty("metrics").GetArrayLength() == 0
                && evidence.GetProperty("message").GetString()!.Contains("Reference ROI", StringComparison.Ordinal)
                && !step.GetProperty("evidence").GetString()!.Contains("NaN", StringComparison.Ordinal)
                && outcomes.GetProperty("errorCount").GetInt32() == 1
                && outcomes.GetProperty("falseReject").GetProperty("measuredLabeledDenominator").GetInt32() == 0
                && outcomes.GetProperty("falseReject").GetProperty("percentage").ValueKind == JsonValueKind.Null;
        }
        finally
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition);
        }
    }

    private static bool VerifyManualOutcomeStages(string directory, Fixture fixture)
    {
        var document = ToolRecipeDocumentStore.Load(fixture.RecipePath);
        var step = document.Steps.Single();
        var beforeCorrection = document with
        {
            Steps = [step with { Parameters = step.Parameters!.Select(parameter => parameter.Name == "MaximumThickness"
                ? parameter with { Value = "20" } : parameter).ToArray() }]
        };
        var manualRecipePath = Path.Combine(directory, "threshold-correction-manual-outcomes.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(manualRecipePath, beforeCorrection);
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(manualRecipePath, ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!);
        var manualReportPath = Path.Combine(directory, "threshold-correction-manual-outcomes.json");
        var exit = ToolRecipeThresholdCorrectionRunnerExecution.Run(manualRecipePath, fixture.CandidateId, manualReportPath,
            "MinimumThickness=1.5;MaximumThickness=4.5");
        using var json = JsonDocument.Parse(File.ReadAllBytes(manualReportPath));
        var root = json.RootElement;
        var summary = root.GetProperty("sampleOutcomes");
        var before = summary.GetProperty("beforeCorrectionAdjustment").GetProperty("overall");
        var after = summary.GetProperty("correctedAdjustment").GetProperty("overall");
        var test = summary.GetProperty("correctedHeldOut").GetProperty("overall");
        return exit == 0 && root.GetProperty("schemaVersion").GetString() == "2.0"
            && VerifySensitivity(root, manualRecipePath, fixture.CandidateId, "manualOverride", ["1.5", "4.5"])
            && before.GetProperty("ngToPass").GetInt32() == 1 && before.GetProperty("ngToFail").GetInt32() == 1
            && after.GetProperty("ngToPass").GetInt32() == 0 && after.GetProperty("ngToFail").GetInt32() == 2
            && before.GetProperty("falseAccept").GetProperty("percentage").ValueKind == JsonValueKind.Null
            && after.GetProperty("falseAccept").GetProperty("percentage").ValueKind == JsonValueKind.Null
            && test.GetProperty("okToPass").GetInt32() == 1
            && test.GetProperty("falseReject").GetProperty("percentage").GetDouble() == 0d
            && test.GetProperty("falseAccept").GetProperty("percentage").ValueKind == JsonValueKind.Null;
    }

    private static bool VerifyHeldOutPinMismatch(string directory, Fixture fixture)
    {
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var heldOut = definition.Samples.Single(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut);
        var heldOutBytes = File.ReadAllBytes(heldOut.SourcePath);
        var expectedSha = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(heldOut.SourcePath).ContentSha256;
        var replacement = definition.Samples.First(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.Adjustment);
        var rejectedSha = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(replacement.SourcePath).ContentSha256;
        var path = Path.Combine(directory, "threshold-correction-pin-mismatch.json");
        try
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition with
            {
                Samples = definition.Samples.Select(sample => sample == heldOut ? sample with { ExpectedSourceSha256 = expectedSha } : sample).ToArray()
            });
            File.Copy(replacement.SourcePath, heldOut.SourcePath, overwrite: true);
            var exit = ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, fixture.CandidateId, path);
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var sample = json.RootElement.GetProperty("heldOutExecution").GetProperty("samples")[0];
            var audit = json.RootElement.GetProperty("contentSeparation");
            var groupAudit = json.RootElement.GetProperty("groupSeparation");
            return exit == 1 && sample.GetProperty("status").GetString() == "Error"
                && sample.GetProperty("steps").GetArrayLength() == 0 && sample.GetProperty("sourceContentSha256").GetString() == string.Empty
                && sample.GetProperty("expectedSourceSha256").GetString() == expectedSha
                && sample.GetProperty("rejectedSourceSha256").GetString() == rejectedSha
                && audit.GetProperty("sourceReplacementCount").GetInt32() == 1 && !audit.GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean()
                && !groupAudit.GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
                && groupAudit.GetProperty("incompleteSamples")[0].GetProperty("reasons")[0].GetString() == "UnconfirmedSourceIdentity"
                && groupAudit.GetProperty("ineligibilityReasons").EnumerateArray().Any(reason => reason.GetString() == "ContentSeparationIneligible");
        }
        finally
        {
            File.WriteAllBytes(heldOut.SourcePath, heldOutBytes);
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition);
        }
    }

    private static bool VerifyOverlapDoesNotInfluenceCandidates(string directory, Fixture fixture, JsonElement baseline)
    {
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var good = definition.Samples.First(sample => sample.EffectiveExpectation == ToolRecipeValidationExpectation.Ok
            && sample.EffectiveUsage == ToolRecipeValidationUsage.Adjustment);
        var testPath = Path.Combine(directory, "threshold-correction-heldout-copy.C3D");
        File.Copy(good.SourcePath, testPath, overwrite: true);
        var overlapReportPath = Path.Combine(directory, "threshold-correction-overlap.json");
        try
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition with
            {
                Samples = definition.Samples.Select(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut
                    ? sample with { SourcePath = testPath } : sample).ToArray()
            });
            var exit = ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, fixture.CandidateId, overlapReportPath);
            using var json = JsonDocument.Parse(File.ReadAllBytes(overlapReportPath));
            var report = json.RootElement;
            var separation = report.GetProperty("contentSeparation");
            var outcomes = report.GetProperty("sampleOutcomes").GetProperty("correctedHeldOut");
            var heldOut = report.GetProperty("heldOutExecution").GetProperty("samples")[0];
            var conflict = separation.GetProperty("crossSplitDuplicates")[0];
            return exit == 0 && heldOut.GetProperty("effectiveExpectation").GetString() == "Ok"
                && report.GetProperty("candidates").GetRawText() == baseline.GetProperty("candidates").GetRawText()
                && heldOut.GetProperty("sourceContentSha256").GetString() != baseline.GetProperty("heldOutExecution").GetProperty("samples")[0]
                    .GetProperty("sourceContentSha256").GetString()
                && separation.GetProperty("crossSplitDuplicateHashCount").GetInt32() == 1
                && separation.GetProperty("missingIdentityCount").GetInt32() == 0
                && !separation.GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean()
                && !report.GetProperty("groupSeparation").GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
                && report.GetProperty("groupSeparation").GetProperty("crossSplitGroupConflictCount").GetInt32() == 0
                && !outcomes.GetProperty("percentagesEligible").GetBoolean()
                && outcomes.GetProperty("overall").GetProperty("falseReject").GetProperty("percentage").ValueKind == JsonValueKind.Null
                && outcomes.GetProperty("overall").GetProperty("okToPass").GetInt32() == 1
                && conflict.GetProperty("samples").EnumerateArray().Select(sample => sample.GetProperty("sourcePath").GetString())
                    .SequenceEqual([good.SourcePath, testPath]);
        }
        finally
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition);
        }
    }

    private static bool VerifyTestExpectationOnly(string directory, Fixture fixture, JsonElement baseline)
    {
        var manifestPath = ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(fixture.RecipePath);
        var manifestBytes = File.ReadAllBytes(manifestPath);
        var recipeSha = FileSha256(fixture.RecipePath);
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var sourceHashes = definition.Samples.ToDictionary(sample => sample.SourcePath, sample => FileSha256(sample.SourcePath));
        var flippedPath = Path.Combine(directory, "threshold-correction-test-label-flipped.json");
        try
        {
            var flipped = definition with
            {
                Samples = definition.Samples.Select(sample => sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut
                    ? sample with { Expectation = ToolRecipeValidationExpectation.Ng } : sample).ToArray()
            };
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, flipped);
            var readBack = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
            if (ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, fixture.CandidateId, flippedPath) != 0)
            {
                return false;
            }

            using var json = JsonDocument.Parse(File.ReadAllBytes(flippedPath));
            var actual = json.RootElement;
            var actualTest = actual.GetProperty("heldOutExecution").GetProperty("samples")[0];
            var baselineTest = baseline.GetProperty("heldOutExecution").GetProperty("samples")[0];
            return readBack.Samples.SequenceEqual(flipped.Samples)
                && actual.GetProperty("candidates").GetRawText() == baseline.GetProperty("candidates").GetRawText()
                && actual.GetProperty("evidence").GetProperty("proposal").GetRawText()
                    == baseline.GetProperty("evidence").GetProperty("proposal").GetRawText()
                && Verdicts(actual).SequenceEqual(Verdicts(baseline))
                && new[] { "order", "sourcePath", "sourceContentSha256", "role", "effectiveUsage", "status" }
                    .All(field => actualTest.GetProperty(field).GetRawText() == baselineTest.GetProperty(field).GetRawText())
                && baselineTest.GetProperty("effectiveExpectation").GetString() == "Ok"
                && actualTest.GetProperty("effectiveExpectation").GetString() == "Ng"
                && actualTest.GetProperty("status").GetString() == "Pass"
                && actual.GetProperty("sampleOutcomes").GetProperty("correctedHeldOut").GetProperty("overall")
                    .GetProperty("ngToPass").GetInt32() == 1
                && actual.GetProperty("sensitivity").GetProperty("inputRecipeSha256").GetString() == recipeSha
                && actual.GetProperty("sensitivity").GetProperty("validationSetManifestSha256").GetString() == FileSha256(manifestPath)
                && actual.GetProperty("sensitivity").GetProperty("validationSetManifestSha256").GetString()
                    != baseline.GetProperty("sensitivity").GetProperty("validationSetManifestSha256").GetString()
                && FileSha256(fixture.RecipePath) == recipeSha
                && sourceHashes.All(pair => FileSha256(pair.Key) == pair.Value);
        }
        finally
        {
            File.WriteAllBytes(manifestPath, manifestBytes);
        }
    }

    private static IEnumerable<(string Identity, string? Status)> Verdicts(JsonElement report) =>
        report.GetProperty("developmentExecution").GetProperty("samples").EnumerateArray()
            .Select(sample => (sample.GetProperty("sourceContentSha256").GetString()!, sample.GetProperty("status").GetString()));

    private static bool VerifyExplicitSelection(string directory, Fixture fixture)
    {
        var document = ToolRecipeDocumentStore.Load(fixture.RecipePath);
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var originalPaths = definition.Samples.Select(sample => sample.SourcePath)
            .Append(fixture.RecipePath).Append(ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(fixture.RecipePath))
            .ToDictionary(path => path, FileSha256);
        var candidates = ToolRecipeThresholdCandidateAnalyzer.Analyze(document,
            ToolRecipeValidationSetExecution.Execute(document, definition.Samples.Select(ToolRecipeValidationSampleInput.FromDefinition).ToArray()));
        var tied = candidates.Candidates.Where(candidate =>
                ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(document, candidate, out _, out _))
            .GroupBy(candidate => candidate.ErrorCount)
            .First(group => group.Count() >= 2).Take(2).ToArray();
        var explicitSelections = tied.Select((candidate, index) =>
        {
            var report = Path.Combine(directory, $"threshold-explicit-tie-{index + 1}.json");
            if (!ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(document, candidate, out var proposal, out _)
                || proposal is null || ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, candidate.CandidateId, report) != 0)
            {
                return false;
            }

            using var applied = JsonDocument.Parse(File.ReadAllBytes(report));
            return VerifySensitivity(applied.RootElement, fixture.RecipePath, candidate.CandidateId, "candidate",
                proposal.Changes.Select(change => change.ProposedValue).ToArray());
        }).ToArray();
        var missingReport = Path.Combine(directory, "threshold-without-selection.json");
        var missing = RunnerCommandRouter.Run(["--threshold-correction-recipe", fixture.RecipePath, "--report", missingReport]);
        var unknownReport = Path.Combine(directory, "threshold-unknown-selection.json");
        var unknown = ToolRecipeThresholdCorrectionRunnerExecution.Run(fixture.RecipePath, "unknown", unknownReport);
        var singleClassRecipe = Path.Combine(directory, "threshold-single-class.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(singleClassRecipe, document);
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(singleClassRecipe, definition with
        {
            Samples = definition.Samples.Where(sample =>
                    sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut
                    || sample.EffectiveExpectation == ToolRecipeValidationExpectation.Ok)
                .Select((sample, index) => sample with { Order = index + 1 }).ToArray()
        });
        var singleClassReport = Path.Combine(directory, "threshold-single-class-must-not-exist.json");
        var singleClass = ToolRecipeThresholdCorrectionRunnerExecution.Run(singleClassRecipe, tied[0].CandidateId, singleClassReport);
        return explicitSelections.All(result => result)
            && missing == 2 && unknown == 1 && singleClass == 1
            && !File.Exists(missingReport) && !File.Exists(unknownReport) && !File.Exists(singleClassReport)
            && originalPaths.All(pair => FileSha256(pair.Key) == pair.Value)
            && !File.Exists(ToolRecipeThresholdCorrectionEvidenceStore.GetPathForRecipe(fixture.RecipePath));
    }

    private static void VerifySensitivityHtml(string directory, string candidatePath, Action<string, bool, string> check)
    {
        var manualPath = Path.Combine(directory, "threshold-correction-manual-outcomes.json");
        var firstTiePath = Path.Combine(directory, "threshold-explicit-tie-1.json");
        var secondTiePath = Path.Combine(directory, "threshold-explicit-tie-2.json");
        var changedTestPath = Path.Combine(directory, "threshold-correction-test-label-flipped.json");
        var output = Path.Combine(directory, "sensitivity-html-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(output);
        var inputPaths = new[] { candidatePath, manualPath, firstTiePath, secondTiePath, changedTestPath };
        var originalHashes = inputPaths.ToDictionary(path => path, FileSha256);
        var candidateHtml = Render(candidatePath, "candidate.html");
        var manualHtml = Render(manualPath, "manual.html");
        var firstTieHtml = Render(firstTiePath, "tie-1.html");
        var secondTieHtml = Render(secondTiePath, "tie-2.html");
        var changedTestHtml = Render(changedTestPath, "changed-test.html");
        const string selectedCounts = """<th scope="row">선택</th><td>2</td><td>4</td><td>0</td><td>0</td><td>4</td>""";
        check("sensitivity HTML displays single-candidate data and exact applied values in tables only",
            candidateHtml.Contains("후보 적용") && candidateHtml.Contains("<td>2</td><td>2</td>")
            && candidateHtml.Contains("<td>4</td><td>4</td>")
            && manualHtml.Contains("수동 적용") && manualHtml.Contains("<td>2</td><td>1.5</td>")
            && manualHtml.Contains("<td>4</td><td>4.5</td>")
            && candidateHtml.Contains(selectedCounts) && manualHtml.Contains(selectedCounts)
            && !candidateHtml.Contains("<svg") && !manualHtml.Contains("<svg")
            && !candidateHtml.Contains("저장된 후보 1개") && !candidateHtml.Contains("Tuning 기록의 과검과 유출 건수를 비교합니다.")
            && !candidateHtml.Contains("Tuning 기록의 과검과 미검 건수를 비교합니다.")
            && IsSingleSelection(candidateHtml) && IsSingleSelection(manualHtml),
            $"candidate/manual examples: {output}");
        check("sensitivity highlights the explicit selection even for tied candidates",
            IsSingleSelection(firstTieHtml) && IsSingleSelection(secondTieHtml)
            && SelectedId(firstTieHtml) != SelectedId(secondTieHtml),
            "two separately selected recorded candidates with the same error rank");
        check("sensitivity HTML excludes Test outcomes and visible internal identities",
            WithoutManifestIdentity(candidateHtml) == WithoutManifestIdentity(changedTestHtml)
            && candidateHtml.Contains("현장 비용 미반영")
            && candidateHtml.Contains("Tuning 샘플 수")
            && !candidateHtml.Contains("<script", StringComparison.OrdinalIgnoreCase)
            && !candidateHtml.Contains("href=", StringComparison.OrdinalIgnoreCase)
            && !candidateHtml.Contains("src=", StringComparison.OrdinalIgnoreCase)
            && !VisibleOnly(candidateHtml).Contains("threshold.")
            && !VisibleOnly(candidateHtml).Contains(".json")
            && !VisibleOnly(candidateHtml).Contains("threshold-correction-good"),
            "changing only Test expectation changes manifest traceability and leaves plot and tables identical");

        var baseline = File.ReadAllText(candidatePath);
        var synthetic = JsonNode.Parse(baseline)!.AsObject();
        var selected = synthetic["evidence"]!["proposal"]!["candidate"]!.AsObject();
        var records = synthetic["candidates"]!["candidates"]!.AsArray();
        var upperAtTwo = Copy("synthetic-range-2", 2, 2);
        RejectSecondGood(upperAtTwo);
        var upperAtThree = Copy("synthetic-range-3", 2, 3);
        RejectSecondGood(upperAtThree);
        records.Add(upperAtTwo);
        records.Add(upperAtThree);
        records.Add(Copy("synthetic-range-duplicate-1", 0, 4));
        records.Add(Copy("synthetic-range-duplicate-2", 0, 4));
        var tiny = Copy("synthetic-minimum-subnormal", double.Epsilon, null);
        tiny["limitKind"] = "Minimum";
        tiny["minimum"] = double.Epsilon;
        tiny["decisions"]![3]!["predictedRole"] = "Good";
        tiny["decisions"]![3]!["decision"] = "FalseAccept";
        tiny["badAcceptedCount"] = 1;
        tiny["badRejectedCount"] = 1;
        tiny["correctCount"] = 3;
        tiny["errorCount"] = 1;
        records.Add(tiny);
        foreach (var record in records.Where(row => (string?)row!["scope"] == "RegionMetric"))
        {
            record!["ownerName"] = "검사 영역 <script>&";
        }
        var syntheticPath = Path.Combine(output, "synthetic-comparable-points.json");
        File.WriteAllText(syntheticPath, synthetic.ToJsonString());
        var syntheticHtml = Render(syntheticPath, "synthetic-comparable-points.html");
        var range = Between(syntheticHtml, "고정 하한 2 · 상한 변경", "</svg>");
        var duplicates = Between(syntheticHtml, "고정 하한 0 · 상한 변경", "</svg>");
        check("sensitivity plots only comparable saved points and preserves subnormal values",
            range.Contains("<svg") && Regex.Count(range, "<polyline") == 4
            && duplicates.Contains("<svg") && !duplicates.Contains("<polyline")
            && syntheticHtml.Contains("5E-324", StringComparison.OrdinalIgnoreCase)
            && syntheticHtml.Contains("검사 영역 &lt;script&gt;&amp;") && !syntheticHtml.Contains("<script>")
            && syntheticHtml.Contains("상한 2 · 과검 1 · 미검 0") && syntheticHtml.Contains("상한 3 · 과검 1 · 미검 0"),
            "two series in one compatible Range slice, a separate duplicate slice, and a distinct Minimum axis");

        var invalid = new (string Name, Action<JsonObject> Change)[]
        {
            ("candidate-reference", node => node["sensitivity"]!["candidateCollectionReference"] = "/evidence/heldOutSamples"),
            ("population", node => node["developmentExecution"]!["samples"]![0]!["effectiveUsage"] = "HeldOut"),
            ("raw-population", node => node["developmentExecution"]!["samples"]![0]!["usage"] = "HeldOut"),
            ("source-hash", node => node["sensitivity"]!["inputRecipeSha256"] = "invalid"),
            ("selected-id", node => node["sensitivity"]!["selectedCandidateId"] = "unknown"),
            ("duplicate-id", node => node["candidates"]!["candidates"]!.AsArray().Add(node["candidates"]!["candidates"]![0]!.DeepClone())),
            ("missing-count", node => node["candidates"]!["candidates"]![0]!.AsObject().Remove("goodRejectedCount")),
            ("metric-unit", node => node["candidates"]!["candidates"]![0]!["unit"] = "invalid"),
            ("threshold-order", node => node["candidates"]!["candidates"]![0]!["minimum"] = 100),
            ("threshold-underflow", node => node["candidates"]!["candidates"]![0]!["minimum"] = JsonNode.Parse("1e-400")),
            ("manual-bounds", node => node["evidence"]!["manualCorrection"]!["parameterChanges"]![0]!["manualValue"] = "999")
        };
        var invalidResults = new List<bool>();
        foreach (var (name, change) in invalid)
        {
            var input = JsonNode.Parse(name == "manual-bounds" ? File.ReadAllText(manualPath) : baseline)!.AsObject();
            change(input);
            invalidResults.Add(Reject(name, input.ToJsonString()));
        }
        invalidResults.Add(Reject("duplicate-property", baseline.Insert(baseline.IndexOf('{') + 1, "\"schemaVersion\":\"1.0\",")));
        var existing = Path.Combine(output, "candidate.html");
        var originalHtmlHash = FileSha256(existing);
        check("sensitivity rejects malformed input and output collisions without modifying files",
            invalidResults.All(result => result)
            && ThresholdSensitivityReport.Run(candidatePath, candidatePath) == 1
            && ThresholdSensitivityReport.Run(manualPath, existing) == 1
            && FileSha256(existing) == originalHtmlHash
            && inputPaths.All(path => FileSha256(path) == originalHashes[path])
            && !Directory.EnumerateFiles(output, "*.tmp.*").Any()
            && Render(candidatePath, "recovered.html") == candidateHtml,
            $"{invalidResults.Count} invalid records rejected, source/output bytes preserved, normal recovery verified");

        JsonObject Copy(string id, double minimum, double? maximum)
        {
            var candidate = selected.DeepClone().AsObject();
            candidate["candidateId"] = id;
            candidate["minimum"] = minimum;
            candidate["maximum"] = maximum;
            return candidate;
        }

        string Render(string input, string name)
        {
            var path = Path.Combine(output, name);
            var exitCode = ThresholdSensitivityReport.Run(input, path);
            if (exitCode != 0) throw new InvalidDataException($"Sensitivity HTML fixture failed: {name}");
            return File.ReadAllText(path);
        }

        bool Reject(string name, string json)
        {
            var input = Path.Combine(output, name + ".invalid.json");
            var path = Path.Combine(output, name + ".must-not-exist.html");
            File.WriteAllText(input, json);
            return ThresholdSensitivityReport.Run(input, path) == 1 && !File.Exists(path);
        }

        static void RejectSecondGood(JsonObject candidate)
        {
            candidate["decisions"]![1]!["predictedRole"] = "Bad";
            candidate["decisions"]![1]!["decision"] = "FalseReject";
            candidate["goodAcceptedCount"] = 1;
            candidate["goodRejectedCount"] = 1;
            candidate["correctCount"] = 3;
            candidate["errorCount"] = 1;
        }

        static string Between(string text, string start, string end)
        {
            var first = text.IndexOf(start, StringComparison.Ordinal);
            var last = first < 0 ? -1 : text.IndexOf(end, first, StringComparison.Ordinal);
            return first < 0 || last < 0 ? string.Empty : text[first..last];
        }

        static bool IsSingleSelection(string html) => Regex.Count(html, "class=\"selected\"") == 1;
        static string SelectedId(string html) => Regex.Match(html, "data-candidate=\"([^\"]+)\" class=\"selected\"").Groups[1].Value;
        static string WithoutManifestIdentity(string html) => Regex.Replace(html, " data-manifest-sha256=\"[^\"]+\"", string.Empty);
        static string VisibleOnly(string html) => Regex.Replace(html, "<[^>]*>", string.Empty);
    }

    private static bool VerifySensitivity(
        JsonElement report, string recipePath, string candidateId, string appliedMode, IReadOnlyList<string> expectedValues)
    {
        var sensitivity = report.GetProperty("sensitivity");
        var candidates = ResolvePointer(report, sensitivity, "candidateCollectionReference");
        var candidateKey = sensitivity.GetProperty("candidateKey").GetString()!;
        var selected = candidates.EnumerateArray().Single(candidate => candidate.GetProperty(candidateKey).GetString() == candidateId);
        var fields = sensitivity.GetProperty("candidateAxisFields").EnumerateArray()
            .Concat(sensitivity.GetProperty("candidateCountFields").EnumerateArray());
        var changes = ResolvePointer(report, sensitivity, "appliedValuesReference");
        var valueField = sensitivity.GetProperty("appliedValueField").GetString()!;
        return sensitivity.GetProperty("candidatePopulation").GetString() == "Tuning"
            && sensitivity.GetProperty("selectedCandidateId").GetString() == candidateId
            && sensitivity.GetProperty("appliedMode").GetString() == appliedMode
            && sensitivity.GetProperty("errorRankingFields").EnumerateArray().Select(item => item.GetString())
                .SequenceEqual(["errorCount", "badAcceptedCount", "goodRejectedCount"])
            && sensitivity.GetProperty("errorWeightPerMisclassification").GetInt32() == 1
            && sensitivity.GetProperty("businessCostPolicy").GetString() == "unspecified"
            && sensitivity.GetProperty("inputRecipeSha256").GetString() == FileSha256(recipePath)
            && sensitivity.GetProperty("validationSetManifestSha256").GetString()
                == FileSha256(ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath))
            && fields.All(field => selected.TryGetProperty(field.GetString()!, out _))
            && selected.GetProperty("developmentSampleCount").GetInt32() == 4
            && selected.GetProperty("goodRejectedCount").GetInt32() + selected.GetProperty("badAcceptedCount").GetInt32()
                == selected.GetProperty("errorCount").GetInt32()
            && changes.EnumerateArray().Select(change => change.GetProperty(valueField).GetString()).SequenceEqual(expectedValues)
            && ResolvePointer(report, sensitivity, "heldOutEvidenceReference").GetArrayLength() == 1;
    }

    private static JsonElement ResolvePointer(JsonElement report, JsonElement sensitivity, string field) =>
        sensitivity.GetProperty(field).GetString()!.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Aggregate(report, (element, property) => element.GetProperty(property));

    private static string FileSha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static Fixture CreateFixture(string directory)
    {
        var taughtPath = Path.Combine(directory, "threshold-correction-taught.C3D");
        var goodLowPath = Path.Combine(directory, "threshold-correction-good-low.C3D");
        var goodHighPath = Path.Combine(directory, "threshold-correction-good-high.C3D");
        var badLowPath = Path.Combine(directory, "threshold-correction-bad-low.C3D");
        var badHighPath = Path.Combine(directory, "threshold-correction-bad-high.C3D");
        var heldOutPath = Path.Combine(directory, "threshold-correction-heldout.C3D");
        var unassignedPath = Path.Combine(directory, "threshold-correction-unassigned-tuning.C3D");
        CreateThicknessFixture(taughtPath, 3d);
        CreateThicknessFixture(goodLowPath, 2d);
        CreateThicknessFixture(goodHighPath, 4d);
        CreateThicknessFixture(badLowPath, -10d);
        CreateThicknessFixture(badHighPath, 20d);
        CreateThicknessFixture(heldOutPath, 3d);
        CreateThicknessFixture(unassignedPath, 55d);

        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(taughtPath);
        var sourceInfo = new FileInfo(taughtPath);
        var source = new ToolRecipeSource(
            "source.validation.threshold-runner",
            "Threshold Correction Runner source",
            "C3D",
            "model",
            "frame.c3d-grid-index",
            taughtPath,
            sourceInfo.Length,
            binding.ContentSha256,
            binding.GridWidth,
            binding.GridHeight);
        var reference = new ToolRecipeSelection(
            "selection.validation.threshold-runner.reference",
            "Reference ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            source.Id,
            source.FrameId,
            binding,
            new ToolRecipeGridRectangle(0, 0, 2, 4),
            null,
            null);
        var measurement = new ToolRecipeSelection(
            "selection.validation.threshold-runner.measurement",
            "Measurement ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            source.Id,
            source.FrameId,
            binding,
            new ToolRecipeGridRectangle(2, 0, 2, 4),
            null,
            null);
        var step = new ToolRecipeStep(
            "step.validation.threshold-runner.thickness",
            "thickness",
            "Thickness",
            3,
            [source.Id, reference.Id, measurement.Id],
            "result.validation.threshold-runner.thickness",
            [
                new ToolRecipeParameter("MinimumThickness", "0"),
                new ToolRecipeParameter("MaximumThickness", "10"),
                new ToolRecipeParameter("MinimumValidSampleCount", "1")
            ]);
        var document = new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Threshold Correction Runner fixture",
            source,
            [],
            [step],
            [reference, measurement]);
        var recipePath = Path.Combine(
            directory,
            "threshold-correction-runner-fixture.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, document);
        var samples = new[]
        {
            new ToolRecipeValidationSampleDefinition(1, goodLowPath, ToolRecipeValidationSampleRole.Good),
            new ToolRecipeValidationSampleDefinition(2, goodHighPath, ToolRecipeValidationSampleRole.Good),
            new ToolRecipeValidationSampleDefinition(3, badLowPath, ToolRecipeValidationSampleRole.Bad),
            new ToolRecipeValidationSampleDefinition(4, badHighPath, ToolRecipeValidationSampleRole.Bad),
            new ToolRecipeValidationSampleDefinition(5, unassignedPath, ToolRecipeValidationSampleRole.HeldOut)
            { Expectation = ToolRecipeValidationExpectation.Unset, Usage = ToolRecipeValidationUsage.Adjustment },
            new ToolRecipeValidationSampleDefinition(6, heldOutPath, ToolRecipeValidationSampleRole.HeldOut)
            { Expectation = ToolRecipeValidationExpectation.Ok, Usage = ToolRecipeValidationUsage.HeldOut }
        }.Select(sample => sample with
        {
            Lineage = new ToolRecipeValidationSampleLineage($"specimen-{sample.Order}",
                sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut ? "lot-test" : "lot-tuning")
        }).ToArray();
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(
            recipePath,
            new ToolRecipeValidationSetDefinition(
                ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                document.Name,
                document.Source.ContentSha256!,
                samples));
        var result = ToolRecipeValidationSetExecution.Execute(
            document,
            samples.Select(ToolRecipeValidationSampleInput.FromDefinition).ToArray());
        var candidates = ToolRecipeThresholdCandidateAnalyzer.Analyze(document, result).Candidates;
        var candidate = candidates.First(item =>
            ToolRecipeThresholdCandidateParameterMapper.TryCreateProposal(
                document,
                item,
                out _,
                out _));
        return new Fixture(recipePath, candidate.CandidateId);
    }

    private static void CreateThicknessFixture(string path, double thickness)
    {
        var values = new double[16];
        for (var row = 0; row < 4; row++)
        for (var column = 0; column < 4; column++)
        {
            var plane = 10d + (0.5d * row) + (0.25d * column);
            values[row * 4 + column] = row < 2 ? plane : plane + thickness;
        }

        C3DHeightFieldSnapshot.CreateForVerification(
            "source.validation.threshold-runner",
            4,
            4,
            values).SaveC3D(path);
    }

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3
        && bytes[0] == 0xEF
        && bytes[1] == 0xBB
        && bytes[2] == 0xBF;

    private sealed record Fixture(string RecipePath, string CandidateId);
}
