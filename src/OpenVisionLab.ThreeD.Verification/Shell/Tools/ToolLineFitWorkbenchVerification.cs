using System.IO;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Tools;

namespace OpenVisionLab.ThreeD.Verification.Shell.Tools;

internal static class ToolLineFitWorkbenchVerification
{
    public static bool Verify(string reportPath, out string summary) =>
        Verify(reportPath, out summary, inspectInputPicker: null);

    public static bool Verify(
        string reportPath,
        out string summary,
        Action<ToolWorkbenchViewModel, ToolWorkbenchPipelineStepItem, string, string, Action<string, bool, string>>? inspectInputPicker)
    {
        var lines = new List<string> { "OpenVisionLab 3D Line Fit Workbench verification" };
        var passed = 0;
        var total = 0;
        var root = Path.Combine(Path.GetTempPath(), "OpenVisionLab.ThreeD", "LineFitWorkbench", Guid.NewGuid().ToString("N"));
        ToolWorkbenchViewModel? workbench = null;
        void Check(string name, bool condition, string detail)
        {
            total++;
            if (condition) passed++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
        }

        try
        {
            Directory.CreateDirectory(root);
            var source = C3DHeightFieldSnapshot.CreateForVerification("source.synthetic", 4, 4, [1, 1, 10, 10, 1, 1, 10, 10, 1, 1, 10, 10, 1, 1, 10, 10]);
            var sourcePath = Path.Combine(root, "source.c3d");
            source.SaveC3D(sourcePath);
            var selection = new ToolRecipeSelection("selection.edge.01", "Synthetic edge band", ToolRecipeSelectionKinds.GridRectangle, source.EntityId, source.FrameId, new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, source.Width, source.Height), new ToolRecipeGridRectangle(0, 0, 4, 4), null, null);
            var document = new ToolRecipeDocument(
                ToolRecipeDocument.CurrentSchemaVersion,
                "Line Fit Workbench",
                new ToolRecipeSource(source.EntityId, "Synthetic", "C3D", source.Unit, source.FrameId, sourcePath, source.ByteLength, source.ContentSha256, source.Width, source.Height),
                [],
                [
                    new ToolRecipeStep("step.filter.01", "filter", "Filter", 1, [source.EntityId], "derived.filtered.01", [new("Method", "Median"), new("KernelSize", "3"), new("MissingValuePolicy", "PreserveMask"), new("BoundaryPolicy", "AvailableNeighbors")]),
                    new ToolRecipeStep("step.edge.01", "height-difference-edge", "Height Difference Edge", 1, ["derived.filtered.01", selection.Id], "derived.edgepoints.01", [new("ComparisonAxis", "AcrossColumns"), new("Polarity", "Rising"), new("MinimumDelta", "5"), new("CandidatePolicy", "StrongestPerScanline"), new("PointPolicy", "PairMidpoint"), new("MissingValuePolicy", "SkipPair"), new("BoundaryPolicy", "WithinSelection")]),
                    new ToolRecipeStep("step.line.01", "three-d-line-fit", "3D Line Fit", 1, ["derived.edgepoints.01"], "derived.line.01", [new("FitMethod", "DeterministicConsensusOrthogonalTls"), new("MaximumOrthogonalResidual", "0.01"), new("MinimumInlierCount", "3"), new("MinimumInlierRatio", "0.75"), new("MinimumInlierScanlineSpan", "2"), new("HypothesisPolicy", "Sha256PairSchedule"), new("MaximumHypotheses", "256"), new("RefinementPolicy", "OrthogonalTlsUntilStable10"), new("DirectionPolicy", "PositiveScanlineAxis"), new("EndpointPolicy", "InlierProjectionExtents")])
                ],
                [selection]);
            var firstLine = document.Steps.Single(step => step.Id == "step.line.01");
            var firstFilter = document.Steps.Single(step => step.Id == "step.filter.01");
            document = document with { Steps = [.. document.Steps,
                firstLine with { Id = "step.line.02", ToolName = "Second Line Fit", OutputEntityId = "derived.line.02" },
                firstFilter with { Id = "step.filter.02", ToolName = "Independent Filter", OutputEntityId = "derived.filtered.02" }] };
            var recipePath = Path.Combine(root, "line-fit.ov3d-teach.json");
            ToolRecipeDocumentStore.Save(recipePath, document);
            workbench = new ToolWorkbenchViewModel();
            Check("open typed recipe", workbench.TryOpenTeachingRecipe(recipePath, out var open), open);
            workbench.SelectPipelineStep("step.line.01");
            Check("line fit refuses absent upstream", !workbench.PreviewSelectedStepCommand.CanExecute(null), workbench.LineFitUpstreamSummary);
            workbench.SelectPipelineStep("step.filter.01");
            Check("explicit Filter Preview", workbench.PreviewSelectedFilterAsync().GetAwaiter().GetResult(), workbench.FilterExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            Check("explicit Filter Publish", workbench.IsFilterPreviewPublished, workbench.FilterExecutionSummary);
            workbench.SelectPipelineStep("step.edge.01");
            Check("explicit Edge Preview", workbench.PreviewSelectedHeightDifferenceEdgeAsync().GetAwaiter().GetResult(), workbench.HeightDifferenceEdgeExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            var publishedEdge = workbench.CurrentHeightDifferenceEdgeOutput;
            Check("explicit Edge Publish", workbench.IsEdgePreviewPublished && publishedEdge is not null, workbench.HeightDifferenceEdgeExecutionSummary);

            C3DLineFeature? preview = null;
            C3DLineFeature? published = null;
            workbench.LineFitDisplayRequested += (_, args) =>
            {
                if (args.IsPublished) published = args.Output;
                else preview = args.Output;
            };
            workbench.SelectPipelineStep("step.line.01");
            Check("line fit becomes ready only from published edge", workbench.PreviewSelectedStepCommand.CanExecute(null), workbench.LineFitUpstreamSummary);
            var linePreview = workbench.PreviewSelectedLineFitAsync().GetAwaiter().GetResult();
            Check("explicit Line Fit Preview", linePreview && preview?.Diagnostics.InlierCount == 4 && workbench.LineFitResidualPlotPoints.Count == 4, workbench.LineFitExecutionSummary);
            var headless = ToolRecipeLineFitExecution.Execute(document, "step.line.01", publishedEdge!);
            Check("Workbench and headless share exact output hash", preview?.ContentSha256 == headless.Output?.ContentSha256, $"workbench={preview?.ContentSha256};headless={headless.Output?.ContentSha256}");
            Check("Line Fit does not rerun Edge", ReferenceEquals(publishedEdge, workbench.CurrentHeightDifferenceEdgeOutput), $"edge={publishedEdge?.ContentSha256}");
            workbench.SelectPipelineStep("step.line.02");
            Check("unexecuted Line Fit cannot publish another Line Fit preview", !workbench.PublishSelectedStepCommand.CanExecute(null), workbench.SelectedPipelineStep!.State);
            workbench.SelectPipelineStep("step.line.01");
            workbench.PublishSelectedStepCommand.Execute(null);
            Check("Publish reuses exact Preview", workbench.IsLineFitPreviewPublished && ReferenceEquals(preview, published), $"preview={preview?.ContentSha256};published={published?.ContentSha256}");
            var firstPublishedLine = published;
            workbench.SelectedPipelineStep!.ToolName = "Renamed Line Fit";
            Check("Line Fit display name preserves result and diagnostics", workbench.IsLineFitPreviewPublished
                && workbench.LineFitResidualPlotPoints.Count == 4
                && workbench.TryGetPublishedLineFitOutput("derived.line.01", out var namedLine)
                && ReferenceEquals(namedLine, firstPublishedLine), workbench.LineFitExecutionSummary);
            workbench.SelectPipelineStep("step.filter.02");
            workbench.SetFilterKernel5Command.Execute(null);
            Check("independent Filter edit preserves downstream Line Fit", workbench.TryGetPublishedLineFitOutput("derived.line.01", out var independentLine)
                && ReferenceEquals(independentLine, firstPublishedLine), workbench.LineFitExecutionSummary);
            workbench.SelectPipelineStep("step.line.02");
            Check("second Line Fit explicit Preview", workbench.PreviewSelectedLineFitAsync().GetAwaiter().GetResult(), workbench.LineFitExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            workbench.SelectedPipelineStep!.Parameters.Single(parameter => parameter.Name == "MaximumOrthogonalResidual").Value = "0.02";
            Check("Line Fit edit invalidates only affected published output", !workbench.TryGetPublishedLineFitOutput("derived.line.02", out _)
                && workbench.TryGetPublishedLineFitOutput("derived.line.01", out var retainedLine)
                && ReferenceEquals(retainedLine, firstPublishedLine), workbench.LineFitExecutionSummary);
            Check("second Line Fit explicit recovery", workbench.PreviewSelectedLineFitAsync().GetAwaiter().GetResult(), workbench.LineFitExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            Check("published recovery preserves first output", workbench.TryGetPublishedLineFitOutput("derived.line.01", out var recoveredFirstLine)
                && ReferenceEquals(recoveredFirstLine, firstPublishedLine)
                && workbench.TryGetPublishedLineFitOutput("derived.line.02", out _), workbench.LineFitExecutionSummary);
            Check("remove current Line Fit preserves independent output", workbench.ConfirmSelectedStepRemoval("step.line.02")
                && workbench.TryGetPublishedLineFitOutput("derived.line.01", out var afterRemoval)
                && ReferenceEquals(afterRemoval, firstPublishedLine)
                && !workbench.TryGetPublishedLineFitOutput("derived.line.02", out _), "isolated generated recipe only");
            Check("restore Line Fit settings keeps output unexecuted", workbench.TryRestoreLastRemovedStep(out var restoredLine)
                && !workbench.TryGetPublishedLineFitOutput("derived.line.02", out _), restoredLine);
            Check("restored Line Fit explicit recovery", workbench.PreviewSelectedLineFitAsync().GetAwaiter().GetResult(), workbench.LineFitExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            workbench.SelectPipelineStep("step.line.01");
            Check("first Line Fit explicit reselect recovery", workbench.PreviewSelectedLineFitAsync().GetAwaiter().GetResult(), workbench.LineFitExecutionSummary);
            workbench.PublishSelectedStepCommand.Execute(null);
            workbench.SelectLineFitDiagnostic(2);
            Check("diagnostic selection is presentation only", workbench.SelectedLineFitDiagnostic?.InputPointIndex == 2 && ReferenceEquals(preview, workbench.CurrentLineFitOutput), workbench.LineFitSelectedDiagnosticSummary);
            var oldHash = preview?.ContentSha256;
            workbench.SelectedPipelineStep!.Parameters.Single(parameter => parameter.Name == "MaximumOrthogonalResidual").Value = "0.02";
            Check("parameter change marks Line Fit stale without rerun", workbench.IsLineFitPreviewStale && !workbench.IsLineFitPreviewPublished && workbench.LineFitResidualPlotPoints.Count == 0 && oldHash == preview?.ContentSha256, $"hash={oldHash};state={workbench.SelectedPipelineStep.State}");
            Check("second Line Fit remains current after first Line Fit edit", workbench.TryGetPublishedLineFitOutput("derived.line.02", out _)
                && workbench.TryGetPublishedHeightDifferenceEdgeOutput("derived.edgepoints.01", out _), "second line and Edge are current before upstream edit");
            workbench.SelectPipelineStep("step.filter.01");
            workbench.SetFilterKernel5Command.Execute(null);
            Check("changed upstream rejects both Line Fit outputs", !workbench.TryGetPublishedLineFitOutput("derived.line.01", out _)
                && !workbench.TryGetPublishedLineFitOutput("derived.line.02", out _)
                && !workbench.TryGetPublishedHeightDifferenceEdgeOutput("derived.edgepoints.01", out _), workbench.LineFitExecutionSummary);
            Check("whole recipe Run remains blocked", !workbench.RunTeachingRecipeCommand.CanExecute(null), "No partial Filter + Edge + Line Fit recipe success is reported.");

            VerifyInputRepair(workbench, document, Path.GetDirectoryName(Path.GetFullPath(reportPath))!, Check, inspectInputPicker);
            workbench.Dispose();
            Check(
                "Line Fit disposal clears output, diagnostics, residual plot, and published registry",
                workbench.CurrentLineFitOutput is null
                    && workbench.SelectedLineFitDiagnostic is null
                    && workbench.LineFitPointDiagnostics.Count == 0
                    && workbench.LineFitResidualPlotPoints.Count == 0
                    && !workbench.TryGetPublishedLineFitOutput("derived.line.01", out _)
                    && !workbench.IsLineFitPreviewRunning,
                "disposed Line Fit owner is empty and fail-closed");
            var previewAfterDispose = workbench.PreviewSelectedLineFitAsync()
                .GetAwaiter()
                .GetResult();
            workbench.Dispose();
            Check(
                "repeated Workbench disposal rejects new Line Fit execution",
                !previewAfterDispose
                    && !workbench.PreviewSelectedStepCommand.CanExecute(null),
                "second Dispose is safe; Preview and command CanExecute remain false");
        }
        catch (Exception exception)
        {
            total++;
            lines.Add($"FAIL | unexpected exception | {exception}");
        }
        finally
        {
            workbench?.Dispose();
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }

        summary = $"3D Line Fit Workbench verification: {(passed == total ? "PASS" : "FAIL")} ({passed}/{total})";
        lines.Insert(1, summary);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        File.WriteAllLines(reportPath, lines);
        return passed == total;
    }

    private static void VerifyInputRepair(
        ToolWorkbenchViewModel workbench, ToolRecipeDocument document, string reportDirectory, Action<string, bool, string> check,
        Action<ToolWorkbenchViewModel, ToolWorkbenchPipelineStepItem, string, string, Action<string, bool, string>>? inspectInputPicker)
    {
        workbench.SelectedTool = workbench.Tools.Single(tool => tool.Id == "plane-flatness");
        check("W06 a raw map alone cannot propose the transformed input contract",
            !workbench.IsSelectedToolProposedRouteCompatible
            && workbench.SelectedToolProposedRouteDetail.Contains("TransformedHeightField", StringComparison.Ordinal),
            workbench.SelectedToolProposedRouteDetail);

        var edgeId = document.Steps[1].OutputEntityId;
        var lineId = document.Steps[2].Id;
        var lineOutputId = document.Steps[2].OutputEntityId;
        const string independentId = "derived.filtered.02";
        workbench.SelectPipelineStep("step.filter.02");
        var independentPublished = Publish(workbench.PreviewSelectedFilterAsync);
        var independent = workbench.ArtifactRegistry.Single(artifact => artifact.Id == independentId);
        workbench.SelectPipelineStep("step.filter.01");
        workbench.SetFilterKernel3Command.Execute(null);
        var upstreamPublished = Publish(workbench.PreviewSelectedFilterAsync);
        workbench.SelectPipelineStep("step.edge.01");
        var edgePublished = Publish(workbench.PreviewSelectedHeightDifferenceEdgeAsync);
        workbench.SelectPipelineStep(lineId);
        var line = workbench.SelectedPipelineStep!;
        var activeLinePublished = Publish(workbench.PreviewSelectedLineFitAsync);
        var activeInput = workbench.SelectedToolWorkspace.Inputs.Single();
        check("W06 a connected port publishes its required type and actual frame",
            independentPublished && upstreamPublished && edgePublished && activeLinePublished
            && activeInput.RequiredContract.Contains("EdgePointSet", StringComparison.Ordinal)
            && activeInput.EntityId == edgeId && activeInput.FrameId == document.Source.FrameId
            && workbench.TryGetPublishedLineFitOutput(lineOutputId, out _),
            $"required={activeInput.RequiredContract};frame={activeInput.FrameId};edge={activeInput.EntityId}");

        var originalRoute = line.InputEntityIds.ToArray();
        workbench.BeginFlowConnectionCommand.Execute(edgeId);
        var invalidSlot = new ToolWorkbenchFlowInputItem(line, line.FlowInputs.Count, "EdgePointSet", "");
        var invalidSlotRejected = !workbench.ConnectFlowOutputCommand.CanExecute(invalidSlot);
        workbench.ConnectFlowOutputCommand.Execute(invalidSlot);
        workbench.CancelFlowConnectionCommand.Execute(null);
        workbench.BeginFlowConnectionCommand.Execute(workbench.Source.Id);
        workbench.ConnectFlowOutputCommand.Execute(line.FlowInputs[0]);
        var incompatibleRejected = workbench.HasPendingFlowConnection
            && workbench.FlowConnectionMessage == workbench.Localization.FlowConnectionRejected;
        workbench.CancelFlowConnectionCommand.Execute(null);
        check("W06 the wrong port index and an incompatible raw input leave the live route unchanged",
            invalidSlotRejected && incompatibleRejected && line.InputEntityIds.SequenceEqual(originalRoute)
            && workbench.TryGetPublishedLineFitOutput(lineOutputId, out _),
            $"invalidIndex={invalidSlotRejected};rawRejected={incompatibleRejected};route={line.InputEntityIdsText}");

        var changed = document.Steps.ToArray();
        changed[1] = changed[1] with { InputEntityIds = [lineOutputId, document.Selections!.Single().Id] };
        var cycle = document with { Steps = changed };
        var cycleRejected = !ToolRecipeOrderedGraphExecution.CanExecute(cycle, out var cycleReason);
        var wrongFrame = document with { Selections = [document.Selections!.Single() with { FrameId = "frame.other" }] };
        var frameRejected = !ToolRecipeOrderedGraphExecution.CanExecute(wrongFrame, out var frameReason);
        check("W06 a genuine dependency cycle and the wrong ROI frame fail runtime admission",
            cycle.DependsOnEntity(changed[1].Id, lineOutputId) && cycle.DependsOnEntity(lineId, edgeId)
            && cycleRejected && cycleReason.Contains(lineOutputId, StringComparison.Ordinal)
            && frameRejected && frameReason.Contains("frame.other", StringComparison.Ordinal)
            && frameReason.Contains(document.Source.FrameId, StringComparison.Ordinal),
            $"cycle={cycleReason};frame={frameReason}");

        workbench.SelectPipelineStep("step.edge.01");
        var removed = workbench.ConfirmSelectedStepRemoval("step.edge.01");
        var removedIssue = workbench.FlowPortDiagnostics.SingleOrDefault(item => item.Step.Id == lineId && item.Port == "Input");
        if (removedIssue is not null) workbench.FocusFlowProblemStepCommand.Execute(removedIssue);
        var knownIndependent = workbench.ArtifactRegistry.Single(artifact => artifact.Id == independentId);
        check("W06 deleting an upstream step invalidates its dependent line without disturbing independent published output",
            removed && removedIssue is { Kind: "Unresolved" } && removedIssue.Detail.Contains(edgeId, StringComparison.Ordinal)
            && ReferenceEquals(workbench.SelectedPipelineStep, line) && !workbench.TryGetPublishedLineFitOutput(lineOutputId, out _)
            && knownIndependent.State == "Published" && knownIndependent.ContentSha256 == independent.ContentSha256
            && workbench.IsSelectedToolInputSectionExpanded && workbench.IsAdvancedInputRouteEditingExpanded,
            $"issue={removedIssue?.Detail};independent={knownIndependent.State}/{knownIndependent.ContentSha256}");

        var restored = workbench.TryRestoreLastRemovedStep(out var restoredMessage);
        var restoredEdgePublished = Publish(workbench.PreviewSelectedHeightDifferenceEdgeAsync);
        workbench.SelectPipelineStep(lineId);
        line.InputEntityIdsText = "";
        var emptyIssue = workbench.SelectedStepFlowProblem;
        var emptyPort = workbench.SelectedToolWorkspace.Inputs.Single();
        var available = emptyPort.Choices.FirstOrDefault(choice => choice.EntityId == edgeId);
        var compatible = available is { IsAvailable: true } && workbench.ChooseWorkspaceInputCommand.CanExecute(available);
        check("W06 an unconnected Line Fit port exposes its compatible published EdgePointSet",
            restored && restoredEdgePublished && emptyIssue is { Kind: "Unresolved" }
            && emptyPort.RequiredContract.Contains("EdgePointSet", StringComparison.Ordinal)
            && compatible && emptyPort.Choices.All(choice => choice.EntityId != workbench.Source.Id),
            $"restored={restoredMessage};required={emptyPort.RequiredContract};candidates={string.Join(',', emptyPort.Choices.Select(choice => choice.EntityId))};compatible={compatible}");
        var runCount = workbench.RunLog.Count(entry => entry.Category is "Preview" or "Publish" or "Run");
        if (compatible)
        {
            workbench.ChooseWorkspaceInputCommand.Execute(available);
        }
        else
        {
            workbench.BeginFlowConnectionCommand.Execute(edgeId);
            workbench.ConnectFlowOutputCommand.Execute(line.FlowInputs[0]);
        }
        var repairedWithoutExecution = line.InputEntityIds.SequenceEqual([edgeId])
            && !workbench.HasSelectedStepFlowProblem && !workbench.TryGetPublishedLineFitOutput(lineOutputId, out _)
            && workbench.RunLog.Count(entry => entry.Category is "Preview" or "Publish" or "Run") == runCount;
        var rerun = Publish(workbench.PreviewSelectedLineFitAsync);
        check("W06 explicit reconnection restores readiness and only explicit rerun republishes the line",
            repairedWithoutExecution && rerun && workbench.TryGetPublishedLineFitOutput(lineOutputId, out _)
            && workbench.ArtifactRegistry.Single(artifact => artifact.Id == independentId).ContentSha256 == independent.ContentSha256,
            $"route={line.InputEntityIdsText};repairedWithoutExecution={repairedWithoutExecution};rerun={rerun}");
        inspectInputPicker?.Invoke(workbench, line, edgeId, reportDirectory, check);

        bool Publish(Func<Task<bool>> preview)
        {
            if (!preview().GetAwaiter().GetResult() || !workbench.PublishSelectedStepCommand.CanExecute(null)) return false;
            workbench.PublishSelectedStepCommand.Execute(null);
            return true;
        }
    }
}
