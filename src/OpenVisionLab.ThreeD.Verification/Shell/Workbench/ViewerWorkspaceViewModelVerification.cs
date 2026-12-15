using System.ComponentModel;
using System.IO;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Verification.Shell.Workbench;

internal static class ViewerWorkspaceViewModelVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        var fullReportPath = Path.GetFullPath(reportPath);
        var reportDirectory = Path.GetDirectoryName(fullReportPath)!;
        Directory.CreateDirectory(reportDirectory);
        var lines = new List<string> { "OpenVisionLab 3D Viewer workspace presentation verification" };
        var passed = 0;
        var total = 0;

        void Check(string name, bool condition)
        {
            total++;
            if (condition)
            {
                passed++;
            }
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name}");
        }

        try
        {
            var session = new ViewerWorkspaceSession();
            var selection = new InspectionWorkspaceSelectionSession();
            selection.SynchronizeTool("step.viewer", "source.viewer", InspectionWorkspaceRegionRole.Selection, "roi.viewer", "output.original");
            var initialSelection = selection.Current;
            var localization = ThreeDLocalization.Shared;
            var sourceReady = false;
            var sourcePath = Path.Combine(reportDirectory, "missing-native-grid.c3d");
            IReadOnlyList<ToolWorkbenchRenderableC3DTarget> targets = [];
            (string A, string B, string C) compareSlots = ("output.a", "output.b", "output.c");
            (bool IsActive, string? Path) inspectionInput = (false, null);
            using var owner = new ViewerWorkspaceViewModel(
                session,
                selection,
                localization,
                () => (sourceReady, sourcePath),
                () => targets,
                () => compareSlots,
                _ => null,
                _ => false,
                () => { },
                () => inspectionInput);
            var notifications = new List<string?>();
            owner.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
            var commandNotifications = 0;
            owner.SplitViewerVerticallyCommand.CanExecuteChanged += (_, _) => commandNotifications++;

            Check("construction leaves source, selection, and layout unchanged",
                selection.Current == initialSelection && session.Layout == ViewerWorkspaceLayout.Single
                && session.MainContentId.Length == 0 && session.AuxiliaryContentId.Length == 0);
            compareSlots = (string.Empty, string.Empty, string.Empty);
            owner.RefreshOutputCompareSlots();
            Check("selected step can open A/B compare with both output slots empty",
                owner.ShowOutputCompareViewerCommand.CanExecute(null)
                && owner.CanShowOutputCompareViewer
                && owner.EffectiveMainViewerContentId.Length == 0
                && owner.EffectiveAuxiliaryViewerContentId.Length == 0);
            owner.ShowOutputCompareViewerCommand.Execute(null);
            Check("opening empty A/B compare changes only Viewer presentation",
                owner.IsOutputCompareViewerActive
                && owner.EffectiveViewerLayout == ViewerWorkspaceLayout.SplitVertical
                && owner.EffectiveMainViewerContentId.Length == 0
                && owner.EffectiveAuxiliaryViewerContentId.Length == 0
                && selection.Current == initialSelection
                && compareSlots == (string.Empty, string.Empty, string.Empty));
            owner.ShowOutputCompareViewerCommand.Execute(null);
            selection.ClearRecipeSelection();
            Check("empty A/B compare closes and disables without a selected inspection step",
                !owner.IsOutputCompareViewerActive
                && !owner.CanShowOutputCompareViewer
                && !owner.ShowOutputCompareViewerCommand.CanExecute(null)
                && session.Layout == ViewerWorkspaceLayout.Single);
            selection.SynchronizeTool(
                initialSelection.SelectedStepId,
                initialSelection.SelectedInputEntityId,
                initialSelection.ActiveRegionRole,
                initialSelection.SelectedRegionId,
                initialSelection.SelectedOutputEntityId);
            compareSlots = ("output.a", "output.b", "output.c");
            owner.RefreshOutputCompareSlots();
            Check("empty inputs disable auxiliary, native image, and camera commands",
                !owner.SplitViewerVerticallyCommand.CanExecute(null)
                && !owner.SplitViewerHorizontallyCommand.CanExecute(null)
                && !owner.PopOutViewerCommand.CanExecute(null)
                && !owner.OpenHeightImageCommand.CanExecute(null)
                && !owner.ToggleViewerCameraLinkCommand.CanExecute(null));

            ToolWorkbenchRenderableC3DTarget Target(string id, bool isSource = false, bool isDisplayable = true) =>
                new(id, id, "HeightField / raw-height", "Ready", sourcePath, id, isSource, isDisplayable, null, null);

            var allTargets = new[]
            {
                Target("output.a"), Target("source.viewer", isSource: true),
                Target("output.b"), Target("output.c"), Target("output.hidden", isDisplayable: false)
            };
            targets = allTargets;
            owner.ReconcileViewerWorkspaceContents();
            Check("projection includes only displayable catalog targets without mutating them",
                owner.ViewerWorkspaceCandidates.Select(item => item.Id)
                    .SequenceEqual(new[] { "output.a", "source.viewer", "output.b", "output.c" })
                && targets.Count == 5 && !targets[4].IsDisplayable);
            Check("reconciliation prefers source in main and compare slot B in auxiliary",
                owner.MainViewerContentId == "source.viewer" && owner.AuxiliaryViewerContentId == "output.b"
                && selection.Current == initialSelection && commandNotifications > 0);
            Check("candidate lookup preserves case-insensitive identity",
                owner.GetMainViewerCandidate("OUTPUT.A")?.Id == "output.a"
                && owner.GetViewerWorkspaceCandidate("OUTPUT.B")?.Id == "output.b");

            var workspaceItems = owner.ViewerWorkspaceCandidates;
            var mainItems = owner.MainViewerCandidates;
            targets = allTargets.Select(item => item with { }).ToArray();
            notifications.Clear();
            owner.ReconcileViewerWorkspaceContents();
            owner.RefreshInspectionDataView();
            Check("unchanged projection preserves both ItemsSource references across repeated notifications",
                ReferenceEquals(workspaceItems, owner.ViewerWorkspaceCandidates) && ReferenceEquals(mainItems, owner.MainViewerCandidates)
                && notifications.Contains(nameof(owner.ViewerWorkspaceCandidates)) && notifications.Contains(nameof(owner.MainViewerCandidates))
                && selection.Current == initialSelection);

            var first = allTargets[0];
            foreach (var (field, changed) in new[]
            {
                (nameof(first.Id), first with { Id = "OUTPUT.A" }),
                (nameof(first.DisplayName), first with { DisplayName = "Updated" }),
                (nameof(first.C3DPath), first with { C3DPath = sourcePath + ".new" }),
                (nameof(first.Contract), first with { Contract = "C3D" }),
                (nameof(first.State), first with { State = "Changed" }),
                (nameof(first.IsSource), first with { IsSource = true })
            })
            {
                targets = [changed, .. allTargets.Skip(1)];
                var main = owner.MainViewerCandidates;
                var workspace = owner.ViewerWorkspaceCandidates;
                Check($"a change to {field} refreshes both projections",
                    !ReferenceEquals(mainItems, main) && !ReferenceEquals(workspaceItems, workspace)
                    && new[] { main[0], workspace[0] }.All(item =>
                        item.Id == changed.Id && item.DisplayName == changed.DisplayName && item.SourcePath == changed.C3DPath
                        && item.Contract == changed.Contract && item.State == changed.State && item.IsSource == changed.IsSource));
                targets = allTargets;
                workspaceItems = owner.ViewerWorkspaceCandidates;
                mainItems = owner.MainViewerCandidates;
            }
            targets = allTargets.Reverse().ToArray();
            Check("candidate order changes refresh both projections",
                owner.ViewerWorkspaceCandidates[0].Id == "output.c" && owner.MainViewerCandidates[0].Id == "output.c");
            targets = allTargets;
            mainItems = owner.MainViewerCandidates;
            workspaceItems = owner.ViewerWorkspaceCandidates;

            sourceReady = true;
            Check("ready source with missing file does not expose native image", !owner.OpenHeightImageCommand.CanExecute(null));
            sourcePath = Path.Combine(reportDirectory, "native-grid-presence-only.fixture");
            File.WriteAllText(sourcePath, "Candidate availability fixture; not decoded or executed.");
            Check("native image is first auxiliary candidate and excluded from main candidates",
                owner.ViewerWorkspaceCandidates[0].Kind == ViewerWorkspaceCandidateKind.HeightImage
                && owner.ViewerWorkspaceCandidates[0].SourcePath == sourcePath
                && owner.MainViewerCandidates.All(item => item.Kind == ViewerWorkspaceCandidateKind.ThreeDArtifact)
                && owner.OpenHeightImageCommand.CanExecute(null));
            Check("adding only the native height image preserves the main ItemsSource",
                !ReferenceEquals(workspaceItems, owner.ViewerWorkspaceCandidates) && ReferenceEquals(mainItems, owner.MainViewerCandidates));
            session.SetLayout(ViewerWorkspaceLayout.Single);
            session.ResetContentPins();
            owner.SplitViewerVerticallyCommand.Execute(null);
            Check("opening split from single prefers native image without changing selected output",
                owner.IsSplitVerticalViewerLayout && owner.AuxiliaryViewerContentId == ViewerWorkspaceViewModel.HeightImageViewerContentId
                && selection.SelectedOutputEntityId == initialSelection.SelectedOutputEntityId
                && !owner.CanLinkViewerCameras && !owner.ToggleViewerCameraLinkCommand.CanExecute(null));

            owner.AuxiliaryViewerContentId = "OUTPUT.B";
            Check("pinning auxiliary output selects its stable identity and focuses auxiliary",
                owner.AuxiliaryViewerContentId == "output.b" && selection.SelectedOutputEntityId == "output.b"
                && session.FocusedSlotId == ViewerWorkspaceSession.AuxiliarySlotId
                && selection.FocusedViewerSlotId == ViewerWorkspaceSession.AuxiliarySlotId && owner.CanLinkViewerCameras);
            owner.MainViewerContentId = "output.a";
            Check("D45 an explicit Main source choice overrides the selected tool display without changing its input or output",
                owner.CanEditMainViewerPin && owner.EffectiveMainViewerContentId == "output.a"
                && selection.SelectedInputEntityId == initialSelection.SelectedInputEntityId
                && selection.SelectedOutputEntityId == "output.b");
            owner.ToggleViewerPaneMaximizedCommand.Execute(ViewerWorkspaceSession.AuxiliarySlotId);
            Check("D45 pane maximization preserves split layout, source pins and selected tool",
                owner.MaximizedViewerSlotId == ViewerWorkspaceSession.AuxiliarySlotId
                && session.Layout == ViewerWorkspaceLayout.SplitVertical
                && owner.MainViewerContentId == "output.a" && owner.AuxiliaryViewerContentId == "output.b"
                && selection.SelectedStepId == initialSelection.SelectedStepId);
            owner.ToggleViewerPaneMaximizedCommand.Execute(ViewerWorkspaceSession.AuxiliarySlotId);
            Check("D45 the same pane command restores display without repinning or executing",
                owner.MaximizedViewerSlotId.Length == 0 && session.Layout == ViewerWorkspaceLayout.SplitVertical
                && !owner.ToggleViewerPaneMaximizedCommand.CanExecute("viewer.unknown"));
            owner.MainViewerContentId = ViewerWorkspaceViewModel.HeightImageViewerContentId;
            owner.AuxiliaryViewerContentId = "output.missing";
            Check("main accepts only 3D candidates and invalid pins leave selection unchanged",
                owner.MainViewerContentId == "output.a" && owner.AuxiliaryViewerContentId == "output.b"
                && selection.SelectedOutputEntityId == "output.b");
            owner.ToggleViewerCameraLinkCommand.Execute(null);
            Check("camera command links two 3D viewers and updates presentation",
                owner.IsViewerCameraLinked && owner.ViewerCameraLinkLabel == localization.ViewerCameraUnlink
                && owner.ViewerCameraLinkSummary == localization.ViewerCameraLinked);
            owner.ToggleViewerCameraLinkCommand.Execute(null);
            Check("camera command unlinks reversibly", !owner.IsViewerCameraLinked && owner.CanLinkViewerCameras);

            owner.FocusViewerWorkspaceSlotCommand.Execute(ViewerWorkspaceSession.MainSlotId);
            owner.FocusViewerWorkspaceSlotCommand.Execute("viewer.unknown");
            Check("focus command validates slot and preserves output selection",
                session.IsMainFocused && selection.FocusedViewerSlotId == ViewerWorkspaceSession.MainSlotId
                && selection.SelectedOutputEntityId == "output.b"
                && !owner.FocusViewerWorkspaceSlotCommand.CanExecute("viewer.unknown"));
            owner.SplitViewerHorizontallyCommand.Execute(null);
            Check("horizontal layout preserves pinned content", owner.IsSplitHorizontalViewerLayout && owner.AuxiliaryViewerContentId == "output.b");
            owner.PopOutViewerCommand.Execute(null);
            Check("popout layout preserves pinned content", owner.IsPopOutViewerLayout && owner.AuxiliaryViewerContentId == "output.b");
            owner.ToggleViewerCameraLinkCommand.Execute(null);
            owner.SetSingleViewerLayoutCommand.Execute(null);
            Check("single layout disables camera link and restores main focus",
                owner.IsSingleViewerLayout && !owner.IsViewerCameraLinked && session.IsMainFocused
                && selection.FocusedViewerSlotId == ViewerWorkspaceSession.MainSlotId
                && !owner.FocusViewerWorkspaceSlotCommand.CanExecute(ViewerWorkspaceSession.AuxiliarySlotId));

            owner.ClearMainViewerPinCommand.Execute(null);
            owner.ClearAuxiliaryViewerPinCommand.Execute(null);
            owner.ReconcileViewerWorkspaceContents();
            Check("explicit clears survive catalog reconciliation",
                owner.MainViewerContentId.Length == 0 && owner.AuxiliaryViewerContentId.Length == 0
                && session.IsMainContentExplicitlyCleared && session.IsAuxiliaryContentExplicitlyCleared
                && !owner.ClearMainViewerPinCommand.CanExecute(null) && !owner.ClearAuxiliaryViewerPinCommand.CanExecute(null));
            owner.OpenHeightImageCommand.Execute(null);
            Check("explicit native image command reopens auxiliary without repinning main",
                owner.IsSplitVerticalViewerLayout && owner.AuxiliaryViewerContentId == ViewerWorkspaceViewModel.HeightImageViewerContentId
                && owner.MainViewerContentId.Length == 0 && session.IsAuxiliaryFocused);
            owner.MainViewerContentId = "output.a";
            owner.AuxiliaryViewerContentId = "output.b";
            targets = allTargets.Where(item => item.Id is not "output.a" and not "output.b").ToArray();
            owner.ReconcileViewerWorkspaceContents();
            Check("removed candidates retain stale pins and show unavailability",
                owner.MainViewerContentId == "output.a" && owner.AuxiliaryViewerContentId == "output.b"
                && owner.MainViewerSummary == $"{localization.ViewerPinnedUnavailable} | output.a"
                && owner.AuxiliaryViewerSummary == $"{localization.ViewerPinnedUnavailable} | output.b");
            targets = allTargets;
            owner.ReconcileViewerWorkspaceContents();
            Check("restored candidates resolve existing pins without substitution",
                owner.MainViewerSummary == "output.a | HeightField / raw-height"
                && owner.AuxiliaryViewerSummary == "output.b | HeightField / raw-height");

            sourceReady = false;
            compareSlots = ("output.a", "missing", "output.c");
            session.ResetContentPins();
            owner.ReconcileViewerWorkspaceContents();
            Check("missing compare B falls back to compare A", owner.AuxiliaryViewerContentId == "output.a");
            compareSlots = ("missing", "missing", "output.c");
            session.ResetContentPins();
            owner.ReconcileViewerWorkspaceContents();
            Check("missing compare A and B fall back to compare C", owner.AuxiliaryViewerContentId == "output.c");
            compareSlots = ("missing", "missing", "missing");
            session.ResetContentPins();
            owner.ReconcileViewerWorkspaceContents();
            Check("missing compare slots fall back to first available artifact", owner.AuxiliaryViewerContentId == "output.a");

            var inspectionPath = Path.Combine(reportDirectory, "inspection-display-only.c3d");
            File.WriteAllBytes(inspectionPath, [1]);
            var teachingPins = (session.MainContentId, session.AuxiliaryContentId, session.Layout);
            var teachingSummary = owner.MainViewerSummary;
            var teachingSelection = selection.Current;
            var teachingCandidates = owner.ViewerWorkspaceCandidates.Select(candidate => candidate.Id).ToArray();
            inspectionInput = (true, inspectionPath);
            owner.RefreshInspectionFileContext();
            Check("inspection input resolves both viewers without loading it as the authored source",
                owner.ViewerWorkspaceCandidates.Count == 2
                && owner.ViewerWorkspaceCandidates.All(candidate => candidate.SourcePath == inspectionPath && !candidate.IsSource)
                && owner.GetMainViewerCandidate(owner.EffectiveMainViewerContentId)?.SourcePath == inspectionPath
                && owner.GetViewerWorkspaceCandidate(owner.EffectiveAuxiliaryViewerContentId)?.SourcePath == inspectionPath
                && !owner.HasInspectionStep && !owner.CanShowOutputCompareViewer
                && owner.IsInspectionInputView && !owner.HasEffectiveSignedDeltaOutput);
            workspaceItems = owner.ViewerWorkspaceCandidates;
            mainItems = owner.MainViewerCandidates;
            owner.RefreshInspectionFileContext();
            Check("repeated inspection refresh preserves candidate references and teaching pins",
                ReferenceEquals(workspaceItems, owner.ViewerWorkspaceCandidates) && ReferenceEquals(mainItems, owner.MainViewerCandidates)
                && teachingPins == (session.MainContentId, session.AuxiliaryContentId, session.Layout));
            inspectionInput = (true, null);
            owner.RefreshInspectionFileContext();
            Check("empty inspection selection hides the teaching geometry and preserves teaching pins",
                owner.ViewerWorkspaceCandidates.Count == 0
                && !owner.HasEffectiveMainGeometry && owner.EffectiveAuxiliaryViewerContentId.Length == 0
                && teachingPins == (session.MainContentId, session.AuxiliaryContentId, session.Layout));
            inspectionInput = (true, Path.Combine(reportDirectory, "missing-inspection-input.c3d"));
            owner.RefreshInspectionFileContext();
            Check("missing inspection input cannot fall back to a teaching artifact", owner.ViewerWorkspaceCandidates.Count == 0);
            inspectionInput = (false, null);
            owner.RefreshInspectionFileContext();
            Check("returning to teaching restores its candidate and selection identities",
                owner.HasInspectionStep && owner.MainViewerSummary == teachingSummary
                && owner.ViewerWorkspaceCandidates.Select(candidate => candidate.Id).SequenceEqual(teachingCandidates)
                && teachingPins == (session.MainContentId, session.AuxiliaryContentId, session.Layout)
                && selection.Current == teachingSelection);

            owner.SetSingleViewerLayoutCommand.Execute(null);
            owner.SetInspectionDataViewCommand.Execute(ViewerInspectionDataView.InputOutput);
            Check("D90 non-readonly InputOutput does not widen auxiliary focus beyond Session.Single",
                owner.EffectiveViewerLayout == ViewerWorkspaceLayout.SplitVertical && session.Layout == ViewerWorkspaceLayout.Single
                && !owner.FocusViewerWorkspaceSlotCommand.CanExecute(ViewerWorkspaceSession.AuxiliarySlotId));
            owner.SetInspectionDataViewCommand.Execute(ViewerInspectionDataView.Input);
            compareSlots = ("output.a", "output.b", "output.c");
            foreach (var savedLayout in new[] { ViewerWorkspaceLayout.Single, ViewerWorkspaceLayout.SplitVertical, ViewerWorkspaceLayout.SplitHorizontal,
                ViewerWorkspaceLayout.Four, ViewerWorkspaceLayout.PopOut, ViewerWorkspaceLayout.HeightImageOnly })
            {
                session.SetLayout(savedLayout);
                var savedPins = (session.MainContentId, session.AuxiliaryContentId);
                owner.ShowOutputCompareViewerCommand.Execute(null);
                Check($"D90 {savedLayout} active compare preserves the Session split and A/B contract",
                    owner.IsOutputCompareViewerActive && session.Layout == ViewerWorkspaceLayout.SplitVertical
                    && owner.EffectiveViewerLayout == ViewerWorkspaceLayout.SplitVertical
                    && owner.EffectiveMainViewerContentId == compareSlots.A && owner.EffectiveAuxiliaryViewerContentId == compareSlots.B);
                inspectionInput = (true, null);
                owner.RefreshInspectionFileContext();
                var hasAuxiliarySlot = savedLayout is ViewerWorkspaceLayout.SplitVertical or ViewerWorkspaceLayout.SplitHorizontal
                    or ViewerWorkspaceLayout.PopOut or ViewerWorkspaceLayout.Four;
                Check($"D90 {savedLayout} readonly return preserves saved layout and visible auxiliary focus",
                    !owner.IsOutputCompareViewerActive && session.Layout == ViewerWorkspaceLayout.SplitVertical
                    && owner.EffectiveViewerLayout == savedLayout
                    && owner.IsSingleViewerLayout == (savedLayout == ViewerWorkspaceLayout.Single)
                    && owner.IsSplitVerticalViewerLayout == (savedLayout == ViewerWorkspaceLayout.SplitVertical)
                    && owner.FocusViewerWorkspaceSlotCommand.CanExecute(ViewerWorkspaceSession.AuxiliarySlotId) == hasAuxiliarySlot
                    && owner.ToggleViewerPaneMaximizedCommand.CanExecute(ViewerWorkspaceSession.AuxiliarySlotId)
                        == (savedLayout is ViewerWorkspaceLayout.SplitVertical or ViewerWorkspaceLayout.SplitHorizontal or ViewerWorkspaceLayout.Four or ViewerWorkspaceLayout.HeightImageOnly));
                inspectionInput = (false, null);
                owner.RefreshInspectionFileContext();
                Check($"D90 {savedLayout} Teach reentry retains active A/B and saved pins",
                    owner.IsOutputCompareViewerActive && owner.EffectiveViewerLayout == ViewerWorkspaceLayout.SplitVertical
                    && owner.EffectiveMainViewerContentId == compareSlots.A && owner.EffectiveAuxiliaryViewerContentId == compareSlots.B
                    && savedPins == (session.MainContentId, session.AuxiliaryContentId));
                owner.EndOutputCompareViewerCommand.Execute(null);
                Check($"D90 {savedLayout} explicit comparison end restores the original session layout",
                    !owner.IsOutputCompareViewerActive && session.Layout == savedLayout && owner.EffectiveViewerLayout == savedLayout);
            }
            session.SetLayout(ViewerWorkspaceLayout.Single);
            owner.ShowOutputCompareViewerCommand.Execute(null);
            owner.SplitViewerHorizontallyCommand.Execute(null);
            Check("D90 explicit horizontal layout exits compare and applies the chosen layout",
                !owner.IsOutputCompareViewerActive && session.Layout == ViewerWorkspaceLayout.SplitHorizontal && owner.IsSplitHorizontalViewerLayout);
            owner.ShowOutputCompareViewerCommand.Execute(null);
            inspectionInput = (true, null);
            owner.RefreshInspectionFileContext();
            owner.SetSingleViewerLayoutCommand.Execute(null);
            Check("D90 explicit Single in readonly exits suspended compare and applies Single",
                !owner.IsOutputCompareViewerActive && session.Layout == ViewerWorkspaceLayout.Single && owner.IsSingleViewerLayout
                && !owner.FocusViewerWorkspaceSlotCommand.CanExecute(ViewerWorkspaceSession.AuxiliarySlotId));
            inspectionInput = (false, null);
            owner.RefreshInspectionFileContext();

            notifications.Clear();
            var beforeLocalizationSelection = selection.Current;
            owner.RefreshLocalization(new PropertyChangedEventArgs(nameof(ThreeDLocalization.HeightImage)));
            Check("localization refresh notifies all translated presentation properties without selection changes",
                new[]
                {
                    nameof(owner.ViewerWorkspaceLayoutSummary), nameof(owner.MainViewerSummary), nameof(owner.AuxiliaryViewerSummary),
                    nameof(owner.MainViewerCandidates), nameof(owner.ViewerWorkspaceCandidates),
                    nameof(owner.ViewerCameraLinkLabel), nameof(owner.ViewerCameraLinkSummary)
                }.All(notifications.Contains) && selection.Current == beforeLocalizationSelection);
            notifications.Clear();
            owner.RefreshLocalization(new PropertyChangedEventArgs("UnrelatedCaption"));
            Check("unrelated localization properties do not refresh viewer bindings", notifications.Count == 0);
            owner.SynchronizeViewerWorkspaceFocus(ViewerWorkspaceSession.MainSlotId);
            Check("incoming focus synchronization changes only viewer focus", session.IsMainFocused && selection.Current == beforeLocalizationSelection);
            Check("all presentation commands preserve authored tool, input, and region identities",
                selection.SelectedStepId == initialSelection.SelectedStepId
                && selection.SelectedInputEntityId == initialSelection.SelectedInputEntityId
                && selection.SelectedRegionId == initialSelection.SelectedRegionId
                && selection.ActiveRegionRole == initialSelection.ActiveRegionRole);
            notifications.Clear();
            owner.Dispose();
            owner.Dispose();
            session.PinMainContent("output.after-dispose");
            session.SetLayout(ViewerWorkspaceLayout.PopOut);
            Check("owner disposal detaches session presentation notifications", notifications.Count == 0);
        }
        catch (Exception exception)
        {
            total++;
            lines.Add($"FAIL | unexpected exception | {exception}");
        }

        var success = total > 0 && passed == total;
        summary = $"ViewerWorkspaceViewModel|pass={success}|checks={passed}/{total}|report={fullReportPath}";
        lines.Insert(1, summary);
        File.WriteAllLines(fullReportPath, lines);
        return success;
    }
}
