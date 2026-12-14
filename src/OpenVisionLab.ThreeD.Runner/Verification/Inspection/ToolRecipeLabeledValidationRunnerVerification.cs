using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;

internal static class ToolRecipeLabeledValidationRunnerVerification
{
    public static int Run(string reportPath)
    {
        var fullReportPath = Path.GetFullPath(reportPath);
        var directory =
            Path.GetDirectoryName(fullReportPath)
            ?? Environment.CurrentDirectory;
        Directory.CreateDirectory(directory);

        var lines = new List<string> { "Labeled Validation Runner report verification" };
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
            var runnerReportPath = Path.Combine(directory, "labeled-validation-runner.json");
            var firstExitCode = ToolRecipeLabeledValidationRunnerExecution.Run(
                fixture.RecipePath,
                runnerReportPath);
            var firstBytes = File.ReadAllBytes(runnerReportPath);
            var overwriteExitCode = ToolRecipeLabeledValidationRunnerExecution.Run(
                fixture.RecipePath,
                runnerReportPath);
            var overwriteBytes = File.ReadAllBytes(runnerReportPath);
            using var report = JsonDocument.Parse(overwriteBytes);
            var root = report.RootElement;
            var executionSamples = root.GetProperty("execution").GetProperty("samples");
            var evidence = root.GetProperty("evidence");
            var validationSet = root.GetProperty("validationSet");
            var candidates = root.GetProperty("thresholdCandidates");
            var separation = root.GetProperty("contentSeparation");
            var duplicate = separation.GetProperty("crossSplitDuplicates")[0];
            var missing = VerifyMissingIdentity(directory);
            var auditEdges = VerifyCaseInsensitiveAudit(executionSamples[0].GetProperty("sourceContentSha256").GetString()!);
            var group = VerifyGroupSeparation(directory);
            var outcomes = VerifySampleOutcomes(directory, fixture.RecipePath);
            var temporaryFilesRemain = Directory.EnumerateFiles(
                    directory,
                    "labeled-validation-runner.json.tmp.*")
                .Any();

            Check(
                "success execution preserves existing report contract",
                firstExitCode == 0
                && overwriteExitCode == 0
                && root.GetProperty("schemaVersion").GetString() == "1.1"
                && validationSet.GetProperty("sampleCount").GetInt32() == 4
                && executionSamples.GetArrayLength() == 4
                && executionSamples.EnumerateArray().All(sample => sample.GetProperty("steps").EnumerateArray()
                    .All(step => !step.TryGetProperty("colorSnapshot", out _)))
                && evidence.GetProperty("goodSampleCount").GetInt32() == 1
                && evidence.GetProperty("badSampleCount").GetInt32() == 1
                && evidence.GetProperty("heldOutSampleCount").GetInt32() == 1
                && executionSamples[2].GetProperty("effectiveExpectation").GetString() == "Ng"
                && executionSamples[2].GetProperty("effectiveUsage").GetString() == "HeldOut"
                && executionSamples[3].GetProperty("effectiveExpectation").GetString() == "Unset"
                && executionSamples[3].GetProperty("effectiveUsage").GetString() == "Adjustment"
                && candidates.GetProperty("developmentSampleCount").GetInt32() == 2
                && candidates.GetProperty("heldOutSampleCount").GetInt32() == 1
                && separation.GetProperty("adjustmentSampleCount").GetInt32() == 3
                && separation.GetProperty("heldOutSampleCount").GetInt32() == 1
                && separation.GetProperty("crossSplitDuplicateHashCount").GetInt32() == 1
                && separation.GetProperty("missingIdentityCount").GetInt32() == 0
                && !separation.GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean()
                && !separation.GetProperty("physicalIndependenceAssessed").GetBoolean()
                && duplicate.GetProperty("sha256").GetString() == executionSamples[0].GetProperty("sourceContentSha256").GetString()
                && duplicate.GetProperty("samples").EnumerateArray().Select(sample => sample.GetProperty("order").GetInt32()).SequenceEqual([1, 2, 4, 3])
                && duplicate.GetProperty("samples").EnumerateArray().Select(sample => sample.GetProperty("sourcePath").GetString())
                    .SequenceEqual(new[] { 0, 1, 3, 2 }.Select(index => executionSamples[index].GetProperty("sourcePath").GetString()))
                && !root.GetProperty("groupSeparation").GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
                && root.GetProperty("groupSeparation").GetProperty("incompleteSampleCount").GetInt32() == 4
                && missing && auditEdges && group && outcomes,
                $"firstExit={firstExitCode};overwriteExit={overwriteExitCode};samples={executionSamples.GetArrayLength()};good={evidence.GetProperty("goodSampleCount").GetInt32()};bad={evidence.GetProperty("badSampleCount").GetInt32()};heldOut={evidence.GetProperty("heldOutSampleCount").GetInt32()};crossSplitDuplicates={separation.GetProperty("crossSplitDuplicateHashCount").GetInt32()};missingIdentity={missing};caseInsensitiveAndEmptySplit={auditEdges};groupSeparation={group};sampleOutcomes={outcomes}");
            Check(
                "overwrite is complete and UTF-8 has no BOM",
                firstBytes.Length > 0
                && overwriteBytes.Length > 0
                && !HasUtf8Bom(overwriteBytes)
                && root.ValueKind == JsonValueKind.Object,
                $"firstBytes={firstBytes.Length};overwriteBytes={overwriteBytes.Length};bom={HasUtf8Bom(overwriteBytes)}");
            Check(
                "temporary report files are cleaned",
                !temporaryFilesRemain,
                $"temporaryFilesRemain={temporaryFilesRemain}");

            var lockedPath = Path.Combine(directory, "labeled-validation-locked.json");
            var lockedSentinel = Encoding.UTF8.GetBytes("pre-existing-locked-report");
            File.WriteAllBytes(lockedPath, lockedSentinel);
            var lockedExitCode = -1;
            using (var lockedStream = new FileStream(
                       lockedPath,
                       FileMode.Open,
                       FileAccess.Read,
                       FileShare.Read))
            {
                lockedExitCode = ToolRecipeLabeledValidationRunnerExecution.Run(
                    fixture.RecipePath,
                    lockedPath);
            }

            var invalidParent = Path.Combine(directory, "labeled-validation-parent-marker");
            File.WriteAllText(invalidParent, "parent-marker", new UTF8Encoding(false));
            var invalidParentReport = Path.Combine(invalidParent, "report.json");
            var invalidParentExitCode = ToolRecipeLabeledValidationRunnerExecution.Run(
                fixture.RecipePath,
                invalidParentReport);
            Check(
                "locked and invalid-parent failures preserve existing outputs",
                lockedExitCode == 1
                && File.ReadAllBytes(lockedPath).SequenceEqual(lockedSentinel)
                && invalidParentExitCode == 1
                && File.ReadAllText(invalidParent) == "parent-marker"
                && !Directory.EnumerateFiles(directory, "labeled-validation-locked.json.tmp.*").Any()
                && !Directory.EnumerateFiles(directory, "labeled-validation-parent-marker.tmp.*").Any(),
                $"lockedExit={lockedExitCode};invalidParentExit={invalidParentExitCode};lockedPreserved={File.ReadAllBytes(lockedPath).SequenceEqual(lockedSentinel)};invalidParentPreserved={File.ReadAllText(invalidParent) == "parent-marker"}");
            VerifyInspectionTransfer(directory, Check);
        }
        catch (Exception exception)
        {
            Check("unhandled verification exception", false, exception.ToString());
        }

        File.WriteAllLines(fullReportPath, lines);
        Console.WriteLine($"Labeled Validation Runner verification: {passed}/{total} passed | {fullReportPath}");
        return total > 0 && passed == total ? 0 : 1;
    }

    private static void VerifyInspectionTransfer(string directory, Action<string, bool, string> check)
    {
        var work = Path.Combine(directory, $"inspection-transfer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(work);
        var recipePath = CreateFixture(work).RecipePath;
        var recipe = ToolRecipeDocumentStore.Load(recipePath);
        var manifest = ToolRecipeValidationSetDefinitionStore.GetPathForRecipe(recipePath);
        var originalRecipeBytes = File.ReadAllBytes(recipePath);
        var recipeHash = Convert.ToHexString(SHA256.HashData(originalRecipeBytes));
        var context = ToolRecipeValidationSetDefinitionStore.CreateCalculationContextSha256(recipe);
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(recipePath)!;
        var firstSample = definition.Samples[0] with { Lineage = new("specimen-A", "lot-A", recipe.Source.ContentSha256) };
        definition = definition with
        {
            RecipeContentSha256 = recipeHash,
            CalculationContextSha256 = context,
            Samples = [firstSample, .. definition.Samples.Skip(1)]
        };
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath, definition);

        string CreateSource(string name, double edge)
        {
            var path = Path.Combine(work, $"{name}.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(recipe.Source.Id, 4, 4,
                Enumerable.Range(0, 16).Select(index => edge + index % 4).ToArray()).SaveC3D(path);
            return path;
        }

        string WriteRun(string name, string path, string selected, string? runId = null, ResultStatus status = ResultStatus.Fail,
            RunRecordWorkflowKind workflow = RunRecordWorkflowKind.Inspection)
        {
            var target = Path.Combine(work, $"{name}.json");
            var record = new InspectionRunRecord(InspectionRunRecord.CurrentSchemaVersion, runId ?? name, DateTimeOffset.UnixEpoch,
                new("tool-recipe", recipe.SchemaVersion, path, FileSha256(path)),
                new(recipe.Source.Id, selected, FileSha256(selected), new FileInfo(selected).Length, recipe.Source.Unit)
                { FrameId = recipe.Source.FrameId },
                "Thickness", status, "Synthetic recorded inspection outcome", 3, [], [], "NotCompared",
                new("not-run-by-this-command", null, null, target, null, null))
            { WorkflowKind = workflow };
            InspectionRunRecordJson.Write(target, record);
            return target;
        }

        int Transfer(string run, string source, string usage = "Test") => RunnerCommandRouter.Run(
            ["--add-inspection-to-validation", run, "--recipe", recipePath, "--source", source, "--usage", usage]);

        var selected = CreateSource("selected-NG", 50);
        var similar = CreateSource("unselected-NG", 51);
        var selectedRun = WriteRun("selected-run", recipePath, selected);
        var similarRun = WriteRun("unselected-run", recipePath, similar);
        var selectedBytes = File.ReadAllBytes(selected);
        var selectedRecordBytes = File.ReadAllBytes(selectedRun);
        var similarRecordBytes = File.ReadAllBytes(similarRun);
        var selectedSourceHash = FileSha256(selected);
        var selectedRunHash = FileSha256(selectedRun);
        var initialFiles = Directory.GetFiles(work).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        var selectedExit = Transfer(selectedRun, selected);
        var appended = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(recipePath, out var manifestHash)!;
        var row = appended.Samples.Last();
        check("transfer adds just the explicitly selected NG with Test usage and no assumed expectation",
            selectedExit == 0 && appended.Samples.Count == 5 && row.Order == 5 && row.SourcePath == selected
            && row.EffectiveUsage == ToolRecipeValidationUsage.HeldOut && row.EffectiveExpectation == ToolRecipeValidationExpectation.Unset
            && row.ExpectedSourceSha256 == selectedSourceHash && appended.Samples.All(sample => sample.SourcePath != similar)
            && recipe.Source.ContentSha256 != selectedSourceHash,
            $"exit={selectedExit};selected={row.SourcePath};samples={appended.Samples.Count};manifest={manifest}");
        check("reopened manifest preserves origin, old specimen and group, exact inputs, and executes nothing",
            row.Lineage?.InspectionOrigin == new ToolRecipeValidationInspectionOrigin("selected-run", selectedRunHash, recipeHash, ResultStatus.Fail)
            && appended.Samples[0].Lineage == firstSample.Lineage?.Normalize()
            && File.ReadAllBytes(recipePath).SequenceEqual(originalRecipeBytes)
            && File.ReadAllBytes(selected).SequenceEqual(selectedBytes) && File.ReadAllBytes(selectedRun).SequenceEqual(selectedRecordBytes)
            && File.ReadAllBytes(similarRun).SequenceEqual(similarRecordBytes)
            && Directory.GetFiles(work).Order(StringComparer.OrdinalIgnoreCase).SequenceEqual(initialFiles),
            $"run={row.Lineage?.InspectionOrigin?.RunId};source={selectedSourceHash};manifest={manifestHash}");

        var stableManifest = File.ReadAllBytes(manifest);
        bool Preserved() => File.ReadAllBytes(manifest).SequenceEqual(stableManifest);
        var copiedSource = Path.Combine(work, "copied-NG.C3D");
        File.Copy(selected, copiedSource);
        var duplicateContentRun = WriteRun("copied-content-run", recipePath, copiedSource);
        var duplicateRun = WriteRun("duplicate-run", recipePath, similar, runId: "selected-run");
        var legacyContent = Path.Combine(work, "legacy-content-copy.C3D");
        File.Copy(firstSample.SourcePath, legacyContent);
        var existingContentRun = WriteRun("legacy-content-run", recipePath, legacyContent);
        check("duplicate path, pinned content, live unpinned content, and origin are rejected",
            Transfer(selectedRun, selected) == 1 && Preserved()
            && Transfer(duplicateContentRun, copiedSource) == 1 && Preserved()
            && Transfer(existingContentRun, legacyContent) == 1 && Preserved()
            && Transfer(duplicateRun, similar) == 1 && Preserved(), $"manifest={manifest}");

        var movedRun = Path.Combine(work, "copied-run-record.json");
        File.Copy(similarRun, movedRun);
        var validationRun = WriteRun("validation-run", recipePath, similar, workflow: RunRecordWorkflowKind.Validation);
        check("other workflow, copied record location, wrong selected input, and duplicate selector are rejected",
            Transfer(validationRun, similar) == 1 && Preserved()
            && Transfer(movedRun, similar) == 1 && Preserved()
            && Transfer(similarRun, selected) == 1 && Preserved()
            && RunnerCommandRouter.Run(["--add-inspection-to-validation", similarRun, "--recipe", recipePath,
                "--source", similar, "--source", selected]) == 2 && Preserved(), "Original manifest bytes retained.");

        File.AppendAllText(recipePath, " ");
        var changedRecipe = Transfer(similarRun, similar) == 1 && Preserved();
        File.WriteAllBytes(recipePath, originalRecipeBytes);
        var similarBytes = File.ReadAllBytes(similar);
        File.Copy(selected, similar, overwrite: true);
        var changedSource = Transfer(similarRun, similar) == 1 && Preserved();
        File.WriteAllBytes(similar, similarBytes);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        var canceledBeforeSave = false;
        try
        {
            InspectionValidationTransferExecution.Execute(similarRun, recipePath, similar, ToolRecipeValidationUsage.Adjustment, canceled.Token);
        }
        catch (OperationCanceledException)
        {
            canceledBeforeSave = Preserved();
        }

        check("changed recipe, changed inspection input and canceled request leave the set intact",
            changedRecipe && changedSource && canceledBeforeSave && Preserved(),
            $"recipe={changedRecipe};source={changedSource};canceled={canceledBeforeSave}");

        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath, appended with { CalculationContextSha256 = new string('0', 64) });
        var changedManifest = File.ReadAllBytes(manifest);
        var mismatchedContextRejected = Transfer(similarRun, similar) == 1 && File.ReadAllBytes(manifest).SequenceEqual(changedManifest)
            && !File.Exists($"{recipePath}.inspection-transfer.validation-set.json");
        var staleRejected = false;
        try
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipeIfUnchanged(recipePath, appended, manifestHash);
        }
        catch (IOException)
        {
            staleRejected = File.ReadAllBytes(manifest).SequenceEqual(changedManifest);
        }
        File.WriteAllBytes(manifest, stableManifest);
        var canceledBeforeReplace = false;
        try
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipeIfUnchanged(recipePath, appended, manifestHash, canceled.Token);
        }
        catch (OperationCanceledException)
        {
            canceledBeforeReplace = Preserved();
        }
        var ambiguousManifest = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(stableManifest).TrimEnd()[..^1] + ",\"unknown\":true}");
        File.WriteAllBytes(manifest, ambiguousManifest);
        var incompatibleFormatRejected = Transfer(similarRun, similar) == 1 && File.ReadAllBytes(manifest).SequenceEqual(ambiguousManifest);
        File.WriteAllBytes(manifest, stableManifest);
        bool concurrentRejected;
        using (new FileStream($"{manifest}.inspection-transfer.lock", FileMode.CreateNew,
                   FileAccess.Write, FileShare.None, bufferSize: 4096, FileOptions.DeleteOnClose))
        {
            concurrentRejected = Transfer(similarRun, similar) == 1 && Preserved();
        }
        check("incompatible and changed-on-disk manifests are preserved and staging files are removed",
            mismatchedContextRejected && staleRejected && canceledBeforeReplace && incompatibleFormatRejected && concurrentRejected
            && !Directory.EnumerateFiles(work, "*.tmp.*").Any()
            && !Directory.EnumerateFiles(work, "*.inspection-transfer.lock").Any(),
            $"context={mismatchedContextRejected};stale={staleRejected};canceled={canceledBeforeReplace};format={incompatibleFormatRejected};concurrent={concurrentRejected}");

        var tuningRecipe = Path.Combine(work, "tuning.ov3d-recipe.json");
        File.Copy(recipePath, tuningRecipe);
        var errorRun = WriteRun("tuning-error-run", tuningRecipe, similar, status: ResultStatus.Error);
        var tuningExit = RunnerCommandRouter.Run(
            ["--add-inspection-to-validation", errorRun, "--recipe", tuningRecipe, "--source", similar, "--usage", "Tuning"]);
        var tuning = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(tuningRecipe);
        check("a new set accepts an Error record with Tuning usage and still leaves expectation unset",
            tuningExit == 0 && tuning?.Samples.SingleOrDefault() is { EffectiveUsage: ToolRecipeValidationUsage.Adjustment,
                EffectiveExpectation: ToolRecipeValidationExpectation.Unset, Lineage.InspectionOrigin.Status: ResultStatus.Error }
            && tuning.RecipeSourceSha256 == recipe.Source.ContentSha256 && tuning.RecipeContentSha256 == recipeHash
            && tuning.CalculationContextSha256 == context, $"exit={tuningExit};recipe={tuningRecipe}");

        var cliRecipe = Path.Combine(work, "cli-readback.ov3d-recipe.json");
        File.Copy(recipePath, cliRecipe);
        var cliRun = WriteRun("cli-record", cliRecipe, selected);
        File.WriteAllLines(Path.Combine(directory, "transfer-cli-inputs.txt"), [cliRun, cliRecipe, selected]);
    }

    private static string FileSha256(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    private static bool VerifyMissingIdentity(string directory)
    {
        var fixtureDirectory = Path.Combine(directory, "missing-sample");
        Directory.CreateDirectory(fixtureDirectory);
        var fixture = CreateFixture(fixtureDirectory);
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var missingSample = new ToolRecipeValidationSampleDefinition(5, Path.Combine(fixtureDirectory, "not-present.C3D"), ToolRecipeValidationSampleRole.HeldOut);
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition with { Samples = [.. definition.Samples, missingSample] });
        var path = Path.Combine(fixtureDirectory, "report.json");
        var exit = ToolRecipeLabeledValidationRunnerExecution.Run(fixture.RecipePath, path);
        using var json = JsonDocument.Parse(File.ReadAllBytes(path));
        var execution = json.RootElement.GetProperty("execution");
        var separation = json.RootElement.GetProperty("contentSeparation");
        var missing = separation.GetProperty("missingIdentities")[0];
        return exit == 1 && execution.GetProperty("status").GetString() == "Error"
            && execution.GetProperty("samples").GetArrayLength() == 5
            && execution.GetProperty("samples")[4].GetProperty("sourceContentSha256").GetString() == string.Empty
            && separation.GetProperty("missingIdentityCount").GetInt32() == 1
            && missing.GetProperty("reason").GetString() == "MissingExecutedSha256"
            && missing.GetProperty("sample").GetProperty("order").GetInt32() == 5
            && json.RootElement.GetProperty("sampleOutcomes").GetProperty("heldOut").GetProperty("overall").GetProperty("errorCount").GetInt32() == 1
            && json.RootElement.GetProperty("groupSeparation").GetProperty("incompleteSamples").EnumerateArray()
                .Any(row => row.GetProperty("sample").GetProperty("order").GetInt32() == 5
                    && row.GetProperty("reasons").EnumerateArray().Any(reason => reason.GetString() == "UnconfirmedSourceIdentity"))
            && !separation.GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean();
    }

    private static bool VerifyGroupSeparation(string directory)
    {
        var fixtureDirectory = Path.Combine(directory, "source-group-fixture");
        Directory.CreateDirectory(fixtureDirectory);
        var fixture = CreateFixture(fixtureDirectory);
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(fixture.RecipePath)!;
        var distinct = definition.Samples.Select(sample =>
        {
            var values = Enumerable.Range(0, 16).Select(index => 100d + sample.Order * 10d + index).ToArray();
            C3DHeightFieldSnapshot.CreateForVerification("source.validation.runner", 4, 4, values).SaveC3D(sample.SourcePath);
            return sample with
            {
                Lineage = new ToolRecipeValidationSampleLineage($" specimen-{sample.Order} ", sample.EffectiveUsage == ToolRecipeValidationUsage.HeldOut ? "lot-test" : "lot-tuning")
            };
        }).ToArray();
        using var disjoint = Run("disjoint", distinct, out var disjointExit);
        var rootSha = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(distinct[0].SourcePath).ContentSha256;
        var shared = distinct.Select((sample, index) => index switch
        {
            1 => sample with { Lineage = sample.Lineage! with { RootSourceSha256 = rootSha } },
            2 => sample with { Lineage = new ToolRecipeValidationSampleLineage(" SPECIMEN-1 ", " LOT-TUNING ", $" {rootSha.ToLowerInvariant()} ") },
            _ => sample
        }).ToArray();
        using var overlap = Run("overlap", shared, out var overlapExit);
        var incomplete = new[]
        {
            distinct[0] with { Lineage = distinct[0].Lineage! with { SpecimenId = null } }, distinct[1],
            distinct[2] with { Lineage = distinct[2].Lineage! with { LotId = null } }, distinct[3]
        };
        using var missing = Run("missing", incomplete, out var missingExit);

        var disjointGroup = disjoint.RootElement.GetProperty("groupSeparation");
        var overlapGroup = overlap.RootElement.GetProperty("groupSeparation");
        var conflicts = overlapGroup.GetProperty("crossSplitGroupConflicts");
        var missingGroup = missing.RootElement.GetProperty("groupSeparation");
        var test = overlap.RootElement.GetProperty("execution").GetProperty("samples")[2];
        return disjointExit == 0 && overlapExit == 0 && missingExit == 0
            && disjointGroup.GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
            && !disjointGroup.GetProperty("physicalIndependenceAssessed").GetBoolean()
            && overlap.RootElement.GetProperty("contentSeparation").GetProperty("eligibleForContentSeparatedEvaluation").GetBoolean()
            && !overlapGroup.GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean()
            && TestPercentagesAreWithheld(overlap.RootElement)
            && overlapGroup.GetProperty("adjustmentSampleCount").GetInt32() == 3
            && overlapGroup.GetProperty("heldOutSampleCount").GetInt32() == 1
            && overlapGroup.GetProperty("crossSplitGroupConflictCount").GetInt32() == 3 && conflicts.GetArrayLength() == 3
            && IsConflict(conflicts[0], "SharedSpecimenId", "SPECIMEN-1", [1, 3])
            && IsConflict(conflicts[1], "SharedLotId", "LOT-TUNING", [1, 2, 4, 3])
            && IsConflict(conflicts[2], "SharedRootSourceSha256", rootSha, [1, 2, 3])
            && test.GetProperty("lineage").GetProperty("specimenId").GetString() == "SPECIMEN-1"
            && test.GetProperty("effectiveExpectation").GetString() == "Ng" && test.GetProperty("effectiveUsage").GetString() == "HeldOut"
            && missingGroup.GetProperty("incompleteSampleCount").GetInt32() == 2
            && missingGroup.GetProperty("incompleteSamples").EnumerateArray()
                .Select(row => row.GetProperty("reasons")[0].GetString()).SequenceEqual(["MissingSpecimenId", "MissingLotId"])
            && !missingGroup.GetProperty("eligibleForGroupSeparatedEvaluation").GetBoolean();

        JsonDocument Run(string name, ToolRecipeValidationSampleDefinition[] samples, out int exit)
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(fixture.RecipePath, definition with { Samples = samples });
            var path = Path.Combine(fixtureDirectory, name + ".json");
            exit = ToolRecipeLabeledValidationRunnerExecution.Run(fixture.RecipePath, path);
            return JsonDocument.Parse(File.ReadAllBytes(path));
        }

        static bool IsConflict(JsonElement conflict, string reason, string groupId, int[] orders) =>
            conflict.GetProperty("reason").GetString() == reason && conflict.GetProperty("groupId").GetString() == groupId
            && conflict.GetProperty("samples").EnumerateArray().Select(sample => sample.GetProperty("order").GetInt32()).SequenceEqual(orders);
    }

    private static bool VerifySampleOutcomes(string directory, string recipePath)
    {
        var fixtureDirectory = Path.Combine(directory, "sample-outcomes");
        Directory.CreateDirectory(fixtureDirectory);
        var document = ToolRecipeDocumentStore.Load(recipePath);
        var outcomeRecipe = Path.Combine(fixtureDirectory, "outcomes.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(outcomeRecipe, document);
        var cases = Enumerable.Repeat((ToolRecipeValidationExpectation.Ok, ResultStatus.Pass), 6)
            .Concat(Enumerable.Repeat((ToolRecipeValidationExpectation.Ok, ResultStatus.Fail), 2))
            .Append((ToolRecipeValidationExpectation.Ng, ResultStatus.Pass))
            .Concat(Enumerable.Repeat((ToolRecipeValidationExpectation.Ng, ResultStatus.Fail), 3))
            .Append((ToolRecipeValidationExpectation.Unset, ResultStatus.Pass))
            .Append((ToolRecipeValidationExpectation.Ok, ResultStatus.Pass)).ToArray();
        var samples = cases.Select((item, index) =>
        {
            var (expectation, expectedStatus) = item;
            var usage = index == cases.Length - 1 ? ToolRecipeValidationUsage.Adjustment : ToolRecipeValidationUsage.HeldOut;
            var path = Path.Combine(fixtureDirectory, $"sample-{index + 1}.C3D");
            var values = Enumerable.Range(0, 16).Select(cell =>
                100d + index * 4d + 0.5d * (cell / 4) + 0.25d * (cell % 4) + (cell >= 8 ? expectedStatus == ResultStatus.Pass ? 3d : 20d : 0d)).ToArray();
            C3DHeightFieldSnapshot.CreateForVerification(document.Source.Id, 4, 4, values).SaveC3D(path);
            return new ToolRecipeValidationSampleDefinition(index + 1, path, ToolRecipeValidationSampleRole.HeldOut)
            {
                Expectation = expectation,
                Usage = usage,
                Lineage = new ToolRecipeValidationSampleLineage($"specimen-{index + 1}", usage == ToolRecipeValidationUsage.HeldOut ? "lot-test" : "lot-tuning")
            };
        }).ToArray();
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(outcomeRecipe, new ToolRecipeValidationSetDefinition(
            ToolRecipeValidationSetDefinition.CurrentSchemaVersion, document.Name, document.Source.ContentSha256!, samples));
        var reportPath = Path.Combine(fixtureDirectory, "eligible.json");
        var exit = ToolRecipeLabeledValidationRunnerExecution.Run(outcomeRecipe, reportPath);
        using var json = JsonDocument.Parse(File.ReadAllBytes(reportPath));
        var root = json.RootElement;
        var test = root.GetProperty("sampleOutcomes").GetProperty("heldOut");
        var overall = test.GetProperty("overall");
        var tuning = root.GetProperty("sampleOutcomes").GetProperty("adjustment").GetProperty("overall");
        var lot = test.GetProperty("lots")[0];
        return exit == 0 && test.GetProperty("percentagesEligible").GetBoolean()
            && overall.GetProperty("sampleCount").GetInt32() == 13
            && overall.GetProperty("okToPass").GetInt32() == 6 && overall.GetProperty("okToFail").GetInt32() == 2
            && overall.GetProperty("ngToPass").GetInt32() == 1 && overall.GetProperty("ngToFail").GetInt32() == 3
            && overall.GetProperty("unsetExpectationCount").GetInt32() == 1
            && IsRate(overall.GetProperty("falseReject"), 2, 8, 25) && IsRate(overall.GetProperty("falseAccept"), 1, 4, 25)
            && lot.GetProperty("lotId").GetString() == "lot-test"
            && JsonElement.DeepEquals(lot.GetProperty("outcomes"), overall)
            && IsRate(tuning.GetProperty("falseReject"), 0, 1, null) && IsRate(tuning.GetProperty("falseAccept"), 0, 0, null)
            && VerifyDiagnosticOutcomeCounts() && VerifyMissingReferenceOutcomes(fixtureDirectory, outcomeRecipe);
    }

    private static bool VerifyMissingReferenceOutcomes(string directory, string recipePath)
    {
        var definition = ToolRecipeValidationSetDefinitionStore.LoadForRecipe(recipePath)!;
        var missingPath = Path.Combine(directory, "missing-reference.C3D");
        var values = Enumerable.Range(0, 16).Select(index => index < 8 ? double.NaN : 55d + index).ToArray();
        C3DHeightFieldSnapshot.CreateForVerification("source.validation.runner", 4, 4, values).SaveC3D(missingPath);
        var missing = new ToolRecipeValidationSampleDefinition(definition.Samples.Count + 1, missingPath, ToolRecipeValidationSampleRole.HeldOut)
        {
            Expectation = ToolRecipeValidationExpectation.Ok,
            Usage = ToolRecipeValidationUsage.HeldOut,
            Lineage = new ToolRecipeValidationSampleLineage("missing-reference-specimen", "lot-test")
        };
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath, definition with { Samples = [.. definition.Samples, missing] });
        try
        {
            var path = Path.Combine(directory, "missing-reference.json");
            var exit = ToolRecipeLabeledValidationRunnerExecution.Run(recipePath, path);
            using var json = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = json.RootElement;
            var execution = root.GetProperty("execution");
            var samples = execution.GetProperty("samples");
            var step = samples[missing.Order - 1].GetProperty("steps")[0];
            var heldOut = root.GetProperty("sampleOutcomes").GetProperty("heldOut");
            var outcomes = heldOut.GetProperty("overall");
            return exit == 1 && execution.GetProperty("status").GetString() == "Error"
                && samples.GetArrayLength() == missing.Order
                && samples[missing.Order - 1].GetProperty("status").GetString() == "Error"
                && step.GetProperty("status").GetString() == "Error" && step.GetProperty("metrics").GetArrayLength() == 0
                && step.GetProperty("evidence").GetString()!.Contains("Reference ROI", StringComparison.Ordinal)
                && !step.GetProperty("evidence").GetString()!.Contains("NaN", StringComparison.Ordinal)
                && samples[0].GetProperty("steps")[0].GetProperty("metrics").EnumerateArray()
                    .Any(metric => metric.GetProperty("name").GetString() == "Mean" && Math.Abs(metric.GetProperty("value").GetDouble() - 3d) < 1e-9)
                && heldOut.GetProperty("percentagesEligible").GetBoolean() && outcomes.GetProperty("errorCount").GetInt32() == 1
                && IsRate(outcomes.GetProperty("falseReject"), 2, 8, 25) && IsRate(outcomes.GetProperty("falseAccept"), 1, 4, 25);
        }
        finally
        {
            ToolRecipeValidationSetDefinitionStore.SaveForRecipe(recipePath, definition);
        }
    }

    private static bool VerifyDiagnosticOutcomeCounts()
    {
        var statuses = new[] { ResultStatus.Warning, ResultStatus.Error, ResultStatus.NotRun, ResultStatus.Pass };
        var samples = statuses.Select((status, index) => new ToolRecipeValidationSampleResult(index + 1, $"recorded-{index}", "",
            ToolRecipeValidationSampleRole.Good, status, "", TimeSpan.Zero, [])
        { Usage = ToolRecipeValidationUsage.Adjustment, Expectation = index == 3 ? ToolRecipeValidationExpectation.Unset : ToolRecipeValidationExpectation.Ok }).ToArray();
        var execution = new ToolRecipeValidationSetResult(ResultStatus.Error, "", TimeSpan.Zero, samples);
        var summary = ToolRecipeValidationOutcomeReporting.ForLabeled(execution).Outcomes;
        return summary.Adjustment.Overall is { SampleCount: 4, UnsetExpectationCount: 1, WarningCount: 1, ErrorCount: 1, NotRunCount: 1 }
            && summary.Adjustment.Overall.FalseReject is { Numerator: 0, MeasuredLabeledDenominator: 0, Percentage: null }
            && summary.HeldOut.Overall is { SampleCount: 0, NotRunCount: 0 };
    }

    private static bool TestPercentagesAreWithheld(JsonElement report)
    {
        var test = report.GetProperty("sampleOutcomes").GetProperty("heldOut");
        var overall = test.GetProperty("overall");
        return !test.GetProperty("percentagesEligible").GetBoolean()
            && overall.GetProperty("falseReject").GetProperty("percentage").ValueKind == JsonValueKind.Null
            && overall.GetProperty("falseAccept").GetProperty("percentage").ValueKind == JsonValueKind.Null
            && test.GetProperty("lots").EnumerateArray().All(lot =>
                lot.GetProperty("outcomes").GetProperty("falseAccept").GetProperty("percentage").ValueKind == JsonValueKind.Null);
    }

    private static bool IsRate(JsonElement item, int numerator, int denominator, double? percentage) =>
        item.GetProperty("numerator").GetInt32() == numerator && item.GetProperty("measuredLabeledDenominator").GetInt32() == denominator
        && (percentage is { } value ? item.GetProperty("percentage").GetDouble() == value : item.GetProperty("percentage").ValueKind == JsonValueKind.Null);

    private static bool VerifyCaseInsensitiveAudit(string sha256)
    {
        var adjustment = new ToolRecipeValidationSampleResult(1, "adjustment.C3D", sha256, ToolRecipeValidationSampleRole.HeldOut,
            ResultStatus.Pass, "", TimeSpan.Zero, []) { Expectation = ToolRecipeValidationExpectation.Unset, Usage = ToolRecipeValidationUsage.Adjustment };
        var heldOut = adjustment with { SourcePath = "test.C3D", SourceContentSha256 = sha256.ToLowerInvariant(), Usage = ToolRecipeValidationUsage.HeldOut };
        var execution = new ToolRecipeValidationSetResult(ResultStatus.Pass, "", TimeSpan.Zero, [adjustment, heldOut]);
        var duplicate = ToolRecipeValidationContentSeparation.Analyze(execution);
        var empty = ToolRecipeValidationContentSeparation.Analyze(execution with { Samples = [adjustment] });
        var unknown = ToolRecipeValidationContentSeparation.Analyze(execution with { Samples = [adjustment, heldOut with { SourceContentSha256 = "not-a-sha256" }] });
        return duplicate.CrossSplitDuplicateHashCount == 1 && !duplicate.EligibleForContentSeparatedEvaluation
            && !empty.EligibleForContentSeparatedEvaluation && empty.IneligibilityReasons.SequenceEqual(["EmptyHeldOutSplit"])
            && !unknown.EligibleForContentSeparatedEvaluation && unknown.CrossSplitDuplicateHashCount == 0
            && unknown.MissingIdentities.Single().Reason == "InvalidExecutedSha256";
    }

    private static Fixture CreateFixture(string directory)
    {
        var values = new double[]
        {
            10, 11, 12, 13,
            11, 12, 13, 14,
            12, 13, 14, 15,
            13, 14, 15, 16
        };
        var taughtPath = Path.Combine(directory, "labeled-validation-taught.C3D");
        var goodPath = Path.Combine(directory, "labeled-validation-good.C3D");
        var badPath = Path.Combine(directory, "labeled-validation-bad.C3D");
        var heldOutPath = Path.Combine(directory, "labeled-validation-heldout.C3D");
        var unassignedPath = Path.Combine(directory, "labeled-validation-unassigned-tuning.C3D");
        foreach (var path in new[] { taughtPath, goodPath, badPath, heldOutPath, unassignedPath })
        {
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.validation.runner",
                4,
                4,
                values).SaveC3D(path);
        }

        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(taughtPath);
        var sourceInfo = new FileInfo(taughtPath);
        var source = new ToolRecipeSource(
            "source.validation.runner",
            "Labeled Validation Runner source",
            "C3D",
            "model",
            "frame.c3d-grid-index",
            taughtPath,
            sourceInfo.Length,
            binding.ContentSha256,
            binding.GridWidth,
            binding.GridHeight);
        var reference = new ToolRecipeSelection(
            "selection.validation.runner.reference",
            "Reference ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            source.Id,
            source.FrameId,
            binding,
            new ToolRecipeGridRectangle(0, 0, 2, 4),
            null,
            null);
        var measurement = new ToolRecipeSelection(
            "selection.validation.runner.measurement",
            "Measurement ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            source.Id,
            source.FrameId,
            binding,
            new ToolRecipeGridRectangle(2, 0, 2, 4),
            null,
            null);
        var step = new ToolRecipeStep(
            "step.validation.runner.thickness",
            "thickness",
            "Thickness",
            3,
            [source.Id, reference.Id, measurement.Id],
            "result.validation.runner.thickness",
            [
                new ToolRecipeParameter("MinimumThickness", "0"),
                new ToolRecipeParameter("MaximumThickness", "10"),
                new ToolRecipeParameter("MinimumValidSampleCount", "1")
            ]);
        var document = new ToolRecipeDocument(
            ToolRecipeDocument.CurrentSchemaVersion,
            "Labeled Validation Runner fixture",
            source,
            [],
            [step],
            [reference, measurement]);
        var recipePath = Path.Combine(
            directory,
            "labeled-validation-runner-fixture.ov3d-recipe.json");
        ToolRecipeDocumentStore.Save(recipePath, document);
        ToolRecipeValidationSetDefinitionStore.SaveForRecipe(
            recipePath,
            new ToolRecipeValidationSetDefinition(
                ToolRecipeValidationSetDefinition.CurrentSchemaVersion,
                document.Name,
                document.Source.ContentSha256!,
                [
                    new ToolRecipeValidationSampleDefinition(1, goodPath, ToolRecipeValidationSampleRole.Good),
                    new ToolRecipeValidationSampleDefinition(2, badPath, ToolRecipeValidationSampleRole.Bad),
                    new ToolRecipeValidationSampleDefinition(3, heldOutPath, ToolRecipeValidationSampleRole.HeldOut)
                    { Expectation = ToolRecipeValidationExpectation.Ng, Usage = ToolRecipeValidationUsage.HeldOut },
                    new ToolRecipeValidationSampleDefinition(4, unassignedPath, ToolRecipeValidationSampleRole.HeldOut)
                    { Expectation = ToolRecipeValidationExpectation.Unset, Usage = ToolRecipeValidationUsage.Adjustment }
                ]));
        return new Fixture(recipePath);
    }

    private static bool HasUtf8Bom(byte[] bytes)
        => bytes.Length >= 3
        && bytes[0] == 0xEF
        && bytes[1] == 0xBB
        && bytes[2] == 0xBF;

    private sealed record Fixture(string RecipePath);
}
