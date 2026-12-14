using System.IO;
using OpenVisionLab.ThreeD.Verification.Viewer;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenVisionLab;
using OpenVisionLab.Logging;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Shell.Views.Workbench;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Verification.Shell.Tools;

internal static class ToolHeightMeasurementWorkbenchVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        var lines = new List<string> { "Generic height measurement Workbench verification" };
        var passed = 0;
        var total = 0;
        var retainFixture = false;
        var root = Path.Combine(Path.GetTempPath(), "OpenVisionLab.ThreeD", nameof(ToolHeightMeasurementWorkbenchVerification), Guid.NewGuid().ToString("N"));
        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition) passed++;
        }

        try
        {
            Directory.CreateDirectory(root);
            var sourcePath = Path.Combine(root, "measurement.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.measurement", 4, 4,
                [10, 11, 12, 13, 11, 12, 13, 14, 17, 18, 19, 20, 18, 19, 20, 21]).SaveC3D(sourcePath);
            var changedSourcePath = Path.Combine(root, "measurement-changed.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.measurement.changed", 4, 4,
                [10, 11, 12, 13, 11, 12, 13, 14, 17, 18, 19, 20, 18, 19, 20, 22]).SaveC3D(changedSourcePath);
            var recipePath = Path.Combine(root, "measurement.ov3d-recipe.json");
            var workbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent.json"));
            workbench.RecipeName = "Generic measurement recipe";
            workbench.SetC3DSource(sourcePath);
            var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
            var thicknessReferenceSelection = new ToolRecipeSelection(
                "selection.reference-thickness", "Reference surface ROI", ToolRecipeSelectionKinds.GridRectangle,
                workbench.Source.Id, workbench.Source.FrameId, binding,
                new ToolRecipeGridRectangle(0, 0, 2, 4), null, null);
            var selection = new ToolRecipeSelection(
                "selection.measurement", "Measurement ROI", ToolRecipeSelectionKinds.GridRectangle,
                workbench.Source.Id, workbench.Source.FrameId, binding,
                new ToolRecipeGridRectangle(2, 0, 2, 4), null, null);
            workbench.Selections.Add(thicknessReferenceSelection);
            workbench.Selections.Add(selection);

            var thickness = Add(workbench, "Thickness", thicknessReferenceSelection.Id);
            thickness.AcceptanceLimitsConfigured = true;
            Check("Thickness is a typed generic adapter", workbench.IsSelectedStepPropertyGridSupported && workbench.SelectedStepAdapterStatus == workbench.Localization.StepAdapterReady, workbench.SelectedStepAdapterStatus);
            Check("Current one-ROI Thickness treats input 2 as Reference and enables Measurement capture",
                workbench.IsSelectedStepDualRoiMeasurement
                && workbench.PlaneFlatnessReferenceSelection?.Id == thicknessReferenceSelection.Id
                && workbench.PlaneFlatnessMeasurementSelection is null
                && workbench.HasDualRoiFirstSelection
                && !workbench.HasDualRoiSecondSelection
                && !workbench.HasCompleteDualRoiTeaching
                && workbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null)
                && workbench.CanSaveTeachingRecipe
                && !workbench.PreviewSelectedStepCommand.CanExecute(null)
                && workbench.MeasurementExecutionSummary.Contains("requires 3 input", StringComparison.OrdinalIgnoreCase),
                workbench.MeasurementExecutionSummary);
            var referenceOnlyPath = Path.Combine(root, "reference-only-thickness.ov3d-recipe.json");
            var referenceOnlySaved = workbench.TrySaveTeachingRecipe(referenceOnlyPath, out var referenceOnlySaveMessage);
            var referenceOnlyWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "reference-only-recent.json"));
            var referenceOnlyOpened = referenceOnlySaved
                && referenceOnlyWorkbench.TryOpenTeachingRecipe(referenceOnlyPath, out _);
            WaitForSourceQualityIdle(referenceOnlyWorkbench.SourceQuality);
            Check(
                "saved current-schema Reference-only Thickness reopens with Measurement ROI drawing enabled",
                referenceOnlyOpened
                && referenceOnlyWorkbench.PlaneFlatnessReferenceSelection is not null
                && referenceOnlyWorkbench.PlaneFlatnessMeasurementSelection is null
                && referenceOnlyWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null),
                referenceOnlyOpened ? referenceOnlyWorkbench.PlaneFlatnessMeasurementSummary : referenceOnlySaveMessage);
            workbench.SelectedCompatibleSelection = selection;
            workbench.ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
            Check("Teaching Measurement ROI completes the ordered dual-surface route",
                thickness.InputEntityIds.Count == 3
                && thickness.InputEntityIds[1] == thicknessReferenceSelection.Id
                && thickness.InputEntityIds[2] == selection.Id
                && workbench.HasCompleteDualRoiTeaching
                && workbench.CanSaveTeachingRecipe
                && workbench.PreviewSelectedStepCommand.CanExecute(null),
                string.Join(" -> ", thickness.InputEntityIds));

            var readinessSourceBytes = File.ReadAllBytes(sourcePath);
            var readinessTimestamp = File.GetLastWriteTimeUtc(sourcePath);
            var readinessActions = workbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run");
            var readinessDirty = workbench.IsDirty;
            var loadedGrid = C3DHeightGrid.Load(sourcePath);
            using (var guard = C3DSourceReadLease.TryAcquire(loadedGrid) ?? throw new InvalidDataException("Viewer read lease unavailable."))
            {
                workbench.SetC3DSourceFromLoadedViewer(sourcePath, binding, markDirty: false, lease: guard);
                Check("viewer binding proof expires with the synchronous source update",
                    workbench.SourceSession.BindingLease is null && guard.Matches(sourcePath, binding.ContentSha256, binding.GridWidth, binding.GridHeight)
                    && !guard.Matches(changedSourcePath, binding.ContentSha256, binding.GridWidth, binding.GridHeight)
                    && !guard.Matches(sourcePath, binding.ContentSha256, binding.GridWidth + 1, binding.GridHeight),
                    "path and dimensions must match; no persistent bypass");
            }
            var readinessWarm = workbench.PreviewSelectedStepCommand.CanExecute(null) && workbench.PreviewSelectedStepCommand.CanExecute(null);
            bool changedBytesRejected;
            try
            {
                File.Copy(changedSourcePath, sourcePath, overwrite: true);
                File.SetLastWriteTimeUtc(sourcePath, readinessTimestamp);
                using var changedLease = C3DSourceReadLease.TryAcquire(loadedGrid);
                changedBytesRejected = changedLease is null && !workbench.PreviewSelectedStepCommand.CanExecute(null);
            }
            finally
            {
                File.WriteAllBytes(sourcePath, readinessSourceBytes);
                File.SetLastWriteTimeUtc(sourcePath, readinessTimestamp);
            }
            Check("warm measurement readiness rejects same-size and same-timestamp source replacement and recovers",
                readinessWarm && changedBytesRejected && workbench.PreviewSelectedStepCommand.CanExecute(null)
                && workbench.IsDirty == readinessDirty && readinessActions == workbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run"),
                $"warm={readinessWarm};changedBytesRejected={changedBytesRejected}");
            var lockedReadinessRejected = false;
            using (var sourceLock = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                try { lockedReadinessRejected = !workbench.PreviewSelectedStepCommand.CanExecute(null); }
                catch (IOException) { lockedReadinessRejected = true; }
            }
            Check("warm measurement readiness cannot approve a locked source and recovers after release",
                lockedReadinessRejected && workbench.PreviewSelectedStepCommand.CanExecute(null)
                && readinessActions == workbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run"),
                $"lockedRejected={lockedReadinessRejected};recovered={workbench.PreviewSelectedStepCommand.CanExecute(null)}");

            var thicknessMinimumValidSamples = thickness.Parameters.Single(parameter =>
                parameter.Name == "MinimumValidSampleCount");
            thicknessMinimumValidSamples.Value = "9";
            var blockedThicknessPreview = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            var blockedThicknessHealth = workbench.RecipeHealthItems.Single(item =>
                ReferenceEquals(item.Step, thickness));
            var blockedThicknessMessage = workbench.MeasurementExecutionSummary;
            Check(
                "insufficient finite samples retain a structured Thickness execution blocker",
                !blockedThicknessPreview
                && workbench.CurrentMeasurementExecutionBlocker is
                {
                    Reason: ToolWorkbenchExecutionBlockerReason.InsufficientMeasurementSamples,
                    ReferenceSampleCount: 8,
                    MeasurementSampleCount: 8,
                    RequiredReferenceSampleCount: 3,
                    RequiredMeasurementSampleCount: 9
                } blocker
                && blocker.RawMessage == blockedThicknessMessage
                && blocker.EvidenceSummary.Contains("reference 8", StringComparison.Ordinal)
                && blocker.EvidenceSummary.Contains("measurement 8", StringComparison.Ordinal),
                $"preview={blockedThicknessPreview};blocker={workbench.CurrentMeasurementExecutionBlocker};summary={blockedThicknessMessage}");
            Check(
                "Recipe Health exposes the current Thickness execution blocker instead of Ready",
                thickness.State == "Error"
                && blockedThicknessHealth.Category == ToolWorkbenchRecipeHealthCategory.ExecutionBlocked
                && blockedThicknessHealth.IsIssue
                && blockedThicknessHealth.Detail.Contains("8", StringComparison.Ordinal)
                && blockedThicknessHealth.Detail.Contains("9", StringComparison.Ordinal)
                && blockedThicknessHealth.Detail.Contains(blockedThicknessMessage, StringComparison.Ordinal)
                && workbench.RecipeHealthExecutionBlockedCount == 1
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"state={thickness.State};category={blockedThicknessHealth.Category};detail={blockedThicknessHealth.Detail};publish={workbench.PublishSelectedStepCommand.CanExecute(null)}");
            var blockedRecipeIdentity = string.Join(
                "|",
                thickness.InputEntityIds.Concat(thickness.Parameters.Select(parameter =>
                    $"{parameter.Name}={parameter.Value}")));
            var blockedActionCount = workbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            var selectedBlockerHealth = workbench.SelectedRecipeHealthItem;
            Check(
                "Recipe Health blocker projection is read-only and leaves explicit execution unchanged",
                ReferenceEquals(selectedBlockerHealth, blockedThicknessHealth)
                && blockedRecipeIdentity == string.Join(
                    "|",
                    thickness.InputEntityIds.Concat(thickness.Parameters.Select(parameter =>
                        $"{parameter.Name}={parameter.Value}")))
                && blockedActionCount == workbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run")
                && !workbench.HasCurrentMeasurementPreview,
                $"identity={blockedRecipeIdentity};actions={blockedActionCount};current={workbench.HasCurrentMeasurementPreview}");
            var blockerLanguage = OpenVisionLanguageService.CurrentLanguage;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
            var englishBlockerDetail = workbench.RecipeHealthItems.Single(item =>
                ReferenceEquals(item.Step, thickness)).Detail;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            var koreanBlockerDetail = workbench.RecipeHealthItems.Single(item =>
                ReferenceEquals(item.Step, thickness)).Detail;
            OpenVisionLanguageService.SetLanguage(blockerLanguage, save: false);
            Check(
                "Thickness execution blocker keeps the primary cause, counts, and raw result in both languages",
                englishBlockerDetail.Contains("Measurement ROI lacks finite samples:", StringComparison.Ordinal)
                && englishBlockerDetail.Contains("8", StringComparison.Ordinal)
                && englishBlockerDetail.Contains("9", StringComparison.Ordinal)
                && englishBlockerDetail.Contains(blockedThicknessMessage, StringComparison.Ordinal)
                && koreanBlockerDetail.Contains("주 원인: 측정 ROI 샘플 부족", StringComparison.Ordinal)
                && koreanBlockerDetail.Contains(blockedThicknessMessage, StringComparison.Ordinal),
                $"en={englishBlockerDetail};ko={koreanBlockerDetail}");
            thicknessMinimumValidSamples.Value = "1";
            var repairedThicknessHealth = workbench.RecipeHealthItems.Single(item =>
                ReferenceEquals(item.Step, thickness));
            Check(
                "changing the failed definition requires a new explicit Thickness Preview",
                workbench.CurrentMeasurementExecutionBlocker is null
                && thickness.State == "Preview stale"
                && repairedThicknessHealth.Category == ToolWorkbenchRecipeHealthCategory.StalePreview
                && !workbench.HasCurrentMeasurementPreview
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"state={thickness.State};category={repairedThicknessHealth.Category};current={workbench.HasCurrentMeasurementPreview};publish={workbench.PublishSelectedStepCommand.CanExecute(null)}");

            var legacyRecipePath = Path.Combine(root, "legacy-one-roi-thickness.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(
                legacyRecipePath,
                new ToolRecipeDocument(
                    ToolRecipeDocument.GenericMeasurementSchemaVersion,
                    "Legacy one-ROI Thickness",
                    new ToolRecipeSource(
                        workbench.Source.Id, workbench.Source.Name, workbench.Source.Format,
                        workbench.Source.Unit, workbench.Source.FrameId, sourcePath,
                        new FileInfo(sourcePath).Length, binding.ContentSha256, binding.GridWidth, binding.GridHeight),
                    [],
                    [new ToolRecipeStep(
                        "step.legacy-thickness", "thickness", "Thickness", 3,
                        [workbench.Source.Id, selection.Id], "result.legacy-thickness",
                        [
                            new ToolRecipeParameter("MinimumThickness", "0"),
                            new ToolRecipeParameter("MaximumThickness", "100000"),
                            new ToolRecipeParameter("MinimumValidSampleCount", "1")
                        ])],
                    [thicknessReferenceSelection, selection]));
            var legacyWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-legacy.json"));
            var legacyOpened = legacyWorkbench.TryOpenTeachingRecipe(legacyRecipePath, out var legacyOpenMessage);
            legacyWorkbench.SelectPipelineStep("step.legacy-thickness");
            Check("Schema 1.2 one-ROI Thickness preserves its ROI as Measurement",
                legacyOpened
                && legacyWorkbench.PlaneFlatnessReferenceSelection is null
                && legacyWorkbench.PlaneFlatnessMeasurementSelection?.Id == selection.Id
                && legacyWorkbench.MeasurementExecutionSummary.Contains("legacy one-ROI Thickness", StringComparison.OrdinalIgnoreCase),
                $"opened={legacyOpened};message={legacyOpenMessage};schema={legacyWorkbench.RecipeSchemaVersion};" +
                $"reference={legacyWorkbench.PlaneFlatnessReferenceSelection?.Id ?? "(none)"};" +
                $"measurement={legacyWorkbench.PlaneFlatnessMeasurementSelection?.Id ?? "(none)"};" +
                $"summary={legacyWorkbench.MeasurementExecutionSummary}");
            legacyWorkbench.SelectedCompatibleSelection = legacyWorkbench.Selections.Single(item => item.Id == thicknessReferenceSelection.Id);
            legacyWorkbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(null);
            Check("Teaching Reference upgrades legacy Thickness without losing Measurement",
                legacyWorkbench.RecipeSchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
                && legacyWorkbench.SelectedPipelineStep?.InputEntityIds.SequenceEqual(
                    [workbench.Source.Id, thicknessReferenceSelection.Id, selection.Id],
                    StringComparer.OrdinalIgnoreCase) == true,
                string.Join(" -> ", legacyWorkbench.SelectedPipelineStep?.InputEntityIds ?? []));
            Check("Viewer selection synchronizes the active Thickness ROI role",
                workbench.SelectPipelineStepForSelection(thicknessReferenceSelection.Id)
                && workbench.IsPlaneFlatnessReferenceRoleActive
                && workbench.SelectPipelineStepForSelection(selection.Id)
                && workbench.IsPlaneFlatnessMeasurementRoleActive,
                $"referenceActive={workbench.IsPlaneFlatnessReferenceRoleActive}; measurementActive={workbench.IsPlaneFlatnessMeasurementRoleActive}");
            var originalThicknessLanguage = OpenVisionLanguageService.CurrentLanguage;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
            var englishThicknessGuide = (
                workbench.SelectedStepSelectionRequirementTitle,
                workbench.ThicknessRoiTeachingDetail,
                workbench.SelectionCaptureActionText);
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            var koreanThicknessGuide = (
                workbench.SelectedStepSelectionRequirementTitle,
                workbench.ThicknessRoiTeachingDetail,
                workbench.SelectionCaptureActionText);
            OpenVisionLanguageService.SetLanguage(originalThicknessLanguage, save: false);
            Check(
                "Thickness ROI teaching is explicit and independently localized",
                englishThicknessGuide.Item1 == "Measurement ROI \u00B7 2 grid corners"
                && englishThicknessGuide.Item2.Contains("H-axis separation", StringComparison.Ordinal)
                && englishThicknessGuide.Item3 == "Replace ROI"
                && koreanThicknessGuide.Item1 == "측정 ROI · 3D Grid 모서리 2개"
                && koreanThicknessGuide.Item2.Contains("H\uCD95 \uAC70\uB9AC", StringComparison.Ordinal)
                && koreanThicknessGuide.Item3 == "ROI \uAD50\uCCB4",
                $"en={englishThicknessGuide}; ko={koreanThicknessGuide}");
            var thicknessPreview = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            Check("Thickness Preview produces dual-surface H-axis evidence",
                thicknessPreview
                && workbench.MeasurementEvidenceSummary.Contains("H-axis thickness", StringComparison.Ordinal)
                && workbench.CurrentMeasurementOutput?.Result.Metrics.Single(metric => metric.Name == "Mean").Value is double mean
                && Math.Abs(mean - 5d) <= 1e-9,
                workbench.MeasurementEvidenceSummary);
            var selectedThicknessOutput = workbench.SelectedToolWorkspace.Outputs.Single();
            Check(
                "Selected Tool exposes Thickness value, unit, decision, and evidence-only action boundary",
                selectedThicknessOutput.ValueLabel == "Mean"
                && selectedThicknessOutput.Value == "5"
                && selectedThicknessOutput.Unit == workbench.CurrentMeasurementOutput?.Unit
                && selectedThicknessOutput.ResultStatus == workbench.Localization.ResultStatusLabel(ResultStatus.Pass)
                && ReferenceEquals(workbench.SelectedToolWorkspace.CurrentOutput, selectedThicknessOutput)
                && ReferenceEquals(workbench.ViewerInspectionOutput, selectedThicknessOutput)
                && selectedThicknessOutput.Detail.Contains("H-axis thickness mean 5", StringComparison.Ordinal)
                && !selectedThicknessOutput.CanShowInViewer
                && !selectedThicknessOutput.CanPinToCompare
                && !selectedThicknessOutput.CanCompare
                && selectedThicknessOutput.Availability == workbench.Localization.EvidenceOnlyOutput
                && !workbench.ShowWorkspaceOutputCommand.CanExecute(selectedThicknessOutput)
                && !workbench.PinWorkspaceOutputCommand.CanExecute(selectedThicknessOutput)
                && !workbench.CompareWorkspaceOutputCommand.CanExecute(selectedThicknessOutput),
                $"value={selectedThicknessOutput.Value} {selectedThicknessOutput.Unit};status={selectedThicknessOutput.ResultStatus};availability={selectedThicknessOutput.Availability}");
            workbench.PublishSelectedStepCommand.Execute(null);
            Check("Thickness publishes exact Preview", thickness.State == "Published" && workbench.IsMeasurementPreviewPublished, thickness.State);
            var measuredColor = workbench.CurrentMeasurementOutput?.ColorSnapshot;
            Check("Thickness colour map is SDK plane-relative, not the raw input height",
                measuredColor is not null && measuredColor.Width == 4 && measuredColor.Height == 4
                && measuredColor.Values.Span[..8].ToArray().All(double.IsNaN)
                && measuredColor.Values.Span[8..].ToArray().All(value => Math.Abs(value - 5) < 1e-6),
                measuredColor is null ? "missing" : string.Join(",", measuredColor.Values.Span[8..].ToArray()));
            Check("colour limits and input identity are captured by the explicit Thickness result",
                measuredColor is not null && measuredColor.InputContentSha256 == binding.ContentSha256
                && measuredColor.LowerLimit == workbench.CurrentMeasurementOutput!.Result.Metrics.Single(metric => metric.Name == "LowerLimit").Value
                && measuredColor.UpperLimit == workbench.CurrentMeasurementOutput.Result.Metrics.Single(metric => metric.Name == "UpperLimit").Value,
                measuredColor?.ExecutionIdentity ?? "missing");
            workbench.HeightImageViewer.EnsureSourceAsync(sourcePath, workbench.Source.Id, workbench.Source.Unit, workbench.Source.FrameId).GetAwaiter().GetResult();
            var heightAlias = new ViewerWorkspaceCandidateItem(ToolWorkbenchViewModel.HeightImageViewerContentId, "Height", ViewerWorkspaceCandidateKind.HeightImage,
                sourcePath, "HeightField", "Ready", true);
            workbench.AuxiliaryViewerPane.UpdateSource(heightAlias, ViewerPaneKind.Height, true, preserveLegacyInputControls: true);
            using (var links = new OpenVisionLab.ThreeD.Shell.Coordination.ViewerWorkspaceLinkCoordinator())
            {
                links.SetWorkbench(workbench);
                Check("central height-image alias retains the selected executed measurement snapshot", workbench.HeightImageViewer.CanUseMeasurementColor
                    && ReferenceEquals(workbench.HeightImageViewer.HeightDisplayOptions.Measurement, measuredColor), workbench.HeightImageViewer.MeasurementColorSummary);
            }
            var thicknessPublishedOutput = workbench.CurrentMeasurementOutput;
            var thicknessMinimum = thickness.Parameters.Single(parameter => parameter.Name == "MinimumThickness");
            thicknessMinimum.Value = "1";
            Check(
                "parameter revision marks the previous Thickness Preview stale before Publish",
                thicknessPublishedOutput is not null
                && workbench.IsMeasurementPreviewStale
                && !workbench.HasCurrentMeasurementPreview
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"stale={workbench.IsMeasurementPreviewStale};current={workbench.HasCurrentMeasurementPreview};publish={workbench.PublishSelectedStepCommand.CanExecute(null)};state={thickness.State}");
            thicknessMinimum.Value = "0";
            var thicknessRevisionPreview = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            Check(
                "the corrected parameter revision requires a new Thickness Preview",
                thicknessRevisionPreview
                && workbench.HasCurrentMeasurementPreview
                && !workbench.IsMeasurementPreviewPublished,
                $"preview={thicknessRevisionPreview};current={workbench.HasCurrentMeasurementPreview};published={workbench.IsMeasurementPreviewPublished}");
            workbench.PublishSelectedStepCommand.Execute(null);
            Check(
                "the corrected Thickness Preview publishes without changing its output identity",
                workbench.IsMeasurementPreviewPublished
                && thicknessPublishedOutput is not null
                && workbench.CurrentMeasurementOutput is { } correctedThicknessOutput
                && correctedThicknessOutput.OutputEntityId == thicknessPublishedOutput.OutputEntityId
                && correctedThicknessOutput.ContentSha256 == thicknessPublishedOutput.ContentSha256
                && correctedThicknessOutput.SemanticFingerprint == thicknessPublishedOutput.SemanticFingerprint,
                $"published={workbench.IsMeasurementPreviewPublished};sameIdentity={thicknessPublishedOutput is not null && workbench.CurrentMeasurementOutput is { } correctedOutput && correctedOutput.OutputEntityId == thicknessPublishedOutput.OutputEntityId && correctedOutput.ContentSha256 == thicknessPublishedOutput.ContentSha256 && correctedOutput.SemanticFingerprint == thicknessPublishedOutput.SemanticFingerprint}");

            var runCompleted = 0;
            workbench.SelectedStepRunCompleted += (_, _) => Interlocked.Increment(ref runCompleted);
            workbench.RunSelectedStepCommand.Execute(null);
            var singleRunFinished = SpinWait.SpinUntil(() => !workbench.IsSelectedStepPreviewRunning, TimeSpan.FromSeconds(5));
            var retainedRunOutput = workbench.CurrentMeasurementOutput;
            Check("W01 explicit Run computes and publishes the current Thickness result",
                singleRunFinished && runCompleted == 1 && workbench.IsMeasurementPreviewPublished
                && workbench.HasCurrentMeasurementPreview && retainedRunOutput is not null,
                $"finished={singleRunFinished};completed={runCompleted};published={workbench.IsMeasurementPreviewPublished}");
            thicknessMinimumValidSamples.Value = "9";
            workbench.RunSelectedStepCommand.Execute(null);
            var failedRunFinished = SpinWait.SpinUntil(() => !workbench.IsSelectedStepPreviewRunning, TimeSpan.FromSeconds(5));
            Check("W01 failed Run retains prior values as stale and cannot publish them",
                failedRunFinished && runCompleted == 1 && ReferenceEquals(retainedRunOutput, workbench.CurrentMeasurementOutput)
                && workbench.IsMeasurementPreviewStale && !workbench.HasCurrentMeasurementPreview
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"finished={failedRunFinished};retained={ReferenceEquals(retainedRunOutput, workbench.CurrentMeasurementOutput)};stale={workbench.IsMeasurementPreviewStale}");
            thicknessMinimumValidSamples.Value = "3";
            Check("W01 correcting settings does not execute", runCompleted == 1 && !workbench.HasCurrentMeasurementPreview,
                $"completed={runCompleted}");
            workbench.RunSelectedStepCommand.Execute(null);
            var recoveryRunFinished = SpinWait.SpinUntil(() => !workbench.IsSelectedStepPreviewRunning, TimeSpan.FromSeconds(5));
            Check("W01 corrected Thickness Run recovers and exposes the matching value/unit",
                recoveryRunFinished && runCompleted == 2 && workbench.IsMeasurementPreviewPublished
                && workbench.CurrentMeasurementOutput?.Result.Metrics.Single(metric => metric.Name == "Mean").Value is double runMean
                && Math.Abs(runMean - 5d) <= 1e-9,
                $"finished={recoveryRunFinished};completed={runCompleted};evidence={workbench.MeasurementEvidenceSummary}");

            ToolWorkbenchTeachingCaptureRequestEventArgs? thicknessReplaceRequest = null;
            ToolWorkbenchGridRectangleDraftChangedEventArgs? thicknessDraft = null;
            var thicknessDraftEventCount = 0;
            workbench.BeginTeachingSelectionCaptureRequested += (_, args) => thicknessReplaceRequest = args;
            workbench.TeachingGridRectangleDraftChanged += (_, args) =>
            {
                thicknessDraft = args;
                thicknessDraftEventCount++;
            };
            var roiRunEnabled = workbench.RunSelectedStepCommand.CanExecute(null);
            var roiPreviewEnabled = workbench.PreviewSelectedStepCommand.CanExecute(null);
            workbench.RunSelectedStepCommand.CanExecuteChanged += (_, _) =>
                roiRunEnabled = workbench.RunSelectedStepCommand.CanExecute(null);
            workbench.PreviewSelectedStepCommand.CanExecuteChanged += (_, _) =>
                roiPreviewEnabled = workbench.PreviewSelectedStepCommand.CanExecute(null);
            workbench.BeginTeachingSelectionCaptureCommand.Execute(null);
            Check("ROI drawing blocks Run and Preview commands and notifies their listeners",
                workbench.IsTeachingSelectionCaptureActive
                && !workbench.RunSelectedStepCommand.CanExecute(null)
                && !workbench.PreviewSelectedStepCommand.CanExecute(null)
                && !roiRunEnabled && !roiPreviewEnabled && runCompleted == 2,
                $"run={roiRunEnabled};preview={roiPreviewEnabled};completed={runCompleted}");
            Check(
                "Thickness replacement request preserves the authored ROI identity and geometry",
                thicknessReplaceRequest?.ExistingSelection == selection
                && thicknessReplaceRequest.SelectionId == selection.Id
                && workbench.IsTeachingGridRectangleEditorVisible
                && workbench.TeachingGridRectangleRowCount == 2
                && workbench.TeachingGridRectangleColumnCount == 4,
                thicknessReplaceRequest?.ExistingSelection?.GridRectangle?.ToString() ?? "no existing ROI");
            workbench.UpdateTeachingSelectionCaptureState(
                active: true,
                capturedPointCount: 2,
                requiredPointCount: 2,
                canApply: true,
                message: "Seeded replacement candidate.");
            Check(
                "ready GridRectangle capture switches from drawing to explicit review mode",
                workbench.TeachingSelectionCaptureProgress == workbench.Localization.RoiCaptureReadyProgress
                && workbench.TeachingSelectionCaptureInstruction == workbench.Localization.RoiCaptureReadyInstruction
                && workbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null),
                $"{workbench.TeachingSelectionCaptureProgress} | {workbench.TeachingSelectionCaptureInstruction}");
            Check("ROI review keeps execution blocked until explicit Apply or Cancel",
                !workbench.RunSelectedStepCommand.CanExecute(null)
                && !workbench.PreviewSelectedStepCommand.CanExecute(null)
                && !roiRunEnabled && !roiPreviewEnabled && runCompleted == 2,
                $"run={roiRunEnabled};preview={roiPreviewEnabled};completed={runCompleted}");
            workbench.TeachingGridRectangleRowCount = 2;
            workbench.TeachingGridRectangleRow = 1;
            Check(
                "numeric Surface ROI edits raise only a valid transient candidate",
                thicknessDraft?.Rectangle == new ToolRecipeGridRectangle(1, 0, 2, 4)
                && workbench.Selections.Single(item => item.Id == selection.Id).GridRectangle == selection.GridRectangle
                && workbench.IsTeachingGridRectangleDraftValid
                && workbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null),
                thicknessDraft?.Rectangle.ToString() ?? "no draft");
            var validDraftEventCount = thicknessDraftEventCount;
            workbench.TeachingGridRectangleRow = 3;
            Check(
                "out-of-grid numeric ROI is blocked before Apply",
                !workbench.IsTeachingGridRectangleDraftValid
                && !workbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null)
                && thicknessDraftEventCount == validDraftEventCount,
                workbench.TeachingGridRectangleValidationSummary);
            workbench.TeachingGridRectangleRow = 2;
            var editedThicknessSelection = thicknessReplaceRequest!.ExistingSelection! with
            {
                GridRectangle = thicknessDraft!.Rectangle
            };
            Check(
                "explicit Apply replaces the same selection once without invoking inspection",
                workbench.TryApplyCapturedTeachingSelection(editedThicknessSelection, out var editMessage)
                && workbench.Selections.Count == 2
                && workbench.Selections.Single(item => item.Id == selection.Id).GridRectangle == new ToolRecipeGridRectangle(2, 0, 2, 4)
                && !workbench.IsTeachingSelectionCaptureActive,
                editMessage);
            Check("ROI Apply restores executable commands and their listeners without executing",
                workbench.RunSelectedStepCommand.CanExecute(null)
                && workbench.PreviewSelectedStepCommand.CanExecute(null)
                && roiRunEnabled && roiPreviewEnabled && runCompleted == 2,
                $"run={roiRunEnabled};preview={roiPreviewEnabled};completed={runCompleted}");
            var appliedSelection = workbench.Selections.Single(item => item.Id == selection.Id);
            workbench.BeginTeachingSelectionCaptureCommand.Execute(null);
            workbench.CancelTeachingSelectionCaptureCommand.Execute(null);
            Check("ROI Cancel restores execution and retains the applied ROI without executing",
                !workbench.IsTeachingSelectionCaptureActive
                && roiRunEnabled && roiPreviewEnabled && runCompleted == 2
                && workbench.Selections.Single(item => item.Id == selection.Id) == appliedSelection,
                $"run={roiRunEnabled};preview={roiPreviewEnabled};completed={runCompleted}");

            var warpage = Add(workbench, "Warpage", selection.Id);
            // 새 Warpage의 기본 최소 유효 점 수는 1,000이다. 이 검증의 원본은 4x4 격자(ROI 8셀)라 이전 기본값 3으로 맞춘다.
            warpage.Parameters.Single(parameter => parameter.Name == "MinimumValidSampleCount").Value = "3";
            warpage.AcceptanceLimitsConfigured = true;
            var thicknessOutputBeforeStepChange = workbench.CurrentMeasurementOutput;
            Check(
                "changing the selected measurement step removes the previous step's Publish candidate",
                thicknessOutputBeforeStepChange is not null
                && !workbench.HasCurrentMeasurementPreview
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"current={workbench.HasCurrentMeasurementPreview};publish={workbench.PublishSelectedStepCommand.CanExecute(null)};published={workbench.IsMeasurementPreviewPublished};output={thicknessOutputBeforeStepChange?.OutputEntityId}");
            Check("Warpage is another tool step, not a workspace mode", workbench.IsSelectedStepWarpage && workbench.IsSelectedStepPropertyGridSupported, workbench.SelectedPipelineStepTitle);
            var warpagePreview = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            Check("Warpage Preview produces P2V evidence", warpagePreview && workbench.MeasurementEvidenceSummary.Contains("P2V", StringComparison.Ordinal), workbench.MeasurementEvidenceSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            Check("Warpage publishes exact Preview", warpage.State == "Published" && workbench.IsMeasurementPreviewPublished, warpage.State);
            var warpageInputRoute = warpage.InputEntityIdsText;
            warpage.InputEntityIdsText = $"{workbench.Source.Id}; {thicknessReferenceSelection.Id}";
            Check(
                "ROI/input route revision marks the Warpage Preview stale before Publish",
                workbench.IsMeasurementPreviewStale
                && !workbench.HasCurrentMeasurementPreview
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"stale={workbench.IsMeasurementPreviewStale};current={workbench.HasCurrentMeasurementPreview};publish={workbench.PublishSelectedStepCommand.CanExecute(null)};state={warpage.State}");
            warpage.InputEntityIdsText = warpageInputRoute;
            var warpageRepairPreview = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            Check(
                "restoring the ROI/input route requires and accepts a fresh Warpage Preview",
                warpageRepairPreview && workbench.HasCurrentMeasurementPreview,
                $"preview={warpageRepairPreview};current={workbench.HasCurrentMeasurementPreview}");
            workbench.PublishSelectedStepCommand.Execute(null);

            using var runningWorkbench = CreateRunningMeasurementWorkbench(root);
            var previousWarpageOutput = runningWorkbench.CurrentMeasurementOutput;
            runningWorkbench.PreviewSelectedStepCommand.Execute(null);
            var runningPreviewObserved = runningWorkbench.IsMeasurementPreviewRunning;
            var deletionBlockedWhileRunning = !runningWorkbench.RemoveSelectedTeachingSelectionCommand.CanExecute(null);
            var sameOutputWhileRunning = ReferenceEquals(previousWarpageOutput, runningWorkbench.CurrentMeasurementOutput);
            var publishCandidateWhileRunning = runningWorkbench.HasCurrentMeasurementPreview
                || runningWorkbench.PublishSelectedStepCommand.CanExecute(null);
            runningWorkbench.PublishSelectedStepCommand.Execute(null);
            var publishedWhileRunning = runningWorkbench.IsMeasurementPreviewPublished;
            WaitForMeasurementPreviewIdle(runningWorkbench);
            Check(
                "a replacement Preview hides the previous output and rejects direct Publish while running",
                runningPreviewObserved
                && deletionBlockedWhileRunning
                && sameOutputWhileRunning
                && !publishCandidateWhileRunning
                && !publishedWhileRunning,
                $"running={runningPreviewObserved};deleteBlocked={deletionBlockedWhileRunning};sameOutput={sameOutputWhileRunning};candidate={publishCandidateWhileRunning};publishedDuringRun={publishedWhileRunning}");
            Check(
                "the replacement Preview commits only after its current revision completes",
                !runningWorkbench.IsMeasurementPreviewRunning
                && runningWorkbench.HasCurrentMeasurementPreview
                && !runningWorkbench.IsMeasurementPreviewPublished,
                $"running={runningWorkbench.IsMeasurementPreviewRunning};current={runningWorkbench.HasCurrentMeasurementPreview};published={runningWorkbench.IsMeasurementPreviewPublished}");

            var planeWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-plane.json"));
            planeWorkbench.SetC3DSource(sourcePath);
            PrepareTransformedHeightFieldRoute(planeWorkbench);
            var referenceSelection = new ToolRecipeSelection(
                "selection.reference", "Reference ROI", ToolRecipeSelectionKinds.GridRectangle,
                planeWorkbench.Source.Id, planeWorkbench.Source.FrameId, binding,
                new ToolRecipeGridRectangle(0, 0, 2, 2), null, null);
            var measurementSelection = new ToolRecipeSelection(
                "selection.measurement-plane", "Measurement ROI", ToolRecipeSelectionKinds.GridRectangle,
                planeWorkbench.Source.Id, planeWorkbench.Source.FrameId, binding,
                new ToolRecipeGridRectangle(2, 2, 2, 2), null, null);
            var replacementReferenceSelection = new ToolRecipeSelection(
                "selection.reference-replacement", "Replacement reference ROI", ToolRecipeSelectionKinds.GridRectangle,
                planeWorkbench.Source.Id, planeWorkbench.Source.FrameId, binding,
                new ToolRecipeGridRectangle(0, 1, 2, 2), null, null);
            planeWorkbench.Selections.Add(referenceSelection);
            planeWorkbench.Selections.Add(measurementSelection);
            planeWorkbench.Selections.Add(replacementReferenceSelection);
            planeWorkbench.SelectedTool = planeWorkbench.Tools.Single(tool => tool.Id == "plane-flatness");
            planeWorkbench.AddSelectedToolCommand.Execute(null);
            Check("Plane Flatness is a generic three-input Measure tool",
                planeWorkbench.SelectedPipelineStep is { ToolId: "plane-flatness", MinimumInputCount: 3 }
                && planeWorkbench.IsSelectedStepPlaneFlatness
                && planeWorkbench.IsSelectedStepPropertyGridSupported
                && planeWorkbench.SelectedStepPropertyDraft is PlaneFlatnessStepProperties,
                planeWorkbench.SelectedStepAdapterStatus);
            var planeStep = planeWorkbench.SelectedPipelineStep!;
            // This fixture exercises legacy source-bound ROI ordering. The shared
            // route suite separately proves that new Plane Flatness insertion
            // requires a TransformedHeightField and opens legacy repair directly.
            planeStep.InputEntityIdsText = planeWorkbench.Source.Id;
            var originalOutputId = planeStep.OutputEntityId;
            Check("Plane Flatness starts at Reference ROI and blocks Measurement ROI",
                planeWorkbench.IsPlaneFlatnessReferenceRoleActive
                && planeWorkbench.CapturePlaneFlatnessReferenceRoiCommand.CanExecute(null)
                && !planeWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null)
                && !planeWorkbench.HasCurrentMeasurementPreview,
                $"reference={planeWorkbench.PlaneFlatnessReferenceState}; measurement={planeWorkbench.PlaneFlatnessMeasurementState}");

            planeWorkbench.SelectedCompatibleSelection = referenceSelection;
            planeWorkbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(null);
            Check("Reference ROI reuse routes input 2 and advances to Measurement ROI",
                planeStep.InputEntityIds.Count == 2
                && string.Equals(planeStep.InputEntityIds[1], referenceSelection.Id, StringComparison.Ordinal)
                && planeWorkbench.IsPlaneFlatnessMeasurementRoleActive
                && planeWorkbench.CanTeachPlaneFlatnessMeasurementRoi,
                string.Join(" -> ", planeStep.InputEntityIds));

            planeWorkbench.SelectedCompatibleSelection = measurementSelection;
            planeWorkbench.ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
            Check("Measurement ROI reuse completes the ordered three-input route",
                planeStep.InputEntityIds.Count == 3
                && string.Equals(planeStep.InputEntityIds[1], referenceSelection.Id, StringComparison.Ordinal)
                && string.Equals(planeStep.InputEntityIds[2], measurementSelection.Id, StringComparison.Ordinal)
                && planeWorkbench.PlaneFlatnessReferenceSelection is not null
                && planeWorkbench.PlaneFlatnessMeasurementSelection is not null,
                string.Join(" -> ", planeStep.InputEntityIds));

            planeWorkbench.SelectedCompatibleSelection = replacementReferenceSelection;
            planeWorkbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(null);
            Check("Reference ROI replacement preserves role order and Measurement ROI",
                planeStep.InputEntityIds.Count == 3
                && string.Equals(planeStep.InputEntityIds[1], replacementReferenceSelection.Id, StringComparison.Ordinal)
                && string.Equals(planeStep.InputEntityIds[2], measurementSelection.Id, StringComparison.Ordinal),
                string.Join(" -> ", planeStep.InputEntityIds));
            Check("ROI teaching never runs Preview or mutates the declared output",
                !planeWorkbench.HasCurrentMeasurementPreview
                && string.Equals(planeStep.OutputEntityId, originalOutputId, StringComparison.Ordinal),
                $"preview={planeWorkbench.HasCurrentMeasurementPreview}; output={planeStep.OutputEntityId}");

            var originalLanguage = OpenVisionLanguageService.CurrentLanguage;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
            var englishTeachingTitle = planeWorkbench.Localization.PlaneFlatnessRoiTeaching;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            var koreanTeachingTitle = planeWorkbench.Localization.PlaneFlatnessRoiTeaching;
            OpenVisionLanguageService.SetLanguage(originalLanguage, save: false);
            Check("Plane Flatness teaching labels are distinct in English and Korean",
                englishTeachingTitle == "Plane Flatness ROI teaching order"
                && koreanTeachingTitle == "평면도 ROI 티칭 순서",
                $"en={englishTeachingTitle}; ko={koreanTeachingTitle}");

            var volumeWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-volume.json"));
            volumeWorkbench.SetC3DSource(sourcePath);
            PrepareTransformedHeightFieldRoute(volumeWorkbench);
            volumeWorkbench.SelectedTool = volumeWorkbench.Tools.Single(tool => tool.Id == "volume");
            volumeWorkbench.AddSelectedToolCommand.Execute(null);
            Check("Volume is a generic dual-ROI Measure tool with typed WPG parameters",
                volumeWorkbench.SelectedPipelineStep is { ToolId: "volume", MinimumInputCount: 3 }
                && volumeWorkbench.IsSelectedStepVolume
                && volumeWorkbench.IsSelectedStepDualRoiMeasurement
                && volumeWorkbench.IsSelectedStepPropertyGridSupported
                && volumeWorkbench.SelectedStepPropertyDraft is VolumeStepProperties,
                volumeWorkbench.SelectedStepAdapterStatus);
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
            var englishVolumeTitle = volumeWorkbench.DualRoiTeachingTitle;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            var koreanVolumeTitle = volumeWorkbench.DualRoiTeachingTitle;
            OpenVisionLanguageService.SetLanguage(originalLanguage, save: false);
            Check("Volume ROI teaching title is localized independently in English and Korean",
                englishVolumeTitle == "Volume ROI teaching order"
                && koreanVolumeTitle == "\uCCB4\uC801 ROI \uD2F0\uCE6D \uC21C\uC11C",
                $"en={englishVolumeTitle}; ko={koreanVolumeTitle}");

            var crossSectionWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-cross-section.json"));
            crossSectionWorkbench.SetC3DSource(sourcePath);
            PrepareTransformedHeightFieldRoute(crossSectionWorkbench);
            crossSectionWorkbench.SelectedTool = crossSectionWorkbench.Tools.Single(tool => tool.Id == "cross-section-dimensions");
            crossSectionWorkbench.AddSelectedToolCommand.Execute(null);
            Check("Cross-section Dimensions is a generic single-row Measure tool with typed WPG parameters",
                crossSectionWorkbench.SelectedPipelineStep is { ToolId: "cross-section-dimensions", MinimumInputCount: 2 }
                && crossSectionWorkbench.IsSelectedStepCrossSectionDimensions
                && crossSectionWorkbench.IsSelectedStepMeasurement
                && crossSectionWorkbench.IsSelectedStepPropertyGridSupported
                && crossSectionWorkbench.SelectedStepPropertyDraft is CrossSectionDimensionsStepProperties
                && crossSectionWorkbench.SelectedStepSelectionRequirement is { Kind: ToolRecipeSelectionKinds.GridRectangle, RequiredPointCount: 2 },
                crossSectionWorkbench.SelectedStepAdapterStatus);
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
            var englishCrossSectionTitle = crossSectionWorkbench.SelectedStepSelectionRequirement?.Name;
            OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
            var koreanCrossSectionTitle = crossSectionWorkbench.SelectedStepSelectionRequirement?.Name;
            OpenVisionLanguageService.SetLanguage(originalLanguage, save: false);
            Check("Cross-section row selection is localized independently in English and Korean",
                englishCrossSectionTitle == "Cross-section row segment"
                && koreanCrossSectionTitle == "\uB2E8\uBA74 \uD589 \uAD6C\uAC04",
                $"en={englishCrossSectionTitle}; ko={koreanCrossSectionTitle}");

            var completenessWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(root, "recent-completeness.json"));
            completenessWorkbench.SetC3DSource(sourcePath);
            var completenessReference = thicknessReferenceSelection with
            {
                Id = "selection.completeness-reference",
                Name = "Completeness reference"
            };
            var completenessGrid = selection with
            {
                Id = "selection.completeness-grid",
                Name = "Completeness inspection grid",
                GridRectangle = new ToolRecipeGridRectangle(0, 0, 4, 4)
            };
            completenessWorkbench.Selections.Add(completenessReference);
            completenessWorkbench.Selections.Add(completenessGrid);
            completenessWorkbench.SelectedTool = completenessWorkbench.Tools.Single(
                tool => tool.Id == "completeness-grid");
            var completenessAddReady = WaitForCanExecute(
                completenessWorkbench,
                null);
            if (completenessAddReady)
            {
                completenessWorkbench.AddSelectedToolCommand.Execute(null);
            }

            var completenessStep = completenessWorkbench.SelectedPipelineStep;
            Check(
                "Completeness Grid is a typed dual-ROI Measure tool",
                completenessStep is
                {
                    ToolId: "completeness-grid",
                    MinimumInputCount: 3
                }
                && completenessWorkbench.IsSelectedStepCompletenessGrid
                && completenessWorkbench.IsSelectedStepDualRoiMeasurement
                && completenessWorkbench.IsSelectedStepPropertyGridSupported
                && completenessWorkbench.SelectedStepPropertyDraft
                    is CompletenessGridStepProperties,
                $"{completenessWorkbench.SelectedStepAdapterStatus};" +
                $"sourceReady={completenessWorkbench.IsSourceReadyForRecipe};" +
                $"source={completenessWorkbench.Source.Path};" +
                $"selectedTool={completenessWorkbench.SelectedTool?.Id};" +
                $"canAddBefore={completenessAddReady};" +
                $"canAdd={completenessWorkbench.AddSelectedToolCommand.CanExecute(null)};" +
                $"route={completenessWorkbench.SelectedToolProposedRouteDetail};" +
                $"pipelineCount={completenessWorkbench.PipelineSteps.Count};" +
                $"pipeline={string.Join(",", completenessWorkbench.PipelineSteps.Select(item => $"{item.Id}:{item.ToolId}"))};" +
                $"artifacts={string.Join(",", completenessWorkbench.ArtifactRegistry.Select(item => $"{item.Id}:{item.Contract}:{item.State}"))}");
            if (completenessStep is null)
            {
                throw new InvalidOperationException(
                    "Completeness Grid was not added after its command became ready.");
            }
            completenessStep.AcceptanceLimitsConfigured = true;
            completenessWorkbench.SelectedCompatibleSelection =
                completenessReference;
            completenessWorkbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(
                null);
            completenessWorkbench.SelectedCompatibleSelection = completenessGrid;
            completenessWorkbench
                .ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
            Check(
                "Completeness roles preserve Reference then Inspection Grid order",
                completenessStep.InputEntityIds.SequenceEqual(
                    [
                        completenessWorkbench.Source.Id,
                        completenessReference.Id,
                        completenessGrid.Id
                    ])
                && completenessWorkbench.DualRoiSecondLabel
                    == completenessWorkbench.Localization.InspectionGridRoi,
                string.Join(" -> ", completenessStep.InputEntityIds));
            var completenessPreview = completenessWorkbench
                .PreviewSelectedMeasurementAsync()
                .GetAwaiter()
                .GetResult();
            Check(
                "Completeness Preview exposes typed cell, aggregate, and Height Image overlay evidence",
                completenessPreview
                && completenessWorkbench.CurrentMeasurementOutput
                    ?.CompletenessGrid is
                    {
                        Cells.Count: 4,
                        Profile.Rows: 2,
                        Profile.Columns: 2
                    } completenessOutput
                && completenessOutput.Cells.All(cell =>
                    cell.FiniteCoverageRatio == 1d)
                && completenessOutput.Cells.All(cell =>
                    cell.Decision == ResultStatus.Pass)
                && completenessOutput is
                {
                    PassedCellCount: 4,
                    FailedCellCount: 0,
                    AggregateStatus: ResultStatus.Pass,
                    CellOverlays.Count: 4
                }
                && completenessWorkbench.CurrentMeasurementOutput.Result.Status
                    == ResultStatus.Pass
                && completenessWorkbench.MeasurementEvidenceSummary.Contains(
                    "pass 4 | fail 0 | aggregate Pass",
                    StringComparison.Ordinal)
                && completenessWorkbench.HeightImageViewer
                    .CompletenessCellOverlays.Count == 4,
                completenessWorkbench.MeasurementEvidenceSummary);
            Check(
                "All-pass Completeness review selects a visible cell but disables failed-cell navigation",
                completenessWorkbench.HasCompletenessCellResults
                && completenessWorkbench.CompletenessCellResults.Count == 4
                && completenessWorkbench.SelectedCompletenessCellId
                    == completenessWorkbench.CompletenessCellResults[0].CellId
                && completenessWorkbench.HeightImageViewer
                    .SelectedCompletenessCellId
                    == completenessWorkbench.SelectedCompletenessCellId
                && !completenessWorkbench.CanNavigateCompletenessFailures
                && !completenessWorkbench.PreviousCompletenessFailureCommand
                    .CanExecute(null)
                && !completenessWorkbench.NextCompletenessFailureCommand
                    .CanExecute(null),
                completenessWorkbench.CompletenessFailureNavigationSummary);
            completenessWorkbench.PublishSelectedStepCommand.Execute(null);
            Check(
                "Completeness publishes the exact Preview identity",
                completenessStep.State == "Published"
                && completenessWorkbench.IsMeasurementPreviewPublished
                && completenessWorkbench.CurrentMeasurementOutput
                    ?.ContentSha256
                    == completenessWorkbench.CurrentMeasurementOutput
                        ?.CompletenessGrid?.ContentSha256,
                completenessWorkbench.CurrentMeasurementOutput
                    ?.ContentSha256
                    ?? "no output");

            completenessStep.Parameters.Single(parameter =>
                parameter.Name == "MinimumReferenceRelativeMeanRawHeight").Value = "-2";
            completenessStep.Parameters.Single(parameter =>
                parameter.Name == "MaximumReferenceRelativeMeanRawHeight").Value = "2";
            var mixedPreview = completenessWorkbench
                .PreviewSelectedMeasurementAsync()
                .GetAwaiter()
                .GetResult();
            var mixedOutputSha =
                completenessWorkbench.CurrentMeasurementOutput?.ContentSha256;
            var mixedRecipeDirty = completenessWorkbench.IsDirty;
            var mixedStepId = completenessStep.Id;
            var mixedOutputId = completenessStep.OutputEntityId;
            var firstFailedCell = completenessWorkbench
                .CompletenessCellResults
                .FirstOrDefault(item => item.Status == ResultStatus.Fail);
            completenessWorkbench.NextCompletenessFailureCommand.Execute(null);
            var secondFailedCellId =
                completenessWorkbench.SelectedCompletenessCellId;
            completenessWorkbench.NextCompletenessFailureCommand.Execute(null);
            var wrappedFailedCellId =
                completenessWorkbench.SelectedCompletenessCellId;
            completenessWorkbench.PreviousCompletenessFailureCommand.Execute(
                null);
            Check(
                "Failed-cell Previous/Next navigation is row-major, wraps, and synchronizes Height Image selection",
                mixedPreview
                && completenessWorkbench.CurrentMeasurementOutput
                    ?.CompletenessGrid is
                    {
                        PassedCellCount: 2,
                        FailedCellCount: 2,
                        AggregateStatus: ResultStatus.Fail
                    }
                && firstFailedCell is not null
                && firstFailedCell.CellId == "r002.c001"
                && secondFailedCellId == "r002.c002"
                && wrappedFailedCellId == "r002.c001"
                && completenessWorkbench.SelectedCompletenessCellId == "r002.c002"
                && completenessWorkbench.HeightImageViewer
                    .SelectedCompletenessCellId == "r002.c002",
                $"{completenessWorkbench.CompletenessFailureNavigationSummary}; selected={completenessWorkbench.SelectedCompletenessCellId}");
            Check(
                "Failed-cell review is presentation-only",
                completenessWorkbench.IsDirty == mixedRecipeDirty
                && completenessStep.Id == mixedStepId
                && completenessStep.OutputEntityId == mixedOutputId
                && completenessWorkbench.CurrentMeasurementOutput
                    ?.ContentSha256 == mixedOutputSha,
                $"dirty={completenessWorkbench.IsDirty}; step={completenessStep.Id}; output={completenessStep.OutputEntityId}; sha={mixedOutputSha}");

            var thicknessTool = completenessWorkbench.Tools.Single(
                tool => tool.Id == "thickness");
            var tabSteps = Enumerable.Range(1, 8)
                .Select(number => new ToolWorkbenchPipelineStepItem(
                    $"step.tab-{number}",
                    thicknessTool,
                    completenessWorkbench.Source.Id,
                    $"output.tab-{number}",
                    toolName: $"Tab {number} Thickness"))
                .ToArray();
            var tabBefore = tabSteps
                .Select(step => (step.Id, step.ToolName, step.OutputEntityId))
                .ToArray();
            var tabMap =
                ToolWorkbenchCompletenessReviewOwner.CreateTabThicknessIdentityMap(
                    tabSteps.Select(step => new ToolWorkbenchCompletenessTabSnapshot(
                        step.Id,
                        step.ToolId,
                        step.ToolName,
                        step.OutputEntityId)));
            var tabAfter = tabSteps
                .Select(step => (step.Id, step.ToolName, step.OutputEntityId))
                .ToArray();
            Check(
                "Tab 1..8 Thickness names map row-major to cell presentation with stable step and output identities",
                tabMap.Count == 8
                && Enumerable.Range(1, 8).All(number =>
                    tabMap[number].DisplayName == $"Tab {number} Thickness"
                    && tabMap[number].StepId == $"step.tab-{number}"
                    && tabMap[number].OutputEntityId == $"output.tab-{number}")
                && tabBefore.SequenceEqual(tabAfter),
                string.Join(
                    "; ",
                    tabMap.OrderBy(pair => pair.Key)
                        .Select(pair =>
                            $"{pair.Key}:{pair.Value.StepId}->{pair.Value.OutputEntityId}")));

            var captureRecipePath = Path.Combine(root, "captured-plane.ov3d-recipe.json");
            var captureWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-captured-plane.json"));
            captureWorkbench.SetC3DSource(sourcePath);
            PrepareTransformedHeightFieldRoute(captureWorkbench);
            captureWorkbench.SelectedTool = captureWorkbench.Tools.Single(tool => tool.Id == "plane-flatness");
            captureWorkbench.AddSelectedToolCommand.Execute(null);
            var captureStep = captureWorkbench.SelectedPipelineStep!;
            // Keep this legacy-route fixture focused on ROI command plumbing; typed-route
            // prevention and repair are verified separately by the recipe-teaching suite.
            captureStep.InputEntityIdsText = captureWorkbench.Source.Id;
            ToolWorkbenchTeachingCaptureRequestEventArgs? request = null;
            captureWorkbench.BeginTeachingSelectionCaptureRequested += (_, args) => request = args;
            ToolWorkbenchTeachingSelectionRemovalRequestEventArgs? removalRequest = null;
            captureWorkbench.RemoveSelectedTeachingSelectionRequested += (_, args) =>
                removalRequest = args;

            captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.Execute(null);
            Check("Reference ROI command raises a role-specific Viewer capture request",
                request is { Kind: ToolRecipeSelectionKinds.GridRectangle, RequiredPointCount: 2 }
                && request.SelectionId.EndsWith(".reference-roi", StringComparison.Ordinal)
                && request.SelectionName.Contains(captureWorkbench.Localization.ReferenceRoi, StringComparison.Ordinal),
                request is null ? "no request" : $"{request.SelectionId}; {request.SelectionName}");
            ToolWorkbenchGridRectangleDraftChangedEventArgs? firstReferenceDraft = null;
            captureWorkbench.TeachingGridRectangleDraftChanged += (_, args) => firstReferenceDraft = args;
            captureWorkbench.UpdateTeachingSelectionCaptureState(
                active: true, capturedPointCount: 2, requiredPointCount: 2, canApply: true,
                message: "First Reference ROI candidate.");
            Check("The first Rectangle ROI candidate exposes numeric correction before any Apply",
                request?.ExistingSelection is null
                && captureWorkbench.IsTeachingGridRectangleEditorVisible
                && captureWorkbench.IsTeachingGridRectangleEditorEnabled
                && captureWorkbench.Selections.Count == 0,
                $"visible={captureWorkbench.IsTeachingGridRectangleEditorVisible};enabled={captureWorkbench.IsTeachingGridRectangleEditorEnabled};selections={captureWorkbench.Selections.Count}");
            captureWorkbench.TeachingGridRectangleRowCount = 2;
            captureWorkbench.TeachingGridRectangleColumnCount = 2;
            Check("First ROI numeric correction remains transient and does not execute inspection",
                firstReferenceDraft?.Rectangle == new ToolRecipeGridRectangle(0, 0, 2, 2)
                && captureWorkbench.Selections.Count == 0
                && !captureWorkbench.HasCurrentMeasurementPreview
                && captureWorkbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null),
                firstReferenceDraft?.Rectangle.ToString() ?? "no numeric draft");
            var rectangleLanguage = OpenVisionLanguageService.CurrentLanguage;
            var rectangleMessageNotified = false;
            System.ComponentModel.PropertyChangedEventHandler rectangleLanguageChanged = (_, args) =>
            {
                if (args.PropertyName == nameof(ToolWorkbenchViewModel.TeachingGridRectangleValidationSummary)) rectangleMessageNotified = true;
            };
            captureWorkbench.PropertyChanged += rectangleLanguageChanged;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                captureWorkbench.TeachingGridRectangleColumn = 4;
                Check("An out-of-grid Rectangle candidate reports English source bounds and blocks Apply",
                    !captureWorkbench.IsTeachingGridRectangleDraftValid
                    && !captureWorkbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null)
                    && captureWorkbench.TeachingGridRectangleValidationSummary.Contains("Rows 0–3, columns 0–3", StringComparison.Ordinal),
                    captureWorkbench.TeachingGridRectangleValidationSummary);
                rectangleMessageNotified = false;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                Check("Changing language refreshes the existing Rectangle error without changing the candidate",
                    rectangleMessageNotified
                    && captureWorkbench.TeachingGridRectangleColumn == 4
                    && captureWorkbench.TeachingGridRectangleValidationSummary == "ROI 범위 · 행 0~3, 열 0~3"
                    && !captureWorkbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null),
                    $"notified={rectangleMessageNotified};{captureWorkbench.TeachingGridRectangleValidationSummary}");
                captureWorkbench.TeachingGridRectangleColumn = 0;
                captureWorkbench.TeachingGridRectangleRowCount = 0;
                Check("An empty Rectangle reports the required positive row and column counts",
                    !captureWorkbench.IsTeachingGridRectangleDraftValid
                    && captureWorkbench.TeachingGridRectangleValidationSummary == "시작 행·열 ≥ 0, 행·열 수 ≥ 1",
                    captureWorkbench.TeachingGridRectangleValidationSummary);
                captureWorkbench.TeachingGridRectangleRowCount = 2;
                Check("Valid Rectangle recovery re-enables Apply while retaining a transient draft",
                    captureWorkbench.IsTeachingGridRectangleDraftValid
                    && captureWorkbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null)
                    && firstReferenceDraft?.Rectangle == new ToolRecipeGridRectangle(0, 0, 2, 2)
                    && captureWorkbench.Selections.Count == 0
                    && !captureWorkbench.HasCurrentMeasurementPreview,
                    firstReferenceDraft?.Rectangle.ToString() ?? "no recovered draft");
            }
            finally
            {
                captureWorkbench.PropertyChanged -= rectangleLanguageChanged;
                OpenVisionLanguageService.SetLanguage(rectangleLanguage, save: false);
            }
            var capturedReference = CapturedRectangle(request!, new ToolRecipeGridRectangle(0, 0, 2, 2));
            Check("Shell applies the Viewer-shaped Reference ROI candidate",
                capturedReference.GridRectangle == new ToolRecipeGridRectangle(0, 0, 2, 2)
                && captureWorkbench.TryApplyCapturedTeachingSelection(capturedReference, out _)
                && captureWorkbench.PlaneFlatnessReferenceSelection?.Id == request!.SelectionId
                && captureWorkbench.IsPlaneFlatnessMeasurementRoleActive
                && captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null),
                capturedReference.Id);

            request = null;
            var referenceCaptureEnabled = captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.CanExecute(null);
            var measurementCaptureEnabled = captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null);
            captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.CanExecuteChanged += (_, _) =>
                referenceCaptureEnabled = captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.CanExecute(null);
            captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecuteChanged += (_, _) =>
                measurementCaptureEnabled = captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null);
            captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.Execute(null);
            Check("Both ROI command listeners receive disabled state when Measurement capture begins",
                !referenceCaptureEnabled && !measurementCaptureEnabled,
                $"reference={referenceCaptureEnabled};measurement={measurementCaptureEnabled}");
            Check("Measurement ROI command raises a distinct Viewer capture request after Reference",
                request is { Kind: ToolRecipeSelectionKinds.GridRectangle, RequiredPointCount: 2 }
                && request.SelectionId.EndsWith(".measurement-roi", StringComparison.Ordinal)
                && !string.Equals(request.SelectionId, capturedReference.Id, StringComparison.Ordinal),
                request?.SelectionId ?? "no request");
            var capturedMeasurement = CapturedRectangle(request!, new ToolRecipeGridRectangle(2, 2, 2, 2));
            Check("Shell applies the Viewer-shaped Measurement ROI candidate in input 3",
                capturedMeasurement.GridRectangle == new ToolRecipeGridRectangle(2, 2, 2, 2)
                && captureWorkbench.TryApplyCapturedTeachingSelection(capturedMeasurement, out _)
                && captureStep.InputEntityIds.Count == 3
                && captureStep.InputEntityIds[1] == capturedReference.Id
                && captureStep.InputEntityIds[2] == capturedMeasurement.Id,
                capturedMeasurement.Id);

            Check("Both ROI command listeners receive enabled state after the second ROI is applied without switching roles",
                referenceCaptureEnabled && measurementCaptureEnabled,
                $"reference={referenceCaptureEnabled};measurement={measurementCaptureEnabled}");

            var initialMeasurementId = capturedMeasurement.Id;
            request = null;
            captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.Execute(null);
            var replacementReference = CapturedRectangle(request!, new ToolRecipeGridRectangle(0, 1, 2, 2));
            var replacementApplied = captureWorkbench.TryApplyCapturedTeachingSelection(replacementReference, out var replacementMessage);
            Check("Reference ROI recapture replaces the same identity and preserves Measurement ROI",
                replacementApplied
                && replacementReference.Id == capturedReference.Id
                && replacementReference.GridRectangle == new ToolRecipeGridRectangle(0, 1, 2, 2)
                && captureWorkbench.Selections.Count == 2
                && captureStep.InputEntityIds[2] == initialMeasurementId,
                replacementMessage);
            var rawCaptureSaved = captureWorkbench.TrySaveTeachingRecipe(captureRecipePath, out var rawCaptureSaveMessage);
            Check("Workbench keeps raw-C3D Plane Flatness as a repairable non-executable draft",
                !captureWorkbench.HasCurrentMeasurementPreview
                && rawCaptureSaved
                && captureWorkbench.ValidationMessages.Any(item => item.Message.Contains(
                    "TransformedHeightField is required",
                    StringComparison.Ordinal))
                && captureWorkbench.FlowPortDiagnostics.Any(item =>
                    ReferenceEquals(item.Step, captureStep)
                    && item.Status == captureWorkbench.Localization.FlowPortIncompatible),
                rawCaptureSaveMessage);

            Check("Measurement ROI exposes a direct Delete command",
                captureWorkbench.RemovePlaneFlatnessMeasurementRoiCommand.CanExecute(null),
                captureWorkbench.PlaneFlatnessMeasurementSummary);
            removalRequest = null;
            captureWorkbench.RemovePlaneFlatnessMeasurementRoiCommand.Execute(null);
            var measurementRemovalConfirmed = removalRequest is not null
                && captureWorkbench.ConfirmSelectedTeachingSelectionRemoval(removalRequest);
            Check("Deleting Measurement ROI retains Reference and re-enables Measurement capture",
                measurementRemovalConfirmed
                && captureStep.InputEntityIds.Count == 2
                && captureStep.InputEntityIds[1] == replacementReference.Id
                && captureWorkbench.PlaneFlatnessReferenceSelection?.Id == replacementReference.Id
                && captureWorkbench.PlaneFlatnessMeasurementSelection is null
                && captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null)
                && captureWorkbench.CanSaveTeachingRecipe,
                string.Join(" -> ", captureStep.InputEntityIds));

            request = null;
            captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.Execute(null);
            var recapturedMeasurement = CapturedRectangle(request!, new ToolRecipeGridRectangle(2, 2, 2, 2));
            Check("Measurement ROI can be created again after Delete",
                captureWorkbench.TryApplyCapturedTeachingSelection(recapturedMeasurement, out var recaptureMessage)
                && captureStep.InputEntityIds.Count == 3
                && captureStep.InputEntityIds[2] == recapturedMeasurement.Id,
                recaptureMessage);

            Check("Reference ROI exposes a direct Delete command",
                captureWorkbench.RemovePlaneFlatnessReferenceRoiCommand.CanExecute(null),
                captureWorkbench.PlaneFlatnessReferenceSummary);
            removalRequest = null;
            captureWorkbench.RemovePlaneFlatnessReferenceRoiCommand.Execute(null);
            var referenceRemovalConfirmed = removalRequest is not null
                && captureWorkbench.ConfirmSelectedTeachingSelectionRemoval(removalRequest);
            var incompleteRecipePath = Path.Combine(root, "incomplete-plane-draft.ov3d-recipe.json");
            var incompleteSaved = captureWorkbench.TrySaveTeachingRecipe(incompleteRecipePath, out var incompleteSaveMessage);
            var incompleteReopened = incompleteSaved
                ? ToolRecipeDocumentStore.Load(incompleteRecipePath)
                : null;
            Check("Deleting Reference preserves the Measurement role and saves an incomplete draft",
                referenceRemovalConfirmed
                && captureStep.InputEntityIds.Count == 2
                && captureStep.InputEntityIds[1] == recapturedMeasurement.Id
                && captureWorkbench.PlaneFlatnessReferenceSelection is null
                && captureWorkbench.PlaneFlatnessMeasurementSelection?.Id == recapturedMeasurement.Id
                && captureWorkbench.Selections.Any(item => item.Id == recapturedMeasurement.Id)
                && !captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null)
                && incompleteSaved
                && incompleteReopened?.SchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
                && incompleteReopened.Steps.Single(step => step.ToolId == "plane-flatness").InputEntityIds.Count == 2
                && incompleteReopened.Steps.Single(step => step.ToolId == "plane-flatness").DualRoiRouting
                    == new ToolRecipeDualRoiRouting(null, recapturedMeasurement.Id),
                $"save={incompleteSaved};message={incompleteSaveMessage};" +
                $"route={string.Join(" -> ", captureStep.InputEntityIds)};" +
                $"reference={captureWorkbench.PlaneFlatnessReferenceSelection?.Id ?? "(none)"};" +
                $"measurement={captureWorkbench.PlaneFlatnessMeasurementSelection?.Id ?? "(none)"};" +
                $"captureMeasurement={captureWorkbench.CapturePlaneFlatnessMeasurementRoiCommand.CanExecute(null)};" +
                $"reopenedSchema={incompleteReopened?.SchemaVersion ?? "(none)"};" +
                $"reopenedRoute={string.Join(" -> ", incompleteReopened?.Steps.SingleOrDefault(step => step.ToolId == "plane-flatness")?.InputEntityIds ?? [])};" +
                $"reopenedDual={incompleteReopened?.Steps.SingleOrDefault(step => step.ToolId == "plane-flatness")?.DualRoiRouting}");

            request = null;
            captureWorkbench.CapturePlaneFlatnessReferenceRoiCommand.Execute(null);
            var restoredReference = CapturedRectangle(request!, new ToolRecipeGridRectangle(0, 1, 2, 2));
            Check("Redrawing deleted Reference restores the ordered dual-ROI route",
                captureWorkbench.TryApplyCapturedTeachingSelection(restoredReference, out var restoredReferenceMessage)
                && captureStep.InputEntityIds.Count == 3
                && captureStep.InputEntityIds[1] == restoredReference.Id
                && captureStep.InputEntityIds[2] == recapturedMeasurement.Id
                && captureStep.DualRoiRouting
                    == new ToolRecipeDualRoiRouting(restoredReference.Id, recapturedMeasurement.Id),
                restoredReferenceMessage);

            const string transformedId = "derived.transformed-height-field.verification";
            var transformedBinding = new ToolRecipeSelectionSourceBinding(
                "TransformedHeightField", new string('D', 64), 4, 4,
                transformedId, binding.ContentSha256, "unitless", "frame.transformed.verification");
            var persistedReference = replacementReference with
            {
                FrameId = transformedBinding.FrameId!,
                SourceBinding = transformedBinding
            };
            var persistedMeasurement = capturedMeasurement with
            {
                FrameId = transformedBinding.FrameId!,
                SourceBinding = transformedBinding
            };
            var capturedDocument = new ToolRecipeDocument(
                ToolRecipeDocument.CurrentSchemaVersion,
                "Captured Plane Flatness roles",
                new ToolRecipeSource(
                    captureWorkbench.Source.Id, captureWorkbench.Source.Name, captureWorkbench.Source.Format,
                    captureWorkbench.Source.Unit, captureWorkbench.Source.FrameId, sourcePath,
                    new FileInfo(sourcePath).Length, binding.ContentSha256, binding.GridWidth, binding.GridHeight),
                [new ToolRecipeReference(transformedId, "Published transformed verification artifact", "TransformedHeightField")],
                [new ToolRecipeStep(
                    captureStep.Id, captureStep.ToolId, captureStep.ToolName, 3,
                    [transformedId, persistedReference.Id, persistedMeasurement.Id], captureStep.OutputEntityId,
                    [
                        new ToolRecipeParameter("MaximumFlatness", "100000"),
                        new ToolRecipeParameter("MinimumReferenceSampleCount", "3"),
                        new ToolRecipeParameter("MinimumMeasurementSampleCount", "3")
                    ])],
                [persistedReference, persistedMeasurement]);
            ToolRecipeDocumentStore.Save(captureRecipePath, capturedDocument);
            var reopenedCaptureDocument = ToolRecipeDocumentStore.Load(captureRecipePath);
            var reopenedPlaneStep = reopenedCaptureDocument.Steps.Single();
            Check("Artifact-owned captured role identities and rectangles survive document reopen",
                reopenedPlaneStep.InputEntityIds.Count == 3
                && reopenedPlaneStep.InputEntityIds[1] == capturedReference.Id
                && reopenedPlaneStep.InputEntityIds[2] == initialMeasurementId
                && reopenedCaptureDocument.Selections!.Single(selection => selection.Id == capturedReference.Id).GridRectangle == new ToolRecipeGridRectangle(0, 1, 2, 2)
                && reopenedCaptureDocument.Selections!.Single(selection => selection.Id == initialMeasurementId).GridRectangle == new ToolRecipeGridRectangle(2, 2, 2, 2),
                captureRecipePath);

            Check("generic recipe saves", workbench.TrySaveTeachingRecipe(recipePath, out var saveMessage), saveMessage);
            var reopened = new ToolWorkbenchViewModel(Path.Combine(root, "recent-reopen.json"));
            Check("generic recipe reopens both measurement steps", reopened.TryOpenTeachingRecipe(recipePath, out var openMessage)
                && reopened.PipelineSteps.Count(step => step.ToolId is "thickness" or "warpage") == 2
                && reopened.Selections.Count == 2, openMessage);
            reopened.SelectPipelineStep(thickness.Id);
            var reopenActionLogCount = reopened.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            Check(
                "reopen restores complete dual-ROI setup without implicit execution",
                reopened.HasCompleteDualRoiTeaching
                && reopened.SelectedToolWorkspace.Inputs.FirstOrDefault()?.EntityId == reopened.Source.Id
                && reopenActionLogCount == 0,
                $"complete={reopened.HasCompleteDualRoiTeaching}; actionLogs={reopenActionLogCount}");
            reopened.CreateNewTeachingRecipe("Reset recipe");
            Check(
                "new-recipe reset returns contextual setup to safe empty defaults",
                reopened.PipelineSteps.Count == 0
                && reopened.Selections.Count == 0
                && reopened.SelectedPipelineStep is null
                && reopened.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run") == reopenActionLogCount,
                $"steps={reopened.PipelineSteps.Count}; selections={reopened.Selections.Count}; actionLogs={reopenActionLogCount}");

            var sourceChangeWorkbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-source-change.json"));
            sourceChangeWorkbench.SetC3DSource(sourcePath);
            sourceChangeWorkbench.Selections.Add(thicknessReferenceSelection);
            sourceChangeWorkbench.Selections.Add(selection);
            var sourceChangeStep = Add(sourceChangeWorkbench, "Thickness", selection.Id);
            // 새 Thickness의 기본 최소 유효 셀 수는 3,000이다. 이 검증의 원본은 4x4 격자라 이전 기본값 1로 맞춘다.
            sourceChangeStep.Parameters.Single(parameter => parameter.Name == "MinimumValidSampleCount").Value = "1";
            sourceChangeWorkbench.SelectedCompatibleSelection = thicknessReferenceSelection;
            sourceChangeWorkbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(null);
            sourceChangeWorkbench.SelectedCompatibleSelection = selection;
            sourceChangeWorkbench.ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
            // 이름을 정한 적 없는 레시피(기본 이름)를 처음 저장하면 고른 파일 이름이 레시피 이름이 되고, 이후 다른 경로로 저장해도 그 이름을 유지한다.
            var unnamedDefaultBefore = sourceChangeWorkbench.RecipeName == ToolWorkbenchRecipeSession.DefaultName;
            var unnamedFirstPath = Path.Combine(root, "unnamed-first-save.ov3d-recipe.json");
            var unnamedFirstSaved = sourceChangeWorkbench.TrySaveTeachingRecipe(unnamedFirstPath, out var unnamedFirstMessage);
            var unnamedFirstName = unnamedFirstSaved ? ToolRecipeDocumentStore.Load(unnamedFirstPath).Name : string.Empty;
            var unnamedSecondPath = Path.Combine(root, "unnamed-second-save.ov3d-recipe.json");
            var unnamedSecondSaved = unnamedFirstSaved && sourceChangeWorkbench.TrySaveTeachingRecipe(unnamedSecondPath, out _);
            Check(
                "first save of an unnamed recipe names it after the file and a later save keeps that name",
                unnamedDefaultBefore && unnamedFirstSaved && unnamedFirstName == "unnamed-first-save"
                && unnamedSecondSaved && ToolRecipeDocumentStore.Load(unnamedSecondPath).Name == "unnamed-first-save",
                $"default={unnamedDefaultBefore}|saved={unnamedFirstSaved}|name={unnamedFirstName}|current={sourceChangeWorkbench.RecipeName}|{unnamedFirstMessage}");
            var sourceChangePreview = sourceChangeWorkbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
            sourceChangeWorkbench.PublishSelectedStepCommand.Execute(null);
            sourceChangeWorkbench.SetC3DSource(changedSourcePath);
            Check(
                "source replacement keeps the existing Clear contract and removes the measurement Publish candidate",
                sourceChangePreview
                && sourceChangeStep.State != "Published"
                && !sourceChangeWorkbench.HasCurrentMeasurementPreview
                && !sourceChangeWorkbench.IsMeasurementPreviewPublished
                && sourceChangeWorkbench.CurrentMeasurementOutput is null,
                $"preview={sourceChangePreview};state={sourceChangeStep.State};current={sourceChangeWorkbench.HasCurrentMeasurementPreview};published={sourceChangeWorkbench.IsMeasurementPreviewPublished};output={sourceChangeWorkbench.CurrentMeasurementOutput is not null}");
            sourceChangeWorkbench.Dispose();

            var savedDocument = ToolRecipeDocumentStore.Load(recipePath);
            var semanticStep = savedDocument.Steps.Single(step => step.Id == thickness.Id);
            var semanticEvaluation = ToolRecipeHeightMeasurementExecution.Execute(
                savedDocument,
                semanticStep.Id,
                root);
            var semanticOutput = semanticEvaluation.Output;
            var originalPath = Path.GetFullPath(savedDocument.Source.Path, root);
            var loaded = C3DHeightGrid.Load(originalPath);
            var proof = C3DSourceReadLease.TryAcquire(loaded) ?? throw new InvalidDataException("Missing source proof.");
            using (proof)
            {
                var accepted = ToolRecipeHeightMeasurementExecution.CheckViewerReadiness(savedDocument, semanticStep.Id, root, proof, out var detail);
                var replaced = savedDocument with { Source = savedDocument.Source with { ContentSha256 = new string('F', 64) } };
                Check("verified display readiness accepts only the bound document", accepted &&
                    !ToolRecipeHeightMeasurementExecution.CheckViewerReadiness(replaced, semanticStep.Id, root, proof, out _), detail);
            }
            Check("disposed read proof cannot validate a later action",
                !ToolRecipeHeightMeasurementExecution.CheckViewerReadiness(savedDocument, semanticStep.Id, root, proof, out _),
                "explicit measurement still uses full preparation");
            var semanticPreparationReady = ToolRecipeHeightMeasurementExecution.TryPrepare(
                savedDocument,
                semanticStep.Id,
                root,
                out var semanticPreparation,
                out var semanticPreparationMessage);
            var changedUnit = $"{savedDocument.Source.Unit}.changed";
            var changedFrame = $"{savedDocument.Source.FrameId}.changed";
            var changedMetadataSelections = semanticPreparationReady
                ? semanticPreparation!.Selections
                    .Select(selection => selection with
                    {
                        FrameId = changedFrame,
                        SourceBinding = selection.SourceBinding with
                        {
                            Unit = changedUnit,
                            FrameId = changedFrame
                        }
                    })
                    .ToArray()
                : [];
            var changedMetadataFingerprint = semanticPreparationReady
                ? ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    semanticPreparation!.Step,
                    semanticPreparation.InputContentSha256,
                    changedUnit,
                    changedFrame,
                    changedMetadataSelections)
                : string.Empty;
            Check(
                "same source bytes keep ContentSha256 but changed unit/frame receive a different semantic fingerprint",
                semanticOutput is not null
                && semanticPreparationReady
                && semanticEvaluation.Result.Status == ResultStatus.Pass
                && string.Equals(
                    savedDocument.Source.ContentSha256,
                    semanticPreparation!.InputContentSha256,
                    StringComparison.OrdinalIgnoreCase)
                && !string.Equals(semanticOutput.SemanticFingerprint, changedMetadataFingerprint, StringComparison.Ordinal),
                $"content={semanticOutput?.ContentSha256};source={semanticPreparation?.InputContentSha256};" +
                $"semantic={semanticOutput?.SemanticFingerprint};changedSemantic={changedMetadataFingerprint};" +
                $"unit={changedUnit};frame={changedFrame}");

            var reorderedParametersDocument = savedDocument with
            {
                Steps = savedDocument.Steps
                    .Select(step => step.Id == semanticStep.Id
                        ? step with { Parameters = step.Parameters.Reverse().ToArray() }
                        : step)
                    .ToArray()
            };
            var reorderedParametersEvaluation = ToolRecipeHeightMeasurementExecution.Execute(
                reorderedParametersDocument,
                semanticStep.Id,
                root);
            Check(
                "parameter dictionary order does not change the semantic fingerprint",
                semanticOutput is not null
                && reorderedParametersEvaluation.Output is { } reorderedOutput
                && reorderedParametersEvaluation.Result.Status == ResultStatus.Pass
                && reorderedOutput.ContentSha256 == semanticOutput.ContentSha256
                && reorderedOutput.SemanticFingerprint == semanticOutput.SemanticFingerprint,
                $"base={semanticOutput?.SemanticFingerprint};reordered={reorderedParametersEvaluation.Output?.SemanticFingerprint};" +
                $"parameters={string.Join(",", reorderedParametersDocument.Steps.Single(step => step.Id == semanticStep.Id).Parameters.Select(parameter => parameter.Name))}");

            var orderedGraphEvaluation = ToolRecipeOrderedGraphExecution.Execute(
                savedDocument,
                sourcePath);
            var orderedSemanticStep = orderedGraphEvaluation.Steps.SingleOrDefault(step => step.StepId == semanticStep.Id);
            Check(
                "ordered graph exposes the separate measurement semantic fingerprint without changing output correlation",
                semanticOutput is not null
                && orderedGraphEvaluation.Status == ResultStatus.Pass
                && orderedSemanticStep is not null
                && orderedSemanticStep.OutputContentSha256 == semanticOutput.ContentSha256
                && orderedSemanticStep.OutputSemanticFingerprint == semanticOutput.SemanticFingerprint,
                $"status={orderedGraphEvaluation.Status};message={orderedGraphEvaluation.Message};" +
                $"content={orderedSemanticStep?.OutputContentSha256};semantic={orderedSemanticStep?.OutputSemanticFingerprint}");

            var alternateAlgorithmFingerprint = semanticPreparationReady
                ? ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    semanticPreparation!.Step,
                    semanticPreparation.InputContentSha256,
                    semanticPreparation.Unit,
                    semanticPreparation.FrameId,
                    semanticPreparation.Selections,
                    algorithmDefinitionVersion: "height-measurement-execution-v2")
                : string.Empty;
            var alternateSdkFingerprint = semanticPreparationReady
                ? ToolRecipeHeightMeasurementExecution.CalculateSemanticFingerprint(
                    semanticPreparation!.Step,
                    semanticPreparation.InputContentSha256,
                    semanticPreparation.Unit,
                    semanticPreparation.FrameId,
                    semanticPreparation.Selections,
                    sdkVersion: "3.0.1-dev.next")
                : string.Empty;
            Check(
                "algorithm-definition and SDK version changes invalidate the semantic fingerprint",
                semanticOutput is not null
                && semanticPreparationReady
                && !string.IsNullOrWhiteSpace(semanticOutput.SemanticFingerprint)
                && alternateAlgorithmFingerprint != semanticOutput.SemanticFingerprint
                && alternateSdkFingerprint != semanticOutput.SemanticFingerprint,
                $"prepared={semanticPreparationReady};message={semanticPreparationMessage};base={semanticOutput?.SemanticFingerprint};" +
                $"algorithmV2={alternateAlgorithmFingerprint};sdkNext={alternateSdkFingerprint}");

            var canceledDocument = savedDocument with
            {
                Source = savedDocument.Source with
                {
                    Path = Path.Combine(root, "missing-canceled-source.C3D")
                }
            };
            using var canceledPreparation = new CancellationTokenSource();
            canceledPreparation.Cancel();
            var cancellationObserved = false;
            var cancellationDetail = "no exception";
            try
            {
                _ = ToolRecipeHeightMeasurementExecution.Execute(
                    canceledDocument,
                    thickness.Id,
                    root,
                    canceledPreparation.Token);
            }
            catch (OperationCanceledException)
            {
                cancellationObserved = true;
                cancellationDetail = nameof(OperationCanceledException);
            }
            catch (Exception exception)
            {
                cancellationDetail = $"{exception.GetType().Name}: {exception.Message}";
            }
            Check(
                "pre-cancelled Height Measurement stops before raw C3D preparation",
                cancellationObserved
                && !File.Exists(canceledDocument.Source.Path),
                cancellationDetail);

            var hadMeasurementOutputBeforeDispose = workbench.CurrentMeasurementOutput is not null;
            workbench.Dispose();
            workbench.Dispose();
            Check(
                "Height Measurement disposal clears Preview state idempotently",
                hadMeasurementOutputBeforeDispose
                && !workbench.IsMeasurementPreviewRunning
                && !workbench.HasCurrentMeasurementPreview
                && !workbench.IsMeasurementPreviewPublished
                && workbench.CurrentMeasurementOutput is null
                && !workbench.PreviewSelectedStepCommand.CanExecute(null)
                && !workbench.PublishSelectedStepCommand.CanExecute(null)
                && !workbench.CancelSelectedPreviewCommand.CanExecute(null),
                $"before={hadMeasurementOutputBeforeDispose};running={workbench.IsMeasurementPreviewRunning};current={workbench.HasCurrentMeasurementPreview};published={workbench.IsMeasurementPreviewPublished};output={workbench.CurrentMeasurementOutput is not null};preview={workbench.PreviewSelectedStepCommand.CanExecute(null)};publish={workbench.PublishSelectedStepCommand.CanExecute(null)};cancel={workbench.CancelSelectedPreviewCommand.CanExecute(null)}");

            // The rendering fixture shuts down the WPF app and its log appenders.
            OVLog.Flush();
            var logDirectory = OVLog.GetLogDirectory();
            var allLog = string.IsNullOrWhiteSpace(logDirectory)
                ? null
                : Directory.EnumerateFiles(logDirectory, "*ALL.log", SearchOption.AllDirectories)
                    .OrderByDescending(File.GetLastWriteTimeUtc)
                    .FirstOrDefault();
            var persistedLog = allLog is null ? string.Empty : ReadSharedText(allLog);
            Check("Workbench ROI and save diagnostics persist to the application log",
                persistedLog.Contains($"step={captureStep.Id}", StringComparison.Ordinal)
                && persistedLog.Contains("Selection deleted", StringComparison.Ordinal)
                && persistedLog.Contains("Recipe save requested", StringComparison.Ordinal)
                && persistedLog.Contains("role=measurement", StringComparison.Ordinal),
                allLog ?? "no ALL log");

            var blockerRendering = VerifyRecipeHealthBlockerRendering(root);
            Check("Rectangle XAML inputs block malformed drafts, retain errors, and recover without applying or running", blockerRendering.RectangleInputPassed, blockerRendering.RectangleInputDetail);
            Check(
                "Recipe Health navigates to and renders the blocker without mutation or Compact/Wide clipping",
                blockerRendering.Passed,
                blockerRendering.Detail);
        }
        catch (HealthRenderingIncompleteException)
        { retainFixture = true; throw; }
        catch (Exception exception)
        {
            lines.Add($"FAIL | unexpected exception | {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            if (!retainFixture)
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception cleanupException) { Check("fixture cleanup", false, cleanupException.ToString()); }
        }

        var success = total > 0 && passed == total && !lines.Any(line => line.StartsWith("FAIL | unexpected", StringComparison.Ordinal));
        lines.Add($"Result: {(success ? "Pass" : "Fail")} ({passed}/{total} checks)");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        summary = $"Generic height measurement Workbench verification: {(success ? "Pass" : "Fail")} ({passed}/{total} checks)";
        return success;
    }

    private static ToolWorkbenchPipelineStepItem Add(ToolWorkbenchViewModel workbench, string name, string selectionId)
    {
        workbench.SelectedTool = workbench.Tools.Single(tool => tool.Name == name);
        if (!WaitForCanExecute(workbench, null))
        {
            throw new InvalidOperationException(
                $"{name} was not ready to add: {workbench.SelectedToolProposedRouteDetail}");
        }

        workbench.AddSelectedToolCommand.Execute(null);
        var step = workbench.SelectedPipelineStep ?? throw new InvalidOperationException($"{name} was not added.");
        step.InputEntityIdsText = $"{workbench.Source.Id}; {selectionId}";
        return step;
    }

    private static void PrepareTransformedHeightFieldRoute(ToolWorkbenchViewModel workbench)
    {
        foreach (var toolId in new[] { "xyz-affine-apply", "re-grid-height-map" })
        {
            var tool = workbench.Tools.Single(candidate => candidate.Id == toolId);
            if (!WaitForCanExecute(workbench, tool))
            {
                throw new InvalidOperationException(
                    $"{toolId} was not ready to add: {workbench.SelectedToolProposedRouteDetail}");
            }

            workbench.AddSelectedToolCommand.Execute(tool);
        }
    }

    private static bool WaitForCanExecute(
        ToolWorkbenchViewModel workbench,
        object? parameter)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (DateTimeOffset.UtcNow < deadline
               && (workbench.SourceQuality.IsLoading
                   || !workbench.AddSelectedToolCommand.CanExecute(parameter)))
        {
            Thread.Sleep(10);
        }

        return !workbench.SourceQuality.IsLoading
               && workbench.AddSelectedToolCommand.CanExecute(parameter);
    }

    private static void WaitForSourceQualityIdle(
        SourceQualityWorkspaceViewModel workspace)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        while (workspace.IsLoading && DateTimeOffset.UtcNow < deadline)
        {
            Thread.Sleep(10);
        }
    }

    private static void WaitForMeasurementPreviewIdle(ToolWorkbenchViewModel workbench)
    {
        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(10);
        while (workbench.IsMeasurementPreviewRunning && DateTimeOffset.UtcNow < deadline)
        {
            Thread.Sleep(10);
        }
    }

    private static ToolWorkbenchViewModel CreateRunningMeasurementWorkbench(string root)
    {
        const int width = 512;
        const int height = 512;
        var sourcePath = Path.Combine(root, "running-measurement.C3D");
        var values = Enumerable.Range(0, width * height)
            .Select(index => 10d + index % 37)
            .ToArray();
        C3DHeightFieldSnapshot.CreateForVerification(
            "source.running.measurement",
            width,
            height,
            values).SaveC3D(sourcePath);

        var workbench = new ToolWorkbenchViewModel(Path.Combine(root, "recent-running-measurement.json"));
        workbench.SetC3DSource(sourcePath);
        var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
        var reference = new ToolRecipeSelection(
            "selection.running.reference",
            "Running reference ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            workbench.Source.Id,
            workbench.Source.FrameId,
            binding,
            new ToolRecipeGridRectangle(0, 0, width / 2, height),
            null,
            null);
        var measurement = new ToolRecipeSelection(
            "selection.running.measurement",
            "Running measurement ROI",
            ToolRecipeSelectionKinds.GridRectangle,
            workbench.Source.Id,
            workbench.Source.FrameId,
            binding,
            new ToolRecipeGridRectangle(width / 2, 0, width / 2, height),
            null,
            null);
        workbench.Selections.Add(reference);
        workbench.Selections.Add(measurement);
        _ = Add(workbench, "Thickness", measurement.Id);
        workbench.SelectedCompatibleSelection = reference;
        workbench.ReusePlaneFlatnessReferenceRoiCommand.Execute(null);
        workbench.SelectedCompatibleSelection = measurement;
        workbench.ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
        if (!workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult())
        {
            workbench.Dispose();
            throw new InvalidOperationException("The running measurement Thickness fixture did not preview.");
        }

        workbench.PublishSelectedStepCommand.Execute(null);
        _ = Add(workbench, "Warpage", measurement.Id);
        if (!workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult())
        {
            workbench.Dispose();
            throw new InvalidOperationException("The running measurement Warpage fixture did not preview.");
        }

        workbench.PublishSelectedStepCommand.Execute(null);
        return workbench;
    }

    private static ToolRecipeSelection CapturedRectangle(
        ToolWorkbenchTeachingCaptureRequestEventArgs request,
        ToolRecipeGridRectangle rectangle) =>
        new(
            request.SelectionId,
            request.SelectionName,
            request.Kind,
            request.RootSourceId,
            request.FrameId,
            request.SourceBinding,
            rectangle,
            null,
            null);

    private static string ReadSharedText(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static (bool Passed, string Detail) VerifyRectangleTextInputBinding(string root)
    {
        var passed = false;
        var detail = "STA binding verification did not complete.";
        try
        {
            using var workbench = new ToolWorkbenchViewModel(Path.Combine(root, "rectangle-input-recent.json"));
            workbench.SetC3DSource(Path.Combine(root, "measurement.C3D"));
            PrepareTransformedHeightFieldRoute(workbench);
            workbench.SelectedTool = workbench.Tools.Single(tool => tool.Id == "plane-flatness");
            workbench.AddSelectedToolCommand.Execute(null);
            workbench.SelectedPipelineStep!.InputEntityIdsText = workbench.Source.Id;
            ToolWorkbenchTeachingCaptureRequestEventArgs? request = null;
            workbench.BeginTeachingSelectionCaptureRequested += (_, args) => request = args;
            workbench.CapturePlaneFlatnessReferenceRoiCommand.Execute(null);
            workbench.UpdateTeachingSelectionCaptureState(true, 2, 2, true, "Rectangle input verification.");
            workbench.TeachingGridRectangleColumnCount = 2;
            workbench.TeachingGridRectangleRowCount = 2;
            var view = new SelectedToolWorkspaceView { DataContext = workbench };
            view.Measure(new Size(400, 1000));
            view.Arrange(new Rect(0, 0, 400, 1000));
            view.UpdateLayout();
            var column = (TextBox)view.FindName("GridRectangleColumnEditor");
            var row = (TextBox)view.FindName("GridRectangleRowEditor");
            var columns = (TextBox)view.FindName("GridRectangleColumnCountEditor");
            var rows = (TextBox)view.FindName("GridRectangleRowCountEditor");
            var notice = (TextBlock)view.FindName("GridRectangleValidationNotice");
            var applyRequests = 0;
            var observedCanApply = workbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null);
            workbench.ApplyTeachingSelectionCaptureRequested += (_, _) => applyRequests++;
            workbench.ApplyTeachingSelectionCaptureCommand.CanExecuteChanged += (_, _) =>
                observedCanApply = workbench.ApplyTeachingSelectionCaptureCommand.CanExecute(null);
            var selectedCount = workbench.Selections.Count;
            var dirty = workbench.IsDirty;
            var actionCount = workbench.RunLog.Count(item => item.Category is "Run" or "Preview" or "Publish");
            var cases = new List<string>();
            foreach (var (editor, invalid, restored) in new[]
            {
                (column, "abc1280", "0"),
                (row, "", "0"),
                (columns, "2147483648", "2"),
                (rows, "1.5", "2"),
            })
            {
                editor.Text = invalid;
                view.UpdateLayout();
                workbench.ApplyTeachingSelectionCaptureCommand.Execute(null);
                var callbackRejected = !workbench.TryApplyCapturedTeachingSelection(
                    CapturedRectangle(request!, new ToolRecipeGridRectangle(0, 0, 2, 2)), out _);
                var blocked = !observedCanApply && !workbench.IsTeachingGridRectangleDraftValid
                    && notice.Visibility == Visibility.Visible && !string.IsNullOrWhiteSpace(notice.Text)
                    && callbackRejected && workbench.IsTeachingSelectionCaptureActive
                    && workbench.Selections.Count == selectedCount && applyRequests == 0;
                editor.Text = restored;
                view.UpdateLayout();
                var recovered = observedCanApply && workbench.IsTeachingGridRectangleDraftValid
                    && notice.Visibility == Visibility.Collapsed && applyRequests == 0;
                cases.Add($"{invalid}:blocked={blocked},recovered={recovered}");
                passed = cases.Count == 1 ? blocked && recovered : passed && blocked && recovered;
            }

            column.Text = "invalid";
            row.Text = "1";
            var retained = column.Text == "invalid" && !observedCanApply && !workbench.IsTeachingGridRectangleDraftValid;
            column.Text = "0";
            var validNumbers = workbench.TeachingGridRectangleRow == 1 && workbench.TeachingGridRectangleColumn == 0;
            workbench.TeachingGridRectangleRow = 0;
            var backToControl = row.Text == "0";
            ToolWorkbenchGridRectangleDraftChangedEventArgs? asymmetricDraft = null;
            workbench.TeachingGridRectangleDraftChanged += (_, args) => asymmetricDraft = args;
            column.Text = "1";
            row.Text = "0";
            columns.Text = "2";
            rows.Text = "3";
            var asymmetric = asymmetricDraft?.Rectangle == new ToolRecipeGridRectangle(Row: 0, Column: 1, RowCount: 3, ColumnCount: 2)
                && column.Text == "1" && row.Text == "0" && columns.Text == "2" && rows.Text == "3"
                && workbench.TeachingGridRectangleColumn == 1 && workbench.TeachingGridRectangleRow == 0
                && workbench.TeachingGridRectangleColumnCount == 2 && workbench.TeachingGridRectangleRowCount == 3;
            var noExecution = workbench.IsDirty == dirty && applyRequests == 0
                && workbench.Selections.Count == selectedCount
                && workbench.RunLog.Count(item => item.Category is "Run" or "Preview" or "Publish") == actionCount;
            passed &= retained && validNumbers && backToControl && asymmetric && noExecution;
            detail = $"{string.Join(";", cases)};retained={retained};numbers={validNumbers};sourceToControl={backToControl};asymmetric={asymmetric};noExecution={noExecution}";
        }
        catch (Exception exception)
        {
            passed = false;
            detail = $"{exception.GetType().Name}: {exception.Message}";
        }
        return (passed, detail);
    }


    internal sealed record HealthRenderingResult(bool Passed, string Detail, bool RectangleInputPassed, string RectangleInputDetail);
    private sealed class HealthRenderingState
    {
        internal HealthRenderingResult Result = new(false, "STA rendering did not complete.", false, "STA binding verification did not complete.");
    }
    internal sealed record HealthApplicationObservation(
        bool Owned, bool Initialized, bool ProcessingPausedDuringBody, bool ShutdownRequestedBeforeResume,
        bool ProcessingResumed, bool StartupUriPreserved, string? OriginalStartupUri, int StartupEvents, int ExitEvents,
        int CreatedThreadId, int ReleaseThreadId, bool ReleaseAttempted, bool ApplicationReleased,
        bool NoOwnedWindows, bool CleanupTimerStopped);
    internal sealed record HealthRenderingLifetimeResult(
        HealthRenderingResult Result, VerificationStaObservation Sta, HealthApplicationObservation Application);

    private sealed class HealthApplicationOwner(TimeSpan cleanupTimeout, Action<string, CancellationToken>? lifecycleStage)
    {
        private readonly System.Windows.Threading.Dispatcher dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        private readonly int createdThreadId = Environment.CurrentManagedThreadId;
        private System.Windows.Threading.DispatcherProcessingDisabled processingScope;
        private App? application;
        private Uri? originalStartupUri;
        private bool initialized, processingActive, processingPausedDuringBody, processingResumed, shutdownRequestedBeforeResume,
            startupUriPreserved, releaseAttempted, applicationReleased, noOwnedWindows = true, cleanupTimerStopped = true;
        private int startupEvents, exitEvents, releaseThreadId;
        private System.Windows.Threading.DispatcherFrame? exitFrame;

        internal void Initialize()
        {
            dispatcher.VerifyAccess();
            // The original synchronous fixture did not pump its STA while
            // rendering. Use the supported queue-pause scope to preserve that
            // contract without modifying App.xaml's StartupUri or OnStartup.
            processingScope = dispatcher.DisableProcessing();
            processingActive = true; processingPausedDuringBody = true;
            if (Application.Current is not null) return; // Never shut down a borrowed Application.
            application = new App();
            application.Startup += (_, _) => startupEvents++;
            application.Exit += (_, _) =>
            {
                exitEvents++;
                dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Background, new Action(() =>
                {
                    applicationReleased = !ReferenceEquals(Application.Current, application);
                    if (exitFrame is not null) exitFrame.Continue = false;
                }));
            };
            application.InitializeComponent(); initialized = true;
            originalStartupUri = application.StartupUri;
            startupUriPreserved = originalStartupUri is not null;
            application.ShutdownMode = ShutdownMode.OnExplicitShutdown;
            noOwnedWindows = application.Windows.Count == 0;
            if (!startupUriPreserved || !noOwnedWindows || startupEvents != 0)
                throw new InvalidOperationException("Health fixture must initialize actual App resources without displaying or changing its startup UI.");
        }
        internal HealthApplicationObservation Observe() => new(application is not null, initialized,
            processingPausedDuringBody, shutdownRequestedBeforeResume, processingResumed, startupUriPreserved,
            originalStartupUri?.OriginalString, startupEvents, exitEvents, createdThreadId, releaseThreadId, releaseAttempted,
            application is null || applicationReleased, noOwnedWindows, cleanupTimerStopped);

        internal void Release()
        {
            dispatcher.VerifyAccess(); releaseThreadId = Environment.CurrentManagedThreadId; releaseAttempted = true;
            Exception? failure = null;
            void Retain(Exception exception) => failure = failure is null ? exception : new AggregateException(failure, exception);
            try { lifecycleStage?.Invoke("health-application-releasing", CancellationToken.None); }
            catch (Exception exception) { Retain(exception); }
            var mayResume = application is null;
            try
            {
                if (application is not null)
                {
                    noOwnedWindows &= application.Windows.Count == 0;
                    if (initialized) startupUriPreserved &= ReferenceEquals(application.StartupUri, originalStartupUri);
                    // Request the real Application shutdown while its queued
                    // startup callback is still paused. Then allow its actual
                    // shutdown callback/OnExit to run on this same STA.
                    application.Shutdown();
                    shutdownRequestedBeforeResume = processingActive && !processingResumed;
                    mayResume = shutdownRequestedBeforeResume;
                }
            }
            catch (Exception exception) { Retain(exception); }
            if (processingActive && mayResume)
            {
                try { processingScope.Dispose(); processingActive = false; processingResumed = true; }
                catch (Exception exception) { Retain(exception); }
            }
            if (processingActive)
            {
                // A failed shutdown request must not enable queued startup or
                // invent release. Keep the owned STA/fixture for observation.
                Retain(new InvalidOperationException("Health Dispatcher processing pause retained because safe shutdown/resume was not confirmed."));
            }
            else if (application is not null)
            {
                try
                {
                    var frame = new System.Windows.Threading.DispatcherFrame(); exitFrame = frame;
                    var timer = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Send, dispatcher)
                    { Interval = cleanupTimeout };
                    EventHandler expired = (_, _) => frame.Continue = false;
                    timer.Tick += expired;
                    try
                    {
                        cleanupTimerStopped = false;
                        applicationReleased = !ReferenceEquals(Application.Current, application);
                        if (!applicationReleased)
                        {
                            timer.Start();
                            System.Windows.Threading.Dispatcher.PushFrame(frame);
                        }
                    }
                    finally { timer.Stop(); timer.Tick -= expired; cleanupTimerStopped = !timer.IsEnabled; exitFrame = null; }
                    applicationReleased = !ReferenceEquals(Application.Current, application);
                    if (!applicationReleased || exitEvents != 1 || startupEvents != 0 || !noOwnedWindows || !cleanupTimerStopped
                        || !shutdownRequestedBeforeResume || !processingResumed || (initialized && !startupUriPreserved))
                        throw new InvalidOperationException("Actual Health non-displayed App shutdown, unchanged StartupUri, queue resume or timer cleanup was not confirmed.");
                }
                catch (Exception exception) { Retain(exception); }
            }
            if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
        }
    }


    internal sealed class HealthRenderingIncompleteException : TimeoutException
    {
        private readonly VerificationStaIncompleteException incomplete;
        private readonly Func<HealthApplicationObservation?> application;
        internal HealthRenderingIncompleteException(VerificationStaIncompleteException incomplete, Func<HealthApplicationObservation?> application)
            : base("Health STA/application cleanup is incomplete; retain the fixture and stop dependent execution.", incomplete)
        { this.incomplete = incomplete; this.application = application; }
        internal VerificationStaObservation Sta => incomplete.Observation;
        internal HealthApplicationObservation? Application => application();
        internal bool TryObserveCleanup(TimeSpan timeout) => incomplete.TryObserveExit(timeout)
            && incomplete.Observation is { ThreadExited: true, CleanupCompleted: true, DispatcherReturned: true, CancellationReleased: true, PendingBodyTasks: 0 }
            && application() is { ApplicationReleased: true, NoOwnedWindows: true, CleanupTimerStopped: true,
                ProcessingPausedDuringBody: true, ShutdownRequestedBeforeResume: true, ProcessingResumed: true, StartupUriPreserved: true, StartupEvents: 0 };
    }

    private static (bool Passed, string Detail, bool RectangleInputPassed, string RectangleInputDetail) VerifyRecipeHealthBlockerRendering(string root)
        => VerifyRecipeHealthBlockerRenderingWithStageObserver(root, null);

    internal static (bool Passed, string Detail, bool RectangleInputPassed, string RectangleInputDetail) VerifyRecipeHealthBlockerRenderingWithStageObserver(
        string root, Action<string, bool>? stageCompleted)
    {
        try
        {
            var completed = VerifyRecipeHealthBlockerRenderingLifetime(root, stageCompleted, null,
                CancellationToken.None, TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(10));
            return (completed.Result.Passed, completed.Result.Detail, completed.Result.RectangleInputPassed, completed.Result.RectangleInputDetail);
        }
        catch (HealthRenderingIncompleteException) { throw; }
        catch (Exception exception)
        {
            var partial = exception.Data["HealthRenderingResult"] as HealthRenderingResult;
            return (false, exception.ToString(), partial?.RectangleInputPassed ?? false,
                partial?.RectangleInputDetail ?? "STA binding verification did not complete.");
        }
    }

    internal static HealthRenderingLifetimeResult VerifyRecipeHealthBlockerRenderingLifetime(
        string root, Action<string, bool>? stageCompleted, Action<string, CancellationToken>? lifecycleStage,
        CancellationToken cancellationToken, TimeSpan workTimeout, TimeSpan cleanupTimeout)
    {
        var rendering = new HealthRenderingState(); HealthApplicationOwner? owner = null;
        try
        {
            var observation = VerificationStaOperation.Run<HealthApplicationOwner>(
                () => owner = new HealthApplicationOwner(cleanupTimeout, lifecycleStage),
                (resource, token) =>
                {
                    resource.Initialize(); lifecycleStage?.Invoke("health-application-initialized", token); token.ThrowIfCancellationRequested();
                    var previous = SynchronizationContext.Current;
                    // Original readiness helpers synchronously wait for model
                    // callbacks. Preserve their null-context execution contract;
                    // restore the owner Dispatcher context before releasing App.
                    SynchronizationContext.SetSynchronizationContext(null);
                    try { ExecuteHealthRenderingBody(root, stageCompleted, token, rendering); }
                    finally { SynchronizationContext.SetSynchronizationContext(previous); }
                    token.ThrowIfCancellationRequested();
                    return Task.CompletedTask;
                },
                resource => resource.Release(), cancellationToken, workTimeout, cleanupTimeout);
            return new(rendering.Result, observation, owner!.Observe());
        }
        catch (VerificationStaIncompleteException exception)
        { throw new HealthRenderingIncompleteException(exception, () => owner?.Observe()); }
        catch (Exception exception)
        {
            exception.Data["HealthRenderingResult"] = rendering.Result;
            exception.Data["HealthApplicationObservation"] = owner?.Observe();
            throw;
        }
    }


    private static void ExecuteHealthRenderingBody(string root, Action<string, bool>? stageCompleted,
        CancellationToken token, HealthRenderingState state)
    {
        var passed = false;
        var detail = "STA rendering did not complete.";
        var rectangleInput = (Passed: false, Detail: "STA binding verification did not complete.");
        try
        {
                token.ThrowIfCancellationRequested();
                rectangleInput = VerifyRectangleTextInputBinding(root);
                token.ThrowIfCancellationRequested();

                var sourcePath = Path.Combine(root, "recipe-health-render.C3D");
                C3DHeightFieldSnapshot.CreateForVerification(
                    "source.recipe-health-render",
                    4,
                    4,
                    [10, 11, 12, 13, 11, 12, 13, 14, 17, 18, 19, 20, 18, 19, 20, 21]).SaveC3D(sourcePath);
                using var workbench = new ToolWorkbenchViewModel(Path.Combine(root, "recipe-health-render-recent.json"));
                workbench.SetC3DSource(sourcePath);
                var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
                var reference = new ToolRecipeSelection(
                    "selection.recipe-health-render.reference",
                    "Reference surface ROI",
                    ToolRecipeSelectionKinds.GridRectangle,
                    workbench.Source.Id,
                    workbench.Source.FrameId,
                    binding,
                    new ToolRecipeGridRectangle(0, 0, 2, 4),
                    null,
                    null);
                var measurement = new ToolRecipeSelection(
                    "selection.recipe-health-render.measurement",
                    "Measurement ROI",
                    ToolRecipeSelectionKinds.GridRectangle,
                    workbench.Source.Id,
                    workbench.Source.FrameId,
                    binding,
                    new ToolRecipeGridRectangle(2, 0, 2, 4),
                    null,
                    null);
                workbench.Selections.Add(reference);
                workbench.Selections.Add(measurement);
                var thickness = Add(workbench, "Thickness", reference.Id);
                workbench.SelectedCompatibleSelection = measurement;
                workbench.ReusePlaneFlatnessMeasurementRoiCommand.Execute(null);
                thickness.Parameters.Single(parameter => parameter.Name == "MinimumValidSampleCount").Value = "9";
                token.ThrowIfCancellationRequested();
                var previewed = workbench.PreviewSelectedMeasurementAsync().GetAwaiter().GetResult();
                token.ThrowIfCancellationRequested();
                _ = Add(workbench, "Warpage", measurement.Id);
                var navigationIdentity = string.Join(
                    "|",
                    workbench.PipelineSteps.SelectMany(step =>
                        new[] { step.Id }.Concat(step.InputEntityIds).Concat(
                            step.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}"))));
                var navigationActionCount = workbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                var navigationDirty = workbench.IsDirty;
                var canNavigate = workbench.PreviousRecipeHealthIssueCommand.CanExecute(null);
                workbench.PreviousRecipeHealthIssueCommand.Execute(null);
                var navigationPassed = canNavigate
                    && ReferenceEquals(workbench.SelectedPipelineStep, thickness)
                    && navigationIdentity == string.Join(
                        "|",
                        workbench.PipelineSteps.SelectMany(step =>
                            new[] { step.Id }.Concat(step.InputEntityIds).Concat(
                                step.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}"))))
                    && navigationActionCount == workbench.RunLog.Count(item =>
                        item.Category is "Preview" or "Publish" or "Run")
                    && navigationDirty == workbench.IsDirty;
                var health = workbench.RecipeHealthItems.Single(item => ReferenceEquals(item.Step, thickness));
                var expectedDetail = health.Detail;
                var expectedCounts = workbench.RecipeHealthCountsSecondary;
                var view = new RecipeChainView { DataContext = workbench };
                var renderedWidths = new List<string>();
                foreach (var width in new[] { 280d, 420d })
                {
                    view.Measure(new Size(width, 900));
                    view.Arrange(new Rect(0, 0, width, Math.Max(900, view.DesiredSize.Height)));
                    view.UpdateLayout();

                    var textBlocks = FindVisualChildren<TextBlock>(view).ToArray();
                    var detailBlock = textBlocks.SingleOrDefault(block => block.Text == expectedDetail);
                    var countsBlock = textBlocks.SingleOrDefault(block => block.Text == expectedCounts);
                    var widthPassed = detailBlock is
                    {
                        Visibility: Visibility.Visible,
                        TextWrapping: TextWrapping.Wrap,
                        ActualHeight: > 0
                    }
                    && detailBlock.ActualWidth <= width
                    && detailBlock.ActualHeight
                        + detailBlock.Margin.Top
                        + detailBlock.Margin.Bottom
                        + 0.5 >= detailBlock.DesiredSize.Height
                    && countsBlock is
                    {
                        Visibility: Visibility.Visible,
                        TextWrapping: TextWrapping.Wrap,
                        ActualHeight: > 0
                    };
                    renderedWidths.Add(
                        $"{width:0}px={(widthPassed ? "pass" : "fail")}:detail={detailBlock?.ActualWidth:0.0}x{detailBlock?.ActualHeight:0.0}/{detailBlock?.DesiredSize.Height:0.0},wrap={detailBlock?.TextWrapping},visible={detailBlock?.Visibility};counts={countsBlock?.ActualWidth:0.0}x{countsBlock?.ActualHeight:0.0},wrap={countsBlock?.TextWrapping},visible={countsBlock?.Visibility}");
                    passed = renderedWidths.Count == 1 ? widthPassed : passed && widthPassed;
                    stageCompleted?.Invoke("health-width-checked", passed);
                    token.ThrowIfCancellationRequested();
                }

                passed = !previewed
                    && health.Category == ToolWorkbenchRecipeHealthCategory.ExecutionBlocked
                    && navigationPassed
                    && passed;
                detail = $"preview={previewed};category={health.Category};navigation={navigationPassed};{string.Join(";", renderedWidths)}";
            token.ThrowIfCancellationRequested();
        }
        catch (Exception exception) { passed = false; detail = exception.ToString(); throw; }
        finally { state.Result = new(passed, detail, rectangleInput.Passed, rectangleInput.Detail); }
    }

    private static IEnumerable<T> FindVisualChildren<T>(DependencyObject root)
        where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match)
            {
                yield return match;
            }

            foreach (var descendant in FindVisualChildren<T>(child))
            {
                yield return descendant;
            }
        }
    }
}
