using System.ComponentModel;
using System.IO;
using System.Windows.Threading;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

/// <summary>
/// Exercises Tool Recipe teaching from source selection through ordered
/// routing, JSON persistence, reopen, and invalid-route rejection. Execution
/// remains covered separately by the Filter adapter verification.
/// </summary>
internal static class ToolRecipeTeachingVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);

        var lines = new List<string>
        {
            "OpenVisionLab 3D Tool Recipe teaching verification",
            $"Generated: {DateTimeOffset.Now:O}"
        };
        var passed = 0;
        var total = 0;
        var fixtureRoot = Path.Combine(
            Path.GetTempPath(),
            "OpenVisionLab.ThreeD",
            "ToolRecipeTeachingVerification",
            Guid.NewGuid().ToString("N"));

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
            Directory.CreateDirectory(fixtureRoot);
            var sourcePath = Path.Combine(fixtureRoot, "teaching-source.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.fixture",
                2,
                2,
                [1.0, 2.0, 3.0, 4.0]).SaveC3D(sourcePath);
            var recipePath = Path.Combine(fixtureRoot, "fixture.ov3d-teach.json");
            var emptyRecipePath = Path.Combine(fixtureRoot, "empty.ov3d-recipe.json");

            var routeWorkbench = new ToolWorkbenchViewModel(Path.Combine(fixtureRoot, "recent-route.json"));
            routeWorkbench.SetC3DSource(sourcePath, markDirty: false);
            routeWorkbench.SelectedTool = routeWorkbench.Tools.Single(tool => tool.Id == "thickness");
            var toolSearchLanguage = OpenVisionLanguageService.CurrentLanguage;
            var toolSearchActionLogCount = routeWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                routeWorkbench.ToolSearchText = " 두께 ";
                var koreanThickness = routeWorkbench.FilteredTools.SingleOrDefault(tool => tool.Id == "thickness");
                routeWorkbench.ToolSearchText = "휨";
                var koreanWarpage = routeWorkbench.FilteredTools.SingleOrDefault(tool => tool.Id == "warpage");
                routeWorkbench.ToolSearchText = "뒤틀림";
                var koreanWarpageAlias = routeWorkbench.FilteredTools.SingleOrDefault(tool => tool.Id == "warpage");
                routeWorkbench.ToolSearchText = "높이";
                var koreanHeightTool = routeWorkbench.FilteredTools.Any(tool => tool.Id == "height-difference-edge");
                routeWorkbench.ToolSearchText = "영역";
                var koreanRegionTool = routeWorkbench.FilteredTools.Any(tool => tool.Id == "connected-region");
                Check(
                    "Korean tool names and aliases resolve the intended catalog identities",
                    koreanThickness?.DisplayName == "두께"
                    && koreanWarpage?.DisplayName == "휨"
                    && koreanWarpageAlias is not null
                    && koreanHeightTool
                    && koreanRegionTool
                    && routeWorkbench.RunLog.Count(item =>
                        item.Category is "Preview" or "Publish" or "Run") == toolSearchActionLogCount,
                    $"thickness={koreanThickness?.Id}/{koreanThickness?.DisplayName};"
                    + $"warpage={koreanWarpage?.Id}/{koreanWarpage?.DisplayName};"
                    + $"alias={koreanWarpageAlias?.Id};height={koreanHeightTool};region={koreanRegionTool}");

                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                routeWorkbench.ToolSearchText = "Thickness";
                var englishThickness = routeWorkbench.FilteredTools.SingleOrDefault(tool => tool.Id == "thickness");
                routeWorkbench.ToolSearchText = "Warpage";
                var englishWarpage = routeWorkbench.FilteredTools.SingleOrDefault(tool => tool.Id == "warpage");
                Check(
                    "English names resolve the same tool objects after a locale change",
                    englishThickness is not null
                    && englishWarpage is not null
                    && ReferenceEquals(koreanThickness, englishThickness)
                    && ReferenceEquals(koreanWarpage, englishWarpage)
                    && englishThickness.DisplayName == "Thickness"
                    && englishWarpage.DisplayName == "Warpage",
                    $"thickness={englishThickness?.Id}/{englishThickness?.DisplayName};"
                    + $"warpage={englishWarpage?.Id}/{englishWarpage?.DisplayName};"
                    + $"same={ReferenceEquals(koreanThickness, englishThickness)}/{ReferenceEquals(koreanWarpage, englishWarpage)}");

                routeWorkbench.ToolSearchText = "  THICKNESS  ";
                Check(
                    "tool search trims whitespace and remains case-insensitive",
                    routeWorkbench.FilteredTools.Count == 1
                    && routeWorkbench.FilteredTools[0].Id == "thickness",
                    $"search='{routeWorkbench.ToolSearchText}';matches={routeWorkbench.FilteredTools.Count}");

                routeWorkbench.ToolSearchText = "not-a-real-tool";
                var toolSearchActionLogAfter = routeWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                Check(
                    "tool search reports no result without changing recipe or execution state",
                    routeWorkbench.FilteredTools.Count == 0
                    && routeWorkbench.PipelineSteps.Count == 0
                    && toolSearchActionLogAfter == toolSearchActionLogCount,
                    $"matches={routeWorkbench.FilteredTools.Count};steps={routeWorkbench.PipelineSteps.Count};"
                    + $"actions={toolSearchActionLogAfter}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(toolSearchLanguage, save: false);
            }

            routeWorkbench.ToolSearchText = "Thickness";
            routeWorkbench.SelectedTool = routeWorkbench.Tools.Single(tool => tool.Id == "thickness");
            var selectedStepSetupRequestCount = 0;
            routeWorkbench.SelectedStepSetupRequested += (_, _) => selectedStepSetupRequestCount++;
            Check(
                "proposed Add route exposes actual input and output types before insertion",
                routeWorkbench.IsSelectedToolProposedRouteCompatible
                && routeWorkbench.SelectedToolProposedRouteDetail.Contains(
                    "source.c3d.height-map [SourceC3D / RawHeightField]",
                    StringComparison.Ordinal)
                && routeWorkbench.SelectedToolProposedRouteDetail.Contains(
                    "MeasurementResult",
                    StringComparison.Ordinal),
                routeWorkbench.SelectedToolProposedRouteDetail);
            var routeActionLogCount = routeWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            var routeThickness = AddTool(routeWorkbench, "Thickness");
            Check(
                "localized Add stores the canonical tool identity and name",
                routeThickness.ToolId == "thickness"
                && routeThickness.ToolName == "Thickness",
                $"toolId={routeThickness.ToolId};toolName={routeThickness.ToolName}");
            Check(
                "successful Add clears the Tool Library search without execution",
                string.IsNullOrEmpty(routeWorkbench.ToolSearchText)
                && routeWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == routeActionLogCount,
                $"search='{routeWorkbench.ToolSearchText}'; actionLogs={routeActionLogCount}");
            Check(
                "Add requests the selected-step setup surface exactly once without execution",
                selectedStepSetupRequestCount == 1
                && ReferenceEquals(routeThickness, routeWorkbench.SelectedPipelineStep)
                && routeWorkbench.RunLog.All(item => item.Category is not ("Preview" or "Publish" or "Run")),
                $"requests={selectedStepSetupRequestCount}; selected={routeWorkbench.SelectedPipelineStep?.Id}");
            routeWorkbench.SelectedTool = routeWorkbench.Tools.Single(tool => tool.Id == "warpage");
            var routeWarpageProposal = routeWorkbench.SelectedToolProposedRouteDetail;
            var routeWarpage = AddTool(routeWorkbench, "Warpage");
            Check(
                "HeightField Add skips the last MeasurementResult and routes to the compatible source",
                routeWarpage.InputEntityIds.SequenceEqual([routeWorkbench.Source.Id])
                && routeWarpageProposal.Contains(routeWorkbench.Source.Id, StringComparison.Ordinal)
                && !routeWarpageProposal.Contains(routeThickness.OutputEntityId, StringComparison.Ordinal),
                $"proposal={routeWarpageProposal}; route={routeWarpage.InputSummary}");

            var projectionNotifications = new List<ToolWorkbenchPipelineStepItem?>();
            PropertyChangedEventHandler projectionChanged = (_, args) =>
            {
                if (args.PropertyName == nameof(ToolWorkbenchViewModel.ViewerInspectionInput))
                    projectionNotifications.Add(routeWorkbench.SelectedToolWorkspace.SelectedStep);
            };
            routeWorkbench.PropertyChanged += projectionChanged;
            routeWorkbench.SelectedPipelineStep = routeThickness;
            Check("step selection projects the final tool once before returning without execution",
                projectionNotifications.SequenceEqual([routeThickness])
                && ReferenceEquals(routeWorkbench.SelectedToolWorkspace.ParameterDraft, routeWorkbench.SelectedStepPropertyDraft)
                && routeWorkbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run") == routeActionLogCount,
                $"projections={projectionNotifications.Count};selected={routeWorkbench.SelectedToolWorkspace.SelectedStep?.Id}");
            PropertyChangedEventHandler failingSelection = (_, args) =>
            {
                if (args.PropertyName == nameof(ToolWorkbenchViewModel.SelectedPipelineStep))
                    throw new InvalidOperationException("Owned selection notification failure.");
            };
            var selectionNotificationFailed = false;
            routeWorkbench.PropertyChanged += failingSelection;
            try { routeWorkbench.SelectedPipelineStep = routeWarpage; }
            catch (InvalidOperationException exception) when (exception.Message == "Owned selection notification failure.") { selectionNotificationFailed = true; }
            finally { routeWorkbench.PropertyChanged -= failingSelection; }
            projectionNotifications.Clear();
            routeWorkbench.SelectedPipelineStep = routeThickness;
            Check("a failed selection notification releases projection deferral for the next valid selection",
                selectionNotificationFailed && projectionNotifications.SequenceEqual([routeThickness])
                && routeWorkbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run") == routeActionLogCount,
                $"projections={projectionNotifications.Count};selected={routeWorkbench.SelectedToolWorkspace.SelectedStep?.Id}");
            routeWorkbench.PropertyChanged -= projectionChanged;
            routeWorkbench.SelectedPipelineStep = routeWarpage;

            var routeAdmissionWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(fixtureRoot, "route-admission-recent.json"));
            try
            {
                routeAdmissionWorkbench.SetC3DSource(sourcePath, markDirty: false);
                var routeAdmissionQuality = WaitForSourceQuality(routeAdmissionWorkbench.SourceQuality);
                var surfaceMatchTool = routeAdmissionWorkbench.Tools.Single(tool =>
                    tool.Id == "surface-match");
                routeAdmissionWorkbench.SelectedTool = surfaceMatchTool;
                var surfaceMatchCanAdd = routeAdmissionWorkbench.AddSelectedToolCommand
                    .CanExecute(surfaceMatchTool);
                var surfaceMatchDetail = routeAdmissionWorkbench.SelectedToolProposedRouteDetail;
                routeAdmissionWorkbench.AddSelectedToolCommand.Execute(surfaceMatchTool);
                var surfaceMatchStep = routeAdmissionWorkbench.SelectedPipelineStep;
                var surfaceMatchRecipePath = Path.Combine(
                    fixtureRoot,
                    "surface-match-route-admission.ov3d-recipe.json");
                var surfaceMatchSaved = routeAdmissionWorkbench.TrySaveTeachingRecipe(
                    surfaceMatchRecipePath,
                    out var surfaceMatchSaveMessage);
                Check(
                    "Surface Match remains addable through its dedicated experiment route",
                    routeAdmissionQuality is not null
                    && surfaceMatchTool.RouteKind == ToolWorkbenchToolRouteKind.SpecialExperiment
                    && surfaceMatchCanAdd
                    && surfaceMatchStep?.ToolId == surfaceMatchTool.Id
                    && surfaceMatchStep.InputEntityIds.Count == 0
                    && surfaceMatchDetail == routeAdmissionWorkbench.Localization.SpecialExperimentToolRouteDetail
                    && surfaceMatchSaved,
                    $"quality={routeAdmissionQuality is not null};canAdd={surfaceMatchCanAdd};"
                    + $"route={surfaceMatchTool.RouteKind};step={surfaceMatchStep?.ToolId};"
                    + $"inputs={surfaceMatchStep?.InputEntityIds.Count};detail={surfaceMatchDetail};"
                    + $"saved={surfaceMatchSaved};save={surfaceMatchSaveMessage}");
                Check(
                    "Surface Match route is blocked from Ordered Run with a dedicated message",
                    !routeAdmissionWorkbench.RunTeachingRecipeCommand.CanExecute(null)
                    && routeAdmissionWorkbench.OrderedRunCapabilitySummary
                        == routeAdmissionWorkbench.Localization.SpecialExperimentToolRouteDetail,
                    routeAdmissionWorkbench.OrderedRunCapabilitySummary);

                var overlayControlReviewTool = routeAdmissionWorkbench.Tools.Single(tool =>
                    tool.Id == "overlay-control-review");
                routeAdmissionWorkbench.SelectedTool = overlayControlReviewTool;
                var overlayStepCount = routeAdmissionWorkbench.PipelineSteps.Count;
                var overlayActionLogCount = routeAdmissionWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                var overlayCanAdd = routeAdmissionWorkbench.AddSelectedToolCommand
                    .CanExecute(overlayControlReviewTool);
                var overlayDetail = routeAdmissionWorkbench.SelectedToolProposedRouteDetail;
                routeAdmissionWorkbench.AddSelectedToolCommand.Execute(overlayControlReviewTool);
                Check(
                    "Overlay / Control Review stays review-only and cannot be added to a new recipe",
                    overlayControlReviewTool.RouteKind == ToolWorkbenchToolRouteKind.ReviewOnly
                    && !overlayCanAdd
                    && !routeAdmissionWorkbench.IsSelectedToolProposedRouteCompatible
                    && overlayDetail == routeAdmissionWorkbench.Localization.ReviewOnlyToolRouteDetail
                    && routeAdmissionWorkbench.PipelineSteps.Count == overlayStepCount
                    && routeAdmissionWorkbench.RunLog.Count(item =>
                        item.Category is "Preview" or "Publish" or "Run") == overlayActionLogCount,
                    $"route={overlayControlReviewTool.RouteKind};canAdd={overlayCanAdd};"
                    + $"compatible={routeAdmissionWorkbench.IsSelectedToolProposedRouteCompatible};"
                    + $"detail={overlayDetail};steps={routeAdmissionWorkbench.PipelineSteps.Count};"
                    + $"actions={overlayActionLogCount}");

                var importedRecipePath = Path.Combine(
                    fixtureRoot,
                    "surface-match-with-imported-review.ov3d-recipe.json");
                var surfaceMatchDocument = ToolRecipeDocumentStore.Load(surfaceMatchRecipePath);
                ToolRecipeDocumentStore.Save(
                    importedRecipePath,
                    surfaceMatchDocument with
                    {
                        Steps =
                        [
                            ..surfaceMatchDocument.Steps,
                            new ToolRecipeStep(
                                "step.overlay-control-review.imported",
                                "overlay-control-review",
                                "Overlay / Control Review",
                                1,
                                [surfaceMatchDocument.Source.Id],
                                "derived.review-overlay.imported",
                                [
                                    new ToolRecipeParameter("Overlay", "Selected results"),
                                    new ToolRecipeParameter("Publish", "Explicit")
                                ])
                        ]
                    });
                var importedRouteWorkbench = new ToolWorkbenchViewModel(
                    Path.Combine(fixtureRoot, "imported-route-recent.json"));
                try
                {
                    var importedOpened = importedRouteWorkbench.TryOpenTeachingRecipe(
                        importedRecipePath,
                        out var importedOpenMessage);
                    var importedReview = importedRouteWorkbench.PipelineSteps.SingleOrDefault(step =>
                        step.ToolId == "overlay-control-review");
                    var importedReviewSelected = importedReview is not null
                        && importedRouteWorkbench.SelectPipelineStep(importedReview.Id);
                    Check(
                        "imported review-only step remains read-only and preserves its parameters",
                        importedOpened
                        && importedReviewSelected
                        && importedRouteWorkbench.SelectedStepAdapterStatus
                            == importedRouteWorkbench.Localization.StepAdapterPartiallySupported
                        && importedRouteWorkbench.SelectedStepPropertyDraft is null
                        && importedRouteWorkbench.UnsupportedStepCount == 1
                        && importedReview?.Parameters.Single(parameter => parameter.Name == "Overlay").Value
                            == "Selected results"
                        && importedRouteWorkbench.RunLog.All(item =>
                            item.Category is not ("Preview" or "Publish" or "Run")),
                        $"opened={importedOpened};selected={importedReviewSelected};"
                        + $"status={importedRouteWorkbench.SelectedStepAdapterStatus};"
                        + $"unsupported={importedRouteWorkbench.UnsupportedStepCount};"
                        + $"message={importedOpenMessage}");
                }
                finally
                {
                    importedRouteWorkbench.Dispose();
                }
            }
            finally
            {
                routeAdmissionWorkbench.Dispose();
            }

            var localizedSearchRecipePath = Path.Combine(fixtureRoot, "localized-search-route.ov3d-recipe.json");
            var localizedSearchSaved = routeWorkbench.TrySaveTeachingRecipe(
                localizedSearchRecipePath,
                out var localizedSearchSaveMessage);
            var localizedSearchReopened = new ToolWorkbenchViewModel(
                Path.Combine(fixtureRoot, "recent-localized-search-reopen.json"));
            try
            {
                var localizedSearchOpened = localizedSearchReopened.TryOpenTeachingRecipe(
                    localizedSearchRecipePath,
                    out var localizedSearchOpenMessage);
                var reopenedThickness = localizedSearchReopened.PipelineSteps.SingleOrDefault(
                    step => step.ToolId == "thickness");
                Check(
                    "localized Add save and reopen retain ToolId and canonical ToolName without execution",
                    localizedSearchSaved
                    && localizedSearchOpened
                    && reopenedThickness is not null
                    && reopenedThickness.ToolName == "Thickness"
                    && reopenedThickness.ToolId == "thickness"
                    && localizedSearchReopened.RunLog.All(item =>
                        item.Category is not ("Preview" or "Publish" or "Run")),
                    $"saved={localizedSearchSaved};opened={localizedSearchOpened};"
                    + $"step={reopenedThickness?.ToolId}/{reopenedThickness?.ToolName};"
                    + $"message={localizedSearchSaveMessage};open={localizedSearchOpenMessage}");
            }
            finally
            {
                localizedSearchReopened.Dispose();
            }

            var gridPolygonDomainWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(fixtureRoot, "recent-grid-polygon-domain-route.json"));
            try
            {
                gridPolygonDomainWorkbench.SetC3DSource(sourcePath, markDirty: false);
                var gridPolygonDomainTool = gridPolygonDomainWorkbench.Tools.Single(tool =>
                    tool.Id == "grid-polygon-domain");
                var gridPolygonDomainQuality = WaitForSourceQuality(
                    gridPolygonDomainWorkbench.SourceQuality);
                gridPolygonDomainWorkbench.SelectedTool = gridPolygonDomainTool;
                var gridPolygonDomainActionCount = gridPolygonDomainWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                var gridPolygonDomainCanAdd = gridPolygonDomainWorkbench.AddSelectedToolCommand
                    .CanExecute(gridPolygonDomainTool);
                var gridPolygonDomainProposal = gridPolygonDomainWorkbench.SelectedToolProposedRouteDetail;
                gridPolygonDomainWorkbench.AddSelectedToolCommand.Execute(gridPolygonDomainTool);
                var gridPolygonDomainStep = gridPolygonDomainWorkbench.SelectedPipelineStep;
                Check(
                    "Grid Polygon Domain can be added from a ready HeightField before polygon teaching",
                    gridPolygonDomainQuality is not null
                    && gridPolygonDomainCanAdd
                    && gridPolygonDomainStep?.ToolId == gridPolygonDomainTool.Id
                    && gridPolygonDomainStep.InputEntityIds.SequenceEqual(
                        [gridPolygonDomainWorkbench.Source.Id])
                    && gridPolygonDomainWorkbench.BeginTeachingSelectionCaptureCommand.CanExecute(null)
                    && gridPolygonDomainWorkbench.RunLog.Count(item =>
                        item.Category is "Preview" or "Publish" or "Run")
                        == gridPolygonDomainActionCount,
                    $"quality={gridPolygonDomainQuality is not null};canAdd={gridPolygonDomainCanAdd};"
                    + $"proposal={gridPolygonDomainProposal};step={gridPolygonDomainStep?.ToolId};"
                    + $"inputs={gridPolygonDomainStep?.InputSummary};captureCanBegin={gridPolygonDomainWorkbench.BeginTeachingSelectionCaptureCommand.CanExecute(null)}");
            }
            finally
            {
                gridPolygonDomainWorkbench.Dispose();
            }

            routeWorkbench.SelectedTool = routeWorkbench.Tools.Single(tool => tool.Id == "plane-flatness");
            routeWorkbench.ToolSearchText = "Plane Flatness";
            var rejectedAddStepCount = routeWorkbench.PipelineSteps.Count;
            var rejectedAddActionLogCount = routeWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            Check(
                "Add is unavailable when no TransformedHeightField route exists",
                !routeWorkbench.AddSelectedToolCommand.CanExecute(routeWorkbench.SelectedTool)
                && !routeWorkbench.IsSelectedToolProposedRouteCompatible
                && routeWorkbench.SelectedToolProposedRouteDetail.Contains(
                    "TransformedHeightField",
                    StringComparison.Ordinal),
                routeWorkbench.SelectedToolProposedRouteDetail);
            routeWorkbench.AddSelectedToolCommand.Execute(routeWorkbench.SelectedTool);
            Check(
                "rejected Add retains the visible search and changes no recipe or execution state",
                routeWorkbench.ToolSearchText == "Plane Flatness"
                && routeWorkbench.PipelineSteps.Count == rejectedAddStepCount
                && routeWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == rejectedAddActionLogCount,
                $"search='{routeWorkbench.ToolSearchText}'; steps={routeWorkbench.PipelineSteps.Count}; actionLogs={rejectedAddActionLogCount}");
            Check(
                "compatible Add does not invoke Preview, Publish, or Run",
                routeWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == routeActionLogCount,
                $"actionLogs={routeActionLogCount}");

            var inputSummaryLanguage = OpenVisionLanguageService.CurrentLanguage;
            var inputSummaryWorkbench = new ToolWorkbenchViewModel(
                Path.Combine(fixtureRoot, "recent-input-summary.json"));
            try
            {
                var emptyInputStep = new ToolWorkbenchPipelineStepItem(
                    "verification.empty-input",
                    inputSummaryWorkbench.Tools.Single(tool => tool.Id == "thickness"),
                    string.Empty,
                    "verification.empty-output");
                inputSummaryWorkbench.PipelineSteps.Add(emptyInputStep);
                var inputSummaryPropertyChanges = new List<string>();
                emptyInputStep.PropertyChanged += (_, args) =>
                {
                    if (!string.IsNullOrWhiteSpace(args.PropertyName))
                    {
                        inputSummaryPropertyChanges.Add(args.PropertyName);
                    }
                };

                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishInputSummary = emptyInputStep.InputSummary;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanInputSummary = emptyInputStep.InputSummary;
                Check(
                    "empty input summary localizes and refreshes without changing input identity or execution",
                    englishInputSummary == "Connect an input by entity ID"
                    && koreanInputSummary == inputSummaryWorkbench.Localization.FlowPortNoInputDetail
                    && englishInputSummary != koreanInputSummary
                    && emptyInputStep.InputEntityIds.Count == 0
                    && inputSummaryPropertyChanges.Contains(nameof(ToolWorkbenchPipelineStepItem.InputSummary), StringComparer.Ordinal)
                    && inputSummaryWorkbench.RunLog.All(item => item.Category is not ("Preview" or "Publish" or "Run")),
                    $"en={englishInputSummary}; ko={koreanInputSummary}; ids={emptyInputStep.InputEntityIds.Count}; changes={string.Join(',', inputSummaryPropertyChanges)}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(inputSummaryLanguage, save: false);
                inputSummaryWorkbench.Dispose();
            }

            var circleSourcePath = Path.Combine(fixtureRoot, "grid-circle-source.C3D");
            C3DHeightFieldSnapshot.CreateForVerification(
                "source.circle",
                7,
                7,
                Enumerable.Range(0, 49).Select(value => (double)value).ToArray()).SaveC3D(circleSourcePath);
            var circleBinding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(circleSourcePath);
            var circleSelection = new ToolRecipeSelection(
                "selection.grid-circle.01",
                "Circular region",
                ToolRecipeSelectionKinds.GridCircle,
                "source.circle",
                "frame.c3d-grid-index",
                circleBinding,
                null,
                null,
                null,
                GridCircle: new ToolRecipeGridCircle(3, 3, 2));
            var circleDocument = new ToolRecipeDocument(
                ToolRecipeDocument.CurrentSchemaVersion,
                "GridCircle teaching fixture",
                new ToolRecipeSource(
                    "source.circle",
                    "GridCircle source",
                    "C3D",
                    "raw-height",
                    "frame.c3d-grid-index",
                    circleSourcePath,
                    new FileInfo(circleSourcePath).Length,
                    circleBinding.ContentSha256,
                    circleBinding.GridWidth,
                    circleBinding.GridHeight),
                [],
                [
                    new ToolRecipeStep(
                        "step.grid-circle-authoring.01",
                        "grid-circle-authoring",
                        "Circular Region Authoring",
                        2,
                        ["source.circle", circleSelection.Id],
                        "derived.grid-circle-authoring.01",
                        [])
                ],
                [circleSelection]);
            var circleRecipePath = Path.Combine(fixtureRoot, "grid-circle.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(circleRecipePath, circleDocument);
            var circleWorkbench = new ToolWorkbenchViewModel(Path.Combine(fixtureRoot, "recent-circle.json"));
            var circleOpened = circleWorkbench.TryOpenTeachingRecipe(circleRecipePath, out var circleOpenMessage);
            Check(
                "GridCircle recipe opens with its numeric editor context",
                circleOpened
                && circleWorkbench.SelectPipelineStep("step.grid-circle-authoring.01")
                && circleWorkbench.SelectedStepTeachingSelection?.GridCircle == circleSelection.GridCircle
                && circleWorkbench.IsTeachingGridCircleEditorVisible,
                circleOpenMessage);

            ToolWorkbenchTeachingCaptureRequestEventArgs? circleRequest = null;
            circleWorkbench.BeginTeachingSelectionCaptureRequested += (_, args) => circleRequest = args;
            var circleActionLogsBefore = circleWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            circleWorkbench.BeginTeachingSelectionCaptureCommand.Execute(null);
            circleWorkbench.UpdateTeachingSelectionCaptureState(true, 2, 2, true, "Circle ready");
            circleWorkbench.UpdateTeachingGridCircleDraft(circleSelection.GridCircle);
            ToolRecipeGridCircle? numericDraft = null;
            circleWorkbench.TeachingGridCircleDraftChanged += (_, args) => numericDraft = args.Circle;
            circleWorkbench.TeachingGridCircleCenterColumn = 4;
            circleWorkbench.TeachingGridCircleRadius = 1;
            Check(
                "GridCircle center-and-boundary capture and numeric draft stay transient",
                circleRequest is
                {
                    Kind: ToolRecipeSelectionKinds.GridCircle,
                    RequiredPointCount: 2,
                    ExistingSelection.GridCircle: not null
                }
                && numericDraft == new ToolRecipeGridCircle(3, 4, 1)
                && circleWorkbench.SelectedStepTeachingSelection?.GridCircle == new ToolRecipeGridCircle(3, 3, 2)
                && circleWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == circleActionLogsBefore,
                $"draft={numericDraft};applied={circleWorkbench.SelectedStepTeachingSelection?.GridCircle}");

            var appliedCircle = circleSelection with { GridCircle = numericDraft };
            var circleApplied = circleWorkbench.TryApplyCapturedTeachingSelection(appliedCircle, out var circleApplyMessage);
            Check(
                "explicit Apply replaces the same GridCircle without inspection execution",
                circleApplied
                && circleWorkbench.SelectedStepTeachingSelection?.Id == circleSelection.Id
                && circleWorkbench.SelectedStepTeachingSelection.GridCircle == numericDraft
                && circleWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == circleActionLogsBefore,
                circleApplyMessage);

            var circleSavedPath = Path.Combine(fixtureRoot, "grid-circle-saved.ov3d-recipe.json");
            var circleSaved = circleWorkbench.TrySaveTeachingRecipe(circleSavedPath, out var circleSaveMessage);
            var circleReopened = circleSaved ? ToolRecipeDocumentStore.Load(circleSavedPath) : null;
            Check(
                "Workbench GridCircle save and reopen preserve exact geometry and route",
                circleSaved
                && circleReopened?.SchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
                && circleReopened.Selections is [var savedCircle]
                && savedCircle.Id == circleSelection.Id
                && savedCircle.GridCircle == numericDraft
                && circleReopened.Steps.Single().InputEntityIds.SequenceEqual(
                    ["source.circle", circleSelection.Id]),
                circleSaveMessage);
            // 이름을 정한 적 없는 레시피(기본 이름)를 처음 저장하면 고른 파일 이름이 레시피 이름이 된다. 이름을 정한 레시피는 다른 경로로 저장해도 그대로다.
            // 위 워크벤치는 이미 이름을 가지므로(GridCircle teaching fixture) 파일 이름으로 바뀌지 않는다. 이름을 정한 레시피는 저장 경로와 상관없이 그대로다.
            Check(
                "a recipe that already has a name keeps it when saved to a file with another name",
                circleSaved && circleReopened?.Name == circleWorkbench.RecipeName && circleWorkbench.RecipeName != "grid-circle-saved"
                && circleWorkbench.RecipeName != ToolWorkbenchRecipeSession.DefaultName,
                $"saved={circleReopened?.Name}|current={circleWorkbench.RecipeName}");

            var polygonSelection = new ToolRecipeSelection(
                "selection.grid-polygon.01",
                "Irregular region",
                ToolRecipeSelectionKinds.GridPolygon,
                "source.circle",
                "frame.c3d-grid-index",
                circleBinding,
                null,
                null,
                null,
                GridPolygon: new ToolRecipeGridPolygon(
                [
                    new ToolRecipeGridPolygonVertex(1, 1),
                    new ToolRecipeGridPolygonVertex(1, 2.5),
                    new ToolRecipeGridPolygonVertex(2, 2),
                    new ToolRecipeGridPolygonVertex(2, 1)
                ]));
            var polygonDocument = circleDocument with
            {
                Name = "GridPolygon teaching fixture",
                Steps =
                [
                    new ToolRecipeStep(
                        "step.grid-polygon-authoring.01",
                        "grid-polygon-authoring",
                        "Irregular Region Authoring",
                        2,
                        ["source.circle", polygonSelection.Id],
                        "derived.grid-polygon-authoring.01",
                        [])
                ],
                Selections = [polygonSelection]
            };
            var polygonRecipePath = Path.Combine(fixtureRoot, "grid-polygon.ov3d-recipe.json");
            ToolRecipeDocumentStore.Save(polygonRecipePath, polygonDocument);
            var polygonWorkbench = new ToolWorkbenchViewModel(Path.Combine(fixtureRoot, "recent-polygon.json"));
            var polygonOpened = polygonWorkbench.TryOpenTeachingRecipe(polygonRecipePath, out var polygonOpenMessage);
            Check(
                "GridPolygon recipe opens with ordered numeric editor context",
                polygonOpened
                && polygonWorkbench.SelectPipelineStep("step.grid-polygon-authoring.01")
                && polygonWorkbench.SelectedStepTeachingSelection?.GridPolygon?.Vertices.SequenceEqual(
                    polygonSelection.GridPolygon!.Vertices) == true
                && polygonWorkbench.IsTeachingGridPolygonEditorVisible
                && polygonWorkbench.TeachingGridPolygonVertices.Select(vertex => vertex.Order).SequenceEqual([1, 2, 3, 4]),
                polygonOpenMessage);

            ToolWorkbenchTeachingCaptureRequestEventArgs? polygonRequest = null;
            polygonWorkbench.BeginTeachingSelectionCaptureRequested += (_, args) => polygonRequest = args;
            var polygonActionLogsBefore = polygonWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            polygonWorkbench.BeginTeachingSelectionCaptureCommand.Execute(null);
            polygonWorkbench.UpdateTeachingSelectionCaptureState(true, 4, 3, true, "Polygon ready");
            polygonWorkbench.UpdateTeachingGridPolygonDraft(polygonSelection.GridPolygon);
            ToolRecipeGridPolygon? numericPolygonDraft = null;
            polygonWorkbench.TeachingGridPolygonDraftChanged += (_, args) => numericPolygonDraft = args.Polygon;
            polygonWorkbench.TeachingGridPolygonVertices[1].Column = 2.75;
            var firstPolygonVertex = polygonWorkbench.TeachingGridPolygonVertices[0];
            polygonWorkbench.MoveTeachingGridPolygonVertexDownCommand.Execute(firstPolygonVertex);
            polygonWorkbench.MoveTeachingGridPolygonVertexUpCommand.Execute(firstPolygonVertex);
            Check(
                "GridPolygon order and numeric draft stay transient until Apply",
                polygonRequest is
                {
                    Kind: ToolRecipeSelectionKinds.GridPolygon,
                    RequiredPointCount: 3,
                    ExistingSelection.GridPolygon: not null
                }
                && numericPolygonDraft?.Vertices.SequenceEqual(
                    [
                        new ToolRecipeGridPolygonVertex(1, 1),
                        new ToolRecipeGridPolygonVertex(1, 2.75),
                        new ToolRecipeGridPolygonVertex(2, 2),
                        new ToolRecipeGridPolygonVertex(2, 1)
                    ]) == true
                && polygonWorkbench.SelectedStepTeachingSelection?.GridPolygon?.Vertices.SequenceEqual(
                    polygonSelection.GridPolygon!.Vertices) == true
                && polygonWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == polygonActionLogsBefore,
                $"draft={numericPolygonDraft};applied={polygonWorkbench.SelectedStepTeachingSelection?.GridPolygon}");

            var appliedPolygon = polygonSelection with { GridPolygon = numericPolygonDraft };
            var polygonApplied = polygonWorkbench.TryApplyCapturedTeachingSelection(appliedPolygon, out var polygonApplyMessage);
            Check(
                "explicit Apply replaces the same GridPolygon without inspection execution",
                polygonApplied
                && polygonWorkbench.SelectedStepTeachingSelection?.GridPolygon?.Vertices.SequenceEqual(
                    appliedPolygon.GridPolygon!.Vertices) == true
                && polygonWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == polygonActionLogsBefore,
                polygonApplyMessage);

            var polygonSavedPath = Path.Combine(fixtureRoot, "grid-polygon-saved.ov3d-recipe.json");
            var polygonSaved = polygonWorkbench.TrySaveTeachingRecipe(polygonSavedPath, out var polygonSaveMessage);
            var polygonReopened = polygonSaved ? ToolRecipeDocumentStore.Load(polygonSavedPath) : null;
            Check(
                "Workbench GridPolygon save and reopen preserve exact vertex order and route",
                polygonSaved
                && polygonReopened?.SchemaVersion == ToolRecipeDocument.CurrentSchemaVersion
                && polygonReopened.Selections is [var savedPolygon]
                && savedPolygon.GridPolygon?.Vertices.SequenceEqual(appliedPolygon.GridPolygon!.Vertices) == true
                && polygonReopened.Steps.Single().InputEntityIds.SequenceEqual(
                    ["source.circle", polygonSelection.Id]),
                polygonSaveMessage);

            var warpageRouteBeforeReject = routeWarpage.InputEntityIdsText;
            routeWorkbench.BeginFlowConnectionCommand.Execute(routeThickness.OutputEntityId);
            routeWorkbench.ConnectFlowOutputCommand.Execute(routeWarpage);
            var incompatibleGraphRouteRejected =
                routeWarpage.InputEntityIdsText == warpageRouteBeforeReject
                && routeWorkbench.HasPendingFlowConnection
                && routeWorkbench.FlowConnectionMessage == routeWorkbench.Localization.FlowConnectionRejected;
            routeWorkbench.CancelFlowConnectionCommand.Execute(null);
            Check(
                "graph rejects an incompatible output without changing the saved route",
                incompatibleGraphRouteRejected
                && !routeWorkbench.HasPendingFlowConnection
                && routeWorkbench.RunLog.All(item => item.Category is not ("Preview" or "Publish" or "Run")),
                $"route={routeWarpage.InputEntityIdsText};message={routeWorkbench.FlowConnectionMessage}");

            var thicknessRouteBeforeForwardReject = routeThickness.InputEntityIdsText;
            routeWorkbench.BeginFlowConnectionCommand.Execute(routeWarpage.OutputEntityId);
            routeWorkbench.ConnectFlowOutputCommand.Execute(routeThickness);
            var forwardGraphRouteRejected =
                routeThickness.InputEntityIdsText == thicknessRouteBeforeForwardReject
                && routeWorkbench.HasPendingFlowConnection
                && routeWorkbench.FlowConnectionMessage == routeWorkbench.Localization.FlowConnectionRejected;
            routeWorkbench.CancelFlowConnectionCommand.Execute(null);
            Check(
                "graph rejects a later step output and preserves the earlier step route",
                forwardGraphRouteRejected
                && !routeWorkbench.HasPendingFlowConnection
                && routeWorkbench.RunLog.All(item => item.Category is not ("Preview" or "Publish" or "Run")),
                $"route={routeThickness.InputEntityIdsText};message={routeWorkbench.FlowConnectionMessage}");

            routeWarpage.InputEntityIdsText = routeThickness.OutputEntityId;
            var legacyRecipePath = Path.Combine(fixtureRoot, "legacy-incompatible-route.ov3d-recipe.json");
            Check(
                "legacy incompatible route is diagnosed and remains loadable for repair",
                routeWorkbench.FlowPortDiagnostics.Any(item =>
                    ReferenceEquals(item.Step, routeWarpage)
                    && item.Status == routeWorkbench.Localization.FlowPortIncompatible)
                && routeWorkbench.ValidationMessages.Any(item => item.Message.Contains(
                    "is MeasurementResult; HeightField is required.",
                    StringComparison.Ordinal))
                && routeWorkbench.TrySaveTeachingRecipe(legacyRecipePath, out _),
                routeWorkbench.FlowProblemsSummary);
            var repairWorkbench = new ToolWorkbenchViewModel(Path.Combine(fixtureRoot, "recent-repair.json"));
            repairWorkbench.ToolSearchText = "Warpage";
            var legacyOpened = repairWorkbench.TryOpenTeachingRecipe(legacyRecipePath, out var legacyOpenMessage);
            var legacyProblem = repairWorkbench.FlowPortDiagnostics.FirstOrDefault(item =>
                item.Step.ToolId == "warpage"
                && item.Status == repairWorkbench.Localization.FlowPortIncompatible);
            repairWorkbench.SelectedPipelineStep = legacyProblem?.Step;
            var directRepairProblem = repairWorkbench.SelectedStepFlowProblem;
            repairWorkbench.FocusFlowProblemStepCommand.Execute(directRepairProblem);
            var sameRepairProblemIdentity = directRepairProblem is not null
                && legacyProblem is not null
                && string.Equals(directRepairProblem.Step.Id, legacyProblem.Step.Id, StringComparison.Ordinal)
                && string.Equals(directRepairProblem.Port, legacyProblem.Port, StringComparison.Ordinal)
                && string.Equals(directRepairProblem.Kind, legacyProblem.Kind, StringComparison.Ordinal)
                && string.Equals(directRepairProblem.Status, legacyProblem.Status, StringComparison.Ordinal)
                && string.Equals(directRepairProblem.EntityId, legacyProblem.EntityId, StringComparison.Ordinal);
            var repairHasNoExecution = repairWorkbench.RunLog.All(item =>
                item.Category is not ("Preview" or "Publish" or "Run"));
            Check(
                "selected legacy step exposes Repair route and opens input editing without execution",
                legacyOpened
                && legacyProblem is not null
                && repairWorkbench.HasSelectedStepFlowProblem
                && directRepairProblem is not null
                && sameRepairProblemIdentity
                && ReferenceEquals(repairWorkbench.SelectedPipelineStep, directRepairProblem.Step)
                && repairWorkbench.IsSelectedToolInputSectionExpanded
                && repairWorkbench.IsAdvancedInputRouteEditingExpanded
                && repairHasNoExecution,
                $"opened={legacyOpened}; legacyProblem={legacyProblem is not null}; "
                + $"selectedProblem={repairWorkbench.HasSelectedStepFlowProblem}; "
                + $"directProblem={directRepairProblem is not null}; "
                + $"sameProblemIdentity={sameRepairProblemIdentity}; "
                + $"sameStep={ReferenceEquals(repairWorkbench.SelectedPipelineStep, directRepairProblem?.Step)}; "
                + $"inputExpanded={repairWorkbench.IsSelectedToolInputSectionExpanded}; "
                + $"advancedExpanded={repairWorkbench.IsAdvancedInputRouteEditingExpanded}; "
                + $"noExecution={repairHasNoExecution}; message={legacyOpenMessage}");
            Check(
                "successful recipe open clears the Tool Library search without execution",
                string.IsNullOrEmpty(repairWorkbench.ToolSearchText)
                && repairWorkbench.RunLog.All(item => item.Category is not ("Preview" or "Publish" or "Run")),
                $"search='{repairWorkbench.ToolSearchText}'");
            var repairStep = repairWorkbench.SelectedPipelineStep!;
            var graphRepairActionCount = repairWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            var routeBeforeGraphCancel = repairStep.InputEntityIdsText;
            repairWorkbench.BeginFlowConnectionCommand.Execute(repairWorkbench.Source.Id);
            var graphCancelStarted = repairWorkbench.HasPendingFlowConnection;
            repairWorkbench.BeginFlowConnectionCommand.Execute(repairWorkbench.Source.Id);
            var repeatedOutputClickCancelled =
                repairStep.InputEntityIdsText == routeBeforeGraphCancel
                && !repairWorkbench.HasPendingFlowConnection
                && repairWorkbench.FlowConnectionMessage == repairWorkbench.Localization.FlowConnectionCancelled
                && repairWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == graphRepairActionCount;
            Check(
                "repeating the selected output cancels without changing the stored route",
                graphCancelStarted && repeatedOutputClickCancelled,
                $"started={graphCancelStarted};route={repairStep.InputEntityIdsText};message={repairWorkbench.FlowConnectionMessage}");

            repairWorkbench.BeginFlowConnectionCommand.Execute(repairWorkbench.Source.Id);
            var graphRepairStarted = repairWorkbench.HasPendingFlowConnection
                && repairWorkbench.FlowConnectionMessage.Contains(
                    repairWorkbench.Source.Name,
                    StringComparison.Ordinal);
            repairWorkbench.ConnectFlowOutputCommand.Execute(repairStep);
            var graphRepairApplied = repairStep.InputEntityIds
                    .SequenceEqual([repairWorkbench.Source.Id])
                && !repairWorkbench.HasPendingFlowConnection
                && repairWorkbench.FlowConnectionMessage == repairWorkbench.Localization.FlowConnectionSaved
                && repairWorkbench.IsDirty
                && repairWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == graphRepairActionCount;
            Check(
                "compatible graph connection repairs the selected route without running inspection",
                graphRepairStarted && graphRepairApplied,
                $"started={graphRepairStarted};route={string.Join(';', repairStep.InputEntityIds)};dirty={repairWorkbench.IsDirty};message={repairWorkbench.FlowConnectionMessage}");
            var repairedRecipePath = Path.Combine(fixtureRoot, "repaired-valid-route.ov3d-recipe.json");
            var repairedSaved = repairWorkbench.TrySaveTeachingRecipe(repairedRecipePath, out var repairedSaveMessage);
            var reopenedRouteWorkbench = new ToolWorkbenchViewModel(Path.Combine(fixtureRoot, "recent-reopened-route.json"));
            var repairedOpened = reopenedRouteWorkbench.TryOpenTeachingRecipe(repairedRecipePath, out _);
            Check(
                "valid repaired route survives save and reopen",
                repairedSaved
                && repairedOpened
                && reopenedRouteWorkbench.PipelineSteps.Single(step => step.ToolId == "warpage")
                    .InputEntityIds.SequenceEqual([reopenedRouteWorkbench.Source.Id]),
                repairedSaveMessage);

            var alignmentLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var alignment = new ToolWorkbenchViewModel();
                Check(
                    "alignment summary reports no taught stage initially",
                    alignment.AlignmentStatusSummary == "Alignment not taught",
                    alignment.AlignmentStatusSummary);
                alignment.SetC3DSource(sourcePath, markDirty: false);
                var legacyTool = new ToolWorkbenchToolItem(
                    "Transform", "XYZ Affine Transform", "xyz-affine-transform", 1,
                    "Legacy input", "Legacy output", "Verification-only legacy recipe step.", []);
                var legacyStep = new ToolWorkbenchPipelineStepItem(
                    "step.legacy-affine", legacyTool, alignment.Source.Id, "legacy.affine");
                alignment.PipelineSteps.Add(legacyStep);
                Check(
                    "legacy alignment summary reports the legacy step state",
                    alignment.AlignmentStatusSummary == $"Legacy XYZ Affine Transform | {legacyStep.State}",
                    alignment.AlignmentStatusSummary);
                var alignmentSolve = AddTool(alignment, "XYZ Affine Solve");
                Check(
                    "A1 alignment summary supersedes the legacy stage",
                    alignment.AlignmentStatusSummary == $"A1 XYZ Affine Solve | {alignmentSolve.State}",
                    alignment.AlignmentStatusSummary);
                var alignmentApply = AddTool(alignment, "Apply XYZ Affine");
                Check(
                    "A2 alignment summary supersedes A1",
                    alignment.AlignmentStatusSummary == $"A2 Apply XYZ Affine | {alignmentApply.State}",
                    alignment.AlignmentStatusSummary);
                var alignmentRegrid = AddTool(alignment, "Re-grid Height Map");
                Check(
                    "A3 alignment summary supersedes A2",
                    alignment.AlignmentStatusSummary == $"A3 Re-grid Height Map | {alignmentRegrid.State}",
                    alignment.AlignmentStatusSummary);
                var alignmentSummaryNotifications = 0;
                alignment.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(ToolWorkbenchViewModel.AlignmentStatusSummary))
                    {
                        alignmentSummaryNotifications++;
                    }
                };
                var actionLogCount = alignment.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run");
                alignmentRegrid.State = "Published";
                Check(
                    "alignment step state change refreshes the header summary",
                    alignmentSummaryNotifications == 1
                    && alignment.AlignmentStatusSummary == "A3 Re-grid Height Map | Published",
                    $"notifications={alignmentSummaryNotifications}; summary={alignment.AlignmentStatusSummary}");
                var adapterStatusNotifications = 0;
                alignment.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName == nameof(ToolWorkbenchViewModel.SelectedStepAdapterStatus))
                    {
                        adapterStatusNotifications++;
                    }
                };
                Check(
                    "selected step adapter status uses the concise English label",
                    alignment.SelectedStepAdapterStatus == "Settings available",
                    alignment.SelectedStepAdapterStatus);
                Check(
                    "alignment status refresh causes no Preview, Publish, or Run action",
                    alignment.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run") == actionLogCount,
                    $"actionLogs={actionLogCount}");
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                Check(
                    "alignment summary refreshes localized labels without changing state",
                    alignmentSummaryNotifications == 2
                    && alignment.AlignmentStatusSummary == "A3 Height Map Regrid | Published",
                    $"notifications={alignmentSummaryNotifications}; summary={alignment.AlignmentStatusSummary}");
                Check(
                    "selected step adapter status refreshes its localized label without changing state",
                    adapterStatusNotifications == 1
                    && alignment.SelectedStepAdapterStatus == "\uC124\uC815 \uD3B8\uC9D1 \uAC00\uB2A5",
                    $"notifications={adapterStatusNotifications}; status={alignment.SelectedStepAdapterStatus}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(alignmentLanguage, save: false);
            }

            var workbench = new ToolWorkbenchViewModel();
            Check(
                "initial empty recipe is clean and unsaved",
                !workbench.IsDirty && string.IsNullOrWhiteSpace(workbench.RecipePath),
                workbench.RecipeStateSummary);
            var emptyWorkspaceLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishInitialWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                var englishInitialParameterStatus = englishInitialWorkspace.ParameterStatus;
                var englishInitialHelp = englishInitialWorkspace.Help;
                var englishInitialCommonState = englishInitialWorkspace.CommonState;
                var englishInitialOutputPolicy = englishInitialWorkspace.OutputPolicy;
                var englishInitialParameterStatusExpected = workbench.Localization.StepParameterSelectTypedTool;
                var englishInitialOutputPolicyExpected = workbench.Localization.OutputEnabled;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanInitialWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                var koreanInitialParameterStatus = koreanInitialWorkspace.ParameterStatus;
                var koreanInitialHelp = koreanInitialWorkspace.Help;
                var koreanInitialCommonState = koreanInitialWorkspace.CommonState;
                var koreanInitialOutputPolicy = koreanInitialWorkspace.OutputPolicy;
                Check(
                    "selected-tool workspace initial defaults localize without recipe state",
                    englishInitialParameterStatus == englishInitialParameterStatusExpected
                    && string.IsNullOrEmpty(englishInitialHelp)
                    && englishInitialCommonState == "Empty"
                    && englishInitialOutputPolicy == englishInitialOutputPolicyExpected
                    && koreanInitialParameterStatus == workbench.Localization.StepParameterSelectTypedTool
                    && string.IsNullOrEmpty(koreanInitialHelp)
                    && koreanInitialCommonState == workbench.Localization.StateLabel(InspectionStepState.Empty)
                    && koreanInitialOutputPolicy == workbench.Localization.OutputEnabled
                    && englishInitialParameterStatus != koreanInitialParameterStatus
                    && englishInitialCommonState != koreanInitialCommonState
                    && englishInitialOutputPolicy != koreanInitialOutputPolicy
                    && !workbench.IsDirty,
                    $"enParameter={englishInitialParameterStatus}; koParameter={koreanInitialParameterStatus}; enState={englishInitialCommonState}; koState={koreanInitialCommonState}; enPolicy={englishInitialOutputPolicy}; koPolicy={koreanInitialOutputPolicy}");
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishEmptyWorkspaceTitle = workbench.SelectedToolWorkspace.Title;
                var englishEmptyWorkspaceState = workbench.SelectedToolWorkspace.State;
                var englishEmptyWorkspaceExample = workbench.SelectedToolWorkspace.Example;
                var englishEmptyWorkspaceOverlay = workbench.SelectedToolWorkspace.ExpectedOverlay;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanEmptyWorkspaceTitle = workbench.SelectedToolWorkspace.Title;
                var koreanEmptyWorkspaceState = workbench.SelectedToolWorkspace.State;
                var koreanEmptyWorkspaceExample = workbench.SelectedToolWorkspace.Example;
                var koreanEmptyWorkspaceOverlay = workbench.SelectedToolWorkspace.ExpectedOverlay;
                Check(
                    "selected-tool workspace empty title and state localize without changing recipe state",
                    englishEmptyWorkspaceTitle == "No taught step selected"
                    && englishEmptyWorkspaceState == "No selection"
                    && koreanEmptyWorkspaceTitle == workbench.Localization.NoTaughtStepSelected
                    && koreanEmptyWorkspaceState == workbench.Localization.NoSelectedToolState
                    && englishEmptyWorkspaceExample == "Select a step for an input example"
                    && englishEmptyWorkspaceOverlay == "Select a step for its expected overlay"
                    && koreanEmptyWorkspaceExample == workbench.Localization.SelectedToolEmptyExample
                    && koreanEmptyWorkspaceOverlay == workbench.Localization.SelectedToolEmptyExpectedOverlay
                    && englishEmptyWorkspaceTitle != koreanEmptyWorkspaceTitle
                    && englishEmptyWorkspaceExample != koreanEmptyWorkspaceExample
                    && englishEmptyWorkspaceOverlay != koreanEmptyWorkspaceOverlay
                    && !workbench.IsDirty,
                    $"enTitle={englishEmptyWorkspaceTitle}; koTitle={koreanEmptyWorkspaceTitle}; enState={englishEmptyWorkspaceState}; koState={koreanEmptyWorkspaceState}; enExample={englishEmptyWorkspaceExample}; koExample={koreanEmptyWorkspaceExample}; enOverlay={englishEmptyWorkspaceOverlay}; koOverlay={koreanEmptyWorkspaceOverlay}; dirty={workbench.IsDirty}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(emptyWorkspaceLanguage, save: false);
            }
            var sourceLoadCancellationRequested = false;
            workbench.CancelC3DSourceLoadRequested += (_, _) => sourceLoadCancellationRequested = true;
            workbench.BeginC3DSourceLoad(sourcePath);
            workbench.ReportC3DSourceLoadProgress(42.0);
            workbench.CancelC3DSourceLoadCommand.Execute(null);
            Check(
                "C3D source load state exposes progress, disables Open, and routes Cancel",
                workbench.IsC3DSourceLoading
                && Math.Abs(workbench.C3DSourceLoadProgressPercent - 42.0) < 0.001
                && workbench.C3DSourceLoadStatus.Contains(Path.GetFileName(sourcePath), StringComparison.Ordinal)
                && !workbench.LoadC3DSourceCommand.CanExecute(null)
                && sourceLoadCancellationRequested,
                $"loading={workbench.IsC3DSourceLoading}; progress={workbench.C3DSourceLoadProgressPercent:F1}; cancel={sourceLoadCancellationRequested}");
            workbench.CancelC3DSourceLoad(elapsedMilliseconds: 1);
            Check(
                "cancelled C3D load restores Open without modifying the recipe",
                !workbench.IsC3DSourceLoading
                && workbench.LoadC3DSourceCommand.CanExecute(null)
                && !workbench.IsDirty
                && string.IsNullOrWhiteSpace(workbench.RecipePath),
                $"loading={workbench.IsC3DSourceLoading}; open={workbench.LoadC3DSourceCommand.CanExecute(null)}; dirty={workbench.IsDirty}");
            Check(
                "catalog covers intended 3D teaching chain",
                workbench.Tools.Any(tool => tool.Name == "Filter")
                && workbench.Tools.Any(tool => tool.Name == "Height Difference Edge")
                && workbench.Tools.Any(tool => tool.Name == "3D Line Fit")
                && workbench.Tools.Any(tool => tool.Name == "Line Intersection")
                && workbench.Tools.Any(tool => tool.Name == "XYZ Affine Solve")
                && workbench.Tools.Any(tool => tool.Name == "Re-grid Height Map")
                && workbench.Tools.Any(tool => tool.Name == "Thickness")
                && workbench.Tools.Any(tool => tool.Name == "Warpage"),
                string.Join(", ", workbench.Tools.Select(tool => tool.Name)));
            var operatorCopyLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishDescriptions = workbench.Tools.ToDictionary(
                    tool => tool.Id,
                    tool => tool.DisplayDescription,
                    StringComparer.Ordinal);
                var internalProse = new[]
                {
                    "approved Median contract",
                    "G12 metrics",
                    "not a product mode",
                    "evidence-centric"
                };
                var englishDescriptionFailures = englishDescriptions
                    .Where(item => !item.Value.Contains("Input:", StringComparison.Ordinal)
                        || !item.Value.Contains("Result:", StringComparison.Ordinal)
                        || item.Value.Length > 420
                        || internalProse.Any(term => item.Value.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .Select(item => $"{item.Key}={item.Value}")
                    .ToArray();
                Check(
                    "English catalog descriptions expose inputs and results without mandatory procedural narration",
                    englishDescriptions.Count == workbench.Tools.Count
                    && englishDescriptions.Values.All(description =>
                        description.Contains("Input:", StringComparison.Ordinal)
                        && description.Contains("Result:", StringComparison.Ordinal)
                        && description.Length <= 420)
                    && englishDescriptions.Values.All(description =>
                        internalProse.All(term => !description.Contains(term, StringComparison.OrdinalIgnoreCase))),
                    $"count={englishDescriptions.Count};maxLength={englishDescriptions.Values.Max(description => description.Length)};failures={string.Join(" || ", englishDescriptionFailures)}");

                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanDescriptions = workbench.Tools.ToDictionary(
                    tool => tool.Id,
                    tool => tool.DisplayDescription,
                    StringComparer.Ordinal);
                // Only the approved short descriptions omit the input/result labels.
                var shortDescriptions = new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["filter"] = "높이 노이즈 제거 · 빈 셀 유지",
                    ["height-threshold-background-removal"] = "높이 기준으로 배경 제거 · 경계값 포함 · 원본 유지",
                    ["signed-delta-background-subtraction"] = "현재 높이 − 배경 높이 · 차이 0 유지 · 빈 셀 제외",
                    ["remove-outlier-pixels"] = "주변과 높이 차가 큰 값 제외 · 원본 유지",
                    ["connected-region"] = "필터 결과에서 연결 영역과 경계 추출",
                    ["grid-polygon-domain"] = "Polygon ROI 내부 셀 선택",
                    ["xyz-affine-apply"] = "XYZ 변환 적용 · 원본 행·열 유지 · Regrid 별도",
                    ["re-grid-height-map"] = "변환 결과를 기준 Grid에 투영 · 범위 밖과 빈 셀 제외"
                };
                var koreanDescriptionFailures = koreanDescriptions
                    .Where(item => (shortDescriptions.TryGetValue(item.Key, out var expected)
                            ? item.Value != expected
                            : !item.Value.Contains("입력:", StringComparison.Ordinal)
                                || !item.Value.Contains("결과:", StringComparison.Ordinal))
                        || item.Value.Length > 420
                        || internalProse.Any(term => item.Value.Contains(term, StringComparison.OrdinalIgnoreCase)))
                    .Select(item => $"{item.Key}={item.Value}")
                    .Concat(shortDescriptions.Keys.Except(koreanDescriptions.Keys).Select(id => $"{id}=missing"))
                    .ToArray();
                Check(
                    "Korean catalog uses approved short descriptions and retains input/result labels for all other tools",
                    koreanDescriptions.Count == workbench.Tools.Count && koreanDescriptionFailures.Length == 0,
                    $"count={koreanDescriptions.Count};maxLength={koreanDescriptions.Values.Max(description => description.Length)};failures={string.Join(" || ", koreanDescriptionFailures)}");

                var thicknessCatalogTool = workbench.Tools.Single(tool => tool.Id == "thickness");
                var descriptionBeforeLanguage = thicknessCatalogTool.Description;
                var inputContractBeforeLanguage = thicknessCatalogTool.InputContract;
                var outputContractBeforeLanguage = thicknessCatalogTool.OutputContract;
                var descriptionNotifications = new List<string>();
                thicknessCatalogTool.PropertyChanged += (_, args) =>
                {
                    if (args.PropertyName is { } propertyName)
                    {
                        descriptionNotifications.Add(propertyName);
                    }
                };
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishThicknessDescription = thicknessCatalogTool.DisplayDescription;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanThicknessDescription = thicknessCatalogTool.DisplayDescription;
                Check(
                    "localized catalog description refresh preserves tool identity and contracts",
                    englishThicknessDescription != koreanThicknessDescription
                    && descriptionNotifications.Contains(nameof(thicknessCatalogTool.DisplayDescription), StringComparer.Ordinal)
                    && thicknessCatalogTool.Description == descriptionBeforeLanguage
                    && thicknessCatalogTool.InputContract == inputContractBeforeLanguage
                    && thicknessCatalogTool.OutputContract == outputContractBeforeLanguage
                    && !workbench.IsDirty,
                    $"notifications={string.Join(",", descriptionNotifications)};en={englishThicknessDescription};ko={koreanThicknessDescription};dirty={workbench.IsDirty}");

                SelectedToolWorkspaceProjection CreateCopyProjection(ToolWorkbenchPipelineStepItem step) =>
                    new(
                        step,
                        null,
                        false,
                        false,
                        string.Empty,
                        Array.Empty<ToolWorkbenchArtifactItem>(),
                        Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                        SelectedToolOutputEvidence.Empty,
                        null,
                        null,
                        false,
                        false,
                        null,
                        null,
                        string.Empty,
                        string.Empty,
                        false,
                        false,
                        workbench.Localization);

                var copyGuidanceCases = new[]
                {
                    (ToolId: "thickness", EnglishToken: "Reference", KoreanToken: "기준면"),
                    (ToolId: "height-difference-edge", EnglishToken: "EdgePointSet", KoreanToken: "에지 점 집합"),
                    (ToolId: "three-d-line-fit", EnglishToken: "inlier", KoreanToken: "인라이어")
                };
                var copyWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                foreach (var guidanceCase in copyGuidanceCases)
                {
                    var guidanceTool = workbench.Tools.Single(tool => tool.Id == guidanceCase.ToolId);
                    var guidanceStep = new ToolWorkbenchPipelineStepItem(
                        $"step.copy.{guidanceCase.ToolId}",
                        guidanceTool,
                        string.Empty,
                        $"derived.copy.{guidanceCase.ToolId}");
                    OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                    copyWorkspace.Refresh(CreateCopyProjection(guidanceStep));
                    var englishDescription = guidanceTool.DisplayDescription;
                    var englishGuidance = $"{copyWorkspace.Example} {copyWorkspace.ExpectedOverlay}";
                    var englishHelp = copyWorkspace.Help;
                    OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                    copyWorkspace.Refresh(CreateCopyProjection(guidanceStep));
                    var koreanDescription = guidanceTool.DisplayDescription;
                    var koreanGuidance = $"{copyWorkspace.Example} {copyWorkspace.ExpectedOverlay}";
                    var koreanHelp = copyWorkspace.Help;
                    Check(
                        $"{guidanceCase.ToolId} guidance is concrete and localized",
                        englishGuidance.Contains(guidanceCase.EnglishToken, StringComparison.OrdinalIgnoreCase)
                        && englishGuidance.Contains("Run selected tool", StringComparison.OrdinalIgnoreCase)
                        && !englishGuidance.Contains("Preview", StringComparison.Ordinal)
                        && !englishGuidance.Contains("Publish", StringComparison.Ordinal)
                        && koreanGuidance.Contains(guidanceCase.KoreanToken, StringComparison.OrdinalIgnoreCase)
                        && koreanGuidance.Contains("선택 Tool 실행", StringComparison.Ordinal)
                        && !koreanGuidance.Contains("Preview", StringComparison.Ordinal)
                        && !koreanGuidance.Contains("Publish", StringComparison.Ordinal)
                        && !englishGuidance.Contains("confirm inputs and recipe-owned regions", StringComparison.OrdinalIgnoreCase)
                        && !koreanGuidance.Contains("레시피 소유 영역을 확인", StringComparison.Ordinal)
                        && englishHelp.Contains(englishDescription, StringComparison.Ordinal)
                        && koreanHelp.Contains(koreanDescription, StringComparison.Ordinal),
                        $"en={englishGuidance};ko={koreanGuidance}");
                }
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(operatorCopyLanguage, save: false);
            }
            Check(
                "source-less empty recipe can save but cannot execute",
                workbench.CanSaveTeachingRecipe && !workbench.IsTeachingRecipeExecutionReady,
                workbench.ValidationSummary);
            var emptySaved = workbench.TrySaveTeachingRecipe(emptyRecipePath, out var emptySaveMessage);
            Check("source-less empty recipe saves", emptySaved && File.Exists(emptyRecipePath), emptySaveMessage);
            var emptyStored = ToolRecipeDocumentStore.Load(emptyRecipePath);
            Check(
                "source-less empty recipe storage contract preserves zero steps and empty source path",
                emptyStored.Steps.Count == 0
                && string.IsNullOrEmpty(emptyStored.Source.Path)
                && ToolRecipeValidator.ValidateForStorage(emptyStored).IsValid
                && !ToolRecipeValidator.Validate(emptyStored).IsValid,
                $"steps={emptyStored.Steps.Count}; source='{emptyStored.Source.Path}'");
            var emptyReopened = new ToolWorkbenchViewModel();
            var emptyOpened = emptyReopened.TryOpenTeachingRecipe(emptyRecipePath, out var emptyOpenMessage);
            Check(
                "source-less empty recipe reopens as a saved editable draft",
                emptyOpened
                && emptyReopened.PipelineSteps.Count == 0
                && string.IsNullOrEmpty(emptyReopened.Source.Path)
                && emptyReopened.CanSaveTeachingRecipe
                && !emptyReopened.IsTeachingRecipeExecutionReady
                && !emptyReopened.IsDirty,
                emptyOpenMessage);
            var newLifecycle = new ToolWorkbenchViewModel();
            newLifecycle.SetC3DSource(sourcePath, markDirty: false);
            Check("automatic startup source does not create an unsaved-change prompt", !newLifecycle.IsDirty, newLifecycle.RecipeStateSummary);
            var loadedGrid = C3DHeightGrid.Load(sourcePath, maxRenderedPoints: 4);
            var viewerBinding = ToolRecipeSelectionSourceBindingVerifier.FromHeightGrid(loadedGrid);
            var viewerBoundWorkbench = new ToolWorkbenchViewModel();
            viewerBoundWorkbench.SetC3DSourceFromLoadedViewer(sourcePath, viewerBinding, markDirty: false);
            Check(
                "loaded Viewer C3D identity can be reused without changing recipe semantics",
                viewerBoundWorkbench.IsSourceReadyForRecipe
                && !viewerBoundWorkbench.IsDirty
                && string.Equals(
                    viewerBoundWorkbench.Source.Path,
                    Path.GetFullPath(sourcePath),
                    StringComparison.OrdinalIgnoreCase),
                viewerBoundWorkbench.SourceReadinessSummary);
            var invalidViewerBindingRejected = false;
            try
            {
                viewerBoundWorkbench.SetC3DSourceFromLoadedViewer(
                    sourcePath,
                    viewerBinding with { Format = "PLY" },
                    markDirty: false);
            }
            catch (ArgumentException)
            {
                invalidViewerBindingRejected = true;
            }
            Check(
                "loaded Viewer source reuse rejects a non-C3D identity",
                invalidViewerBindingRejected,
                $"rejected={invalidViewerBindingRejected}");
            newLifecycle.RecipeName = "Discarded draft";
            newLifecycle.ToolSearchText = "Filter";
            newLifecycle.CreateNewTeachingRecipe("Created recipe");
            Check(
                "New resets to a named source-less clean zero-step draft",
                newLifecycle.RecipeName == "Created recipe"
                && newLifecycle.PipelineSteps.Count == 0
                && string.IsNullOrWhiteSpace(newLifecycle.Source.Path)
                && !newLifecycle.IsSourceReadyForRecipe
                && !newLifecycle.AddSelectedToolCommand.CanExecute(null)
                && string.IsNullOrEmpty(newLifecycle.ToolSearchText)
                && string.IsNullOrWhiteSpace(newLifecycle.RecipePath)
                && !newLifecycle.IsDirty,
                newLifecycle.RecipeStateSummary);

            var failedOpenWorkbench = new ToolWorkbenchViewModel();
            failedOpenWorkbench.ToolSearchText = "Keep on failure";
            var failedOpenActionLogCount = failedOpenWorkbench.RunLog.Count(item =>
                item.Category is "Preview" or "Publish" or "Run");
            var failedOpen = failedOpenWorkbench.TryOpenTeachingRecipe(
                Path.Combine(fixtureRoot, "missing.ov3d-recipe.json"),
                out _);
            Check(
                "failed recipe open retains the visible search and changes no execution state",
                !failedOpen
                && failedOpenWorkbench.ToolSearchText == "Keep on failure"
                && failedOpenWorkbench.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run") == failedOpenActionLogCount,
                $"search='{failedOpenWorkbench.ToolSearchText}'; actionLogs={failedOpenActionLogCount}");

            workbench.RecipeName = "Fixture XYZ Affine Inspection";
            workbench.SetC3DSource(sourcePath);
            var filterTool = workbench.Tools.Single(tool => tool.Name == "Filter");
            var unavailableFilterGate = SourceQualityToolGate.Evaluate(
                filterTool.Id,
                "SourceC3D / RawHeightField",
                report: null,
                expectedSourceEntityId: workbench.Source.Id,
                expectedSourceContentSha256: workbench.SourceSession.SourceBinding?.ContentSha256);
            Check(
                "Filter remains blocked while Source Quality is unavailable",
                !unavailableFilterGate.IsAllowed
                && unavailableFilterGate.Reason == SourceQualityToolGateReason.ReportUnavailable,
                $"allowed={unavailableFilterGate.IsAllowed};reason={unavailableFilterGate.Reason};detail={unavailableFilterGate.Detail}");
            var sourceQualityReport = WaitForSourceQuality(workbench.SourceQuality);
            Check(
                "Filter becomes addable only after current Source Quality is ready",
                sourceQualityReport is not null
                && !workbench.SourceQuality.HasError
                && sourceQualityReport.Source.ContentSha256
                    == workbench.SourceSession.SourceBinding?.ContentSha256
                && workbench.AddSelectedToolCommand.CanExecute(filterTool),
                $"report={sourceQualityReport is not null};error={workbench.SourceQuality.Error};source={sourceQualityReport?.Source.ContentSha256};binding={workbench.SourceSession.SourceBinding?.ContentSha256};canAdd={workbench.AddSelectedToolCommand.CanExecute(filterTool)}");
            var binding = ToolRecipeSelectionSourceBindingVerifier.ReadIdentity(sourcePath);
            var filter = AddTool(workbench, "Filter");
            filter.Parameters.Single(parameter => parameter.Name == "KernelSize").Value = "5";
            var selectedWorkspaceLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishSelectedWorkspaceTitle = workbench.SelectedToolWorkspace.Title;
                var englishSelectedWorkspaceTitleExpected = string.Format(
                    workbench.Localization.SelectedPipelineStepTitleFormat,
                    filter.Order,
                    filter.ToolName);
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanSelectedWorkspaceTitle = workbench.SelectedToolWorkspace.Title;
                Check(
                    "selected-tool workspace selected title uses the shared step format",
                    englishSelectedWorkspaceTitle == englishSelectedWorkspaceTitleExpected
                    && koreanSelectedWorkspaceTitle == string.Format(
                        workbench.Localization.SelectedPipelineStepTitleFormat,
                        filter.Order,
                        filter.ToolName)
                    && englishSelectedWorkspaceTitle != koreanSelectedWorkspaceTitle
                    && workbench.SelectedToolWorkspace.State == filter.State,
                    $"en={englishSelectedWorkspaceTitle}; ko={koreanSelectedWorkspaceTitle}; state={workbench.SelectedToolWorkspace.State}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(selectedWorkspaceLanguage, save: false);
            }
            var outputFallbackLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var fallbackWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                fallbackWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var englishOutput = fallbackWorkspace.Outputs.Single();
                var englishOutputState = englishOutput.State;
                var englishOutputDetail = englishOutput.Detail;
                var englishOutputStateExpected = workbench.Localization.FlowPortDeclared;
                var englishOutputValueLabelExpected = workbench.Localization.SelectedToolOutputValueLabel;
                var englishOutputDetailExpected = string.Format(
                    workbench.Localization.FlowPortDeclaredDetailFormat,
                    filter.OutputEntityId);
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                fallbackWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var koreanOutput = fallbackWorkspace.Outputs.Single();
                Check(
                    "selected-tool workspace output fallback localizes without changing output identity or display state",
                    englishOutputState == englishOutputStateExpected
                    && englishOutputDetail == englishOutputDetailExpected
                    && englishOutput.ValueLabel == englishOutputValueLabelExpected
                    && koreanOutput.State == workbench.Localization.FlowPortDeclared
                    && koreanOutput.Detail == string.Format(
                        workbench.Localization.FlowPortDeclaredDetailFormat,
                        filter.OutputEntityId)
                    && koreanOutput.ValueLabel == workbench.Localization.SelectedToolOutputValueLabel
                    && englishOutputState != koreanOutput.State
                    && englishOutputDetail != koreanOutput.Detail
                    && englishOutput.ValueLabel != koreanOutput.ValueLabel
                    && koreanOutput.EntityId == filter.OutputEntityId
                    && !koreanOutput.CanShowInViewer
                    && !koreanOutput.CanPinToCompare
                    && !koreanOutput.IsShownInViewer
                    && !koreanOutput.IsPinnedToCompare,
                    $"enState={englishOutputState}; koState={koreanOutput.State}; enDetail={englishOutputDetail}; koDetail={koreanOutput.Detail}; enValueLabel={englishOutput.ValueLabel}; koValueLabel={koreanOutput.ValueLabel}; entity={koreanOutput.EntityId}; show={koreanOutput.CanShowInViewer}; pin={koreanOutput.CanPinToCompare}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(outputFallbackLanguage, save: false);
            }
            var outputEvidenceLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var outputEvidenceWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                SelectedToolOutputItem ReadOutputEvidence(
                    IReadOnlyList<SelectedToolOutputEvidence> evidence)
                {
                    outputEvidenceWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                        filter,
                        null,
                        false,
                        false,
                        string.Empty,
                        Array.Empty<ToolWorkbenchArtifactItem>(),
                        Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                        evidence[0],
                        null,
                        null,
                        false,
                        false,
                        null,
                        null,
                        string.Empty,
                        string.Empty,
                        false,
                        false,
                        workbench.Localization));
                    return outputEvidenceWorkspace.Outputs.Single();
                }

                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishStatuses = new[]
                {
                    workbench.Localization.Preview,
                    workbench.Localization.RecipeHealthPublished,
                    workbench.Localization.Preview,
                    workbench.Localization.Preview
                };
                var englishEvidence = new[]
                {
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolRemovedOutliersLabel, "2", "count", englishStatuses[0]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolReferenceRmsLabel, "0.125", "mm", englishStatuses[1]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolOutputMissingCellsLabel, "3", "count", englishStatuses[2]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolOutputCellsLabel, "9", "count", englishStatuses[3])
                };
                var englishLabels = englishEvidence.Select(evidence => evidence.ValueLabel).ToArray();
                var englishOutputs = englishEvidence.Select(evidence => ReadOutputEvidence([evidence])).ToArray();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanStatuses = new[]
                {
                    workbench.Localization.Preview,
                    workbench.Localization.RecipeHealthPublished,
                    workbench.Localization.Preview,
                    workbench.Localization.Preview
                };
                var koreanEvidence = new[]
                {
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolRemovedOutliersLabel, "2", "count", koreanStatuses[0]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolReferenceRmsLabel, "0.125", "mm", koreanStatuses[1]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolOutputMissingCellsLabel, "3", "count", koreanStatuses[2]),
                    new SelectedToolOutputEvidence(workbench.Localization.SelectedToolOutputCellsLabel, "9", "count", koreanStatuses[3])
                };
                var koreanLabels = koreanEvidence.Select(evidence => evidence.ValueLabel).ToArray();
                var koreanOutputs = koreanEvidence.Select(evidence => ReadOutputEvidence([evidence])).ToArray();
                Check(
                    "selected-tool output evidence labels localize without changing values, units, status, or identity",
                    englishOutputs.Length == 4
                    && koreanOutputs.Length == 4
                    && englishOutputs.Zip(koreanOutputs).All(pair =>
                        pair.First.EntityId == filter.OutputEntityId
                        && pair.Second.EntityId == filter.OutputEntityId
                        && pair.First.Value == pair.Second.Value
                        && pair.First.Unit == pair.Second.Unit
                        && !string.IsNullOrWhiteSpace(pair.First.ResultStatus)
                        && !string.IsNullOrWhiteSpace(pair.Second.ResultStatus)
                        && !pair.First.CanShowInViewer
                        && !pair.First.CanPinToCompare
                        && !pair.Second.CanShowInViewer
                        && !pair.Second.CanPinToCompare)
                    && englishOutputs.Select(item => item.ValueLabel).SequenceEqual(englishLabels)
                    && koreanOutputs.Select(item => item.ValueLabel).SequenceEqual(koreanLabels)
                    && !englishLabels.SequenceEqual(koreanLabels),
                    $"en={string.Join(",", englishOutputs.Select(item => item.ValueLabel))}; ko={string.Join(",", koreanOutputs.Select(item => item.ValueLabel))}; values={string.Join(",", koreanOutputs.Select(item => item.Value))}");
                Check(
                    "selected-tool output evidence statuses localize without changing values, units, or identity",
                    englishOutputs.Length == 4
                    && koreanOutputs.Length == 4
                    && englishOutputs.Select(item => item.ResultStatus).SequenceEqual(englishStatuses)
                    && koreanOutputs.Select(item => item.ResultStatus).SequenceEqual(koreanStatuses)
                    && !englishStatuses.SequenceEqual(koreanStatuses)
                    && englishOutputs.Zip(koreanOutputs).All(pair =>
                        pair.First.EntityId == pair.Second.EntityId
                        && pair.First.Value == pair.Second.Value
                        && pair.First.Unit == pair.Second.Unit),
                    $"en={string.Join(",", englishOutputs.Select(item => item.ResultStatus))}; ko={string.Join(",", koreanOutputs.Select(item => item.ResultStatus))}; values={string.Join(",", koreanOutputs.Select(item => item.Value))}");
                var resultRow = ReadOutputEvidence([
                    new SelectedToolOutputEvidence("Mean", "8", "raw-height", "Pass", "7.75–8.25", "Within limits")]);
                Check(
                    "selected-tool result row retains typed input, limit, and reason evidence",
                    resultRow.InputSummary == string.Join(" → ", filter.InputEntityIds)
                    && resultRow.LimitSummary == "7.75–8.25"
                    && resultRow.Reason == "Within limits"
                    && resultRow.HasExecutionResult
                    && resultRow.Value == "8"
                    && resultRow.Unit == "raw-height",
                    $"input={resultRow.InputSummary};limits={resultRow.LimitSummary};reason={resultRow.Reason}");
                Check(
                    "unexecuted selected-tool output has no result row",
                    !ReadOutputEvidence([SelectedToolOutputEvidence.Empty]).HasExecutionResult,
                    "Empty evidence remains unexecuted");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(outputEvidenceLanguage, save: false);
            }
            var resultStatusLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var resultStatuses = Enum.GetValues<ResultStatus>();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishResultStatuses = resultStatuses
                    .Select(workbench.Localization.ResultStatusLabel)
                    .ToArray();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanResultStatuses = resultStatuses
                    .Select(workbench.Localization.ResultStatusLabel)
                    .ToArray();
                Check(
                    "selected-tool measurement output status formatter localizes every ResultStatus value",
                    englishResultStatuses.SequenceEqual(["Not run", "Pass", "Fail", "Warning", "Error"])
                    && koreanResultStatuses.SequenceEqual(["미실행", "OK", "NG", "경고", "오류"])
                    && !englishResultStatuses.SequenceEqual(koreanResultStatuses),
                    $"en={string.Join(",", englishResultStatuses)}; ko={string.Join(",", koreanResultStatuses)}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(resultStatusLanguage, save: false);
            }
            var outputStateLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var outputStates = new[] { "Preview", "Published", "Stale", "Ready", "Disabled", "CustomState" };
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishOutputStates = outputStates
                    .Select(workbench.Localization.SelectedToolOutputStateLabel)
                    .ToArray();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanOutputStates = outputStates
                    .Select(workbench.Localization.SelectedToolOutputStateLabel)
                    .ToArray();
                Check(
                    "selected-tool output state labels localize known states and preserve unknown identity",
                    englishOutputStates.SequenceEqual(["Preview", "Published", "Stale", "Ready", "Disabled", "CustomState"])
                    && koreanOutputStates.SequenceEqual([
                        workbench.Localization.Preview,
                        workbench.Localization.RecipeHealthPublished,
                        workbench.Localization.FlowPortStale,
                        workbench.Localization.FlowPortReady,
                        workbench.Localization.OutputDisabled,
                        "CustomState"])
                    && !englishOutputStates.SequenceEqual(koreanOutputStates),
                    $"en={string.Join(",", englishOutputStates)}; ko={string.Join(",", koreanOutputStates)}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(outputStateLanguage, save: false);
            }
            var regionSummaryLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var regionWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession());
                var regionSelection = new ToolRecipeSelection(
                    "selection.fixture-grid-rectangle",
                    "Fixture grid rectangle",
                    ToolRecipeSelectionKinds.GridRectangle,
                    sourcePath,
                    binding.FrameId ?? workbench.Source.FrameId,
                    binding,
                    new ToolRecipeGridRectangle(2, 3, 4, 5),
                    null,
                    null);
                var regionRequirement = new ToolWorkbenchTeachingSelectionRequirement(
                    "Fixture ROI",
                    ToolRecipeSelectionKinds.GridRectangle,
                    0,
                    false,
                    "Fixture ROI for Selected Tool Workspace summary.");
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                regionWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    regionRequirement,
                    regionSelection,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var englishRegion = regionWorkspace.Regions.Single();
                var englishRegionDetailExpected = string.Format(
                    workbench.Localization.SelectedToolGridRectangleFormat,
                    regionSelection.GridRectangle!.Column,
                    regionSelection.GridRectangle.Row,
                    regionSelection.GridRectangle.ColumnCount,
                    regionSelection.GridRectangle.RowCount);
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                regionWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    regionRequirement,
                    regionSelection,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var koreanRegion = regionWorkspace.Regions.Single();
                Check(
                    "selected-tool workspace region summary localizes without changing selection identity or lifecycle",
                    englishRegion.Detail == englishRegionDetailExpected
                    && koreanRegion.Detail == string.Format(
                        workbench.Localization.SelectedToolGridRectangleFormat,
                        regionSelection.GridRectangle.Column,
                        regionSelection.GridRectangle.Row,
                        regionSelection.GridRectangle.ColumnCount,
                        regionSelection.GridRectangle.RowCount)
                    && englishRegion.Detail != koreanRegion.Detail
                    && englishRegion.SelectionId == koreanRegion.SelectionId
                    && englishRegion.Lifecycle == koreanRegion.Lifecycle
                    && englishRegion.State == "Applied"
                    && koreanRegion.State == workbench.Localization.RoiApplied,
                    $"en={englishRegion.Detail}; ko={koreanRegion.Detail}; id={koreanRegion.SelectionId}; lifecycle={koreanRegion.Lifecycle}; state={koreanRegion.State}");

                var regionCircleSelection = regionSelection with
                {
                    Id = "selection.fixture-grid-circle",
                    Name = "Fixture grid circle",
                    Kind = ToolRecipeSelectionKinds.GridCircle,
                    GridRectangle = null,
                    GridCircle = new ToolRecipeGridCircle(3, 3, 1)
                };
                var circleRequirement = regionRequirement with
                {
                    Name = "Fixture circle",
                    Kind = ToolRecipeSelectionKinds.GridCircle
                };
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                regionWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    circleRequirement,
                    regionCircleSelection,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var englishCircle = regionWorkspace.Regions.Single();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                regionWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    circleRequirement,
                    regionCircleSelection,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var koreanCircle = regionWorkspace.Regions.Single();
                Check(
                    "selected-tool workspace localizes known non-rectangle selection kinds while preserving identity and lifecycle",
                    englishCircle.Detail == $"Grid circle selection | {regionCircleSelection.Id}"
                    && koreanCircle.Detail == $"Circle ROI | {regionCircleSelection.Id}"
                    && englishCircle.Detail != koreanCircle.Detail
                    && englishCircle.SelectionId == koreanCircle.SelectionId
                    && englishCircle.Lifecycle == koreanCircle.Lifecycle
                    && englishCircle.State == "Applied"
                    && koreanCircle.State == workbench.Localization.RoiApplied,
                    $"en={englishCircle.Detail}; ko={koreanCircle.Detail}; id={koreanCircle.SelectionId}; lifecycle={koreanCircle.Lifecycle}; state={koreanCircle.State}");

                var unknownSelection = regionCircleSelection with
                {
                    Id = "selection.fixture-custom",
                    Name = "Fixture custom",
                    Kind = "custom-kind",
                    GridCircle = null
                };
                var unknownRequirement = circleRequirement with
                {
                    Name = "Fixture custom",
                    Kind = "custom-kind"
                };
                regionWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    filter,
                    null,
                    false,
                    false,
                    string.Empty,
                    Array.Empty<ToolWorkbenchArtifactItem>(),
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    unknownRequirement,
                    unknownSelection,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var unknownRegion = regionWorkspace.Regions.Single();
                Check(
                    "selected-tool workspace preserves unknown selection kind identity",
                    unknownRegion.Detail == $"custom-kind | {unknownSelection.Id}"
                    && unknownRegion.SelectionId == unknownSelection.Id
                    && unknownRegion.Lifecycle == InspectionWorkspaceRegionLifecycleState.Applied,
                    $"detail={unknownRegion.Detail}; id={unknownRegion.SelectionId}; lifecycle={unknownRegion.Lifecycle}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(regionSummaryLanguage, save: false);
            }
            var inputFallbackLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                var inputAvailable = false;
                using var inputFallbackWorkspace = new SelectedToolWorkspaceViewModel(
                    new InspectionWorkspaceSelectionSession(), isInputAvailable: _ => inputAvailable);
                var inputFallbackTool = new ToolWorkbenchToolItem(
                    "Verification",
                    "Input fallback",
                    "input-fallback",
                    2,
                    "HeightField",
                    "MeasurementResult",
                    "Verification-only input fallback fixture.",
                    []);
                var inputFallbackStep = new ToolWorkbenchPipelineStepItem(
                    "step.input-fallback",
                    inputFallbackTool,
                    "source.fixture",
                    "derived.input-fallback");
                var inputFallbackArtifact = new ToolWorkbenchArtifactItem(
                    "source.fixture",
                    "Fixture source",
                    "HeightField",
                    "Published",
                    "source.fixture",
                    string.Empty,
                    "mm",
                    binding.FrameId ?? workbench.Source.FrameId,
                    string.Empty,
                    "Fixture input artifact.",
                    inputFallbackStep,
                    "Source");
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var inputProjection = new SelectedToolWorkspaceProjection(
                    inputFallbackStep,
                    null,
                    false,
                    false,
                    string.Empty,
                    [inputFallbackArtifact],
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization);
                inputFallbackWorkspace.Refresh(inputProjection);
                var englishInputs = inputFallbackWorkspace.Inputs.ToArray();
                var dataInputs = inputFallbackWorkspace.DataInputs;
                var originalOutput = inputFallbackWorkspace.CurrentOutput;
                var projectionResets = 0;
                inputFallbackWorkspace.Inputs.CollectionChanged += (_, _) => projectionResets++;
                inputFallbackWorkspace.Regions.CollectionChanged += (_, _) => projectionResets++;
                inputFallbackWorkspace.Outputs.CollectionChanged += (_, _) => projectionResets++;
                inputFallbackWorkspace.Refresh(inputProjection with { Artifacts = [inputFallbackArtifact] });
                Check("unchanged tool refresh retains bound rows and choices without resetting collections",
                    projectionResets == 0 && ReferenceEquals(dataInputs, inputFallbackWorkspace.DataInputs)
                    && ReferenceEquals(originalOutput, inputFallbackWorkspace.CurrentOutput)
                    && ReferenceEquals(englishInputs[0], inputFallbackWorkspace.Inputs[0])
                    && ReferenceEquals(englishInputs[0].Choices, inputFallbackWorkspace.Inputs[0].Choices)
                    && !englishInputs[0].Choices.Single().IsAvailable,
                    $"collection changes={projectionResets}");
                inputAvailable = true;
                inputFallbackWorkspace.Refresh(inputProjection);
                var availableInput = inputFallbackWorkspace.Inputs[0];
                inputFallbackWorkspace.Selection.SelectInput(inputFallbackArtifact.Id);
                inputFallbackWorkspace.Refresh(inputProjection);
                Check("input availability and selection refresh independently on the same step",
                    availableInput.Choices.Single().IsAvailable && !availableInput.IsSelected
                    && inputFallbackWorkspace.Inputs[0].IsSelected
                    && ReferenceEquals(availableInput.Choices, inputFallbackWorkspace.Inputs[0].Choices)
                    && ReferenceEquals(dataInputs.First(), inputFallbackWorkspace.Inputs[0])
                    && ReferenceEquals(englishInputs[1], inputFallbackWorkspace.Inputs[1])
                    && ReferenceEquals(availableInput.Choices.Single().Port.Step, inputFallbackStep),
                    $"available={availableInput.Choices.Single().IsAvailable}; selected={inputFallbackWorkspace.Inputs[0].IsSelected}");
                inputAvailable = false;
                inputFallbackWorkspace.Selection.SelectInput(null);
                var englishInputContractExpected = string.Format(
                    workbench.Localization.SelectedToolInputFormat,
                    2);
                var englishInputNotAssignedExpected = workbench.Localization.SelectedToolInputNotAssigned;
                var englishInputMissingExpected = workbench.Localization.RoiMissing;
                var englishInputPublishedState = workbench.Localization.SelectedToolOutputStateLabel("Published");
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                inputFallbackWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    inputFallbackStep,
                    null,
                    false,
                    false,
                    string.Empty,
                    [inputFallbackArtifact],
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var koreanInputs = inputFallbackWorkspace.Inputs.ToArray();
                var koreanInputPublishedState = workbench.Localization.SelectedToolOutputStateLabel("Published");
                Check(
                    "selected-tool workspace input fallbacks localize without changing entity or artifact state",
                    englishInputs.Length == 2
                    && koreanInputs.Length == 2
                    && englishInputs[0].EntityId == koreanInputs[0].EntityId
                    && englishInputs[0].DisplayName == "Fixture source"
                    && koreanInputs[0].DisplayName == "Fixture source"
                    && englishInputs[0].State == englishInputPublishedState
                    && koreanInputs[0].State == koreanInputPublishedState
                    && englishInputs[1].EntityId.Length == 0
                    && koreanInputs[1].EntityId.Length == 0
                    && englishInputs[1].RequiredContract == englishInputContractExpected
                    && koreanInputs[1].RequiredContract == string.Format(
                        workbench.Localization.SelectedToolInputFormat,
                        2)
                    && englishInputs[1].DisplayName == englishInputNotAssignedExpected
                    && koreanInputs[1].DisplayName == workbench.Localization.SelectedToolInputNotAssigned
                    && englishInputs[1].State == englishInputMissingExpected
                    && koreanInputs[1].State == workbench.Localization.RoiMissing
                    && englishInputs[1].RequiredContract != koreanInputs[1].RequiredContract
                    && englishInputs[1].DisplayName != koreanInputs[1].DisplayName,
                    $"enContract={englishInputs[1].RequiredContract}; koContract={koreanInputs[1].RequiredContract}; enName={englishInputs[1].DisplayName}; koName={koreanInputs[1].DisplayName}; enState={englishInputs[1].State}; koState={koreanInputs[1].State}; entity={koreanInputs[0].EntityId}; artifactState={koreanInputs[0].State}");

                var currentSelectionArtifact = inputFallbackArtifact with
                {
                    State = "Current selection",
                    Detail = "Verification-only current selection fixture."
                };
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                inputFallbackWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    inputFallbackStep,
                    null,
                    false,
                    false,
                    string.Empty,
                    [currentSelectionArtifact],
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var englishCurrentSelectionInput = inputFallbackWorkspace.Inputs.First();
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                inputFallbackWorkspace.Refresh(new SelectedToolWorkspaceProjection(
                    inputFallbackStep,
                    null,
                    false,
                    false,
                    string.Empty,
                    [currentSelectionArtifact],
                    Array.Empty<ToolWorkbenchDisplayedOutputItem>(),
                    SelectedToolOutputEvidence.Empty,
                    null,
                    null,
                    false,
                    false,
                    null,
                    null,
                    string.Empty,
                    string.Empty,
                    false,
                    false,
                    workbench.Localization));
                var koreanCurrentSelectionInput = inputFallbackWorkspace.Inputs.First();
                Check(
                    "selected-tool workspace input artifact state localizes without changing canonical identity",
                    englishCurrentSelectionInput.State == "Current selection"
                    && koreanCurrentSelectionInput.State == "현재 선택"
                    && englishCurrentSelectionInput.State != koreanCurrentSelectionInput.State
                    && englishCurrentSelectionInput.EntityId == currentSelectionArtifact.Id
                    && koreanCurrentSelectionInput.EntityId == currentSelectionArtifact.Id
                    && englishCurrentSelectionInput.DisplayName == currentSelectionArtifact.DisplayName
                    && koreanCurrentSelectionInput.DisplayName == currentSelectionArtifact.DisplayName
                    && englishCurrentSelectionInput.FrameId == (currentSelectionArtifact.FrameId ?? string.Empty)
                    && koreanCurrentSelectionInput.FrameId == (currentSelectionArtifact.FrameId ?? string.Empty)
                    && englishCurrentSelectionInput.Unit == currentSelectionArtifact.Unit
                    && koreanCurrentSelectionInput.Unit == currentSelectionArtifact.Unit,
                    $"enState={englishCurrentSelectionInput.State}; koState={koreanCurrentSelectionInput.State}; entity={koreanCurrentSelectionInput.EntityId}; frame={koreanCurrentSelectionInput.FrameId}; unit={koreanCurrentSelectionInput.Unit}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(inputFallbackLanguage, save: false);
            }
            var parameterStatusLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var parameterActionLogCount = workbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run");
                var englishParameterStatus = workbench.StepParameterEditStatus;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanParameterStatus = workbench.StepParameterEditStatus;
                workbench.MarkSelectedStepParameterDraftDirty();
                var koreanPendingParameterStatus = workbench.StepParameterEditStatus;
                Check(
                    "normal parameter status stays quiet; pending changes localize without inspection",
                    string.IsNullOrEmpty(englishParameterStatus)
                    && string.IsNullOrEmpty(koreanParameterStatus)
                    && koreanPendingParameterStatus == workbench.Localization.StepParameterPendingChanges
                    && !string.IsNullOrWhiteSpace(koreanPendingParameterStatus)
                    && workbench.HasPendingStepParameterChanges
                    && workbench.RunLog.Count(item => item.Category is "Preview" or "Publish" or "Run") == parameterActionLogCount,
                    $"en={englishParameterStatus}; ko={koreanParameterStatus}; pending={koreanPendingParameterStatus}; pendingState={workbench.HasPendingStepParameterChanges}");
            }
            finally
            {
                workbench.DiscardSelectedStepParameterDraft();
                OpenVisionLanguageService.SetLanguage(parameterStatusLanguage, save: false);
            }
            Check(
                "typed Filter is ready for explicit Preview only",
                filter.State == "Ready"
                && workbench.PreviewSelectedStepCommand.CanExecute(null)
                && !workbench.PublishSelectedStepCommand.CanExecute(null),
                $"state={filter.State}; preview={workbench.PreviewSelectedStepCommand.CanExecute(null)}; publish={workbench.PublishSelectedStepCommand.CanExecute(null)}");
            string? requestedToolLabId = null;
            workbench.ToolLabRequested += (_, args) => requestedToolLabId = args.ToolId;
            Check(
                "selected Filter exposes its routed input/output and focused Tool Lab",
                workbench.SelectedRouteInputIds == workbench.Source.Id
                && workbench.SelectedRouteOutputId == filter.OutputEntityId
                && workbench.IsSelectedToolLabAvailable
                && workbench.OpenSelectedToolLabCommand.CanExecute(null),
                $"input={workbench.SelectedRouteInputIds}; output={workbench.SelectedRouteOutputId}; available={workbench.IsSelectedToolLabAvailable}");
            workbench.OpenSelectedToolLabCommand.Execute(null);
            Check("focused Tool Lab request preserves selected Filter", requestedToolLabId == "filter" && ReferenceEquals(workbench.SelectedPipelineStep, filter), requestedToolLabId ?? "(none)");

            var edge = AddTool(workbench, "Height Difference Edge");
            var edgeSelection = new ToolRecipeSelection(
                "selection.edge-search-roi",
                "Edge search ROI",
                ToolRecipeSelectionKinds.GridRectangle,
                workbench.Source.Id,
                workbench.Source.FrameId,
                binding,
                new ToolRecipeGridRectangle(0, 0, 2, 2),
                null,
                null);
            workbench.Selections.Add(edgeSelection);
            edge.InputEntityIdsText = $"{filter.OutputEntityId}; {edgeSelection.Id}";
            edge.Parameters.Single(parameter => parameter.Name == "ComparisonAxis").Value = "AcrossColumns";

            var firstLine = AddTool(workbench, "3D Line Fit");
            firstLine.InputEntityIdsText = edge.OutputEntityId;
            var secondLine = AddTool(workbench, "3D Line Fit");
            secondLine.InputEntityIdsText = edge.OutputEntityId;

            var corner = AddTool(workbench, "Line Intersection");
            corner.InputEntityIdsText = $"{firstLine.OutputEntityId}; {secondLine.OutputEntityId}";

            workbench.NewReferenceId = "reference.fixture-landmarks";
            workbench.NewReferenceName = "Fixture landmarks";
            workbench.NewReferenceKind = "Reference landmark set";
            workbench.AddReferenceCommand.Execute(null);

            var correspondence = AddTool(workbench, "Landmark Correspondence");
            var selectionSummaryLanguage = OpenVisionLanguageService.CurrentLanguage;
            try
            {
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                var englishSelectionSummary = workbench.SelectedStepTeachingSelectionSummary;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanSelectionSummary = workbench.SelectedStepTeachingSelectionSummary;
                Check(
                    "selected-step teaching-selection fallback localizes without creating a selection",
                    englishSelectionSummary == "No region is connected to this tool."
                    && koreanSelectionSummary == "\uC774 Tool\uC5D0 \uC5F0\uACB0\uB41C \uC601\uC5ED\uC774 \uC5C6\uC2B5\uB2C8\uB2E4."
                    && workbench.SelectedStepTeachingSelection is null,
                    $"en={englishSelectionSummary}; ko={koreanSelectionSummary}");
            }
            finally
            {
                OpenVisionLanguageService.SetLanguage(selectionSummaryLanguage, save: false);
            }
            var correspondenceSelection = new ToolRecipeSelection(
                "selection.fixture-correspondences",
                "Fixture correspondences",
                ToolRecipeSelectionKinds.LandmarkCorrespondenceSet,
                workbench.Source.Id,
                workbench.Source.FrameId,
                binding,
                null,
                null,
                [
                    new ToolRecipeLandmarkCorrespondence(edge.OutputEntityId, "fixture.p1", new ToolRecipeXyz(0, 0, 0), "frame.fixture"),
                    new ToolRecipeLandmarkCorrespondence(firstLine.OutputEntityId, "fixture.p2", new ToolRecipeXyz(1, 0, 0), "frame.fixture"),
                    new ToolRecipeLandmarkCorrespondence(secondLine.OutputEntityId, "fixture.p3", new ToolRecipeXyz(0, 1, 0), "frame.fixture"),
                    new ToolRecipeLandmarkCorrespondence(corner.OutputEntityId, "fixture.p4", new ToolRecipeXyz(0, 0, 1), "frame.fixture")
                ],
                new ToolRecipeLandmarkCorrespondenceDescriptor(
                    "frame.fixture",
                    "raw-height",
                    "Structural teaching fixture",
                    "R1",
                    "ExactlyFour",
                    "CurrentPublishedCornerAnchor",
                    "RequireNonDegenerateTetrahedra",
                    0.000001));
            workbench.Selections.Add(correspondenceSelection);
            correspondence.InputEntityIdsText = correspondenceSelection.Id;
            var affine = AddTool(workbench, "XYZ Affine Solve");
            affine.InputEntityIdsText = correspondence.OutputEntityId;
            var regrid = AddTool(workbench, "Re-grid Height Map");
            regrid.InputEntityIdsText = affine.OutputEntityId;
            var thicknessReferenceSelection = new OpenVisionLab.ThreeD.Core.ToolRecipeSelection(
                "selection.thickness-reference-roi", "Thickness Reference ROI", OpenVisionLab.ThreeD.Core.ToolRecipeSelectionKinds.GridRectangle,
                workbench.Source.Id, workbench.Source.FrameId, binding,
                new OpenVisionLab.ThreeD.Core.ToolRecipeGridRectangle(0, 0, 2, 2), null, null);
            var measurementSelection = new OpenVisionLab.ThreeD.Core.ToolRecipeSelection(
                "selection.measurement-roi", "Measurement ROI", OpenVisionLab.ThreeD.Core.ToolRecipeSelectionKinds.GridRectangle,
                workbench.Source.Id, workbench.Source.FrameId, binding,
                new OpenVisionLab.ThreeD.Core.ToolRecipeGridRectangle(0, 0, 2, 2), null, null);
            workbench.Selections.Add(thicknessReferenceSelection);
            workbench.Selections.Add(measurementSelection);
            var thickness = AddTool(workbench, "Thickness");
            thickness.ToolName = "Tab 1 Thickness";
            thickness.InputEntityIdsText = $"{workbench.Source.Id}; {thicknessReferenceSelection.Id}; {measurementSelection.Id}";
            thickness.Parameters.Single(parameter => parameter.Name == "MaximumThickness").Value = "120";
            workbench.DiscardSelectedStepParameterDraft();
            var limitsLanguage = OpenVisionLanguageService.CurrentLanguage;
            var committedLimits = thickness.Parameters.Select(parameter => (parameter.Name, parameter.Value)).ToArray();
            var outputCountBeforeInvalidDraft = workbench.DisplayedOutputs.Count;
            try
            {
                var invalidLimits = (ThicknessStepProperties)workbench.SelectedStepPropertyDraft!;
                invalidLimits.MinimumThickness = 121;
                invalidLimits.MaximumThickness = 120;
                workbench.MarkSelectedStepParameterDraftDirty();
                var acceptedInvalidLimits = workbench.TryApplySelectedStepParameterDraft(out var limitsError);
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                var koreanLimitsError = workbench.SelectedToolWorkspace.ParameterStatus;
                OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                Check("reversed thickness limits retain committed parameters and expose bilingual correction without execution",
                    !acceptedInvalidLimits && limitsError == "Thickness limits must be finite and ordered."
                    && koreanLimitsError == "두께 한계는 유한한 값 · 최소 ≤ 최대"
                    && workbench.SelectedToolWorkspace.ParameterStatus == "Finite thickness limits required · Minimum ≤ maximum"
                    && workbench.HasPendingStepParameterChanges && workbench.DisplayedOutputs.Count == outputCountBeforeInvalidDraft
                    && thickness.Parameters.Select(parameter => (parameter.Name, parameter.Value)).SequenceEqual(committedLimits),
                    $"accepted={acceptedInvalidLimits};raw={limitsError};Korean={koreanLimitsError};English={workbench.SelectedToolWorkspace.ParameterStatus}");
            }
            finally
            {
                workbench.DiscardSelectedStepParameterDraft();
                OpenVisionLanguageService.SetLanguage(limitsLanguage, save: false);
            }
            // 두께 기준면 최대 RMS(시안 B2): 선택 파라미터라서 비어 있으면 키가 없고, 값을 적용하면 들어가며, 비워 적용하면 키가 지워진다.
            // 판정 한계가 아니므로 이 값만 바꿔 적용해도 "값만 측정" 단계가 판정 단계로 바뀌지 않는다. 되돌리기는 키까지 복원한다.
            // 아래 뒤 검사에 영향이 없도록 마지막에 원래 값으로 되돌린다.
            var referenceFitName = OpenVisionLab.ThreeD.Core.ToolRecipeParameterContract.ThicknessMaximumReferenceFitRms;
            string? StoredReferenceFit() => thickness.Parameters.FirstOrDefault(parameter => parameter.Name == referenceFitName)?.Value;
            ThicknessStepProperties CurrentThicknessDraft() => (ThicknessStepProperties)workbench.SelectedStepPropertyDraft!;
            var measureOnlyBefore = thickness.AcceptanceLimitsConfigured;
            Check("a new Thickness has no reference-fit RMS limit and the editor shows it empty",
                StoredReferenceFit() is null && CurrentThicknessDraft().MaximumReferenceFitRms.Length == 0, $"stored={StoredReferenceFit() ?? "(none)"}");
            CurrentThicknessDraft().MaximumReferenceFitRms = "0.0005";
            workbench.MarkSelectedStepParameterDraftDirty();
            var smallLimitApplied = workbench.TryApplySelectedStepParameterDraft(out var smallLimitError);
            Check("a reference-fit RMS limit below 0.001 is rejected without changing the recipe",
                !smallLimitApplied && smallLimitError.Contains("0.001", StringComparison.Ordinal) && StoredReferenceFit() is null, smallLimitError);
            workbench.DiscardSelectedStepParameterDraft();
            CurrentThicknessDraft().MaximumReferenceFitRms = "0.05";
            workbench.MarkSelectedStepParameterDraftDirty();
            workbench.ApplySelectedStepParameterDraftCommand.Execute(null);
            Check("applying a reference-fit RMS limit stores it and records the change for undo",
                StoredReferenceFit() == "0.05" && CurrentThicknessDraft().MaximumReferenceFitRms == "0.05"
                && workbench.HasSelectedStepParameterHistory && workbench.SelectedStepLastAppliedChange.Contains("0.05", StringComparison.Ordinal),
                $"stored={StoredReferenceFit() ?? "(none)"};history={workbench.HasSelectedStepParameterHistory};last={workbench.SelectedStepLastAppliedChange}");
            Check("a reference-fit RMS limit alone does not turn a measure-only Thickness into a judged one",
                measureOnlyBefore == false && thickness.AcceptanceLimitsConfigured == measureOnlyBefore, $"before={measureOnlyBefore};after={thickness.AcceptanceLimitsConfigured}");
            CurrentThicknessDraft().MaximumReferenceFitRms = string.Empty;
            workbench.MarkSelectedStepParameterDraftDirty();
            workbench.ApplySelectedStepParameterDraftCommand.Execute(null);
            Check("clearing the limit removes the parameter instead of storing an empty value",
                StoredReferenceFit() is null && thickness.Parameters.All(parameter => parameter.Value.Length > 0) && CurrentThicknessDraft().MaximumReferenceFitRms.Length == 0,
                $"stored={StoredReferenceFit() ?? "(none)"};parameters={string.Join(",", thickness.Parameters.Select(parameter => parameter.Name))}");
            workbench.UndoSelectedStepParametersCommand.Execute(null);
            var restoredByUndo = StoredReferenceFit();
            workbench.UndoSelectedStepParametersCommand.Execute(null);
            Check("undo restores the cleared limit first and then removes the applied one",
                restoredByUndo == "0.05" && StoredReferenceFit() is null && thickness.Parameters.Select(parameter => (parameter.Name, parameter.Value)).SequenceEqual(committedLimits),
                $"afterFirstUndo={restoredByUndo ?? "(none)"};afterSecondUndo={StoredReferenceFit() ?? "(none)"}");
            var judgementBefore = thickness.AcceptanceLimitsConfigured;
            CurrentThicknessDraft().MaximumThickness = 130;
            workbench.MarkSelectedStepParameterDraftDirty();
            workbench.ApplySelectedStepParameterDraftCommand.Execute(null);
            Check("changing a thickness limit still starts judgement", judgementBefore == false && thickness.AcceptanceLimitsConfigured == true,
                $"before={judgementBefore};after={thickness.AcceptanceLimitsConfigured}");
            workbench.UndoSelectedStepParametersCommand.Execute(null);
            Check("the fixture is back to its committed Thickness parameters and judgement state",
                thickness.Parameters.Select(parameter => (parameter.Name, parameter.Value)).SequenceEqual(committedLimits) && thickness.AcceptanceLimitsConfigured == judgementBefore,
                string.Join(";", thickness.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}")));
            var warpage = AddTool(workbench, "Warpage");
            warpage.InputEntityIdsText = $"{workbench.Source.Id}; {measurementSelection.Id}";
            warpage.Parameters.Single(parameter => parameter.Name == "MaximumPeakToValley").Value = "80";
            AddTool(workbench, "Surface Match");

            workbench.ValidateTeachingRecipeCommand.Execute(null);
            Check(
                "whole Run is blocked while a special route is not an ordered adapter",
                !workbench.RunTeachingRecipeCommand.CanExecute(null),
                "Surface Match uses its dedicated experiment route in this 11-step fixture.");
            Check(
                "ordered entity routing validates",
                workbench.CanSaveTeachingRecipe
                && !workbench.IsTeachingRecipeExecutionReady
                && workbench.PipelineSteps.Count == 11,
                workbench.ValidationSummary);
            Check(
                "affine solve keeps its exact numerical contract without implicit execution",
                affine.ToolId == "xyz-affine-solve"
                && affine.Parameters.Single(parameter => parameter.Name == "SolvePolicy").Value == "ExactFourPartialPivot"
                && affine.Parameters.Any(parameter => parameter.Name == "MaximumConditionEstimate")
                && affine.Parameters.Any(parameter => parameter.Name == "ArithmeticResidualWarning"),
                string.Join(" | ", affine.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}")));

            var saved = workbench.TrySaveTeachingRecipe(recipePath, out var saveMessage);
            Check("save teaching JSON", saved && File.Exists(recipePath), saveMessage);
            Check("save clears modified state", saved && !workbench.IsDirty, workbench.RecipeStateSummary);
            workbench.SetC3DSource(sourcePath);
            Check("reloading the same source path preserves saved state", !workbench.IsDirty, workbench.RecipeStateSummary);

            var stored = ToolRecipeDocumentStore.Load(recipePath);
            Check(
                "saved document preserves the portable source, reference, steps, and parameters",
                stored.Name == "Fixture XYZ Affine Inspection"
                && stored.Source.Path == Path.GetFileName(sourcePath)
                && stored.References.Single().Id == "reference.fixture-landmarks"
                && stored.Steps.Count == 11
                && stored.Source.ContentSha256?.Length == 64
                && stored.Steps.Single(step => step.ToolId == "filter").Parameters.Single(parameter => parameter.Name == "KernelSize").Value == "5",
                $"steps={stored.Steps.Count}; source={stored.Source.Path}");

            var reopened = new ToolWorkbenchViewModel();
            var opened = reopened.TryOpenTeachingRecipe(recipePath, out var openMessage);
            Check(
                "reopen restores editable teaching graph",
                opened
                && !reopened.IsDirty
                && reopened.CanSaveTeachingRecipe
                && reopened.PipelineSteps.Count == 11
                && reopened.References.Single().Id == "reference.fixture-landmarks"
                && reopened.SelectedPipelineStep?.ToolName == "Filter",
                openMessage);
            Check(
                "recipe session owns reopened identity, lifecycle, and validation state",
                reopened.RecipeSession.SchemaVersion == reopened.RecipeSchemaVersion
                && reopened.RecipeSession.Name == reopened.RecipeName
                && reopened.RecipeSession.Path == reopened.RecipePath
                && reopened.RecipeSession.IsDirty == reopened.IsDirty
                && reopened.RecipeSession.StorageValidation.IsValid == reopened.CanSaveTeachingRecipe
                && reopened.RecipeSession.SourceBindingErrors.Count == 0,
                $"schema={reopened.RecipeSession.SchemaVersion}; path={reopened.RecipeSession.Path}; dirty={reopened.RecipeSession.IsDirty}; storageValid={reopened.RecipeSession.StorageValidation.IsValid}");
            Check(
                "step instance name survives save and reopen",
                reopened.PipelineSteps.Single(step => step.ToolId == "thickness").ToolName == "Tab 1 Thickness",
                reopened.PipelineSteps.Single(step => step.ToolId == "thickness").ToolName);

            var restoredFilter = reopened.PipelineSteps.Single(step => step.ToolId == "filter");
            restoredFilter.InputEntityIdsText = "missing.entity";
            Check("editing reopened recipe marks it modified", reopened.IsDirty, reopened.RecipeStateSummary);
            Check(
                "invalid entity route is blocked",
                !reopened.CanSaveTeachingRecipe
                && reopened.ValidationMessages.Any(message => message.Level == "Error" && message.Message.Contains("missing.entity", StringComparison.OrdinalIgnoreCase)),
                reopened.ValidationSummary);

            restoredFilter.InputEntityIdsText = reopened.Source.Id;
            Check("route correction restores save eligibility", reopened.CanSaveTeachingRecipe, reopened.ValidationSummary);

            var templatePath = Path.Combine(
                Environment.CurrentDirectory,
                "recipes",
                "c3d-xyz-affine-teaching-template.ov3d-teach.json");
            var template = new ToolWorkbenchViewModel();
            var templateOpened = template.TryOpenTeachingRecipe(templatePath, out var templateMessage);
            Check(
                "shipped legacy affine scaffold opens as a repairable draft but cannot execute with missing selection roles",
                templateOpened
                && template.CanSaveTeachingRecipe
                && !template.IsTeachingRecipeExecutionReady
                && template.PipelineSteps.Count == 17
                && File.Exists(template.Source.Path)
                && template.ValidationMessages.Any(item => item.Message.Contains(
                    "search-region",
                    StringComparison.Ordinal))
                && template.ValidationMessages.Any(item => item.Message.Contains(
                    "correspondences",
                    StringComparison.Ordinal)),
                templateOpened ? $"{template.Source.Path} | {template.ValidationSummary}" : templateMessage);

            if (templateOpened)
            {
                var healthCountTotal = template.RecipeHealthReadyCount
                    + template.RecipeHealthNeedsInputCount
                    + template.RecipeHealthNeedsSelectionCount
                    + template.RecipeHealthNeedsParametersCount
                    + template.RecipeHealthExecutionBlockedCount
                    + template.RecipeHealthStalePreviewCount
                    + template.RecipeHealthPublishedCount;
                Check(
                    "recipe health assigns every long-chain step to exactly one visible state",
                    template.RecipeHealthItems.Count == 17
                    && healthCountTotal == 17
                    && template.RecipeHealthItems.Select(item => item.Step.Id).Distinct(StringComparer.Ordinal).Count() == 17,
                    $"items={template.RecipeHealthItems.Count}; counts={healthCountTotal}; summary={template.RecipeHealthCountsPrimary} | {template.RecipeHealthCountsSecondary}");

                var templateFilter = template.PipelineSteps[0];
                var firstDependent = template.PipelineSteps[1];
                var originalFilterState = templateFilter.State;
                var originalDependentState = firstDependent.State;
                var kernel = templateFilter.Parameters.Single(parameter => parameter.Name == "KernelSize");
                var originalKernel = kernel.Value;
                ToolWorkbenchRecipeHealthCategory CategoryOf(ToolWorkbenchPipelineStepItem step) =>
                    template.RecipeHealthItems.Single(item => ReferenceEquals(item.Step, step)).Category;

                templateFilter.State = "Published";
                var publishedCategory = CategoryOf(templateFilter);
                templateFilter.State = "Preview stale";
                var staleCategory = CategoryOf(templateFilter);
                templateFilter.State = "Ready";
                var readyCategory = CategoryOf(templateFilter);
                firstDependent.State = originalDependentState;
                templateFilter.State = "Published";
                var dependentAfterPublished = CategoryOf(firstDependent);
                templateFilter.State = originalFilterState;
                var dependentWithoutPublishedInput = CategoryOf(firstDependent);
                kernel.Value = "2";
                templateFilter.State = "Ready";
                var parameterCategory = CategoryOf(templateFilter);
                kernel.Value = originalKernel;
                templateFilter.State = originalFilterState;
                firstDependent.State = originalDependentState;

                Check(
                    "recipe health distinguishes Ready, input, selection, parameters, execution blockers, stale Preview, and Published",
                    readyCategory == ToolWorkbenchRecipeHealthCategory.Ready
                    && dependentWithoutPublishedInput == ToolWorkbenchRecipeHealthCategory.NeedsInput
                    && dependentAfterPublished == ToolWorkbenchRecipeHealthCategory.NeedsSelection
                    && parameterCategory == ToolWorkbenchRecipeHealthCategory.NeedsParameters
                    && staleCategory == ToolWorkbenchRecipeHealthCategory.StalePreview
                    && publishedCategory == ToolWorkbenchRecipeHealthCategory.Published,
                    $"ready={readyCategory}; input={dependentWithoutPublishedInput}; selection={dependentAfterPublished}; parameters={parameterCategory}; stale={staleCategory}; published={publishedCategory}");

                var flowDiagnosticsLanguage = OpenVisionLanguageService.CurrentLanguage;
                try
                {
                    var dependentInputId = firstDependent.InputEntityIds.Single();
                    OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.English, save: false);
                    templateFilter.State = "Published";
                    var originalFirstDependentToolName = firstDependent.ToolName;
                    firstDependent.ToolName = originalFirstDependentToolName + " [localization-test]";
                    firstDependent.ToolName = originalFirstDependentToolName;
                    var englishInputPortDetail = firstDependent.InputPortDetail;
                    OpenVisionLanguageService.SetLanguage(OpenVisionLanguage.Korean, save: false);
                    var koreanInputPortDetail = firstDependent.InputPortDetail;
                    Check(
                        "flow diagnostics artifact state detail localizes without changing route identity",
                        englishInputPortDetail == $"{dependentInputId} | Published"
                        && koreanInputPortDetail == $"{dependentInputId} | {template.Localization.RecipeHealthPublished}"
                        && englishInputPortDetail != koreanInputPortDetail
                        && firstDependent.InputPortState == template.Localization.FlowPortReady
                        && firstDependent.InputEntityIds.Single() == dependentInputId,
                        $"en={englishInputPortDetail}; ko={koreanInputPortDetail}; state={firstDependent.InputPortState}; input={firstDependent.InputEntityIds.Single()}");
                }
                finally
                {
                    templateFilter.State = originalFilterState;
                    OpenVisionLanguageService.SetLanguage(flowDiagnosticsLanguage, save: false);
                }

                var beforeNavigationRecipe = string.Join(
                    "|",
                    template.PipelineSteps.Select(step =>
                        $"{step.Id}:{step.State}:{step.InputEntityIdsText}:{string.Join(',', step.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}"))}"));
                var beforeNavigationSource = $"{template.Source.Id}|{template.Source.Path}|{template.Source.FrameId}|{template.Source.Unit}";
                var beforeNavigationDirty = template.IsDirty;
                var beforeNavigationActionCount = template.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                var revealedRequirements = new List<string>();
                var navigationGuard = 0;
                while (template.NextRecipeHealthIssueCommand.CanExecute(null)
                       && navigationGuard++ < template.PipelineSteps.Count)
                {
                    template.NextRecipeHealthIssueCommand.Execute(null);
                    var revealed = template.SelectedRecipeHealthItem;
                    if (revealed is null
                        || !ReferenceEquals(revealed.Step, template.SelectedPipelineStep)
                        || string.IsNullOrWhiteSpace(revealed.Detail))
                    {
                        break;
                    }

                    revealedRequirements.Add(revealed.Step.Id);
                }

                var lastRequirementStep = template.SelectedPipelineStep;
                template.NextRecipeHealthIssueCommand.Execute(null);
                var nextDidNotWrap = ReferenceEquals(lastRequirementStep, template.SelectedPipelineStep);
                while (template.PreviousRecipeHealthIssueCommand.CanExecute(null)
                       && navigationGuard++ < template.PipelineSteps.Count * 2)
                {
                    template.PreviousRecipeHealthIssueCommand.Execute(null);
                }

                var firstRequirementStep = template.SelectedPipelineStep;
                template.PreviousRecipeHealthIssueCommand.Execute(null);
                var previousDidNotWrap = ReferenceEquals(firstRequirementStep, template.SelectedPipelineStep);
                var afterNavigationRecipe = string.Join(
                    "|",
                    template.PipelineSteps.Select(step =>
                        $"{step.Id}:{step.State}:{step.InputEntityIdsText}:{string.Join(',', step.Parameters.Select(parameter => $"{parameter.Name}={parameter.Value}"))}"));
                var afterNavigationSource = $"{template.Source.Id}|{template.Source.Path}|{template.Source.FrameId}|{template.Source.Unit}";
                var afterNavigationActionCount = template.RunLog.Count(item =>
                    item.Category is "Preview" or "Publish" or "Run");
                Check(
                    "requirement navigation is non-wrapping and reveals the owning step without execution or recipe mutation",
                    revealedRequirements.Count > 0
                    && revealedRequirements.Distinct(StringComparer.Ordinal).Count() == revealedRequirements.Count
                    && nextDidNotWrap
                    && previousDidNotWrap
                    && string.Equals(beforeNavigationRecipe, afterNavigationRecipe, StringComparison.Ordinal)
                    && string.Equals(beforeNavigationSource, afterNavigationSource, StringComparison.Ordinal)
                    && beforeNavigationDirty == template.IsDirty
                    && beforeNavigationActionCount == afterNavigationActionCount,
                    $"revealed={string.Join(',', revealedRequirements)}; nextNoWrap={nextDidNotWrap}; previousNoWrap={previousDidNotWrap}; dirty={beforeNavigationDirty}->{template.IsDirty}; actions={beforeNavigationActionCount}->{afterNavigationActionCount}");
            }
        }
        catch (Exception exception)
        {
            lines.Add($"FAIL | unexpected exception | {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            try
            {
                if (Directory.Exists(fixtureRoot))
                {
                    Directory.Delete(fixtureRoot, recursive: true);
                }
            }
            catch (IOException exception)
            {
                lines.Add($"FAIL | fixture cleanup | {exception.Message}");
            }
        }

        var reportDirectory = Path.GetDirectoryName(reportPath);
        if (!string.IsNullOrWhiteSpace(reportDirectory))
        {
            Directory.CreateDirectory(reportDirectory);
        }

        var succeeded = passed == total && total > 0 && !lines.Any(line => line.StartsWith("FAIL | unexpected exception", StringComparison.Ordinal));
        lines.Add($"Result: {(succeeded ? "Pass" : "Fail")} ({passed}/{total} checks)");
        File.WriteAllLines(reportPath, lines);
        summary = $"Tool Recipe teaching verification: {(succeeded ? "Pass" : "Fail")} ({passed}/{total} checks)";
        return succeeded;
    }

    private static ToolWorkbenchPipelineStepItem AddTool(ToolWorkbenchViewModel workbench, string name)
    {
        var tool = workbench.Tools.Single(tool => tool.Name == name);
        if (!workbench.AddSelectedToolCommand.CanExecute(tool))
        {
            throw new InvalidOperationException($"The '{name}' teaching tool cannot be added.");
        }

        workbench.AddSelectedToolCommand.Execute(tool);
        return workbench.SelectedPipelineStep
            ?? throw new InvalidOperationException($"The '{name}' teaching tool was not focused after being added.");
    }

    private static SourceQualityReport? WaitForSourceQuality(
        SourceQualityWorkspaceViewModel workspace)
    {
        if (workspace.Report is not null || workspace.HasError)
        {
            return workspace.Report;
        }

        var deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5);
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(10)
        };
        timer.Tick += (_, _) =>
        {
            if (workspace.Report is not null
                || workspace.HasError
                || DateTimeOffset.UtcNow >= deadline)
            {
                frame.Continue = false;
            }
        };
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }

        return workspace.Report;
    }
}
