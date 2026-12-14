using System.ComponentModel;
using System.Text.RegularExpressions;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

namespace OpenVisionLab.ThreeD.Shell;

/// <summary>
/// Shared, view-only language surface for the 3D Studio authoring UI.
/// The OpenVisionLab localization catalog owns persistence and language changes.
/// </summary>
public sealed class ThreeDLocalization : INotifyPropertyChanged
{
    private static readonly string[] PropertyNames =
    [
        nameof(StudioSubtitle), nameof(Teach), nameof(RecipeWorkbench), nameof(Calibrate), nameof(RecipeManager), nameof(RecipeCenter), nameof(ToolLabs),
        nameof(CalibrationOverview), nameof(CalibrationHeightCalibration), nameof(CalibrationSensorAlignment),
        nameof(CalibrationRepeatability), nameof(CalibrationHistory), nameof(CalibrationRunLog),
        nameof(CalibrationProfileHistory), nameof(CalibrationTransform), nameof(CalibrationComingSoon),
        nameof(CalibrationSoonShort), nameof(CalibrationComingSoonToolTip), nameof(CalibrationProfileLifecycleComingSoon),
        nameof(AdvancedLayout), nameof(Language), nameof(OpenRecipeManagerToolTip), nameof(OpenToolLabsToolTip),
        nameof(OpenAdvancedToolTip), nameof(Filter), nameof(HeightDifferenceEdge), nameof(TwoPointLine),
        nameof(ThreePointPlane), nameof(DatumPlaneDeviation), nameof(LineIntersection), nameof(LandmarkCorrespondence),
        nameof(XYZAffineSolve), nameof(XYZAffineApply), nameof(RegridHeightMap), nameof(AlignmentStatusFormat),
        nameof(AlignmentLegacyStatusFormat), nameof(AlignmentNotTaught), nameof(ToolboxAndEntities), nameof(ToolLibrary), nameof(ToolLibraryHint),
        nameof(ToolSearch), nameof(AllTools), nameof(CompactToolLibrary), nameof(RecipeFlow), nameof(CompactRecipeFlow), nameof(FilterOptionalHint),
        nameof(RecipeHealth), nameof(RecipeHealthSummaryFormat), nameof(RecipeHealthCountsPrimaryFormat), nameof(RecipeHealthCountsSecondaryFormat),
        nameof(RecipeHealthReady), nameof(RecipeHealthNeedsInput), nameof(RecipeHealthNeedsSelection), nameof(RecipeHealthNeedsParameters), nameof(RecipeHealthExecutionBlocked), nameof(RecipeHealthStalePreview), nameof(RecipeHealthPublished),
        nameof(RecipeHealthReadyDetail), nameof(RecipeHealthStalePreviewDetail), nameof(RecipeHealthPublishedDetail), nameof(RecipeHealthNoStep), nameof(RecipeHealthNoStepDetail),
        nameof(RecipeHealthStepTitleFormat), nameof(RecipeHealthSelectionRequiredFormat), nameof(RecipeHealthDualRoiRequiredFormat), nameof(RecipeHealthExecutionBlockedDetailFormat), nameof(RecipeHealthReferenceSamplesBlockedFormat), nameof(RecipeHealthMeasurementSamplesBlockedFormat), nameof(RecipeHealthGridRectangle), nameof(RecipeHealthPointSetFormat), nameof(RecipeHealthLandmarkSet),
        nameof(PreviousRequirement), nameof(NextRequirement),
        nameof(AddSelectedStep), nameof(AddToolFromCatalog), nameof(AddToolFromCatalogToolTip),
        nameof(ProposedToolRoute), nameof(ProposedToolRouteFormat), nameof(ProposedToolRouteUnavailableFormat), nameof(SpecialExperimentToolRouteDetail), nameof(ReviewOnlyToolRouteDetail), nameof(Viewer),
        nameof(ViewerLayout), nameof(ViewerSingle), nameof(ViewerSplitVertical), nameof(ViewerSplitHorizontal),
        nameof(ViewerPopOut), nameof(ViewerMainSlot), nameof(ViewerAuxiliarySlot), nameof(ViewerAuxiliaryOutput),
        nameof(ViewerAuxiliaryNoOutput), nameof(ViewerMainNoOutput), nameof(ViewerPinnedUnavailable),
        nameof(ViewerClearPin), nameof(ViewerPresentationOnly), nameof(ViewerPopOutTitle),
        nameof(ViewerReturnToSingle), nameof(ViewerCameraLink), nameof(ViewerCameraUnlink),
        nameof(ViewerCameraLinked), nameof(ViewerCameraLinkSummary), nameof(ViewerCameraLinkUnavailable),
        nameof(ViewerPalette), nameof(ViewerDiagnosticChannel), nameof(ViewerOverlays),
        nameof(ViewerSelectionOverlay), nameof(ViewerResultOverlay), nameof(ViewerMeasurementOverlay),
        nameof(ViewerAutoHeightRange), nameof(ViewerHeightRangeMinimum), nameof(ViewerHeightRangeMaximum),
        nameof(ViewerHeightRangeMinimumDecrease), nameof(ViewerHeightRangeMinimumIncrease), nameof(ViewerHeightRangeMaximumDecrease), nameof(ViewerHeightRangeMaximumIncrease),
        nameof(HeightImage), nameof(OpenHeightImage), nameof(HeightImageLoading),
        nameof(HeightImageUnavailable), nameof(HeightImageFit), nameof(HeightImageActualPixels),
        nameof(HeightImageZoomOut), nameof(HeightImageZoomIn),
        nameof(HeightImageCoordinateHint), nameof(HeightImagePanZoomHint), nameof(HeightImageViewOnly),
        nameof(HeightImageMissingValue), nameof(HeightImagePalette), nameof(HeightImagePaletteHeight),
        nameof(HeightImagePaletteGrayscale), nameof(HeightImagePaletteThermal), nameof(HeightImagePaletteMonochrome),
        nameof(HeightImageAutoRange), nameof(HeightImageManualRange), nameof(HeightImageAutoRangeToolTip),
        nameof(HeightImageRangeMinimum), nameof(HeightImageRangeMaximum), nameof(HeightImageApplyRange),
        nameof(HeightImageApplyRangeToolTip), nameof(HeightImageRangeInvalid),
        nameof(HeightImageInvalidOverlay), nameof(HeightImageInvalidOverlayToolTip),
        nameof(HeightImageInvalidOverlayLegend), nameof(HeightImageInvalidOverlayHidden),
        nameof(HeightImageInvalidOverlayUnavailable),
        nameof(HeightImageViewOnlyShort),
        nameof(HeightImageRoiEditing), nameof(HeightImageRoiDrawHint),
        nameof(HeightImageRoiReviewHint), nameof(HeightImageRoiSelectHint),
        nameof(HeightImageRoiApply), nameof(HeightImageRoiDelete),
        nameof(SharedHeightCursor), nameof(HeightImageCursorFromHeightImage),
        nameof(HeightImageCursorFromThreeD),
        nameof(SourceQuality), nameof(OpenSourceQuality),
        nameof(SourceQualityLoading), nameof(SourceQualityUnavailable), nameof(SourceQualityReady),
        nameof(SourceQualityError), nameof(SourceQualityHint), nameof(SourceQualityViewOnly),
        nameof(SourceQualityGridDiagnostics), nameof(SourceQualityGridDiagnosticsSummaryFormat),
        nameof(SourceAcquisitionProvenanceTitle),
        nameof(SourceAcquisitionState),
        nameof(SourceAcquisitionEvidence), nameof(SourceAcquisitionLimitations),
        nameof(SourceAcquisitionLimitationsHint), nameof(SourceAcquisitionFlagReflective),
        nameof(SourceAcquisitionFlagTransparent), nameof(SourceAcquisitionFlagTextureless),
        nameof(SourceAcquisitionFlagClipped), nameof(SourceAcquisitionFlagLowCoverage),
        nameof(SourceAcquisitionAvailable), nameof(SourceAcquisitionUnavailable),
        nameof(SourceAcquisitionDirectionTitle), nameof(SourceAcquisitionDirectionState),
        nameof(SourceAcquisitionDirectionAvailable), nameof(SourceAcquisitionDirectionUnavailable),
        nameof(SourceAcquisitionDirectionConvention), nameof(SourceAcquisitionDirectionFrame),
        nameof(SourceAcquisitionDirectionVector), nameof(SourceAcquisitionDirectionInvalid),
        nameof(SourceAcquisitionDirectionPersisted), nameof(SourceAcquisitionDirectionFallback),
        nameof(SourceAcquisitionDefaultEvidence), nameof(SourceAcquisitionDefaultLimitations), nameof(SourceAcquisitionLimitationDetails),
        nameof(SourceAcquisitionApply), nameof(SourceAcquisitionReset),
        nameof(SourceAcquisitionEvidenceRequired), nameof(SourceAcquisitionLimitationsRequired),
        nameof(SourceAcquisitionReady),
        nameof(SourceAcquisitionPersisted), nameof(SourceAcquisitionFallback),
        nameof(SourceAcquisitionBoundary),
        nameof(CurrentSourceQualitySummaryFormat), nameof(CurrentSourceQualityDetailFormat),
        nameof(InputNeedsReview), nameof(CheckingInput),
        nameof(ThicknessRepeatGrid), nameof(RepeatAsGrid),
        nameof(ThicknessRepeatReady), nameof(ThicknessRepeatUnavailable),
        nameof(ThicknessRepeatColumns), nameof(ThicknessRepeatRows), nameof(ThicknessRepeatColumnPitch),
        nameof(ThicknessRepeatRowPitch), nameof(ThicknessRepeatNamePattern),
        nameof(ThicknessRepeatReviewFormat), nameof(ApplyThicknessRepeat),
        nameof(CancelThicknessRepeat), nameof(ThicknessGroupFormat), nameof(StepParameters),
        nameof(PipelineValidation), nameof(ValidationSourceCorrectionsFormat), nameof(ValidationStaleSourceSelectionsFormat),
        nameof(ValidationRecipeStructurallyValid), nameof(ValidationRecipeValidWithWarningsFormat),
        nameof(ValidationTeachingCorrectionsFormat), nameof(ValidationTeachingStructuralCorrectionsFormat),
        nameof(RunRecord), nameof(RunRecordTitle), nameof(RunRecordDetail),
        nameof(RunRecordOpen), nameof(RunRecordOpenCurrent), nameof(RunRecordOpenHtml), nameof(RunRecordOpenCsv),
        nameof(RunRecordOpenFolder), nameof(RunRecordExport), nameof(SupportBundleExport),
        nameof(SupportBundlePrivacyNotice), nameof(SupportBundleToolTip),
        nameof(RunRecordRecent), nameof(RunRecordOpenRecent), nameof(RunRecordCompareRecent),
        nameof(RunRecordComparisonTitle), nameof(RunRecordComparisonDetail),
        nameof(RunRecordSummaryFormat), nameof(RunRecordThresholdCorrection),
        nameof(RunRecordThresholdCorrectionDetail), nameof(RunRecordOpenFailed),
        nameof(RunRecordExportedFormat), nameof(SupportBundleExportedFormat), nameof(ResultsWorkspaceTitle),
        nameof(ResultsWorkspaceRunResultTitle), nameof(ResultsWorkspaceNoRun),
        nameof(ResultsWorkspaceItemColumn), nameof(ResultsWorkspaceDecisionColumn),
        nameof(ResultsWorkspaceValueColumn), nameof(ResultsWorkspaceUnitColumn),
        nameof(ResultsWorkspaceLimitsColumn), nameof(ResultsWorkspaceReasonColumn),
        nameof(ResultsWorkspaceDetail), nameof(ResultsWorkspaceRunRecord),
        nameof(ResultsWorkspaceOutputCompare), nameof(ResultsWorkspaceReports),
        nameof(ResultsWorkspaceReportsDetail), nameof(ResultsWorkspaceAdvanced),
        nameof(ResultsWorkspaceImmutable), nameof(ResultsOperatorSummaryTitle),
        nameof(ResultsValueValidityTitle), nameof(ResultsOperatorDecision), nameof(ResultsOperatorAffectedSteps),
        nameof(ResultsOperatorNextAction),
        nameof(ValidationSet), nameof(ValidationSetTitle), nameof(ValidationSetDetail),
        nameof(ValidationSetAddSamples), nameof(ValidationSetAddCurrentInput), nameof(ValidationSetRunAll),
        nameof(ValidationSetRunAllHint), nameof(ValidationSetClear),
        nameof(ValidationSetSamples), nameof(ValidationSetSelectedRecord), nameof(ValidationSetNoSamples),
        nameof(ValidationSetNoSelection), nameof(ValidationSetFile), nameof(ValidationSetDuration),
        nameof(ValidationSetCoverage), nameof(ValidationSetFilterAll), nameof(ValidationSetFilterPass),
        nameof(ValidationSetFilterFail), nameof(ValidationSetFilterError), nameof(ValidationSetPreviousIssue),
        nameof(ValidationSetNextIssue), nameof(ValidationSetOpenComparison), nameof(ValidationSetCancel),
        nameof(ValidationSetMetrics), nameof(ValidationSetOverlays), nameof(ValidationSetNoMetrics),
        nameof(ValidationSetNoOverlays), nameof(ValidationSetComparisonHint),
        nameof(ValidationSetRole), nameof(ValidationSetExpectedRole), nameof(ValidationSetRunState),
        nameof(ValidationSetWorkflowGuide), nameof(ValidationSetMeaningGuide),
        nameof(ValidationSetSelectedExpectedRole), nameof(ValidationSetRoleGood), nameof(ValidationSetRoleBad),
        nameof(ValidationSetRoleHeldOut), nameof(ValidationSetRoleGoodAccessible), nameof(ValidationSetRoleBadAccessible),
        nameof(ValidationSetRoleHeldOutAccessible),
        nameof(ValidationSetLabeledEvidence),
        nameof(ValidationSetScope), nameof(ValidationSetOwner), nameof(ValidationSetMetric),
        nameof(ValidationSetThresholdCandidates), nameof(ValidationSetThresholdReadOnly),
        nameof(ValidationSetThresholdAssistant), nameof(ValidationSetThresholdAnalyze),
        nameof(ValidationSetThresholdPropose), nameof(ValidationSetThresholdReviewStage),
        nameof(ValidationSetThresholdApplyStage),
        nameof(ValidationSetThresholdReview), nameof(ValidationSetThresholdCancelReview),
        nameof(ValidationSetThresholdApplyDraft), nameof(ValidationSetThresholdRevalidateDevelopment),
        nameof(ValidationSetThresholdReplayHeldOut),
        nameof(ValidationWorkspaceSamples), nameof(ValidationWorkspaceResults),
        nameof(ValidationWorkspaceFailures), nameof(ValidationWorkspaceThresholds),
        nameof(ValidationWorkspaceHeldOut), nameof(ValidationWorkspaceOpenInTeach),
        nameof(ValidationWorkspaceOpenInTeachHint), nameof(ValidationFailureSummaryTitle),
        nameof(ValidationFailureSample), nameof(ValidationFailureRule),
        nameof(ValidationFailureReason), nameof(ValidationFailureNextAction),
        nameof(ValidationFailureNextActionDetail),
        nameof(ValidationSetLimits), nameof(ValidationSetCorrect), nameof(ValidationSetErrors),
        nameof(ValidationSetFalseAccept), nameof(ValidationSetFalseReject),
        nameof(ValidationSetExpected), nameof(ValidationSetPredicted), nameof(ValidationSetDecision),
        nameof(ColumnEvidence), nameof(SessionLog), nameof(WorkbenchApplicationLogRetention), nameof(HeightProfile), nameof(FitDiagnostics),
        nameof(IntersectionEvidence), nameof(CorrespondenceEvidence), nameof(OutputCompare), nameof(OutputCompareTitle),
        nameof(OutputCompareDetail), nameof(OutputCompareNoSelection), nameof(OutputComparePinnedOutput),
         nameof(OutputCompareSourceBaseline), nameof(OutputCompareQualityDeltaSummaryFormat), nameof(OutputCompareQualityDeltaUnavailable),
        nameof(OutputComparePreparationQualitySummaryFormat), nameof(OutputCompareOutliersNotEvaluated), nameof(RoiCropQualityDeltaEvidence), nameof(LevelSurfaceQualityDeltaEvidence), nameof(DomainMaskQualityDeltaEvidence), nameof(RemoveOutlierQualityDeltaEvidence), nameof(FilterQualityDeltaEvidence), nameof(OutputCompareSourceIdentityRetained), nameof(DomainMaskReducedDetail), nameof(DomainMaskArtifactDetailFormat), nameof(SourceArtifactReadyDetailFormat), nameof(ConnectedRegionArtifactDetailFormat), nameof(EditableRegionArtifactDetailFormat), nameof(RemoveOutlierArtifactDetailFormat), nameof(RoiCropArtifactDetailFormat), nameof(LevelSurfaceArtifactDetailFormat), nameof(FilterArtifactDetailFormat), nameof(HeightThresholdArtifactDetailFormat), nameof(HeightDifferenceEdgeArtifactDetailFormat), nameof(LineFitArtifactDetailFormat), nameof(TwoPointLineArtifactDetailFormat), nameof(ThreePointPlaneArtifactDetailFormat), nameof(DatumPlaneDeviationArtifactDetailFormat), nameof(LineIntersectionArtifactDetailFormat), nameof(LandmarkCorrespondenceArtifactDetailFormat), nameof(XyzAffineSolveArtifactDetailFormat), nameof(XyzAffineApplyArtifactDetailFormat), nameof(RegridHeightFieldArtifactDetailFormat), nameof(MeasurementArtifactDetailFormat), nameof(FlowMap), nameof(FlowMapTitle),
        nameof(DisplayedOutputs), nameof(DisplayedOutputsTitle), nameof(DisplayedOutputsDetail),
        nameof(DisplayedOutputsNoViewerSelection), nameof(CurrentViewerDisplay), nameof(DisplayedInViewer),
        nameof(ShowInViewer), nameof(PinToCompare), nameof(FocusStep), nameof(DisplayedOutputsSummaryFormat),
         nameof(DisplayableC3DData), nameof(DisplayableHeightImageData), nameof(EvidenceOnlyOutput), nameof(NoCurrentDisplayableOutput), nameof(PinnedSlotsFormat),
        nameof(FlowMapDetail), nameof(FlowMapReadOnly), nameof(FlowMapInput), nameof(FlowMapOutput),
        nameof(FlowMapPortState), nameof(FlowMapEmptyHint), nameof(Problems), nameof(ProblemsTitle),
        nameof(ProblemsDetail), nameof(ProblemsSummaryFormat), nameof(ProblemsRouteChecks),
        nameof(ProblemsValidationMessages), nameof(ProblemsEmptyHint), nameof(FlowPortReady),
        nameof(FlowPortWaitingForUpstream), nameof(FlowPortStale), nameof(FlowPortUnresolved), nameof(FlowPortIncompatible),
        nameof(FlowPortDeclared), nameof(FlowPortCurrent), nameof(FlowPortNoInputDetail), nameof(PipelineEmptyHint),
        nameof(FlowPortUnresolvedDetailFormat), nameof(FlowPortWaitingDetailFormat),
        nameof(FlowPortStaleDetailFormat), nameof(FlowPortDeclaredDetailFormat),
        nameof(FlowPortCurrentDetailFormat), nameof(FlowPortIncompatibleDetailFormat),
        nameof(FlowConnectionIdle), nameof(FlowConnectionEmpty), nameof(FlowConnectionChooseInputFormat),
        nameof(FlowConnectionSaved), nameof(FlowConnectionAlreadyConnected), nameof(FlowConnectionRejected),
        nameof(FlowConnectionCancelled), nameof(FlowConnectionCancel), nameof(FlowConnectionOutputPort),
        nameof(FlowConnectionOutputPortHelp), nameof(FlowConnectionInputPort), nameof(FlowConnectionInputPortHelp),
        nameof(RecipeSource),
        nameof(RecipeNavigator), nameof(CompatibleToolCatalogTitle),
        nameof(CompatibleToolCatalogSummaryFormat), nameof(CompatibleToolCatalogEmpty), nameof(SelectCompatibleTool),
        nameof(AddCompatibleTool), nameof(AddCompatibleToolToolTip), nameof(CompatibleToolBlockerLabel),
        nameof(CompatibleToolBlocked),
        nameof(CompatibleToolBlockerDetailFormat), nameof(RepairRoute), nameof(RepairRouteToolTip),
        nameof(AddInspectionStep), nameof(StepProperties), nameof(NoRecipeStepSelected),
        nameof(NoRecipeStepSelectedDetail), nameof(NoTaughtStepSelected), nameof(SelectedPipelineStepTitleFormat), nameof(RecipePipelineTeachReview), nameof(Validate), nameof(MoveUp),
        nameof(MoveDown), nameof(Remove), nameof(ColumnNumber), nameof(ColumnTool), nameof(ColumnInputs),
        nameof(ColumnTypedOutput), nameof(ColumnState), nameof(Preview), nameof(Run), nameof(Publish), nameof(PublishHelpText), nameof(RunAllHelpText), nameof(SelectInspectionTool), nameof(Cancel),
        nameof(SelectedPaletteItem), nameof(Input), nameof(Output), nameof(ParameterAdapter), nameof(Inputs),
        nameof(InputParameterOutputSummary), nameof(TypedParameters), nameof(StepAdapterNoStepSelected),
        nameof(StepAdapterPartiallySupported), nameof(StepAdapterReady), nameof(StepAdapterReadyUnmappedFormat),
        nameof(StepParameterSelectTypedTool), nameof(StepParameterUnsupportedEditor), nameof(StepParameterMatchesRecipe),
        nameof(StepParameterPendingChanges),

        nameof(SelectedToolExampleLabel), nameof(SelectedToolExpectedOverlayLabel), nameof(SelectedToolEmptyExample), nameof(SelectedToolEmptyExpectedOverlay), nameof(SelectedToolStateLabel),
        nameof(SelectedToolOutputPolicyLabel), nameof(OutputEnabled), nameof(OutputDisabled),
        nameof(Discard), nameof(ApplyParameters), nameof(Produces), nameof(OutputEntity),
        nameof(ExpectedData), nameof(InputEntities), nameof(SelectedRoute),
        nameof(OpenSelectedToolLab), nameof(ToolLabReview), nameof(ToolLabReviewDetail),
        nameof(ShowInput), nameof(TeachingSelections), nameof(ThicknessRoiTeaching), nameof(ThicknessRoiTeachingDetail),
        nameof(ThicknessRoiReadyDetail), nameof(ThicknessMeasurementRoi), nameof(TwoGridCorners),
        nameof(RecipeOwnedSelection), nameof(StaleSelectionRecaptureDetail), nameof(CaptureSelection), nameof(ReplaceSelection), nameof(RemoveSelection),
        nameof(UseExistingSelection), nameof(UseSelection), nameof(UndoLastPoint), nameof(ApplySelection),
        nameof(SurfaceRoiEditor), nameof(SurfaceRoiEditorDetail), nameof(RoiRow), nameof(RoiColumn),
        nameof(RoiRowCount), nameof(RoiColumnCount), nameof(SourceFrameFootprint),
        nameof(SelectionCapture), nameof(SelectionCaptureInactive), nameof(SelectionCaptureProgressFormat),
        nameof(ThreeDBoxReview), nameof(OrderedVertices), nameof(OrderedPolygonVerticesReadyFormat),
        nameof(TransientCandidateEditProgress), nameof(GridPolygonCaptureInstruction), nameof(GridRectangleSourceFrameInvalid), nameof(GridPolygonSourceFrameInvalid),
        nameof(NoViewerSelectionRequired), nameof(OrderedGridVerticesFormat), nameof(C3DGridPicksFormat), nameof(LandmarkCorrespondenceRows),
        nameof(SelectionRequirementUsesExistingEntities), nameof(SelectionCaptureGeometryOnly), nameof(LandmarkCorrespondenceRequirementDetail),
         nameof(NoToolSelected), nameof(SelectedToolTitleFormat), nameof(NoSelectedToolState), nameof(SelectedToolGridRectangleFormat), nameof(NoRecipeOwnedRegion), nameof(SelectedToolInputFormat), nameof(SelectedToolInputNotAssigned), nameof(SelectedToolOutputValueLabel), nameof(SelectedToolOutputDisabledDetailFormat), nameof(SelectedToolRemovedOutliersLabel), nameof(SelectedToolReferenceRmsLabel), nameof(SelectedToolOutputMissingCellsLabel), nameof(SelectedToolOutputCellsLabel), nameof(SelectedToolSignedDeltaLabel), nameof(SelectedToolOutputPreviewRunningStatus),
        nameof(RoiCaptureReadyProgress),
        nameof(RoiCaptureStartInstruction), nameof(RoiCaptureSecondInstruction), nameof(RoiCaptureReadyInstruction),
        nameof(PlaneFlatnessRoiTeaching), nameof(PlaneFlatnessRoiTeachingDetail),
        nameof(ReferenceRoi), nameof(MeasurementRoi), nameof(RoiComplete), nameof(RoiWaiting),
        nameof(RoiMissing), nameof(RoiDrawing), nameof(RoiReview), nameof(RoiApplied),
        nameof(CaptureRoi), nameof(ReplaceRoi), nameof(DrawRoi), nameof(RedrawRoi), nameof(EditRoi), nameof(FitRoi), nameof(ReuseRoi), nameof(ExistingCompatibleRoi),
        nameof(ReferenceRoiRequiredFirst), nameof(NoRoiTaught), nameof(NoRecipeOwnedSelectionRouted), nameof(GapFlushRoiTeaching),
        nameof(GapFlushRoiTeachingDetail), nameof(VolumeRoiTeaching), nameof(VolumeRoiTeachingDetail),
        nameof(CompletenessRoiTeaching), nameof(CompletenessRoiTeachingDetail), nameof(InspectionGridRoi),
        nameof(CrossSectionSelection), nameof(CrossSectionSelectionDetail),
        nameof(FirstRoi), nameof(SecondRoi), nameof(FirstRoiRequiredFirst),
        nameof(RecipeJourneyGuide), nameof(JourneyRecipe), nameof(JourneyInput), nameof(JourneyTools),
        nameof(JourneyTeachPreview), nameof(JourneyValidateRun), nameof(NextAction),
        nameof(LoadInputActionTitle), nameof(LoadInputActionDetail), nameof(Open3DMap), nameof(Open3DMapToolTip),
        nameof(Import3DData), nameof(Import3DDataToolTip), nameof(Loading3DDataFormat),
        nameof(ViewerOnlyImportSummaryFormat), nameof(Cancel3DMapLoadToolTip), nameof(AddFirstToolActionTitle),
        nameof(AddFirstToolActionDetail), nameof(SelectStepActionTitle), nameof(SelectStepActionDetail),
        nameof(TeachSelectedStepActionTitle), nameof(TeachSelectedStepActionDetail),
        nameof(NewRecipe), nameof(OpenExistingRecipe), nameof(CurrentRecipe), nameof(RecentRecipes),
        nameof(FirstRecipeSetup), nameof(FirstRecipeFolder), nameof(FirstRecipeBrowse),
        nameof(FirstRecipeSource), nameof(FirstRecipeStarter), nameof(FirstRecipeNoStarter), nameof(FirstRecipeNoStarterDetail),
        nameof(FirstRecipeThicknessStarter), nameof(FirstRecipeThicknessStarterDetail), nameof(FirstRecipeRememberSetup),
        nameof(RecipeInfoTarget), nameof(RecipeInfoCategory), nameof(RecipeInfoDescription), nameof(RecipeInfoFieldTooLong),
        nameof(AllRecipeCategories),
        nameof(RecipeInfoEdit), nameof(RecipeInfoEditTitle), nameof(RecipeInfoEditDetail), nameof(RecipeInfoApply),
        nameof(FirstRecipeTargetFile), nameof(FirstRecipeReset), nameof(FirstRecipeCreate),
        nameof(CompatibleVariant), nameof(CompatibleVariantSetup), nameof(CompatibleVariantSetupDetail),
        nameof(CompatibleVariantStarter), nameof(CompatibleVariantStarterDetail), nameof(CompatibleVariantCreate),
        nameof(CompatibleVariantReady), nameof(CompatibleVariantCurrentRecipeRequired),
        nameof(CompatibleVariantSelectionUnsupported), nameof(CompatibleVariantSourceMustDiffer),
        nameof(CompatibleVariantGridMismatchFormat), nameof(CompatibleVariantMetadataMismatch),
        nameof(CompatibleVariantReviewRequired), nameof(CompatibleVariantReviewConfirmation),
        nameof(ToolContractDetails), nameof(SourceContractFormat), nameof(SourceContractUnavailable),
        nameof(FirstRecipeNameRequired), nameof(FirstRecipeNameInvalid), nameof(FirstRecipeCreateBusy), nameof(FirstRecipeFolderRequired),
        nameof(FirstRecipeFolderMissing), nameof(FirstRecipeSourceRequired), nameof(FirstRecipeSourceMissing),
        nameof(FirstRecipeSourceMustBeC3D), nameof(FirstRecipeStarterRequired), nameof(FirstRecipeAlreadyExists),
        nameof(FirstRecipeTargetUnavailable), nameof(FirstRecipeStarterUnavailable),
        nameof(FirstRecipeThicknessStarterApplied), nameof(FirstRecipeSetupRemembered), nameof(FirstRecipeSetupNotRemembered),
        nameof(RecipeNameLabel), nameof(RecipeStatusLabel), nameof(RecipePathLabel), nameof(SourceLabel),
        nameof(StepsLabel), nameof(Save), nameof(SaveAs), nameof(RemoveFromRecent),
        nameof(RemoveFromRecentToolTip), nameof(Available), nameof(Unavailable),
        nameof(SourceNotSelected), nameof(SourceUnsupportedFormat), nameof(SourceMissing), nameof(SourceIdentityMismatch),
        nameof(SourceUnreadable), nameof(SourceReadyFormat), nameof(NotSavedYet), nameof(Valid),
        nameof(ValidWarningsFormat), nameof(CorrectionsFormat), nameof(SourceCorrectionsFormat),
        nameof(StaleSelectionsFormat), nameof(Modified), nameof(Unsaved), nameof(Saved),
        nameof(RecipeSaveBlockedTitle), nameof(RecipeSaveBlockedCorrections), nameof(CompatibleVariantBusy), nameof(CompatibleVariantPendingDraft),
        nameof(AdvancedIdentityAndOrder), nameof(StepName), nameof(StepId)
    ];

    public static ThreeDLocalization Shared { get; } = new();

    private ThreeDLocalization() => OpenVisionLanguageService.LanguageChanged += (_, _) => Refresh();

    public event PropertyChangedEventHandler? PropertyChanged;

    public string StudioSubtitle => T("ThreeD.Header.StudioSubtitle", "3D \uAC80\uC0AC \uB808\uC2DC\uD53C \uC6CC\uD06C\uBCA4\uCE58", "3D inspection recipe workbench");
    public string Teach => T("ThreeD.Header.Teach", "\uD2F0\uCE6D", "Teach");
    public string Calibrate => T("ThreeD.Header.Calibrate", "Calibration", "Calibrate");
    public string CalibrationOverview => T("ThreeD.Calibration.Overview", "\uAC1C\uC694", "Overview");
    public string CalibrationHeightCalibration => T("ThreeD.Calibration.HeightCalibration", "높이 Calibration", "Height Calibration");
    public string CalibrationSensorAlignment => T("ThreeD.Calibration.SensorAlignment", "\uC13C\uC11C \uC815\uB82C", "Sensor Alignment");
    public string CalibrationRepeatability => T("ThreeD.Calibration.Repeatability", "\uBC18\uBCF5\uC131", "Repeatability");
    public string CalibrationHistory => T("ThreeD.Calibration.History", "\uC774\uB825", "History");
    public string CalibrationRunLog => T("ThreeD.Calibration.RunLog", "\uC2E4\uD589 \uAE30\uB85D", "Run Log");
    public string CalibrationProfileHistory => T("ThreeD.Calibration.ProfileHistory", "Profile 이력", "Profile History");
    public string CalibrationTransform => T("ThreeD.Calibration.Transform", "\uBCC0\uD658", "Transform");
    public string CalibrationComingSoon => T("ThreeD.Calibration.ComingSoon", "\uC900\uBE44 \uC911", "Coming soon");
    public string CalibrationSoonShort => T("ThreeD.Calibration.SoonShort", "\uC900\uBE44", "Soon");
    public string CalibrationComingSoonToolTip => T(
        "ThreeD.Calibration.ComingSoonToolTip",
        "\uC544\uC9C1 \uC9C0\uC6D0\uD558\uC9C0 \uC54A\uB294 \uAE30\uB2A5\uC785\uB2C8\uB2E4.",
        "This feature is not supported yet.");
    public string CalibrationProfileLifecycleComingSoon => T(
        "ThreeD.Calibration.ProfileLifecycleComingSoon",
        "\uC544\uC9C1 \uC9C0\uC6D0\uD558\uC9C0 \uC54A\uB294 \uAE30\uB2A5\uC785\uB2C8\uB2E4.",
        "This feature is not supported yet.");
    public string RecipeManager => T("ThreeD.Header.RecipeManager", "\uB808\uC2DC\uD53C \uC13C\uD130", "Recipe Center");
    public string RecipeCenter => T("ThreeD.Header.RecipeCenter", "\uB808\uC2DC\uD53C \uC13C\uD130", "Recipe Center");
    public string RecipeWorkbench => T("ThreeD.Header.RecipeWorkbench", "\uAC80\uC0AC \uB808\uC2DC\uD53C", "Inspection Recipe");
    public string SourceQuality => T(
        "ThreeD.SourceQuality.Title",
        "입력 데이터",
        "Source Quality");
    public string OpenSourceQuality => T(
        "ThreeD.SourceQuality.Open",
        "입력 상세",
        "View quality");
    public string SourceQualityLoading => T(
        "ThreeD.SourceQuality.Loading",
        "입력 분석 중",
        "Analyzing source quality");
    public string SourceQualityUnavailable => T(
        "ThreeD.SourceQuality.Unavailable",
        "분석 결과 없음",
        "Source quality unavailable");
    public string SourceQualityReady => T(
        "ThreeD.SourceQuality.Ready",
        "\uBD84\uC11D \uC644\uB8CC",
        "Analysis ready");
    public string SourceQualityError => T(
        "ThreeD.SourceQuality.Error",
        "\uBD84\uC11D \uC2E4\uD328",
        "Analysis failed");
    public string SourceQualityHint => T(
        "ThreeD.SourceQuality.Hint",
        "Grid 크기, 셀 순서, 중복 좌표, 높이값이 있는 셀의 좌표를 확인합니다.",
        "Check grid size, cell order, duplicate locations and coordinates of cells with height data.");
    public string SourceQualityViewOnly => T(
        "ThreeD.SourceQuality.ViewOnly",
        "메모만 레시피에 저장",
        "Quality analysis is read-only \u00b7 only Apply provenance changes the recipe \u00b7 no Preview or Run");
    public string SourceQualityGridDiagnostics => T(
        "ThreeD.SourceQuality.GridDiagnostics.Title",
        "Grid",
        "Grid integrity diagnostics");
    public string SourceQualityGridDiagnosticsSummaryFormat => T(
        "ThreeD.SourceQuality.GridDiagnostics.SummaryFormat",
        "{0} · 전체 셀 {1:N0} · 읽은 샘플 {2:N0} · 중복 제외 위치 {3:N0}",
        "Grid integrity {0} · declared {1:N0} · observed {2:N0} · unique locators {3:N0}");
    public string SourceAcquisitionProvenanceTitle => T(
        "ThreeD.SourceQuality.Acquisition.Title",
        "Scan 정보",
        "Acquisition/source provenance");
    public string SourceAcquisitionState => T(
        "ThreeD.SourceQuality.Acquisition.State",
        "기록 여부",
        "Evidence status");
    public string SourceAcquisitionEvidence => T(
        "ThreeD.SourceQuality.Acquisition.Evidence",
        "Scan 기록",
        "Acquisition evidence");
    public string SourceAcquisitionLimitations => T(
        "ThreeD.SourceQuality.Acquisition.Limitations",
        "Scan 조건",
        "Acquisition limits");
    public string SourceAcquisitionLimitationsHint => T(
        "ThreeD.SourceQuality.Acquisition.LimitationsHint",
        "Scan 조건 메모",
        "Acquisition limits (entered manually)");
    public string SourceAcquisitionFlagReflective => T(
        "ThreeD.SourceQuality.Acquisition.Flag.Reflective",
        "\uBC18\uC0AC\uCCB4",
        "Reflective");
    public string SourceAcquisitionFlagTransparent => T(
        "ThreeD.SourceQuality.Acquisition.Flag.Transparent",
        "\uD22C\uBA85\uCCB4",
        "Transparent");
    public string SourceAcquisitionFlagTextureless => T(
        "ThreeD.SourceQuality.Acquisition.Flag.Textureless",
        "텍스처 없음",
        "Textureless");
    public string SourceAcquisitionFlagClipped => T(
        "ThreeD.SourceQuality.Acquisition.Flag.Clipped",
        "범위 잘림",
        "Clipped");
    public string SourceAcquisitionFlagLowCoverage => T(
        "ThreeD.SourceQuality.Acquisition.Flag.LowCoverage",
        "Coverage 부족",
        "Low coverage");
    public string SourceAcquisitionDirectionTitle => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Title",
        "Scan 방향",
        "Acquisition direction");
    public string SourceAcquisitionDirectionState => T(
        "ThreeD.SourceQuality.Acquisition.Direction.State",
        "방향 기록",
        "Direction evidence status");
    public string SourceAcquisitionDirectionAvailable => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Available",
        "등록",
        "Direction available");
    public string SourceAcquisitionDirectionUnavailable => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Unavailable",
        "미등록",
        "Direction unavailable");
    public string SourceAcquisitionDirectionConvention => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Convention",
        "방향 기준",
        "Direction convention");
    public string SourceAcquisitionDirectionFrame => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Frame",
        "좌표계",
        "Coordinate frame");
    public string SourceAcquisitionDirectionVector => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Vector",
        "센서 → 대상 (XYZ)",
        "Sensor-to-scene XYZ vector");
    public string SourceAcquisitionDirectionInvalid => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Invalid",
        "Scan 기록 필요 · 방향 벡터는 0이 아닌 숫자 벡터",
        "Direction available requires available provenance and a finite, non-zero XYZ vector.");
    public string SourceAcquisitionDirectionPersisted => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Persisted",
        "방향 저장됨",
        "Direction saved");
    public string SourceAcquisitionDirectionFallback => T(
        "ThreeD.SourceQuality.Acquisition.Direction.Fallback",
        "방향 미등록",
        "No direction information");
    public string SourceAcquisitionAvailable => T(
        "ThreeD.SourceQuality.Acquisition.Available",
        "등록",
        "Evidence available");
    public string SourceAcquisitionUnavailable => T(
        "ThreeD.SourceQuality.Acquisition.Unavailable",
        "미등록",
        "Evidence unavailable");
    public string SourceAcquisitionDefaultEvidence => T(
        "ThreeD.SourceQuality.Acquisition.DefaultEvidence",
        "Scan 기록 없음",
        "No acquisition provenance was supplied for this source.");
    public string SourceAcquisitionDefaultLimitations => T(
        "ThreeD.SourceQuality.Acquisition.Unspecified",
        "미확인",
        "Unknown");
    public string SourceAcquisitionLimitationDetails => T(
        "ThreeD.SourceQuality.Acquisition.DefaultLimitations",
        "취득 시각·방향, 센서 위치, Calibration 및 촬영 조건 미확인",
        "Acquisition viewpoint, direction, sensor pose, calibration, and capture conditions are unavailable.");
    public string SourceAcquisitionApply => T(
        "ThreeD.SourceQuality.Acquisition.Apply",
        "적용",
        "Apply input information");
    public string SourceAcquisitionReset => T(
        "ThreeD.SourceQuality.Acquisition.Reset",
        "되돌리기",
        "Reset to applied");
    public string SourceAcquisitionEvidenceRequired => T(
        "ThreeD.SourceQuality.Acquisition.EvidenceRequired",
        "Scan 기록 필요",
        "Acquisition evidence required");
    public string SourceAcquisitionLimitationsRequired => T(
        "ThreeD.SourceQuality.Acquisition.LimitationsRequired",
        "Scan 조건 필요",
        "Known limits required");
    public string SourceAcquisitionReady => T(
        "ThreeD.SourceQuality.Acquisition.Ready",
        "미적용",
        "Ready to apply. The draft is not yet stored in the recipe.");
    public string SourceAcquisitionPersisted => T(
        "ThreeD.SourceQuality.Acquisition.Persisted",
        "저장됨",
        "Explicitly stored in the recipe");
    public string SourceAcquisitionFallback => T(
        "ThreeD.SourceQuality.Acquisition.Fallback",
        "Scan 기록 없음",
        "No saved provenance information");
    public string SourceAcquisitionBoundary => T(
        "ThreeD.SourceQuality.Acquisition.Boundary",
        "사용자 메모 · Calibration 기록과 별도",
        "User-entered notes; not calibration evidence.");
    public string CurrentSourceQualitySummaryFormat => T(
        "ThreeD.SourceQuality.CurrentSummaryFormat",
        "값 있음 {0:P1} · 값 없음 {1:P1}",
        "Quality {0:P1} valid \u00b7 {1:P1} missing");
    public string CurrentSourceQualityDetailFormat => T(
        "ThreeD.SourceQuality.CurrentDetailFormat",
        "Grid {0} · 값 있음 {1} · 값 없음 {2}",
        "Current input state \u00b7 grid {0} \u00b7 valid {1} \u00b7 missing {2}");
    public string InputNeedsReview => T(
        "ThreeD.SourceQuality.Header.InputNeedsReview",
        "\uC785\uB825 \uD655\uC778 \uD544\uC694",
        "Input needs review");
    public string CheckingInput => T(
        "ThreeD.SourceQuality.Header.CheckingInput",
        "\uC785\uB825 \uD655\uC778 \uC911",
        "Checking input");
    public string ToolLabs => T("ThreeD.Header.ToolLabs", "Tool Lab", "Tool Labs");
    public string AdvancedLayout => T("ThreeD.Header.AdvancedLayout", "\uACE0\uAE09 \uB808\uC774\uC544\uC6C3", "Advanced layout");
    public string Language => T("ThreeD.Header.Language", "\uC5B8\uC5B4", "Language");
    public string OpenRecipeManagerToolTip => T("ThreeD.Header.OpenRecipeManagerToolTip", "\uB808\uC2DC\uD53C \uB9CC\uB4E4\uAE30\u00B7\uC5F4\uAE30", "Create or open a recipe");
    public string OpenToolLabsToolTip => T("ThreeD.Header.OpenToolLabsToolTip", "Tool \uC785\uB825\u00B7\uCD9C\uB825\u00B7\uC815\uBCF4", "Tool inputs, outputs, and details");
    public string OpenAdvancedToolTip => T("ThreeD.Header.OpenAdvancedToolTip", "\uAE30\uC874 \uC9C4\uB2E8 \uC804\uC6A9 \uB808\uC774\uC544\uC6C3\uC744 \uC5FD\uB2C8\uB2E4.", "Open the existing diagnostic dock layout.");
    public string Filter => T("ThreeD.Tool.Filter", "\uD544\uD130", "Filter");
    public string HeightDifferenceEdge => T("ThreeD.Tool.HeightDifferenceEdge", "높이차 Edge", "Height Difference Edge");
    public string TwoPointLine => T("ThreeD.Tool.TwoPointLine", "2-Point Line", "2-Point Line");
    public string ThreePointPlane => T("ThreeD.Tool.ThreePointPlane", "3-Point Plane", "3-Point Plane");
    public string DatumPlaneDeviation => T("ThreeD.Tool.DatumPlaneDeviation", "\uAE30\uC900\uBA74 \uD3B8\uCC28", "Datum Plane Deviation");
    public string LineIntersection => T("ThreeD.Tool.LineIntersection", "\uC9C1\uC120 \uAD50\uC810", "Line Intersection");
    public string LandmarkCorrespondence => T("ThreeD.Tool.LandmarkCorrespondence", "Landmark 매칭", "Landmark Correspondence");
    public string XYZAffineSolve => T("ThreeD.Tool.XYZAffineSolve", "XYZ Affine 계산", "XYZ Affine Solve");
    public string XYZAffineApply => T("ThreeD.Tool.XYZAffineApply", "XYZ Affine 적용", "Apply XYZ Affine");
    public string RegridHeightMap => T("ThreeD.Tool.RegridHeightMap", "Height Map Regrid", "Re-grid Height Map");
    public string AlignmentStatusFormat => T("ThreeD.Workbench.AlignmentStatusFormat", "{0} {1} | {2}", "{0} {1} | {2}");
    public string AlignmentLegacyStatusFormat => T(
        "ThreeD.Workbench.AlignmentLegacyStatusFormat",
        "\uB808\uAC70\uC2DC XYZ \uC5B4\uD30C\uC778 \uBCC0\uD658 | {0}",
        "Legacy XYZ Affine Transform | {0}");
    public string AlignmentNotTaught => T("ThreeD.Workbench.AlignmentNotTaught", "\uC815\uB82C \uD2F0\uCE6D \uC548 \uB428", "Alignment not taught");
    public string ToolboxAndEntities => T("ThreeD.Workbench.ToolboxAndEntities", "Tool \uBC0F \uB370\uC774\uD130", "Toolbox & Entities");
    public string ToolLibrary => T("ThreeD.Workbench.ToolLibrary", "\uAC80\uC0AC Tool", "Inspection Tools");
    public string CompactToolLibrary => T("ThreeD.Workbench.CompactToolLibrary", "\uAC80\uC0AC Tool", "Tools");
    public string ToolLibraryHint => T("ThreeD.Workbench.ToolLibraryHint", "3D \uC785\uB825\uC744 \uC5F0 \uB4A4 \uD638\uD658 \uAC80\uC0AC Tool \uCD94\uAC00", "Load 3D input, then add a compatible inspection tool");
    public string ToolSearch => T("ThreeD.Workbench.ToolSearch", "Tool \uAC80\uC0C9", "Search tools");
    public string AllTools => T("ThreeD.Workbench.AllTools", "\uC804\uCCB4 Tool", "All tools");
    public string RecipeFlow => T("ThreeD.Workbench.RecipeFlow", "\uAC80\uC0AC \uAD6C\uC131", "Inspection Flow");
    public string CompactRecipeFlow => T("ThreeD.Workbench.CompactRecipeFlow", "\uAC80\uC0AC \uAD6C\uC131", "Flow");
    public string FilterOptionalHint => T("ThreeD.Workbench.FilterOptionalHint", "필터 선택 사항 · 호환 입력은 측정 Tool에 바로 연결 가능", "Filter is optional. Add a measurement tool directly when the current input is compatible.");
    public string AddSelectedStep => T("ThreeD.Command.AddSelectedStep", "\uC120\uD0DD \uB2E8\uACC4 \uCD94\uAC00", "Add selected step");
    public string AddToolFromCatalog => T("ThreeD.Command.AddToolFromCatalog", "Tool \uCD94\uAC00", "Add tool");
    public string AddToolFromCatalogToolTip => T("ThreeD.Command.AddToolFromCatalogToolTip", "\uB808\uC2DC\uD53C\uC5D0 Tool \uCD94\uAC00", "Add this tool to the recipe");
    public string ProposedToolRoute => T("ThreeD.Workbench.ProposedToolRoute", "\uCD94\uAC00 \uC608\uC815 \uC785\uB825 \u2192 Tool \u2192 \uCD9C\uB825", "Proposed input \u2192 tool \u2192 output");
    public string ProposedToolRouteFormat => T("ThreeD.Workbench.ProposedToolRouteFormat", "{0} [{1}] \u2192 {2} \u2192 {3}", "{0} [{1}] \u2192 {2} \u2192 {3}");
    public string ProposedToolRouteUnavailableFormat => T("ThreeD.Workbench.ProposedToolRouteUnavailableFormat", "\uD638\uD658 \uC785\uB825 \uC5C6\uC74C: {0} \uD544\uC694 | \uC608\uC815 \uCD9C\uB825: {1}", "No compatible input: requires {0} | Proposed output: {1}");
    public string SpecialExperimentToolRouteDetail => T("ThreeD.Workbench.SpecialExperimentToolRouteDetail", "Surface Match는 전용 실험 화면에서 미리보기와 결과 적용을 실행합니다. 순차 검사 단계로는 실행되지 않습니다.", "Surface Match uses its dedicated experiment panel for Preview/Publish. It is not an Ordered Run step.");
    public string ReviewOnlyToolRouteDetail => T("ThreeD.Workbench.ReviewOnlyToolRouteDetail", "오버레이 / 제어 검토는 결과 검토 전용입니다. 새 레시피 단계로 추가하거나 순차 검사로 실행할 수 없습니다.", "Overlay / Control Review is for result review only. It cannot be added to a new recipe or run as an Ordered Run step.");
    public string Viewer => T("ThreeD.Workbench.Viewer", "3D \uBDF0", "3D View");
    public string ViewerLayout => T("ThreeD.Workbench.ViewerLayout", "Viewer \uBC30\uCE58", "Viewer layout");
    public string ViewerSingle => T("ThreeD.Command.ViewerSingle", "\uB2E8\uC77C", "Single");
    public string ViewerSplitVertical => T("ThreeD.Command.ViewerSplitVertical", "\uC88C\uC6B0 \uBD84\uD560", "Side by side");
    public string ViewerSplitHorizontal => T("ThreeD.Command.ViewerSplitHorizontal", "\uC0C1\uD558 \uBD84\uD560", "Stacked");
    public string ViewerPopOut => T("ThreeD.Command.ViewerPopOut", "\uC0C8 \uCC3D", "Pop out");
    public string ViewerMainSlot => T("ThreeD.Workbench.ViewerMainSlot", "\uC8FC \uBDF0", "Main view");
    public string ViewerAuxiliarySlot => T("ThreeD.Workbench.ViewerAuxiliarySlot", "\uBCF4\uC870 \uBDF0", "Auxiliary view");
    public string ViewerAuxiliaryOutput => T("ThreeD.Workbench.ViewerAuxiliaryOutput", "\uBCF4\uC870 \uBDF0 \uCD9C\uB825", "Auxiliary view output");
    public string ViewerAuxiliaryNoOutput => T("ThreeD.Workbench.ViewerAuxiliaryNoOutput", "\uD45C\uC2DC\uD560 \uC2E4\uC81C 3D \uACB0\uACFC \uC5C6\uC74C", "No real 3D output is available");
    public string ViewerMainNoOutput => T("ThreeD.Workbench.ViewerMainNoOutput", "표시할 3D 결과 없음", "No 3D result to display");
    public string ViewerPinnedUnavailable => T("ThreeD.Workbench.ViewerPinnedUnavailable", "\uACE0\uC815\uB41C \uCF58\uD150\uCE20\uB97C \uC0AC\uC6A9\uD560 \uC218 \uC5C6\uC74C", "Pinned content is unavailable");
    public string ViewerClearPin => T("ThreeD.Command.ViewerClearPin", "\uACE0\uC815 \uD574\uC81C", "Clear pin");
    public string ViewerPresentationOnly => T("ThreeD.Workbench.ViewerPresentationOnly", "\uBCF4\uAE30 \uC804\uC6A9 \u00B7 \uB808\uC2DC\uD53C/\uAC80\uC0AC \uBCC0\uACBD \uC5C6\uC74C", "View only \u00B7 recipe and inspection stay unchanged");
    public string ViewerPopOutTitle => T("ThreeD.Workbench.ViewerPopOutTitle", "OpenVisionLab 3D \uBCF4\uC870 \uBDF0", "OpenVisionLab 3D Auxiliary View");
    public string ViewerReturnToSingle => T("ThreeD.Command.ViewerReturnToSingle", "\uB2E8\uC77C \uBDF0\uB85C \uBCF5\uADC0", "Return to single view");
    public string ViewerCameraLink => T("ThreeD.Command.ViewerCameraLink", "\uCE74\uBA54\uB77C \uB9C1\uD06C", "Link camera");
    public string ViewerCameraUnlink => T("ThreeD.Command.ViewerCameraUnlink", "\uCE74\uBA54\uB77C \uB9C1\uD06C \uD574\uC81C", "Unlink camera");
    public string ViewerCameraLinked => T("ThreeD.Workbench.ViewerCameraLinked", "\uC8FC \uBDF0 \u2192 \uBCF4\uC870 \uBDF0 \uC2DC\uC810 \uC5F0\uB3D9", "Main \u2192 auxiliary view linked");
    public string ViewerCameraLinkSummary => T("ThreeD.Workbench.ViewerCameraLinkSummary", "\uC8FC \uBDF0\uC5D0 \uBCF4\uC870 \uBDF0 \uC2DC\uC810\uC744 \uB9DE\uCDA5\uB2C8\uB2E4.", "Match the auxiliary view to the main view.");
    public string ViewerCameraLinkUnavailable => T("ThreeD.Workbench.ViewerCameraLinkUnavailable", "3D \uBCF4\uC870 \uBDF0\uC5D0\uC11C \uC0AC\uC6A9 \uAC00\uB2A5", "Available with a 3D auxiliary view");
    public string ViewerPalette => T("ThreeD.Workbench.ViewerPalette", "\uD314\uB808\uD2B8", "Palette");
    public string ViewerDiagnosticChannel => T("ThreeD.Workbench.ViewerDiagnosticChannel", "\uC9C4\uB2E8 \uCC44\uB110", "Diagnostic channel");
    public string ViewerOverlays => T("ThreeD.Workbench.ViewerOverlays", "\uC624\uBC84\uB808\uC774", "Overlays");
    public string ViewerSelectionOverlay => T("ThreeD.Workbench.ViewerSelectionOverlay", "\uC120\uD0DD", "Selection");
    public string ViewerResultOverlay => T("ThreeD.Workbench.ViewerResultOverlay", "\uACB0\uACFC", "Result");
    public string ViewerMeasurementOverlay => T("ThreeD.Workbench.ViewerMeasurementOverlay", "\uCE21\uC815", "Measurement");
    public string ViewerAutoHeightRange => T("ThreeD.Command.ViewerAutoHeightRange", "AUTO", "AUTO");
    public string ViewerHeightRangeMinimum => T("ThreeD.Workbench.ViewerHeightRangeMinimum", "\uD558\uD55C", "Min");
    public string ViewerHeightRangeMaximum => T("ThreeD.Workbench.ViewerHeightRangeMaximum", "\uC0C1\uD55C", "Max");
    public string ViewerHeightRangeMinimumDecrease => T("ThreeD.Viewer.HeightColorMinimumDecrease", "\uB192\uC774 \uC0C9\uC0C1 \uD558\uD55C \uB0AE\uCD94\uAE30", "Lower the height-color minimum");
    public string ViewerHeightRangeMinimumIncrease => T("ThreeD.Viewer.HeightColorMinimumIncrease", "\uB192\uC774 \uC0C9\uC0C1 \uD558\uD55C \uB192\uC774\uAE30", "Raise the height-color minimum");
    public string ViewerHeightRangeMaximumDecrease => T("ThreeD.Viewer.HeightColorMaximumDecrease", "\uB192\uC774 \uC0C9\uC0C1 \uC0C1\uD55C \uB0AE\uCD94\uAE30", "Lower the height-color maximum");
    public string ViewerHeightRangeMaximumIncrease => T("ThreeD.Viewer.HeightColorMaximumIncrease", "\uB192\uC774 \uC0C9\uC0C1 \uC0C1\uD55C \uB192\uC774\uAE30", "Raise the height-color maximum");
    public string HeightImage => T("ThreeD.Workbench.HeightImage", "\uB192\uC774 \uC774\uBBF8\uC9C0", "Height Image");
    public string OpenHeightImage => T("ThreeD.Command.OpenHeightImage", "\uB192\uC774 \uC774\uBBF8\uC9C0 \uC5F4\uAE30", "Open Height Image");
    public string HeightImageLoading => T("ThreeD.Workbench.HeightImageLoading", "\uC804\uCCB4 \uD574\uC0C1\uB3C4 \uB192\uC774 \uC774\uBBF8\uC9C0 \uB85C\uB4DC \uC911\u2026", "Loading full-resolution Height Image\u2026");
    public string HeightImageUnavailable => T("ThreeD.Workbench.HeightImageUnavailable", "\uD45C\uC2DC\uD560 C3D \uB192\uC774 \uC774\uBBF8\uC9C0 \uC5C6\uC74C", "No C3D Height Image is available");
    public string HeightImageFit => T("ThreeD.Command.HeightImageFit", "\uD654\uBA74\uC5D0 \uB9DE\uCDA4", "Fit");
    public string HeightImageActualPixels => T("ThreeD.Command.HeightImageActualPixels", "1:1 \uD53D\uC140", "1:1 pixels");
    public string HeightImageZoomOut => T("ThreeD.Command.HeightImageZoomOut", "\uCD95\uC18C", "Zoom out");
    public string HeightImageZoomIn => T("ThreeD.Command.HeightImageZoomIn", "\uD655\uB300", "Zoom in");
    public string HeightImageCoordinateHint => T("ThreeD.Workbench.HeightImageCoordinateHint", "\uC5F4 \u2014 \u00B7 \uD589 \u2014 \u00B7 \uB192\uC774 \u2014", "Column — · row — · height —");
    public string HeightImagePanZoomHint => T("ThreeD.Workbench.HeightImagePanZoomHint", "\uD720: \uD655\uB300/\uCD95\uC18C \u00B7 \uC911\uAC04 \uB4DC\uB798\uADF8: \uC774\uB3D9", "Wheel: zoom \u00B7 middle drag: pan");
    public string HeightImageViewOnly => T("ThreeD.Workbench.HeightImageViewOnly", "\uB192\uC774 \uC774\uBBF8\uC9C0", "Height image");
    public string HeightImageMissingValue => T("ThreeD.Workbench.HeightImageMissingValue", "값 없는 셀", "missing cell");
    public string HeightImagePalette => T("ThreeD.Workbench.HeightImagePalette", "\uD314\uB808\uD2B8", "Palette");
    public string HeightImagePaletteHeight => T("ThreeD.Workbench.HeightImagePaletteHeight", "\uB192\uC774", "Height");
    public string HeightImagePaletteGrayscale => T("ThreeD.Workbench.HeightImagePaletteGrayscale", "\uD68C\uC0C9\uC870", "Grayscale");
    public string HeightImagePaletteThermal => T("ThreeD.Workbench.HeightImagePaletteThermal", "Thermal 컬러맵", "Thermal");
    public string HeightImagePaletteMonochrome => T("ThreeD.Workbench.HeightImagePaletteMonochrome", "\uB2E8\uC0C9", "Monochrome");
    public string HeightImageAutoRange => T("ThreeD.Command.HeightImageAutoRange", "\uC790\uB3D9 \uBC94\uC704", "Auto range");
    public string HeightImageManualRange => T("ThreeD.Workbench.HeightImageManualRange", "\uC218\uB3D9 \uBC94\uC704", "Manual range");
    public string HeightImageAutoRangeToolTip => T("ThreeD.Command.HeightImageAutoRangeToolTip", "전체 높이값 범위로 맞춤", "Fit the full valid-height range");
    public string HeightImageRangeMinimum => T("ThreeD.Workbench.HeightImageRangeMinimum", "\uCD5C\uC18C", "Min");
    public string HeightImageRangeMaximum => T("ThreeD.Workbench.HeightImageRangeMaximum", "\uCD5C\uB300", "Max");
    public string HeightImageApplyRange => T("ThreeD.Command.HeightImageApplyRange", "\uBC94\uC704 \uC801\uC6A9", "Apply range");
    public string HeightImageApplyRangeToolTip => T("ThreeD.Command.HeightImageApplyRangeToolTip", "\uB192\uC774 \uC774\uBBF8\uC9C0\uC758 \uC0C9\uC0C1 \uBC94\uC704\uC5D0 \uC801\uC6A9", "Apply to the height-image colour range");
    public string HeightImageRangeInvalid => T("ThreeD.Workbench.HeightImageRangeInvalid", "숫자 입력 · 최소 < 최대", "Finite values required · minimum < maximum");
    public string HeightImageInvalidOverlay => T("ThreeD.Workbench.HeightImageInvalidOverlay", "빈 셀 표시", "Show missing cells");
    public string HeightImageInvalidOverlayToolTip => T("ThreeD.Workbench.HeightImageInvalidOverlayToolTip", "빈 셀 빗금 표시", "Hatch missing cells");
    public string HeightImageInvalidOverlayLegend => T("ThreeD.Workbench.HeightImageInvalidOverlayLegend", "빗금 · 빈 셀", "Hatch = missing cell");
    public string HeightImageInvalidOverlayHidden => T("ThreeD.Workbench.HeightImageInvalidOverlayHidden", "빈 셀 숨김", "Hidden missing cells");
    public string HeightImageInvalidOverlayUnavailable => T("ThreeD.Workbench.HeightImageInvalidOverlayUnavailable", "빈 셀 정보 없음", "Missing-cell information unavailable");
    public string HeightImageViewOnlyShort => T("ThreeD.Workbench.HeightImageViewOnlyShort", "\uBCF4\uAE30 \uC804\uC6A9", "view only");
    public string HeightImageRoiEditing => T("ThreeD.Workbench.HeightImageRoiEditing", "ROI 연동 편집", "Synchronized ROI editing");
    public string HeightImageRoiDrawHint => T("ThreeD.Workbench.HeightImageRoiDrawHint", "드래그로 ROI 지정 · Enter 적용 · Esc 취소", "Drag on Height Image to draw ROI · Enter apply · Esc cancel");
    public string HeightImageRoiReviewHint => T("ThreeD.Workbench.HeightImageRoiReviewHint", "내부 드래그로 이동 · 모서리로 크기 조절 · Enter 적용", "Drag inside ROI to move · Corner handles resize · Enter apply");
    public string HeightImageRoiSelectHint => T("ThreeD.Workbench.HeightImageRoiSelectHint", "ROI 선택 후 Tool에서 편집", "Click ROI to select role · Draw/Edit ROI in Selected Tool");
    public string HeightImageRoiApply => T("ThreeD.Command.HeightImageRoiApply", "ROI \uC801\uC6A9", "Apply ROI");
    public string HeightImageRoiDelete => T("ThreeD.Command.HeightImageRoiDelete", "ROI \uC0AD\uC81C", "Delete ROI");
    public string SharedHeightCursor => T("ThreeD.Workbench.SharedHeightCursor", "연동 커서", "Linked cursor");
    public string HeightImageCursorFromHeightImage => T("ThreeD.Workbench.HeightImageCursorFromHeightImage", "2D", "from 2D");
    public string HeightImageCursorFromThreeD => T("ThreeD.Workbench.HeightImageCursorFromThreeD", "3D", "from 3D");
    public string ThicknessRepeatGrid => T("ThreeD.Workbench.ThicknessRepeatGrid", "\uB450\uAED8 4 \u00D7 2 \uBC18\uBCF5", "Thickness repeat grid");
    public string RepeatAsGrid => T("ThreeD.Command.RepeatAsGrid", "Grid 반복", "Repeat as grid");
    public string ThicknessRepeatReady => T("ThreeD.Workbench.ThicknessRepeatReady", "\uBC18\uBCF5 \uC801\uC6A9\uD560 ROI \uD655\uC778", "Review ROIs to repeat");
    public string ThicknessRepeatUnavailable => T("ThreeD.Workbench.ThicknessRepeatUnavailable", "두께 측정 결과와 기준·측정 ROI 설정 필요", "Requires a completed thickness result and applied reference/measurement ROIs and settings.");
    public string ThicknessRepeatColumns => T("ThreeD.Workbench.ThicknessRepeatColumns", "\uC5F4", "Columns");
    public string ThicknessRepeatRows => T("ThreeD.Workbench.ThicknessRepeatRows", "\uD589", "Rows");
    public string ThicknessRepeatColumnPitch => T("ThreeD.Workbench.ThicknessRepeatColumnPitch", "X \uD53C\uCE58(\uC5F4)", "X pitch (columns)");
    public string ThicknessRepeatRowPitch => T("ThreeD.Workbench.ThicknessRepeatRowPitch", "Z \uD53C\uCE58(\uD589)", "Z pitch (rows)");
    public string ThicknessRepeatNamePattern => T("ThreeD.Workbench.ThicknessRepeatNamePattern", "\uC774\uB984 \uD328\uD134", "Name pattern");
    public string ThicknessRepeatReviewFormat => T("ThreeD.Workbench.ThicknessRepeatReviewFormat", "\uB2E8\uACC4 {0}\uAC1C \u00B7 ROI {1}\uAC1C", "{0} steps \u00B7 {1} ROIs");
    public string ApplyThicknessRepeat => T("ThreeD.Command.ApplyThicknessRepeat", "\uBC18\uBCF5 \uC801\uC6A9", "Apply repeat");
    public string CancelThicknessRepeat => T("ThreeD.Command.CancelThicknessRepeat", "\uBC18\uBCF5 \uCDE8\uC18C", "Cancel repeat");
    public string ThicknessGroupFormat => T("ThreeD.Workbench.ThicknessGroupFormat", "\uB450\uAED8 \uADF8\uB8F9 ({0})", "Thickness group ({0})");
    public string StepParameters => T("ThreeD.Workbench.StepParameters", "Tool \uC124\uC815\uAC12", "Step Parameters");
    public string PipelineValidation => T("ThreeD.Workbench.PipelineValidation", "\uD30C\uC774\uD504\uB77C\uC778 / \uAC80\uC99D", "Pipeline / Validation");
    public string ValidationSourceCorrectionsFormat => T(
        "ThreeD.Workbench.ValidationSourceCorrectionsFormat",
        "Preview·실행 전 입력 {0}건 수정 필요",
        "Recipe source needs {0} correction(s) before Preview or Run.");
    public string ValidationStaleSourceSelectionsFormat => T(
        "ThreeD.Workbench.ValidationStaleSourceSelectionsFormat",
        "저장 전 입력 {0}건 재지정 또는 교체",
        "Teaching has {0} stale source selection(s); recapture or replace them before saving.");
    public string ValidationRecipeStructurallyValid => T(
        "ThreeD.Workbench.ValidationRecipeStructurallyValid",
        "레시피 구조 확인 · Tool별 미리보기·결과 적용 가능 · 전체 검사는 모든 연결 단계에 실행기 필요",
        "Inspection recipe is structurally valid. Typed tool rows support explicit Preview/Publish; whole-recipe Run stays blocked until every routed step has an executor.");
    public string ValidationRecipeValidWithWarningsFormat => T(
        "ThreeD.Workbench.ValidationRecipeValidWithWarningsFormat",
        "레시피 구조 확인 · 경고 {0}개 · Tool별 미리보기·결과 적용 가능 · 전체 검사는 모든 연결 단계에 실행기 필요",
        "Inspection recipe is valid with {0} warning(s). Typed tool rows support explicit Preview/Publish; whole-recipe Run stays blocked until every routed step has an executor.");
    public string ValidationTeachingCorrectionsFormat => T(
        "ThreeD.Workbench.ValidationTeachingCorrectionsFormat",
        "미리보기·실행 전 티칭 수정 {0}건 · 초안 저장 가능",
        "Teaching needs {0} correction(s) before Preview or Run. The draft can still be saved.");
    public string ValidationTeachingStructuralCorrectionsFormat => T(
        "ThreeD.Workbench.ValidationTeachingStructuralCorrectionsFormat",
        "저장 전 티칭 수정 {0}건 필요",
        "Teaching needs {0} structural correction(s) before it can be saved.");
    public string RunRecord => T("ThreeD.Workbench.RunRecord", "\uC2E4\uD589 \uAE30\uB85D", "Run Record");
    public string RunRecordTitle => T("ThreeD.Workbench.RunRecordTitle", "\uC21C\uC11C\uD615 \uB2E4\uC911 \uB2E8\uACC4 \uC2E4\uD589 \uAE30\uB85D", "Ordered multi-step run record");
    public string RunRecordDetail => T("ThreeD.Workbench.RunRecordDetail", "Tool\uBCC4 \uC785\uB825\u00B7\uCD9C\uB825\u00B7\uC0C1\uD0DC\u00B7\uCE21\uC815\uAC12", "Tool inputs, outputs, status, and measurements");
    public string RunRecordOpen => T("ThreeD.Command.RunRecordOpen", "\uC2E4\uD589 \uAE30\uB85D \uC5F4\uAE30", "Open record");
    public string RunRecordOpenCurrent => T("ThreeD.Command.RunRecordOpenCurrent", "JSON \uC5F4\uAE30", "Open JSON");
    public string RunRecordOpenHtml => T("ThreeD.Command.RunRecordOpenHtml", "HTML \uC5F4\uAE30", "Open HTML");
    public string RunRecordOpenCsv => T("ThreeD.Command.RunRecordOpenCsv", "CSV \uC5F4\uAE30", "Open CSV");
    public string RunRecordOpenFolder => T("ThreeD.Command.RunRecordOpenFolder", "\uD3F4\uB354 \uC5F4\uAE30", "Open folder");
    public string RunRecordExport => T("ThreeD.Command.RunRecordExport", "\uACB0\uACFC \uBB36\uC74C \uB0B4\uBCF4\uB0B4\uAE30", "Export bundle");
    public string SupportBundleExport => T(
        "ThreeD.Command.SupportBundleExport",
        "지원용 자료 저장",
        "Save support files");
    public string SupportBundlePrivacyNotice => T(
        "ThreeD.Workbench.SupportBundlePrivacyNotice",
        "기본 제외 · 3D 원본, 절대 경로, 사용자 및 PC 정보",
        "Raw 3D data, absolute paths, and user/machine identity are excluded by default.");
    public string SupportBundleToolTip => T(
        "ThreeD.Command.SupportBundleToolTip",
        "ZIP 내용 · 레시피 설정, 최근 로그, 입력 ID, 품질 정보, 검사 결과. 공유 전 검토 필요",
        "ZIP includes recipe settings, recent logs, input IDs, quality data and results. Review before sharing.");
    public string RunRecordRecent => T("ThreeD.Workbench.RunRecordRecent", "\uCD5C\uADFC \uC2E4\uD589 \uAE30\uB85D", "Recent Run Records");
    public string RunRecordOpenRecent => T("ThreeD.Command.RunRecordOpenRecent", "\uC120\uD0DD \uAE30\uB85D \uC5F4\uAE30", "Open selected");
    public string RunRecordCompareRecent => T("ThreeD.Command.RunRecordCompareRecent", "\uD604\uC7AC\uC640 \uBE44\uAD50", "Compare with current");
    public string RunRecordComparisonTitle => T("ThreeD.Workbench.RunRecordComparisonTitle", "\uB450 \uC2E4\uD589 \uBE44\uAD50", "Two-run comparison");
    public string RunRecordComparisonDetail => T("ThreeD.Workbench.RunRecordComparisonDetail", "\uAC80\uC0AC \uC870\uAC74\uACFC \uACB0\uACFC \uBE44\uAD50", "Compare inspection conditions and results");
    public string RunRecordSummaryFormat => T("ThreeD.Workbench.RunRecordSummaryFormat", "검사 단계 {0}개 · 최종 판정 {1}", "Inspection steps: {0} · Overall: {1}");
    public string RunRecordSourceQuality => T("ThreeD.Workbench.RunRecordSourceQuality", "\uC785\uB825 \uC0C1\uD0DC \uC815\uBCF4", "Source Quality evidence");
    public string RunRecordSourceQualityDetail => T("ThreeD.Workbench.RunRecordSourceQualityDetail", "실행 당시의 입력 상태", "Source quality at the time of the run");
    public string RunRecordThresholdCorrection => T("ThreeD.Workbench.RunRecordThresholdCorrection", "Threshold 수정 정보", "Threshold correction evidence");
    public string RunRecordThresholdCorrectionDetail => T("ThreeD.Workbench.RunRecordThresholdCorrectionDetail", "실행 당시의 Threshold 수정 기록", "Threshold correction recorded for the run");
    public string RunRecordOpenFailed => T("ThreeD.Message.RunRecordOpenFailed", "검사 기록 읽기 실패 · 파일 형식 확인", "Cannot read run record. Check file format.");
    public string RunRecordExportedFormat => T("ThreeD.Message.RunRecordExportedFormat", "\uC2E4\uD589 \uAE30\uB85D \uBB36\uC74C\uC744 \uB0B4\uBCF4\uB0C8\uC2B5\uB2C8\uB2E4: {0}", "Run Record bundle exported: {0}");
    public string SupportBundleExportedFormat => T(
        "ThreeD.Message.SupportBundleExportedFormat",
        "지원용 자료를 저장했습니다: {0}",
        "Support files saved: {0}");
    public string ResultsWorkspaceTitle => T("ThreeD.Results.Title", "기록", "Records");
    public string ResultsWorkspaceRunResultTitle => T("ThreeD.Results.RunResultTitle", "\uC2E4\uD589 \uACB0\uACFC", "Run result");
    public string ResultsWorkspaceNoRun => T("ThreeD.Results.NoRun", "\uAC80\uC0AC \uACB0\uACFC \uC5C6\uC74C", "No inspection results");
    public string ResultsWorkspaceItemColumn => T("ThreeD.Results.ItemColumn", "검사 항목", "Inspection item");
    public string ResultsWorkspaceDecisionColumn => T("ThreeD.Results.DecisionColumn", "판정", "Decision");
    public string ResultsWorkspaceValueColumn => T("ThreeD.Results.ValueColumn", "측정값", "Value");
    public string ResultsWorkspaceUnitColumn => T("ThreeD.Results.UnitColumn", "단위", "Unit");
    public string ResultsWorkspaceLimitsColumn => T("ThreeD.Results.LimitsColumn", "허용 범위", "Allowed range");
    public string ResultsWorkspaceReasonColumn => T("ThreeD.Results.ReasonColumn", "사유", "Reason");
    public string ResultsWorkspaceDetail => T("ThreeD.Results.Detail", "\uAE30\uB85D\uB41C \uC2E4\uD589\u00B7\uCD9C\uB825\u00B7\uBCF4\uACE0\uC11C \uC815\uBCF4\uB97C \uC77D\uAE30 \uC804\uC6A9\uC73C\uB85C \uAC80\uD1A0\uD569\uB2C8\uB2E4.", "Review recorded run, output, and report evidence without changing the recipe.");
    public string ResultsWorkspaceRunRecord => T("ThreeD.Results.RunRecord", "\uC2E4\uD589 \uAE30\uB85D", "Run record");
    public string ResultsWorkspaceOutputCompare => T("ThreeD.Results.OutputCompare", "\uCD9C\uB825 \uBE44\uAD50", "Output compare");
    public string ResultsWorkspaceReports => T("ThreeD.Results.Reports", "\uBCF4\uACE0\uC11C\u00B7\uB0B4\uBCF4\uB0B4\uAE30", "Reports & export");
    public string ResultsWorkspaceReportsDetail => T("ThreeD.Results.ReportsDetail", "\uD604\uC7AC \uC2E4\uD589\uC758 JSON, HTML, CSV \uC815\uBCF4\uB97C \uC5F4\uAC70\uB098 \uACB0\uACFC \uBB36\uC74C\uC73C\uB85C \uB0B4\uBCF4\uB0C5\uB2C8\uB2E4.", "Open the current JSON, HTML, and CSV evidence or export the complete result bundle.");
    public string ResultsWorkspaceAdvanced => T("ThreeD.Results.Advanced", "\uACE0\uAE09 \uC9C4\uB2E8", "Advanced diagnostics");
    public string ResultsWorkspaceImmutable => T("ThreeD.Results.Immutable", "읽기 전용 · 수정은 티칭에서", "Recorded evidence is read-only. Return to Teach to change regions or parameters.");
    public string ResultsOperatorSummaryTitle => T("ThreeD.Results.OperatorSummaryTitle", "\uAC80\uC0AC \uACB0\uACFC", "Inspection result");
    public string ResultsValueValidityTitle => T("ThreeD.Results.ValueValidityTitle", "\uCE21\uC815 \uC815\uBCF4", "Measurement details");
    public string ResultsOperatorDecision => T("ThreeD.Results.OperatorDecision", "\uCD5C\uC885 \uD310\uC815\uACFC \uD575\uC2EC \uCE21\uC815\uAC12", "Decision and key measurement");
    public string ResultsOperatorAffectedSteps => T("ThreeD.Results.OperatorAffectedSteps", "\uC2E4\uD589 \uB2E8\uACC4", "Executed steps");
    public string ResultsOperatorNextAction => T(
        "ThreeD.Results.OperatorNextAction",
        "실패 시 검사 기록 확인 후 티칭에서 수정 · 추가 분석은 고급 진단",
        "Review failed steps in the Run Record and edit in Teach. Advanced diagnostics are optional.");
    public string ValidationSet => T("ThreeD.Workbench.ValidationSet", "\uBC18\uBCF5 \uAC80\uC99D", "Validation Set");
    public string ValidationSetTitle => T("ThreeD.Workbench.ValidationSetTitle", "\uB2E4\uC911 \uC0D8\uD50C \uBC18\uBCF5 \uAC80\uC99D", "Multi-sample repeat validation");
    public string ValidationSetDetail => T("ThreeD.Workbench.ValidationSetDetail", "\uC120\uD0DD\uD55C C3D \uC0D8\uD50C\uC5D0 \uD604\uC7AC \uB808\uC2DC\uD53C\uB97C \uC801\uC6A9\uD574 \uAC80\uC99D\uD569\uB2C8\uB2E4.", "Validate selected C3D samples with the current recipe.");
    public string ValidationSetAddSamples => T("ThreeD.Command.ValidationSetAddSamples", "\uC0D8\uD50C \uCD94\uAC00", "Add samples");
    public string ValidationSetAddCurrentInput => T("ThreeD.Command.ValidationSetAddCurrentInput", "\uD604\uC7AC \uC785\uB825 \uCD94\uAC00", "Add current input");
    public string ValidationSetRunAll => T(
        "ThreeD.Command.ValidationSetRunAll",
        "\uC0D8\uD50C \uC138\uD2B8 \uC2E4\uD589",
        "Run sample set");
    public string ValidationSetRunAllHint => T(
        "ThreeD.Command.ValidationSetRunAllHint",
        "\uC0D8\uD50C \uAC80\uC99D \uC2E4\uD589",
        "Run sample validation");
    public string ValidationSetClear => T("ThreeD.Command.ValidationSetClear", "\uBAA9\uB85D \uBE44\uC6B0\uAE30", "Clear list");
    public string ValidationSetSamples => T("ThreeD.Workbench.ValidationSetSamples", "\uAC80\uC99D \uC0D8\uD50C", "Validation samples");
    public string ValidationSetSelectedRecord => T("ThreeD.Workbench.ValidationSetSelectedRecord", "\uC120\uD0DD \uC0D8\uD50C \uC2E4\uD589 \uAE30\uB85D", "Selected sample record");
    public string ValidationSetNoSamples => T("ThreeD.Workbench.ValidationSetNoSamples", "\uC544\uC9C1 \uAC80\uC99D \uC0D8\uD50C\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.", "No validation samples have been added.");
    public string ValidationSetNoSelection => T("ThreeD.Workbench.ValidationSetNoSelection", "\uC0D8\uD50C \uC120\uD0DD", "Select a sample");
    public string ValidationSetFile => T("ThreeD.Column.ValidationSetFile", "\uD30C\uC77C", "File");
    public string ValidationSetDuration => T("ThreeD.Column.ValidationSetDuration", "\uC2E4\uD589 \uC2DC\uAC04", "Duration");
    public string ValidationSetCoverage => T("ThreeD.Workbench.ValidationSetCoverage", "\uC2E4\uD589 \uC801\uC6A9 \uBC94\uC704", "Execution coverage");
    public string ValidationSetFilterAll => T("ThreeD.Command.ValidationSetFilterAll", "\uC804\uCCB4", "All");
    public string ValidationSetFilterPass => T("ThreeD.Command.ValidationSetFilterPass", "\uD1B5\uACFC", "Pass");
    public string ValidationSetFilterFail => T("ThreeD.Command.ValidationSetFilterFail", "\uC2E4\uD328", "Fail");
    public string ValidationSetFilterError => T("ThreeD.Command.ValidationSetFilterError", "\uC624\uB958", "Error");
    public string ValidationSetPreviousIssue => T("ThreeD.Command.ValidationSetPreviousIssue", "\uC774\uC804 \uBB38\uC81C", "Previous issue");
    public string ValidationSetNextIssue => T("ThreeD.Command.ValidationSetNextIssue", "\uB2E4\uC74C \uBB38\uC81C", "Next issue");
    public string ValidationSetOpenComparison => T("ThreeD.Command.ValidationSetOpenComparison", "3D \uBE44\uAD50 \uC5F4\uAE30", "Open 3D comparison");
    public string ValidationSetCancel => T("ThreeD.Command.ValidationSetCancel", "\uC2E4\uD589 \uCDE8\uC18C", "Cancel run");
    public string ValidationSetMetrics => T("ThreeD.Workbench.ValidationSetMetrics", "\uCE21\uC815\uAC12", "Metrics");
    public string ValidationSetRole => T("ThreeD.Workbench.ValidationSetRole", "\uC5ED\uD560", "Role");
    public string ValidationSetExpectedRole => T(
        "ThreeD.Workbench.ValidationSetExpectedRole",
        "\uC0D8\uD50C \uAD6C\uBD84",
        "Sample category");
    public string ValidationSetRunState => T(
        "ThreeD.Workbench.ValidationSetRunState",
        "\uC2E4\uD589 \uC0C1\uD0DC",
        "Run state");
    public string ValidationSetWorkflowGuide => T(
        "ThreeD.Workbench.ValidationSetWorkflowGuide",
        "1. \uC0D8\uD50C \uCD94\uAC00  \u2192  2. \uC815\uB2F5 \uC9C0\uC815  \u2192  3. \uC0D8\uD50C \uC138\uD2B8 \uC2E4\uD589",
        "1. Add samples  \u2192  2. Set expected roles  \u2192  3. Run sample set");
    public string ValidationSetMeaningGuide => T(
        "ThreeD.Workbench.ValidationSetMeaningGuide",
        "Test = Tuning \uC81C\uC678",
        "Test samples are excluded from Tuning.");
    public string ValidationSetSelectedExpectedRole => T(
        "ThreeD.Workbench.ValidationSetSelectedExpectedRole",
        "\uC0D8\uD50C \uAD6C\uBD84",
        "Sample category");
    public string ValidationSetRoleGood => T("ThreeD.Workbench.ValidationSetRoleGood", "\uC591\uD488", "Good");
    public string ValidationSetRoleBad => T("ThreeD.Workbench.ValidationSetRoleBad", "\uBD88\uB7C9", "Bad");
    public string ValidationSetRoleHeldOut => T("ThreeD.Workbench.ValidationSetRoleHeldOut", "Test", "Test");
    public string ValidationSetRoleGoodAccessible => T(
        "ThreeD.Workbench.ValidationSetRoleGoodAccessible",
        "양품 지정",
        "Expected role for selected sample: Good");
    public string ValidationSetRoleBadAccessible => T(
        "ThreeD.Workbench.ValidationSetRoleBadAccessible",
        "불량 지정",
        "Expected role for selected sample: Bad");
    public string ValidationSetRoleHeldOutAccessible => T(
        "ThreeD.Workbench.ValidationSetRoleHeldOutAccessible",
        "Test 지정",
        "Selected sample usage: Test");
    public string ValidationSetLabeledEvidence => T("ThreeD.Workbench.ValidationSetLabeledEvidence", "\uC815\uB2F5\uBCC4 \uCE21\uC815\uAC12 \uBD84\uD3EC", "Measurement distributions by expected decision");
    public string ValidationSetScope => T("ThreeD.Workbench.ValidationSetScope", "\uBC94\uC704", "Scope");
    public string ValidationSetOwner => T("ThreeD.Workbench.ValidationSetOwner", "\uB2E8\uACC4 / ROI", "Step / ROI");
    public string ValidationSetMetric => T("ThreeD.Workbench.ValidationSetMetric", "\uCE21\uC815\uAC12", "Metric");
    public string ValidationSetThresholdCandidates => T("ThreeD.Workbench.ValidationSetThresholdCandidates", "Threshold 후보 · 오판정", "Threshold candidates and error table");
    public string ValidationSetThresholdReadOnly => T("ThreeD.Workbench.ValidationSetThresholdReadOnly", "\uD6C4\uBCF4 \uAC80\uD1A0", "Candidate review");
    public string ValidationSetThresholdAssistant => T("ThreeD.Workbench.ValidationSetThresholdAssistant", "Threshold 설정", "Task-specific threshold assistant");
    public string ValidationSetThresholdAnalyze => T("ThreeD.Workbench.ValidationSetThresholdAnalyze", "\uBD84\uC11D", "Analyze");
    public string ValidationSetThresholdPropose => T("ThreeD.Workbench.ValidationSetThresholdPropose", "\uC81C\uC548", "Propose");
    public string ValidationSetThresholdReviewStage => T("ThreeD.Workbench.ValidationSetThresholdReviewStage", "\uAC80\uD1A0", "Review");
    public string ValidationSetThresholdApplyStage => T("ThreeD.Workbench.ValidationSetThresholdApplyStage", "\uC801\uC6A9", "Apply");
    public string ValidationSetThresholdReview => T("ThreeD.Command.ValidationSetThresholdReview", "\uAC80\uD1A0", "Review");
    public string ValidationWorkspaceSamples => T(
        "ThreeD.Workbench.ValidationWorkspaceSamples",
        "\uC0D8\uD50C",
        "Samples");
    public string ValidationWorkspaceResults => T(
        "ThreeD.Workbench.ValidationWorkspaceResults",
        "\uC2E4\uD589 \uACB0\uACFC",
        "Run results");
    public string ValidationWorkspaceFailures => T(
        "ThreeD.Workbench.ValidationWorkspaceFailures",
        "\uC2E4\uD328 \uBD84\uC11D",
        "Failure analysis");
    public string ValidationWorkspaceThresholds => T(
        "ThreeD.Workbench.ValidationWorkspaceThresholds",
        "Threshold 검토",
        "Threshold review");
    public string ValidationWorkspaceHeldOut => T(
        "ThreeD.Workbench.ValidationWorkspaceHeldOut",
        "Test",
        "Test");
    public string ValidationWorkspaceOpenInTeach => T(
        "ThreeD.Workbench.ValidationWorkspaceOpenInTeach",
        "\uD2F0\uCE6D\uC5D0\uC11C \uC218\uC815",
        "Fix in Teach");
    public string ValidationWorkspaceOpenInTeachHint => T(
        "ThreeD.Workbench.ValidationWorkspaceOpenInTeachHint",
        "\uD2F0\uCE6D\uC5D0\uC11C \uC218\uC815",
        "Edit in Teach");
    public string ValidationFailureSummaryTitle => T("ThreeD.Validation.FailureSummaryTitle", "실패한 Tool", "Failed tool");
    public string ValidationFailureSample => T("ThreeD.Validation.FailureSample", "\uC2E4\uD328 \uC0D8\uD50C", "Failed sample");
    public string ValidationFailureRule => T("ThreeD.Validation.FailureRule", "실패 조건", "Failed rule");
    public string ValidationFailureReason => T("ThreeD.Validation.FailureReason", "원인", "Reason");
    public string ValidationFailureNextAction => T("ThreeD.Validation.FailureNextAction", "\uB2E4\uC74C \uC791\uC5C5", "Next action");
    public string ValidationFailureNextActionDetail => T(
        "ThreeD.Validation.FailureNextActionDetail",
        "\uC2E4\uD328\uD55C Tool\uC758 \uCE21\uC815\uAC12\uACFC \uC601\uC5ED \uD655\uC778",
        "Check the failed tool’s values and region");
    public string ValidationSetThresholdCancelReview => T("ThreeD.Command.ValidationSetThresholdCancelReview", "\uAC80\uD1A0 \uCDE8\uC18C", "Cancel review");
    public string ValidationSetThresholdApplyDraft => T("ThreeD.Command.ValidationSetThresholdApplyDraft", "\uC124\uC815\uCC3D\uC5D0 \uC785\uB825", "Apply to draft");
    public string ValidationSetThresholdRevalidateDevelopment => T("ThreeD.Command.ValidationSetThresholdRevalidateDevelopment", "Tuning \uC7AC\uAC80\uC99D", "Revalidate Tuning samples");
    public string ValidationSetThresholdReplayHeldOut => T("ThreeD.Command.ValidationSetThresholdReplayHeldOut", "Test \uC7AC\uAC80\uC99D", "Revalidate Test samples");
    public string ValidationSetLimits => T("ThreeD.Workbench.ValidationSetLimits", "\uD55C\uACC4", "Limits");
    public string ValidationSetCorrect => T("ThreeD.Workbench.ValidationSetCorrect", "\uD310\uC815 \uC77C\uCE58", "Matching decisions");
    public string ValidationSetErrors => T("ThreeD.Workbench.ValidationSetErrors", "\uC624\uB958", "Errors");
    public string ValidationSetFalseAccept => T("ThreeD.Workbench.ValidationSetFalseAccept", "\uBD88\uB7C9\uC744 OK\uB85C \uD310\uC815", "Bad classified OK");
    public string ValidationSetFalseReject => T("ThreeD.Workbench.ValidationSetFalseReject", "\uC591\uD488\uC744 NG\uB85C \uD310\uC815", "Good classified NG");
    public string ValidationSetExpected => T("ThreeD.Workbench.ValidationSetExpected", "\uC815\uB2F5", "Expected");
    public string ValidationSetPredicted => T("ThreeD.Workbench.ValidationSetPredicted", "\uD310\uC815", "Predicted");
    public string ValidationSetDecision => T("ThreeD.Workbench.ValidationSetDecision", "\uACB0\uACFC", "Decision");
    public string AdvancedIdentityAndOrder => T("ThreeD.Workbench.AdvancedIdentityAndOrder", "\uACE0\uAE09 \uC2DD\uBCC4\uC790 \uBC0F \uC21C\uC11C", "Advanced identity & order");
    public string StepName => T("ThreeD.Workbench.StepName", "\uAC80\uC0AC \uC774\uB984", "Inspection name");
    public string StepId => T("ThreeD.Workbench.StepId", "\uB2E8\uACC4 ID", "Step ID");
    public string ValidationSetOverlays => T("ThreeD.Workbench.ValidationSetOverlays", "\uC624\uBC84\uB808\uC774", "Overlays");
    public string ValidationSetNoMetrics => T("ThreeD.Workbench.ValidationSetNoMetrics", "\uC774 \uB2E8\uACC4\uC5D0\uB294 \uCE21\uC815\uAC12\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.", "This step has no metrics.");
    public string ValidationSetNoOverlays => T("ThreeD.Workbench.ValidationSetNoOverlays", "\uC774 \uB2E8\uACC4\uC5D0\uB294 \uC624\uBC84\uB808\uC774 \uC815\uBCF4\uAC00 \uC5C6\uC2B5\uB2C8\uB2E4.", "This step has no overlay evidence.");
    public string ValidationSetComparisonHint => T(
        "ThreeD.Workbench.ValidationSetComparisonHint",
        "\uB808\uC2DC\uD53C \uC785\uB825 \uB370\uC774\uD130\uC640 \uC120\uD0DD \uC0D8\uD50C\uC744 \uB3C4\uD0B9 \uCD9C\uB825 \uBE44\uAD50\uC5D0 \uC5FD\uB2C8\uB2E4.",
        "Open the recipe source and selected sample in docked Output Compare. The recipe and main 3D Viewer input are not changed.");
    public string ColumnEvidence => T("ThreeD.Column.Evidence", "\uC2E4\uD589 \uADFC\uAC70", "Execution evidence");
    public string SessionLog => T("ThreeD.Workbench.SessionLog", "\uC138\uC158 \uB85C\uADF8", "Session Log");
    public string WorkbenchApplicationLogRetention => T(
        "ThreeD.Workbench.ApplicationLogRetention",
        $"\uBA54\uBAA8\uB9AC\uC5D0\uB294 \uCD5C\uC2E0 \uD56D\uBAA9 {ToolWorkbenchViewModel.MaximumRunLogEntries:N0}\uAC1C\uB9CC \uD45C\uC2DC\uD569\uB2C8\uB2E4. \uBAA8\uB4E0 Workbench \uC774\uBCA4\uD2B8\uB294 \uC21C\uD658 \uC800\uC7A5\uB418\uB294 Application Log \uD30C\uC77C\uC5D0\uB3C4 \uAE30\uB85D\uB429\uB2C8\uB2E4.",
        $"Latest {ToolWorkbenchViewModel.MaximumRunLogEntries:N0} entries are shown in memory. Every Workbench event is also written to rolling Application Log files.");
    public string HeightProfile => T("ThreeD.Workbench.HeightProfile", "\uB192\uC774 \uB2E8\uBA74", "Height Profile");
    public string FitDiagnostics => T("ThreeD.Workbench.FitDiagnostics", "\uD53C\uD305 \uC9C4\uB2E8", "Fit Diagnostics");
    public string IntersectionEvidence => T("ThreeD.Workbench.IntersectionEvidence", "\uAD50\uC810 \uC815\uBCF4", "Intersection Evidence");
    public string CorrespondenceEvidence => T("ThreeD.Workbench.CorrespondenceEvidence", "\uB300\uC751 \uC815\uBCF4", "Correspondence Evidence");
    public string OutputCompare => T("ThreeD.Workbench.OutputCompare", "\uCD9C\uB825 \uBE44\uAD50", "Output Compare");
    public string OutputCompareTitle => T("ThreeD.Workbench.OutputCompareTitle", "\uD604\uC7AC \uACB0\uACFC \uBE44\uAD50", "Compare current outputs");
    public string OutputCompareDetail => T("ThreeD.Workbench.OutputCompareDetail", "열린 입력과 결과만 고정 가능", "Pin only currently loaded sources or outputs to docked compare slots. Selection never edits or executes the recipe.");
    public string OutputCompareNoSelection => T("ThreeD.Workbench.OutputCompareNoSelection", "\uACE0\uC815\uB41C \uACB0\uACFC \uC5C6\uC74C", "No output pinned");
    public string OutputComparePinnedOutput => T("ThreeD.Workbench.OutputComparePinnedOutput", "\uACE0\uC815 \uACB0\uACFC", "Pinned output");
    public string OutputCompareSourceBaseline => T(
        "ThreeD.Workbench.OutputCompareSourceBaseline",
        "원본 기준",
        "Source quality baseline");
    public string OutputCompareQualityDeltaSummaryFormat => T(
        "ThreeD.Workbench.OutputCompareQualityDeltaSummaryFormat",
        "원본 값 있음 {0:N0} · 누락 {1:N0} → 처리 결과 값 있음 {2:N0} ({3}) · 누락 {4:N0} ({5}) · 제외 {6} · {7}",
        "Source valid {0:N0} \u00B7 missing {1:N0} \u2192 result valid {2:N0} ({3}) \u00B7 missing {4:N0} ({5}) \u00B7 excluded {6} \u00B7 {7}");
    public string OutputCompareQualityDeltaUnavailable => T(
        "ThreeD.Workbench.OutputCompareQualityDeltaUnavailable",
        "비교 데이터 없음",
        "Quality delta unavailable");
    public string OutputComparePreparationQualitySummaryFormat => T(
        "ThreeD.Workbench.OutputComparePreparationQualitySummaryFormat",
        "\uC6D0\uBCF8 {0} \u2192 \uCC98\uB9AC \uACB0\uACFC {1} | {2}",
        "Source {0} \u2192 result {1} | {2}");
    public string OutputCompareOutliersNotEvaluated => T(
        "ThreeD.Workbench.OutputCompareOutliersNotEvaluated",
        "평가 안 함",
        "not evaluated");
    public string RoiCropQualityDeltaEvidence => T(
        "ThreeD.Workbench.RoiCropQualityDeltaEvidence",
        "ROI / Crop\uC5D0\uC11C \uC774\uC0C1\uCE58\uB97C \uD3C9\uAC00\uD558\uC9C0 \uC54A\uC74C",
        "not evaluated by ROI / Crop");
    public string LevelSurfaceQualityDeltaEvidence => T(
        "ThreeD.Workbench.LevelSurfaceQualityDeltaEvidence",
        "Level Surface\uC5D0\uC11C \uC774\uC0C1\uCE58\uB97C \uD3C9\uAC00\uD558\uC9C0 \uC54A\uC74C",
        "not evaluated by Level Surface");
    public string DomainMaskQualityDeltaEvidence => T(
        "ThreeD.Workbench.DomainMaskQualityDeltaEvidence",
        "\uB3C4\uBA54\uC778 \uC140\uC740 \uC5F0\uACB0 \uC601\uC5ED\uC758 \uD569\uC9D1\uD569",
        "domain cells are the explicit Connected Region union");
    public string RemoveOutlierQualityDeltaEvidence => T(
        "ThreeD.Workbench.RemoveOutlierQualityDeltaEvidence",
        "Remove Outlier Pixels \uB9C8\uC2A4\uD06C\uB85C \uAC80\uCD9C\uB428",
        "detected by Remove Outlier Pixels mask");
    public string FilterQualityDeltaEvidence => T(
        "ThreeD.Workbench.FilterQualityDeltaEvidence",
        "Median Filter\uC5D0\uC11C \uC774\uC0C1\uCE58\uB97C \uD3C9\uAC00\uD558\uC9C0 \uC54A\uC74C",
        "not evaluated by Median Filter");
    public string OutputCompareSourceIdentityRetained => T(
        "ThreeD.Workbench.OutputCompareSourceIdentityRetained",
        "\uC6D0\uBCF8 ID \uC720\uC9C0",
        "source identity retained");
    public string DomainMaskReducedDetail => T(
        "ThreeD.Workbench.DomainMaskReducedDetail",
        "마스크 영역으로 제한",
        "Limited to valid region");
    public string DomainMaskArtifactDetailFormat => T(
        "ThreeD.Workbench.DomainMaskArtifactDetailFormat",
        "{0} × {1} | 값 있음 {2:N0}개 | 누락 {3:N0}개 | {4} | {5} | {6}",
        "{0} × {1} | valid {2:N0} | missing {3:N0} | {4} | {5} | {6}");
    public string SourceArtifactReadyDetailFormat => T(
        "ThreeD.Workbench.SourceArtifactReadyDetailFormat",
        "검증된 C3D 입력 · {0} × {1}",
        "Verified C3D source · {0} × {1}");
    public string ConnectedRegionArtifactDetailFormat => T(
        "ThreeD.Workbench.ConnectedRegionArtifactDetailFormat",
        "연결 영역 {0:N0}개 · 마스크 {1} · 필터 결과 {2} · 원본 {3}",
        "{0:N0} region(s) | mask {1} | filtered {2} | root {3}");
    public string EditableRegionArtifactDetailFormat => T(
        "ThreeD.Workbench.EditableRegionArtifactDetailFormat",
        "영역 {0} · 정확한 셀 {1:N0}개 · 범위 {2} × {3} · 연결 {4}",
        "region {0} | {1:N0} exact cell(s) | bounds {2} × {3} | connected {4}");
    public string RemoveOutlierArtifactDetailFormat => T(
        "ThreeD.Workbench.RemoveOutlierArtifactDetailFormat",
        "{0} × {1} | 제거 {2:N0}개 | 이상치 마스크 {3} | {4} | {5}",
        "{0} × {1} | removed {2:N0} | outlier mask {3} | {4} | {5}");
    public string RoiCropArtifactDetailFormat => T(
        "ThreeD.Workbench.RoiCropArtifactDetailFormat",
        "{0} × {1} | 원본 위치 ({2}, {3}) | 값 있음 {4:N0}개 | 누락 {5:N0}개 | {6} | {7}",
        "{0} × {1} | source origin ({2}, {3}) | valid {4:N0} | missing {5:N0} | {6} | {7}");
    public string LevelSurfaceArtifactDetailFormat => T(
        "ThreeD.Workbench.LevelSurfaceArtifactDetailFormat",
        "{0} × {1} | 기준 RMS {2:0.##} | 변환 {3} | 레벨 좌표계 {4} | 좌표계 체인 {5} | 품질 {6} {7} | {8} | {9}",
        "{0} × {1} | reference RMS {2:0.##} | transform {3} | level frame {4} | frame chain {5} | quality {6} {7} | {8} | {9}");
    public string FilterArtifactDetailFormat => T(
        "ThreeD.Workbench.FilterArtifactDetailFormat",
        "격자 {0} × {1} | {2} | {3}",
        "grid {0} × {1} | {2} | {3}");
    public string HeightThresholdArtifactDetailFormat => T(
        "ThreeD.Workbench.HeightThresholdArtifactDetailFormat",
        "격자 {0} × {1} | 임계값 {2:0.##} | 유지 {3:N0}개 · 제거 {4:N0}개 | {5}",
        "grid {0} × {1} | threshold {2:0.##} | retained {3:N0} · removed {4:N0} | {5}");
    public string HeightDifferenceEdgeArtifactDetailFormat => T(
        "ThreeD.Workbench.HeightDifferenceEdgeArtifactDetailFormat",
        "포인트 {0:N0}개 | {1}",
        "{0:N0} points | {1}");
    public string LineFitArtifactDetailFormat => T(
        "ThreeD.Workbench.LineFitArtifactDetailFormat",
        "인라이어 {0:N0}/{1:N0}개 | {2}",
        "inliers {0:N0}/{1:N0} | {2}");
    public string TwoPointLineArtifactDetailFormat => T(
        "ThreeD.Workbench.TwoPointLineArtifactDetailFormat",
        "선택 점 ({0}, {1}) → ({2}, {3}) | {4}",
        "ordered picks ({0}, {1}) -> ({2}, {3}) | {4}");
    public string ThreePointPlaneArtifactDetailFormat => T(
        "ThreeD.Workbench.ThreePointPlaneArtifactDetailFormat",
        "선택 점 ({0}, {1}) → ({2}, {3}) → ({4}, {5}) | {6}",
        "ordered picks ({0}, {1}) -> ({2}, {3}) -> ({4}, {5}) | {6}");
    public string DatumPlaneDeviationArtifactDetailFormat => T(
        "ThreeD.Workbench.DatumPlaneDeviationArtifactDetailFormat",
        "{0} | P2V {1:0.##} 원시 높이 | 사용 샘플 {2:N0}개 | {3}",
        "{0} | P2V {1:0.##} raw-height | {2:N0} samples | {3}");
    public string LineIntersectionArtifactDetailFormat => T(
        "ThreeD.Workbench.LineIntersectionArtifactDetailFormat",
        "{0} | 간격 {1:0.##} | 예각 {2:0.##}도",
        "{0} | gap {1:0.##} | acute {2:0.##} degrees");
    public string LandmarkCorrespondenceArtifactDetailFormat => T(
        "ThreeD.Workbench.LandmarkCorrespondenceArtifactDetailFormat",
        "쌍 {0}/4 | 입력 데이터 순위 {1}/4 | 참조 순위 {2}/4 | 대응 정보 전용",
        "{0}/4 pairs | source rank {1}/4 | reference rank {2}/4 | correspondence evidence only");
    public string XyzAffineSolveArtifactDetailFormat => T(
        "ThreeD.Workbench.XyzAffineSolveArtifactDetailFormat",
        "조건수 {0:0.##} | 최대 잔차 {1:0.##} | 행렬 정보 전용",
        "condition {0:0.##} | max residual {1:0.##} | matrix evidence only");
    public string XyzAffineApplyArtifactDetailFormat => T(
        "ThreeD.Workbench.XyzAffineApplyArtifactDetailFormat",
        "변환한 점 {0:N0}개 | 원본 누락 셀 {1:N0}개 | A3 재격자화 제외",
        "{0:N0} finite transformed points | {1:N0} missing source cells | A3 re-grid excluded");
    public string RegridHeightFieldArtifactDetailFormat => T(
        "ThreeD.Workbench.RegridHeightFieldArtifactDetailFormat",
        "채워진 셀 {0:N0}/{1:N0} | 커버리지 {2:P2} | 누락 {3:N0}개 | 충돌 {4:N0}개",
        "{0:N0}/{1:N0} populated | coverage {2:P2} | missing {3:N0} | collisions {4:N0}");
    public string MeasurementArtifactDetailFormat => T(
        "ThreeD.Workbench.MeasurementArtifactDetailFormat",
        "{0} | {1}",
        "{0} | {1}");
    public string DisplayedOutputs => T("ThreeD.Workbench.DisplayedOutputs", "Viewer \uACB0\uACFC", "Displayed Outputs");
    public string DisplayedOutputsTitle => T("ThreeD.Workbench.DisplayedOutputsTitle", "\uACB0\uACFC \uD45C\uC2DC", "Displayed Outputs / Overlay Manager");
    public string DisplayedOutputsDetail => T("ThreeD.Workbench.DisplayedOutputsDetail", "\uB192\uC774 \uB370\uC774\uD130·\uB192\uC774\uCC28 \uC774\uBBF8\uC9C0 \uD45C\uC2DC \uBC0F \uBE44\uAD50 · \uCE21\uC815\uAC12·\uAC80\uCD9C \uACB0\uACFC\uB294 \uC0C1\uC138 \uC815\uBCF4", "View or compare C3D and signed-delta images · Measurements and detections in Details");
    public string DisplayedOutputsNoViewerSelection => T("ThreeD.Workbench.DisplayedOutputsNoViewerSelection", "Viewer \uD45C\uC2DC \uACB0\uACFC \uBBF8\uC120\uD0DD", "No output selected for the Viewer");
    public string CurrentViewerDisplay => T("ThreeD.Workbench.CurrentViewerDisplay", "\uD604\uC7AC \uBDF0 \uD45C\uC2DC", "Current viewer display");
    public string DisplayedInViewer => T("ThreeD.Workbench.DisplayedInViewer", "Viewer\uC5D0 \uD45C\uC2DC\uB428", "Displayed in Viewer");
    public string ShowInViewer => T("ThreeD.Command.ShowInViewer", "Viewer\uC5D0 \uD45C\uC2DC", "Show in Viewer");
    public string PinToCompare => T("ThreeD.Command.PinToCompare", "\uBE44\uAD50\uC5D0 \uACE0\uC815", "Pin to Compare");
    public string FocusStep => T("ThreeD.Command.FocusStep", "\uD574\uB2F9 Tool\uB85C \uC774\uB3D9", "Go to tool");
    public string DisplayedOutputsSummaryFormat => T("ThreeD.Workbench.DisplayedOutputsSummaryFormat", "\uB192\uC774 \uB370\uC774\uD130 {0} | \uCE21\uC815\u00B7\uAC80\uCD9C \uACB0\uACFC {1}", "{0} renderable | {1} evidence-only");
    public string DisplayableC3DData => T("ThreeD.Workbench.DisplayableC3DData", "C3D Viewer \uB370\uC774\uD130 \uC0AC\uC6A9 \uAC00\uB2A5", "C3D viewer data available");
    public string DisplayableHeightImageData => T("ThreeD.Workbench.DisplayableHeightImageData", "편차 데이터 표시 가능", "Signed delta display available");
    public string EvidenceOnlyOutput => T("ThreeD.Workbench.EvidenceOnlyOutput", "\uAC80\uD1A0\uC6A9 \uACB0\uACFC \u2014 3D \uD45C\uC2DC \uC5C6\uC74C", "Review result \u2014 no 3D display");
    public string NoCurrentDisplayableOutput => T("ThreeD.Workbench.NoCurrentDisplayableOutput", "\uD604\uC7AC \uD45C\uC2DC \uAC00\uB2A5\uD55C \uACB0\uACFC \uC5C6\uC74C", "No current displayable output");
    public string PinnedSlotsFormat => T("ThreeD.Workbench.PinnedSlotsFormat", "\uBE44\uAD50 \uC2AC\uB86F {0}\uC5D0 \uACE0\uC815", "Pinned to comparison slot {0}");
    public string FlowMap => T("ThreeD.Workbench.FlowMap", "\uD750\uB984 \uB9F5", "Flow Map");
    public string FlowMapTitle => T("ThreeD.Workbench.FlowMapTitle", "\uC785\uB825 \u2192 Tool \u2192 \uCD9C\uB825", "Input → Tool → Typed output");
    public string FlowMapDetail => T("ThreeD.Workbench.FlowMapDetail", "\uD2B8\uB9AC \uC120\uD0DD\uACFC \uB3D9\uAE30\uD654\uB41C \uC77D\uAE30 \uC804\uC6A9 \uB370\uC774\uD130 \uACBD\uB85C\uC785\uB2C8\uB2E4.", "Read-only data routes synchronized with the tree. It does not edit connections or run a tool.");
    public string FlowMapReadOnly => T("ThreeD.Workbench.FlowMapReadOnly", "\uC77D\uAE30 \uC804\uC6A9 \u2022 \uC5F0\uACB0 \uC218\uC815 \uC5C6\uC74C", "Read-only • no connection edits");
    public string FlowMapInput => T("ThreeD.Workbench.FlowMapInput", "\uC785\uB825 \uD3EC\uD2B8", "Input port");
    public string FlowMapOutput => T("ThreeD.Workbench.FlowMapOutput", "\uCD9C\uB825 \uD3EC\uD2B8", "Output port");
    public string PipelineEmptyHint => T("ThreeD.Workbench.PipelineEmptyHint", "\uAC80\uC0AC Tool \uCD94\uAC00", "Add an inspection tool");
    public string FlowMapEmptyHint => T("ThreeD.Workbench.FlowMapEmptyHint", "\uAC80\uC0AC Tool \uCD94\uAC00", "Add an inspection tool");
    public string RecipeSource => T("ThreeD.Workbench.RecipeSource", "\uB808\uC2DC\uD53C \uC785\uB825 \uB370\uC774\uD130", "Recipe source");
    public string RecipeNavigator => T("ThreeD.Workbench.RecipeNavigator", "\uAC80\uC0AC \uB2E8\uACC4 \uBAA9\uB85D", "Inspection steps");
    public string CompatibleToolCatalogTitle => T("ThreeD.Workbench.CompatibleToolCatalogTitle", "\uB2E4\uC74C \uD638\uD658 Tool", "Compatible next tools");
    public string CompatibleToolCatalogSummaryFormat => T("ThreeD.Workbench.CompatibleToolCatalogSummaryFormat", "\uD638\uD658 {0}\uAC1C \u00B7 \uCC28\uB2E8 {1}\uAC1C", "{0} compatible \u00B7 {1} blocked");
    public string CompatibleToolCatalogEmpty => T("ThreeD.Workbench.CompatibleToolCatalogEmpty", "\uB2E4\uC74C Tool \uCD94\uCC9C\uC744 \uC704\uD55C \uD604\uC7AC \uC785\uB825\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.", "No current inputs are available for a next-tool suggestion.");
    public string SelectCompatibleTool => T("ThreeD.Command.SelectCompatibleTool", "Toolbox\uC5D0\uC11C \uC120\uD0DD", "Select in Toolbox");
    public string AddCompatibleTool => T("ThreeD.Command.AddCompatibleTool", "\uCD94\uAC00", "Add");
    public string AddCompatibleToolToolTip => T("ThreeD.Command.AddCompatibleToolToolTip", "\uD45C\uC2DC\uB41C \uC785\uB825\uC744 \uC5F0\uACB0\uD574 \uB2E8\uACC4 \uCD94\uAC00", "Add a step using the displayed inputs");
    public string CompatibleToolBlocked => T("ThreeD.Workbench.CompatibleToolBlocked", "입력 조건 불충족", "Blocked by source quality");
    public string CompatibleToolBlockerLabel => T("ThreeD.Workbench.CompatibleToolBlockerLabel", "\uB2E4\uC74C \uBBF8\uCDA9\uC871 \uC785\uB825", "Next missing input");
    public string CompatibleToolBlockerDetailFormat => T("ThreeD.Workbench.CompatibleToolBlockerDetailFormat", "{0}: {1} \uD544\uC694", "{0}: requires {1}");
    public string RepairRoute => T("ThreeD.Command.RepairRoute", "입력 연결 설정", "Edit input connections");
    public string RepairRouteToolTip => T("ThreeD.Command.RepairRouteToolTip", "연결 문제가 있는 Tool의 입력 설정을 엽니다.", "Open input settings for the tool with a connection problem.");
    public string AddInspectionStep => T("ThreeD.Workbench.AddInspectionStep", "\uAC80\uC0AC \uB2E8\uACC4 \uCD94\uAC00", "Add inspection step");
    public string StepProperties => T("ThreeD.Workbench.StepProperties", "\uB2E8\uACC4 \uC18D\uC131", "Step properties");
    public string NoRecipeStepSelected => T("ThreeD.Workbench.NoRecipeStepSelected", "\uB2E8\uACC4 \uC124\uC815 \uB300\uAE30", "Step setup is waiting");
    public string NoRecipeStepSelectedDetail => T("ThreeD.Workbench.NoRecipeStepSelectedDetail", "\uAC80\uC0AC Tool \uC120\uD0DD", "Select an inspection tool");
    public string NoTaughtStepSelected => T("ThreeD.Workbench.NoTaughtStepSelected", "\uC120\uD0DD\uD55C \uD2F0\uCE6D \uB2E8\uACC4 \uC5C6\uC74C", "No taught step selected");
    public string SelectedPipelineStepTitleFormat => T("ThreeD.Workbench.SelectedPipelineStepTitleFormat", "\uB2E8\uACC4 {0}: {1}", "Step {0}: {1}");
    public string RecipePipelineTeachReview => T("ThreeD.Workbench.RecipePipelineTeachReview", "\uB808\uC2DC\uD53C \uD30C\uC774\uD504\uB77C\uC778 / \uD2F0\uCE6D \uAC80\uD1A0", "Recipe Pipeline / Teach Review");
    public string Validate => T("ThreeD.Command.Validate", "\uAC80\uC99D", "Validate");
    public string MoveUp => T("ThreeD.Command.MoveUp", "\uC704\uB85C", "Up");
    public string MoveDown => T("ThreeD.Command.MoveDown", "\uC544\uB798\uB85C", "Down");
    public string Remove => T("ThreeD.Command.Remove", "\uC0AD\uC81C", "Remove");
    public string ColumnNumber => T("ThreeD.Column.Number", "\uBC88\uD638", "#");
    public string ColumnTool => T("ThreeD.Column.Tool", "Tool", "Tool");
    public string ColumnInputs => T("ThreeD.Column.Inputs", "\uC785\uB825", "Inputs");
    public string ColumnTypedOutput => T("ThreeD.Column.TypedOutput", "\uCD9C\uB825", "Typed output");
    public string ColumnState => T("ThreeD.Column.State", "\uC0C1\uD0DC", "State");
    public string Preview => T("ThreeD.Command.Preview", "\uBBF8\uB9AC\uBCF4\uAE30", "Preview");
    public string Run => T("ThreeD.Command.Run", "\uC2E4\uD589", "Run");
    public string Publish => T("ThreeD.Command.Publish", "결과 적용", "Apply result");
    public string PublishHelpText => T("ThreeD.Command.PublishHelpText", "Preview 결과 적용", "Publish the current non-stale Preview without re-running");
    public string RunAllHelpText => T("ThreeD.Command.RunAllHelpText", "레시피 전체 실행", "Run the complete inspection recipe");
    public string SelectInspectionTool => T("ThreeD.Workbench.SelectInspectionTool", "\uAC80\uC0AC Tool \uC120\uD0DD", "Select an inspection tool");
    public string Cancel => T("ThreeD.Command.Cancel", "\uCDE8\uC18C", "Cancel");
    public string SelectedPaletteItem => T("ThreeD.Workbench.SelectedPaletteItem", "\uC120\uD0DD Tool", "Selected palette item");
    public string Input => T("ThreeD.Label.Input", "\uC785\uB825", "Input");
    public string Output => T("ThreeD.Label.Output", "\uCD9C\uB825", "Output");
    public string ParameterAdapter => T("ThreeD.Label.ParameterAdapter", "\uC124\uC815 \uD3B8\uC9D1 \uC9C0\uC6D0", "Parameter adapter");
    public string Inputs => T("ThreeD.Label.Inputs", "\uC785\uB825", "Inputs");
    public string InputParameterOutputSummary => T("ThreeD.Label.InputParameterOutputSummary", "\uC785\uB825 \u2192 \uC124\uC815\uAC12 \u2192 \uCD9C\uB825", "Inputs → Parameters → Output");
    public string TypedParameters => T("ThreeD.Label.TypedParameters", "Tool \uC124\uC815", "Typed parameters");
    public string StepAdapterNoStepSelected => T("ThreeD.Workbench.StepAdapterNoStepSelected", "\uC120\uD0DD\uD55C \uB2E8\uACC4 \uC5C6\uC74C", "No step selected");
    public string StepAdapterPartiallySupported => T("ThreeD.Workbench.StepAdapterPartiallySupported", "\uBD80\uBD84 \uC9C0\uC6D0 - \uC124\uC815\uAC12\uC740 \uC77D\uAE30 \uC804\uC6A9\uC73C\uB85C \uBCF4\uC874\uB428", "Partially supported - parameters are preserved read-only");
    public string StepAdapterReady => T("ThreeD.Workbench.StepAdapterReady", "\uC124\uC815 \uD3B8\uC9D1 \uAC00\uB2A5", "Settings available");
    public string StepAdapterReadyUnmappedFormat => T("ThreeD.Workbench.StepAdapterReadyUnmappedFormat", "\uD3B8\uC9D1\uD560 \uC218 \uC5C6\uB294 \uC124\uC815 {0}\uAC1C \u00B7 \uC800\uC7A5\uAC12 \uC720\uC9C0", "{0} settings cannot be edited · stored values preserved");
    public string StepParameterSelectTypedTool => T(
        "ThreeD.Workbench.StepParameterSelectTypedTool",
        "Tool \uC120\uD0DD",
        "Select a tool");
    public string StepParameterUnsupportedEditor => T(
        "ThreeD.Workbench.StepParameterUnsupportedEditor",
        "\uC774 \uB2E8\uACC4\uB294 \uBCF4\uC874\uB418\uC9C0\uB9CC \uC544\uC9C1 Tool \uC124\uC815 \uD3B8\uC9D1\uAE30\uB97C \uC0AC\uC6A9\uD560 \uC218 \uC5C6\uC2B5\uB2C8\uB2E4.",
        "This step is preserved, but no typed parameter editor is available yet.");
    public string StepParameterMatchesRecipe => T(
        "ThreeD.Workbench.StepParameterMatchesRecipe",
        "\uD604\uC7AC \uB808\uC2DC\uD53C\uC640 \uC77C\uCE58",
        "Parameters match committed recipe · Editing runs neither Preview nor Publish");
    public string StepParameterPendingChanges => T(
        "ThreeD.Workbench.StepParameterPendingChanges",
        "\uBCC0\uACBD\uAC12 \uC801\uC6A9 \uB610\uB294 \uCDE8\uC18C",
        "Apply or discard parameter changes");
    public string SelectedToolExampleLabel => T("ThreeD.Workbench.SelectedToolExampleLabel", "입력 예시", "Example");
    public string SelectedToolExpectedOverlayLabel => T("ThreeD.Workbench.SelectedToolExpectedOverlayLabel", "예상 오버레이", "Expected overlay");
    public string SelectedToolEmptyExample => T(
        "ThreeD.Workbench.SelectedToolEmptyExample",
        "검사 단계 선택: 입력 예시",
        "Select a step for an input example");
    public string SelectedToolEmptyExpectedOverlay => T(
        "ThreeD.Workbench.SelectedToolEmptyExpectedOverlay",
        "검사 단계 선택: 예상 오버레이",
        "Select a step for its expected overlay");
    public string SelectedToolStateLabel => T("ThreeD.Workbench.SelectedToolStateLabel", "공통 상태", "Common state");
    public string SelectedToolOutputPolicyLabel => T("ThreeD.Workbench.SelectedToolOutputPolicyLabel", "출력 사용", "Output policy");
    public string OutputEnabled => T("ThreeD.Workbench.OutputEnabled", "생성 허용", "Enabled");
    public string OutputDisabled => T("ThreeD.Workbench.OutputDisabled", "생성 안 함", "Disabled");
    public string Discard => T("ThreeD.Command.Discard", "\uBCC0\uACBD \uCDE8\uC18C", "Discard");
    public string ApplyParameters => T("ThreeD.Command.ApplyParameters", "\uC124\uC815\uAC12 \uC801\uC6A9", "Apply parameters");
    public string Produces => T("ThreeD.Label.Produces", "\uCD9C\uB825 \uD615\uC2DD", "Output type");
    public string OutputEntity => T("ThreeD.Label.OutputEntity", "\uCD9C\uB825 \uB370\uC774\uD130", "Output entity");
    public string ExpectedData => T("ThreeD.Label.ExpectedData", "\uD544\uC218 \uC785\uB825 \uD615\uC2DD", "Required input type");
    public string InputEntities => T("ThreeD.Label.InputEntities", "\uC785\uB825 \uB370\uC774\uD130 ID (;\uB85C \uAD6C\uBD84)", "Input data IDs (separate with ;)");
    public string SelectedRoute => T("ThreeD.Workbench.SelectedRoute", "\uC120\uD0DD\uD55C \uAC80\uC0AC \uB2E8\uACC4", "Selected inspection step");
    public string OpenSelectedToolLab => T("ThreeD.Command.OpenSelectedToolLab", "\uC0C1\uC138 \uC124\uC815 \uC5F4\uAE30", "Open detailed settings");
    public string RemoveStep => T("ThreeD.Command.RemoveStep", "\uB2E8\uACC4 \uC0AD\uC81C", "Remove step");
    public string ToolLabReview => T("ThreeD.ToolLab.Review", "Tool 설정", "Tool settings");
    public string ToolLabReviewDetail => T("ThreeD.ToolLab.ReviewDetail", "영역·조건 설정 후 미리보기", "Set regions and conditions, then Preview");
    public string ShowInput => T("ThreeD.Command.ShowInput", "\uC785\uB825 \uBCF4\uAE30", "Show input");
    public string TeachingSelections => T("ThreeD.Workbench.TeachingSelections", "\uD2F0\uCE6D \uC120\uD0DD \uC601\uC5ED", "Teaching selections");
    public string ThicknessRoiTeaching => T("ThreeD.Workbench.ThicknessRoiTeaching", "\uB450\uAED8 \uAC80\uC0AC ROI \uD2F0\uCE6D", "Thickness ROI teaching");
    public string ThicknessRoiTeachingDetail => T(
        "ThreeD.Workbench.ThicknessRoiTeachingDetail",
        "1. \uAE30\uC900\uBA74 ROI \uC9C0\uC815·\uC801\uC6A9 2. \uCE21\uC815\uBA74 ROI \uC9C0\uC815·\uC801\uC6A9 3. \uD5C8\uC6A9\uAC12 \uC124\uC815 \uD6C4 \uBBF8\uB9AC\uBCF4\uAE30 · \uACB0\uACFC: \uAE30\uC900\uBA74\uC5D0\uC11C \uCE21\uC815\uBA74\uAE4C\uC9C0\uC758 H\uCD95 \uAC70\uB9AC",
        "1. Set and apply Reference surface ROI. 2. Set and apply Measurement surface ROI. 3. Set limits and Preview. Result: signed H-axis separation from the fitted reference plane.");
    public string ThicknessRoiReadyDetail => T(
        "ThreeD.Workbench.ThicknessRoiReadyDetail",
        "\uC800\uC7A5\uB41C ROI · \uBCC0\uACBD \uC2DC ROI \uAD50\uCCB4 \uD6C4 Viewer\uC5D0\uC11C \uB450 \uBAA8\uC11C\uB9AC \uC9C0\uC815 · \uD5C8\uC6A9\uAC12 \uD655\uC778 \uD6C4 \uBBF8\uB9AC\uBCF4\uAE30",
        "Saved ROI · To change it, select Replace ROI and pick the two corners · Check tolerances, then Preview");
    public string ThicknessMeasurementRoi => T("ThreeD.Workbench.ThicknessMeasurementRoi", "\uB450\uAED8 \uCE21\uC815 ROI", "Thickness measurement ROI");
    public string TwoGridCorners => T("ThreeD.Workbench.TwoGridCorners", "3D Grid 모서리 2개", "2 grid corners");
    public string RecipeOwnedSelection => T("ThreeD.Workbench.RecipeOwnedSelection", "\uB808\uC2DC\uD53C\uC5D0 \uC800\uC7A5\uB41C ROI / \uC120\uD0DD", "Recipe-owned ROI / selection");
    public string StaleSelectionRecaptureDetail => T(
        "ThreeD.Workbench.StaleSelectionRecaptureDetail",
        "입력 데이터가 변경되어 선택 영역을 다시 지정해야 합니다.",
        "Recapture is required because the source binding changed.");
    public string CaptureSelection => T("ThreeD.Command.CaptureSelection", "\uC120\uD0DD \uC601\uC5ED \uC9C0\uC815", "Capture selection");
    public string ReplaceSelection => T("ThreeD.Command.ReplaceSelection", "\uC120\uD0DD \uC601\uC5ED \uAD50\uCCB4", "Replace selection");
    public string RemoveSelection => T("ThreeD.Command.RemoveSelection", "\uC120\uD0DD \uC601\uC5ED \uC0AD\uC81C", "Remove selection");
    public string UseExistingSelection => T("ThreeD.Workbench.UseExistingSelection", "\uAE30\uC874 \uD638\uD658 ROI / \uC120\uD0DD \uC601\uC5ED \uC7AC\uC0AC\uC6A9", "Reuse an existing compatible ROI / selection");
    public string UseSelection => T("ThreeD.Command.UseSelection", "\uC7AC\uC0AC\uC6A9", "Reuse");
    public string UndoLastPoint => T("ThreeD.Command.UndoLastPoint", "\uB9C8\uC9C0\uB9C9 \uD3EC\uC778\uD2B8 \uCDE8\uC18C", "Undo last point");
    public string ApplySelection => T("ThreeD.Command.ApplySelection", "ROI / \uC120\uD0DD \uC601\uC5ED \uC801\uC6A9", "Apply ROI / selection");
    public string SurfaceRoiEditor => T("ThreeD.Workbench.SurfaceRoiEditor", "\uD45C\uBA74 ROI \uD3B8\uC9D1", "Surface ROI editing");
    public string SurfaceRoiEditorDetail => T(
        "ThreeD.Workbench.SurfaceRoiEditorDetail",
        "ROI \uC870\uC815: \uD578\uB4E4 \uB610\uB294 \uC88C\uD45C\uAC12 · Enter \uC801\uC6A9 · Esc \uCDE8\uC18C",
        "Adjust ROI with handles or coordinates · Enter apply · Esc cancel");
    public string RoiRow => T("ThreeD.Workbench.RoiRow", "\uC2DC\uC791 Z (\uD589)", "Start Z (row)");
    public string RoiColumn => T("ThreeD.Workbench.RoiColumn", "\uC2DC\uC791 X (\uC5F4)", "Start X (column)");
    public string RoiRowCount => T("ThreeD.Workbench.RoiRowCount", "Z \uAE38\uC774 (\uD589)", "Z length (rows)");
    public string RoiColumnCount => T("ThreeD.Workbench.RoiColumnCount", "\uB108\uBE44 (\uC5F4)", "Width (columns)");
    public string SourceFrameFootprint => T("ThreeD.Workbench.SourceFrameFootprint", "\uC785\uB825 \uC88C\uD45C\uACC4 X/Z \uC601\uC5ED", "Source-frame X/Z footprint");
    public string SelectionCapture => T("ThreeD.Workbench.SelectionCapture", "ROI / \uC120\uD0DD \uC601\uC5ED \uC9C0\uC815", "ROI / selection capture");
    public string SelectionCaptureInactive => T("ThreeD.Workbench.SelectionCaptureInactive", "\uC9C0\uC815 \uB300\uAE30 \uC0C1\uD0DC", "Capture is inactive.");
    public string SelectionCaptureProgressFormat => T("ThreeD.Workbench.SelectionCaptureProgressFormat", "{0}/{1}\uAC1C \uC9C0\uC815 \u00B7 Esc\uB85C \uCDE8\uC18C", "{0}/{1} picked \u00B7 Esc cancels");
    public string ThreeDBoxReview => T("ThreeD.Workbench.ThreeDBoxReview", "3D Box \uAC80\uD1A0", "3D Box Review");
    public string OrderedVertices => T("ThreeD.Workbench.OrderedVertices", "\uC21C\uC11C\uAC00 \uC788\uB294 \uAF2D\uC9D3\uC810", "ordered vertices");
    public string OrderedPolygonVerticesReadyFormat => T(
        "ThreeD.Workbench.OrderedPolygonVerticesReadyFormat",
        "\uAF2D\uC9D3\uC810 {0}\uAC1C \u00B7 Enter \uC801\uC6A9 \u00B7 Esc \uCDE8\uC18C",
        "{0} vertices \u00B7 Enter applies \u00B7 Esc cancels");
    public string TransientCandidateEditProgress => T(
        "ThreeD.Workbench.TransientCandidateEditProgress",
        "\uC601\uC5ED \uC870\uC815: \uD578\uB4E4 \uB610\uB294 \uC218\uCE58 · Enter \uC801\uC6A9 · Esc \uCDE8\uC18C",
        "Adjust region with handles or values · Enter apply · Esc cancel");
    public string GridPolygonCaptureInstruction => T(
        "ThreeD.Workbench.GridPolygonCaptureInstruction",
        "\uAF2D\uC9D3\uC810 3\uAC1C \uC774\uC0C1 \uC21C\uC11C\uB300\uB85C \uC9C0\uC815 · Enter \uC801\uC6A9 · Esc \uCDE8\uC18C",
        "Set at least 3 vertices in order · Enter apply · Esc cancel");
    public string GridPolygonSourceFrameInvalid => T(
        "ThreeD.Workbench.GridPolygonSourceFrameInvalid",
        "입력 격자 안에서 좌표가 유한한 꼭짓점을 순서대로 지정 · 중복점·일직선 제외",
        "Use ordered, finite, distinct vertices inside the source grid · Nondegenerate polygon required");
    public string GridRectangleSourceFrameInvalid => T(
        "ThreeD.Workbench.GridRectangleSourceFrameInvalid",
        "ROI 값 오류 · 입력 좌표계의 X/Z 영역 표시 불가",
        "X/Z source-frame footprint unavailable until the ROI values are valid.");
    public string NoViewerSelectionRequired => T("ThreeD.Workbench.NoViewerSelectionRequired", "ROI 선택 불필요", "No Viewer selection required");
    public string OrderedGridVerticesFormat => T("ThreeD.Workbench.OrderedGridVerticesFormat", "{0} - \uC21C\uC11C\uAC00 \uC788\uB294 \uACA9\uC790 \uC815\uC810 {1}\uAC1C \uC774\uC0C1", "{0} - {1}+ ordered grid vertex(es)");
    public string C3DGridPicksFormat => T("ThreeD.Workbench.C3DGridPicksFormat", "{0} - C3D \uACA9\uC790 \uC120\uD0DD {1}\uAC1C", "{0} - {1} C3D grid pick(s)");
    public string LandmarkCorrespondenceRows => T("ThreeD.Workbench.LandmarkCorrespondenceRows", "Landmark 대응 행", "Landmark correspondence rows");
    public string SelectionRequirementUsesExistingEntities => T(
        "ThreeD.Workbench.SelectionRequirementUsesExistingEntities",
        "\uC785\uB825 \uB370\uC774\uD130 \uB610\uB294 \uC55E\uC120 Tool\uC758 \uB370\uC774\uD130\uB97C \uC0AC\uC6A9\uD569\uB2C8\uB2E4.",
        "Uses source data or an upstream tool output.");
    public string SelectionCaptureGeometryOnly => T(
        "ThreeD.Workbench.SelectionCaptureGeometryOnly",
        " 지정한 형상 저장",
        " Saves the specified geometry.");
    public string LandmarkCorrespondenceRequirementDetail => T(
        "ThreeD.Workbench.LandmarkCorrespondenceRequirementDetail",
        "\uC801\uC6A9\uD55C \uAD50\uC810 4\uAC1C\uC5D0 \uAE30\uC900 \uC88C\uD45C \uC5F0\uACB0 · \uC88C\uD45C\uACC4·\uB2E8\uC704·\uCD9C\uCC98·\uBC84\uC804·\uBE44\uD3C9\uBA74\uC131 \uC784\uACC4\uAC12 \uC785\uB825",
        "Match 4 applied intersections to reference coordinates · Enter frame, unit, provenance, revision and non-planarity threshold");
    public string NoToolSelected => T("ThreeD.Workbench.NoToolSelected", "\uC120\uD0DD\uB41C Tool \uC5C6\uC74C", "No tool selected");
    public string SelectedToolTitleFormat => T("ThreeD.Workbench.SelectedToolTitleFormat", "{0} / {1}", "{0} / {1}");
    public string NoSelectedToolState => T("ThreeD.Workbench.NoSelectedToolState", "\uC120\uD0DD \uC5C6\uC74C", "No selection");
    public string ViewerReferenceChip => T("ThreeD.Viewer.ReferenceChip", "\uAE30\uC900", "Reference");
    public string ViewerMeasurementChip => T("ThreeD.Viewer.MeasurementChip", "\uCE21\uC815", "Measure");
    public string ViewerRowAxis => T("ThreeD.Viewer.RowAxis", "\uD589", "Row");
    public string ViewerColumnAxis => T("ThreeD.Viewer.ColumnAxis", "\uC5F4", "Col");
    public string ViewerCellUnit => T("ThreeD.Viewer.Cell", "\uC140", "cell");
    public string SelectedToolGridRectangleFormat => T("ThreeD.Workbench.SelectedToolGridRectangleFormat", "\uC5F4 {0}, \uD589 {1}, \uC5F4 \uAC1C\uC218 {2}, \uD589 \uAC1C\uC218 {3}", "column {0}, row {1}, columns {2}, rows {3}");
    internal (string Name, string Description) TeachingSelectionPresentation(ToolWorkbenchTeachingSelectionRequirement requirement)
    {
        var (key, name, description) = requirement.Name switch
        {
            "Grid rectangle" => ("Crop", "사각 영역", "Grid에서 자를 영역의 대각 모서리 두 곳 선택"),
            "Edge search band" => ("Edge", "Edge 검색 영역", "Grid에서 Edge 검색 영역의 대각 모서리 두 곳 선택"),
            "Level reference ROI" => ("Level", "평탄화 기준 영역", "안정된 기준면의 대각 모서리 두 곳 선택 · 같은 Tool에 기준 영역 추가 가능"),
            "Warpage measurement ROI" => ("Warpage", "휨 측정 영역", "Grid에서 휨 측정 영역의 대각 모서리 두 곳 선택"),
            "Point pair" => ("PointPair", "두 점", "좌표 변환 결과에서 서로 다른 Grid 셀 두 개 선택"),
            "Line points" => ("Line", "직선 선택점", "서로 다른 Grid 셀 두 개를 순서대로 선택"),
            "Plane points" => ("Plane", "평면 선택점", "일직선상에 있지 않은 서로 다른 Grid 셀 세 개 선택"),
            "Datum measurement ROI" => ("Datum", "편차 측정 영역", "높이 편차 측정 영역의 대각 모서리 두 곳 선택"),
            "Circular surface ROI" => ("Circle", "원형 영역", "중심 셀과 경계 셀 순서로 선택 · 반지름: 두 셀 중심 사이 거리"),
            "Irregular surface region" => ("Outline", "다각형 영역", "Grid에서 꼭짓점 세 개 이상을 순서대로 선택 · 외곽선만 저장"),
            "Inspection domain polygon" => ("Domain", "검사 영역", "격자에서 꼭짓점 세 개 이상을 순서대로 선택 · 실행 시 현재 입력의 검사 영역 생성"),
            "Landmark correspondences" => ("Correspondence", "기준점 대응", "입력 기준점의 대응 기준 좌표 입력"),
            _ => (string.Empty, requirement.Name, requirement.Description)
        };
        return key.Length == 0
            ? (name, description)
            : (Resolve($"ThreeD.Workbench.SelectionRequirement.{key}.Name", name, requirement.Name),
                Resolve($"ThreeD.Workbench.SelectionRequirement.{key}.Description", description, requirement.Description));
    }

    internal string SelectedToolSelectionKindLabel(string kind) => kind switch
    {
        ToolRecipeSelectionKinds.GridRectangle => RecipeHealthGridRectangle,
        ToolRecipeSelectionKinds.PointSet => Resolve(
            "ThreeD.Workbench.SelectedToolSelectionKind.PointSet",
            "\uC810 \uC9D1\uD569 \uC120\uD0DD",
            "Point set selection"),
        ToolRecipeSelectionKinds.LandmarkCorrespondenceSet => RecipeHealthLandmarkSet,
        ToolRecipeSelectionKinds.OrientedBox3D => Resolve(
            "ThreeD.Workbench.SelectedToolSelectionKind.OrientedBox3D",
            "\uBC29\uD5A5 \uBC15\uC2A4 \uC120\uD0DD",
            "Oriented box selection"),
        ToolRecipeSelectionKinds.GridCircle => Resolve(
            "ThreeD.Workbench.SelectedToolSelectionKind.GridCircle",
            "Circle ROI",
            "Grid circle selection"),
        ToolRecipeSelectionKinds.GridPolygon => Resolve(
            "ThreeD.Workbench.SelectedToolSelectionKind.GridPolygon",
            "Polygon ROI",
            "Grid polygon selection"),
        _ => kind
    };
    public string NoRecipeOwnedRegion => T("ThreeD.Workbench.NoRecipeOwnedRegion", "\uC5F0\uACB0\uB41C \uC601\uC5ED \uC5C6\uC74C", "No connected region");
    public string SelectedToolInputFormat => T("ThreeD.Workbench.SelectedToolInputFormat", "\uC785\uB825 {0}", "Input {0}");
    public string SelectedToolInputNotAssigned => T("ThreeD.Workbench.SelectedToolInputNotAssigned", "\uD560\uB2F9\uB418\uC9C0 \uC54A\uC74C", "Not assigned");
    public string SelectedToolOutputValueLabel => T("ThreeD.Workbench.SelectedToolOutputValueLabel", "\uAC12", "Value");
    public string SelectedToolOutputDisabledDetailFormat => T(
        "ThreeD.Workbench.SelectedToolOutputDisabledDetailFormat",
        "단계 '{0}' 출력 꺼짐 · 미리보기·검사 시 결과와 검토 정보 미생성",
        "Step '{0}' output is disabled. Preview and Run do not produce this result or its review information.");
    public string SelectedToolRemovedOutliersLabel => T("ThreeD.Workbench.SelectedToolRemovedOutliersLabel", "제외한 셀", "Excluded cells");
    public string SelectedToolReferenceRmsLabel => T("ThreeD.Workbench.SelectedToolReferenceRmsLabel", "참조 RMS", "Reference RMS");
    public string SelectedToolOutputMissingCellsLabel => T("ThreeD.Workbench.SelectedToolOutputMissingCellsLabel", "출력 누락 셀", "Output missing cells");
    public string SelectedToolOutputCellsLabel => T("ThreeD.Workbench.SelectedToolOutputCellsLabel", "출력 셀", "Output cells");
    public string SelectedToolSignedDeltaLabel => T("ThreeD.Workbench.SelectedToolSignedDeltaLabel", "높이차 셀", "Height-difference cells");
    public string SelectedToolOutputPreviewRunningStatus => T("ThreeD.Workbench.SelectedToolOutputPreviewRunningStatus", "미리보기 실행 중", "Preview running");
    public string RoiCaptureReadyProgress => T(
        "ThreeD.Workbench.RoiCaptureReadyProgress",
        "\uADF8\uB9AC\uAE30 \uC644\uB8CC \u00B7 \uAC80\uD1A0 \uBAA8\uB4DC \u00B7 Enter \uC801\uC6A9 \u00B7 Esc \uCDE8\uC18C",
        "Drawing complete \u00B7 Review mode \u00B7 Enter applies \u00B7 Esc cancels");
    public string RoiCaptureStartInstruction => T(
        "ThreeD.Workbench.RoiCaptureStartInstruction",
        "\uD45C\uBA74\uC758 \uCCAB \uBAA8\uC11C\uB9AC \uC88C\uD074\uB9AD \uB610\uB294 ROI \uB300\uAC01\uC120 \uB4DC\uB798\uADF8",
        "Left-click the first surface corner or drag diagonally across the ROI");
    public string RoiCaptureSecondInstruction => T(
        "ThreeD.Workbench.RoiCaptureSecondInstruction",
        "\uBC18\uB300\uD3B8 \uBAA8\uC11C\uB9AC \uC88C\uD074\uB9AD",
        "Left-click the opposite corner");
    public string RoiCaptureReadyInstruction => T(
        "ThreeD.Workbench.RoiCaptureReadyInstruction",
        "\uD578\uB4E4\uB85C \uC601\uC5ED \uC870\uC815 \u00B7 Enter \uC801\uC6A9 \u00B7 Esc \uCDE8\uC18C",
        "Adjust the region with handles \u00B7 Enter applies \u00B7 Esc cancels");
    public string PlaneFlatnessRoiTeaching => T("ThreeD.Workbench.PlaneFlatnessRoiTeaching", "\uD3C9\uBA74\uB3C4 ROI \uD2F0\uCE6D \uC21C\uC11C", "Plane Flatness ROI teaching order");
    public string PlaneFlatnessRoiTeachingDetail => T("ThreeD.Workbench.PlaneFlatnessRoiTeachingDetail", "\uAE30\uC900 \uD3C9\uBA74 ROI \uC9C0\uC815 → \uCE21\uC815 ROI \uC9C0\uC815", "Set reference-plane ROI, then measurement ROI");
    public string ReferenceRoi => T("ThreeD.Workbench.ReferenceRoi", "\uAE30\uC900 \uD3C9\uBA74 ROI", "Reference ROI");
    public string MeasurementRoi => T("ThreeD.Workbench.MeasurementRoi", "\uCE21\uC815 ROI", "Measurement ROI");
    public string RoiComplete => T("ThreeD.Workbench.RoiComplete", "\uC644\uB8CC", "Complete");
    public string RoiWaiting => T("ThreeD.Workbench.RoiWaiting", "\uB300\uAE30", "Waiting");
    public string RoiMissing => T("ThreeD.Workbench.RoiMissing", "\uC5C6\uC74C", "Missing");
    public string RoiDrawing => T("ThreeD.Workbench.RoiDrawing", "\uADF8\uB9AC\uB294 \uC911", "Drawing");
    public string RoiReview => T("ThreeD.Workbench.RoiReview", "\uAC80\uD1A0", "Review");
    public string RoiApplied => T("ThreeD.Workbench.RoiApplied", "\uC801\uC6A9\uB428", "Applied");
    public string CaptureRoi => T("ThreeD.Command.CaptureRoi", "ROI \uC9C0\uC815", "Capture ROI");
    public string ReplaceRoi => T("ThreeD.Command.ReplaceRoi", "ROI \uAD50\uCCB4", "Replace ROI");
    public string DrawRoi => T("ThreeD.Command.DrawRoi", "ROI \uADF8\uB9AC\uAE30", "Draw ROI");
    public string RedrawRoi => T("ThreeD.Command.RedrawRoi", "ROI \uB2E4\uC2DC \uADF8\uB9AC\uAE30", "Redraw ROI");
    public string EditRoi => T("ThreeD.Command.EditRoi", "ROI \uD3B8\uC9D1", "Edit ROI");
    public string FitRoi => T("ThreeD.Command.FitRoi", "ROI \uB9DE\uCDA4", "Fit ROI");
    public string ReuseRoi => T("ThreeD.Command.ReuseRoi", "\uAE30\uC874 ROI \uC7AC\uC0AC\uC6A9", "Reuse ROI");
    public string ExistingCompatibleRoi => T("ThreeD.Workbench.ExistingCompatibleRoi", "\uC7AC\uC0AC\uC6A9\uD560 \uD638\uD658 ROI", "Compatible ROI to reuse");
    public string ReferenceRoiRequiredFirst => T("ThreeD.Workbench.ReferenceRoiRequiredFirst", "\uAE30\uC900 \uD3C9\uBA74 ROI \uBA3C\uC800 \uC9C0\uC815", "Set Reference ROI first");
    public string NoRoiTaught => T("ThreeD.Workbench.NoRoiTaught", "\uC9C0\uC815\uB41C ROI \uC5C6\uC74C", "No ROI taught");
    public string NoRecipeOwnedSelectionRouted => T("ThreeD.Workbench.NoRecipeOwnedSelectionRouted", "\uC774 Tool\uC5D0 \uC5F0\uACB0\uB41C \uC601\uC5ED\uC774 \uC5C6\uC2B5\uB2C8\uB2E4.", "No region is connected to this tool.");
    public string GapFlushRoiTeaching => T("ThreeD.Workbench.GapFlushRoiTeaching", "Gap / Flush ROI \uD2F0\uCE6D \uC21C\uC11C", "Gap / Flush ROI teaching order");
    public string GapFlushRoiTeachingDetail => T("ThreeD.Workbench.GapFlushRoiTeachingDetail", "U\uCD95 \uBC29\uD5A5\uC73C\uB85C \uB450 ROI \uC21C\uC11C \uC9C0\uC815 · ROI \uC21C\uC11C\uAC00 \uAC2D\uACFC \uB2E8\uCC28\uC758 \uBD80\uD638\uB97C \uACB0\uC815", "Set both ROIs in U-axis order · Order determines gap and flush signs");
    public string VolumeRoiTeaching => T("ThreeD.Workbench.VolumeRoiTeaching", "\uCCB4\uC801 ROI \uD2F0\uCE6D \uC21C\uC11C", "Volume ROI teaching order");
    public string VolumeRoiTeachingDetail => T("ThreeD.Workbench.VolumeRoiTeachingDetail", "\uAE30\uC900 \uD3C9\uBA74 ROI \uC9C0\uC815 → \uCCB4\uC801 \uCE21\uC815 ROI \uC9C0\uC815", "Set reference-plane ROI, then volume-measurement ROI");
    public string CompletenessRoiTeaching => T("ThreeD.Workbench.CompletenessRoiTeaching", "Grid Coverage · ROI 지정 순서", "Completeness cell-grid ROI teaching order");
    public string CompletenessRoiTeachingDetail => T("ThreeD.Workbench.CompletenessRoiTeachingDetail", "기준 ROI 지정 → 셀 Grid용 검사 ROI 지정", "Set reference ROI, then inspection ROI for the cell grid");
    public string InspectionGridRoi => T("ThreeD.Workbench.InspectionGridRoi", "검사 Grid ROI", "Inspection Grid ROI");
    public string CrossSectionSelection => T("ThreeD.Workbench.CrossSectionSelection", "\uB2E8\uBA74 \uD589 \uAD6C\uAC04", "Cross-section row segment");
    public string CrossSectionSelectionDetail => T("ThreeD.Workbench.CrossSectionSelectionDetail", "A3\uC758 \uAC19\uC740 \uD589\uC5D0\uC11C \uC2DC\uC791·\uB05D \uC140 \uC9C0\uC815", "Pick the start and end cells on the same A3 row");
    public string FirstRoi => T("ThreeD.Workbench.FirstRoi", "\uCCAB \uBC88\uC9F8 ROI", "First ROI");
    public string SecondRoi => T("ThreeD.Workbench.SecondRoi", "\uB458\uC9F8 ROI", "Second ROI");
    public string FirstRoiRequiredFirst => T("ThreeD.Workbench.FirstRoiRequiredFirst", "\uCCAB \uBC88\uC9F8 ROI \uBA3C\uC800 \uC9C0\uC815", "Set the First ROI first");

    public string RecipeJourneyGuide => T("ThreeD.Workbench.RecipeJourneyGuide", "\uCCAB \uB808\uC2DC\uD53C \uC791\uC5C5 \uC21C\uC11C", "First recipe journey");
    public string JourneyRecipe => T("ThreeD.Workbench.JourneyRecipe", "1  \uB808\uC2DC\uD53C", "1  Recipe");
    public string JourneyInput => T("ThreeD.Workbench.JourneyInput", "2  \uC785\uB825", "2  Input");
    public string JourneyTools => T("ThreeD.Workbench.JourneyTools", "3  Tool \uAD6C\uC131", "3  Add tools");
    public string JourneyTeachPreview => T("ThreeD.Workbench.JourneyTeachPreview", "4  \uD2F0\uCE6D\u00B7\uBBF8\uB9AC\uBCF4\uAE30", "4  Teach & Preview");
    public string JourneyValidateRun => T("ThreeD.Workbench.JourneyValidateRun", "5  \uAC80\uC99D\u00B7\uC2E4\uD589", "5  Validate & Run");
    public string NextAction => T("ThreeD.Workbench.NextAction", "\uB2E4\uC74C \uD560 \uC77C", "Next action");
    public string LoadInputActionTitle => T("ThreeD.Workbench.LoadInputActionTitle", "3D \uC785\uB825 \uB370\uC774\uD130 \uC120\uD0DD", "Select 3D input data");
    public string LoadInputActionDetail => T("ThreeD.Workbench.LoadInputActionDetail", "\uB808\uC2DC\uD53C \uC785\uB825: C3D · Viewer \uD45C\uC2DC \uC804\uC6A9: GLB, STL, LAS, LAZ", "Recipe input: C3D · Viewer only: GLB, STL, LAS, LAZ");
    public string Open3DMap => T("ThreeD.Workbench.Open3DMap", "3D \uB9F5 \uC5F4\uAE30", "Open 3D Map");
    public string Open3DMapToolTip => T("ThreeD.Workbench.Open3DMapToolTip", "Viewer\uC640 \uD604\uC7AC \uB808\uC2DC\uD53C\uC5D0 C3D \uB192\uC774 \uB9F5\uC744 \uBD88\uB7EC\uC635\uB2C8\uB2E4. (Ctrl+Shift+O)", "Load a C3D height map into the Viewer and current recipe. (Ctrl+Shift+O)");
    public string Import3DData => T("ThreeD.Workbench.Import3DData", "3D \uB370\uC774\uD130 \uAC00\uC838\uC624\uAE30", "Import 3D Data");
    public string Import3DDataToolTip => T(
        "ThreeD.Workbench.Import3DDataToolTip",
        "레시피 입력 · C3D / Viewer 전용 · GLB, STL, LAS, LAZ",
        "Bind C3D to the current recipe input, or display GLB, STL, LAS, and LAZ in the Viewer only. Import never runs inspection.");
    public string Loading3DDataFormat => T("ThreeD.Workbench.Loading3DDataFormat", "3D \uB370\uC774\uD130 \uAC00\uC838\uC624\uB294 \uC911 \u00B7 {0} \u00B7 {1:0}%", "Importing 3D data \u00B7 {0} \u00B7 {1:0}%");
    public string ViewerOnlyImportSummaryFormat => T("ThreeD.Workbench.ViewerOnlyImportSummaryFormat", "{0} Viewer \uC804\uC6A9 \u00B7 {1} \u00B7 \uB808\uC2DC\uD53C \uC785\uB825 \uC720\uC9C0", "{0} Viewer only \u00B7 {1} \u00B7 recipe input unchanged");
    public string Cancel3DMapLoadToolTip => T("ThreeD.Workbench.Cancel3DMapLoadToolTip", "가져오기 취소 · 현재 입력 유지", "Cancel the new 3D data import and retain the current source.");
    public string AddFirstToolActionTitle => T("ThreeD.Workbench.AddFirstToolActionTitle", "\uCCAB \uAC80\uC0AC Tool \uCD94\uAC00", "Add the first inspection tool");
    public string AddFirstToolActionDetail => T("ThreeD.Workbench.AddFirstToolActionDetail", "Tool \uB77C\uC774\uBE0C\uB7EC\uB9AC\uC5D0\uC11C \uD638\uD658 \uD56D\uBAA9 \uCD94\uAC00", "Add a compatible Tool Library item · Selecting it does not run it");
    public string SelectStepActionTitle => T("ThreeD.Workbench.SelectStepActionTitle", "\uC124\uC815\uD560 \uB808\uC2DC\uD53C \uB2E8\uACC4 \uC120\uD0DD", "Select a recipe step to configure");
    public string SelectStepActionDetail => T("ThreeD.Workbench.SelectStepActionDetail", "\uB808\uC2DC\uD53C \uD750\uB984\uC5D0\uC11C \uB2E8\uACC4 \uC120\uD0DD → \uC785\uB825·\uC124\uC815\uAC12·\uCD9C\uB825 \uC21C\uC11C\uB85C \uD2F0\uCE6D", "Select in Recipe Flow → Teach Inputs, Parameters, Outputs");
    public string TeachSelectedStepActionTitle => T("ThreeD.Workbench.TeachSelectedStepActionTitle", "\uC120\uD0DD \uB2E8\uACC4 \uD2F0\uCE6D", "Teach the selected inspection step");
    public string TeachSelectedStepActionDetail => T("ThreeD.Workbench.TeachSelectedStepActionDetail", "\uC624\uB978\uCABD Tool \uC124\uC815\uC5D0\uC11C \uC785\uB825·ROI·\uC124\uC815\uAC12 \uD655\uC778 \uD6C4 \uBBF8\uB9AC\uBCF4\uAE30", "Set inputs, ROI and parameters in Step Parameters, then Preview");

    public string NewRecipe => T("ThreeD.RecipeCenter.NewRecipe", "\uC0C8 \uB808\uC2DC\uD53C", "New recipe");
    public string OpenExistingRecipe => T("ThreeD.RecipeCenter.OpenExistingRecipe", "\uAE30\uC874 \uB808\uC2DC\uD53C \uC5F4\uAE30", "Open existing recipe");
    public string CurrentRecipe => T("ThreeD.RecipeCenter.CurrentRecipe", "\uD604\uC7AC \uB808\uC2DC\uD53C", "Current recipe");
    public string RecentRecipes => T("ThreeD.RecipeCenter.RecentRecipes", "\uCD5C\uADFC \uB808\uC2DC\uD53C", "Recent recipes");
    public string FirstRecipeSetup => T("ThreeD.RecipeCenter.FirstSetup", "새 레시피 설정", "New recipe setup");
    public string FirstRecipeFolder => T("ThreeD.RecipeCenter.FirstFolder", "레시피 폴더", "Recipe folder");
    public string FirstRecipeBrowse => T("ThreeD.RecipeCenter.FirstBrowse", "찾아보기", "Browse");
    public string FirstRecipeSource => T("ThreeD.RecipeCenter.FirstSource", "C3D 입력", "C3D input");
    public string FirstRecipeStarter => T("ThreeD.RecipeCenter.FirstStarter", "시작 작업", "Task starter");
    public string RecipeInfoTarget => T("ThreeD.RecipeCenter.InfoTarget", "검사 대상", "Inspection target");
    public string RecipeInfoCategory => T("ThreeD.RecipeCenter.InfoCategory", "분류", "Category");
    public string AllRecipeCategories => T("ThreeD.RecipeCenter.AllCategories", "전체 분류", "All categories");
    public string RecipeInfoDescription => T("ThreeD.RecipeCenter.InfoDescription", "검사 목적·설명", "Purpose / description");
    public string RecipeInfoFieldTooLong => T("ThreeD.RecipeCenter.InfoTooLong", "검사 대상·분류·설명: 각각 500자 이내", "Inspection target, category and description: 500 characters each max");
    public string RecipeInfoEdit => T("ThreeD.RecipeCenter.InfoEdit", "정보 편집", "Edit information");
    public string RecipeInfoEditTitle => T("ThreeD.RecipeCenter.InfoEditTitle", "레시피 정보 수정", "Edit recipe information");
    public string RecipeInfoEditDetail => T("ThreeD.RecipeCenter.InfoEditDetail", "레시피 설명 수정 후 저장", "Edit the recipe description, then save");
    public string RecipeInfoApply => T("ThreeD.RecipeCenter.InfoApply", "정보 적용", "Apply information");
    public string FirstRecipeNoStarter => T("ThreeD.RecipeCenter.FirstNoStarter", "비어 있는 레시피", "Empty recipe");
    public string FirstRecipeNoStarterDetail => T("ThreeD.RecipeCenter.FirstNoStarterDetail", "C3D 입력만 연결", "Connect C3D input only");
    public string FirstRecipeThicknessStarter => T("ThreeD.RecipeCenter.FirstThicknessStarter", "두께 측정", "Thickness measurement");
    public string FirstRecipeThicknessStarterDetail => T("ThreeD.RecipeCenter.FirstThicknessStarterDetail", "두께 측정 Tool 1개 추가", "Add one thickness tool");
    public string FirstRecipeRememberSetup => T("ThreeD.RecipeCenter.FirstRemember", "이 작업공간에서 설정 기억", "Remember settings in this workspace");
    public string FirstRecipeTargetFile => T("ThreeD.RecipeCenter.FirstTarget", "생성할 파일", "Target file");
    public string FirstRecipeReset => T("ThreeD.RecipeCenter.FirstReset", "기본값으로 재설정", "Reset to defaults");
    public string FirstRecipeCreate => T("ThreeD.RecipeCenter.FirstCreate", "레시피 만들기", "Create recipe");
    public string CompatibleVariant => T("ThreeD.RecipeCenter.CompatibleVariant", "같은 Grid로 생성", "Create grid-compatible variant");
    public string CompatibleVariantSetup => T("ThreeD.RecipeCenter.CompatibleVariantSetup", "동일 Grid C3D", "Grid-compatible C3D variant");
    public string CompatibleVariantSetupDetail => T("ThreeD.RecipeCenter.CompatibleVariantSetupDetail", "같은 Grid 크기의 C3D로 복제 · ROI 위치 확인", "Copy to a C3D with the same grid size · Check ROI positions");
    public string CompatibleVariantStarter => T("ThreeD.RecipeCenter.CompatibleVariantStarter", "현재 레시피 설정 유지", "Keep current recipe setup");
    public string CompatibleVariantStarterDetail => T("ThreeD.RecipeCenter.CompatibleVariantStarterDetail", "기존 Tool·ROI·설정값 유지 · Grid 크기가 같은 입력 필요", "Keep tools, ROIs and settings · matching grid dimensions required");
    public string CompatibleVariantCreate => T("ThreeD.RecipeCenter.CompatibleVariantCreate", "변형 만들기", "Create variant");
    public string CompatibleVariantReady => T("ThreeD.RecipeCenter.CompatibleVariantReady", "복사한 ROI 위치 확인", "Check copied ROI positions");
    public string CompatibleVariantCurrentRecipeRequired => T("ThreeD.RecipeCenter.CompatibleVariantCurrentRequired", "저장된 레시피와 읽을 수 있는 C3D 입력 먼저 열기", "Open a saved recipe with a readable C3D input first");
    public string CompatibleVariantSelectionUnsupported => T("ThreeD.RecipeCenter.CompatibleVariantSelectionUnsupported", "원본 C3D 격자 ROI만 복사 가능 · 점·박스·대응점·파생 높이장 선택은 재사용 불가", "This recipe contains point, box, correspondence, or derived-height-field selections that cannot be reused safely. Only direct C3D grid-ROI recipes can create this variant.");
    public string CompatibleVariantSourceMustDiffer => T("ThreeD.RecipeCenter.CompatibleVariantSourceMustDiffer", "다른 C3D 입력 선택", "Select a different C3D input");
    public string CompatibleVariantGridMismatchFormat => T("ThreeD.RecipeCenter.CompatibleVariantGridMismatch", "C3D 격자 크기가 다릅니다. 현재 {0} x {1}, 선택 {2} x {3}입니다.", "The C3D grid size differs. Current: {0} x {1}; selected: {2} x {3}.");
    public string CompatibleVariantMetadataMismatch => T("ThreeD.RecipeCenter.CompatibleVariantMetadataMismatch", "입력 형식·단위·좌표계 불일치 · 새 레시피에서 ROI 다시 지정", "Input format, unit or frame mismatch · Reteach ROIs in a new recipe");
    public string CompatibleVariantReviewRequired => T("ThreeD.RecipeCenter.CompatibleVariantReviewRequired", "격자 크기만 일치 · 셀 간격·취득 방향·제품 위치는 미확인 · 같은 셀의 ROI를 쓸 수 있는지 확인 · 확인 불가 시 새 레시피에서 티칭", "Grid size only confirmed · Check cell spacing, acquisition direction, part position and ROI reuse · If unconfirmed, teach a new recipe");
    public string CompatibleVariantReviewConfirmation => T("ThreeD.RecipeCenter.CompatibleVariantReviewConfirmation", "이 입력의 셀 간격·방향·제품 위치를 확인했으며 같은 셀 ROI를 사용합니다.", "I checked this input's cell spacing, direction, and part position and will reuse the same cell ROIs.");
    public string ToolContractDetails => T("ThreeD.Workbench.ToolContractDetails", "상세 정보", "Details");
    public string SourceContractFormat => T("ThreeD.Workbench.SourceContractFormat", "입력 단위: {0}\n좌표계: {1}\nCalibration: 입력 정보 참조", "Input unit: {0}\nFrame: {1}\nPhysical calibration: see input details");
    public string SourceContractUnavailable => T("ThreeD.Workbench.SourceContractUnavailable", "확인되지 않음", "Unverified");
    public string FirstRecipeNameRequired => T("ThreeD.RecipeCenter.FirstNameRequired", "레시피 이름 입력", "Enter a recipe name");
    public string FirstRecipeNameInvalid => T("ThreeD.RecipeCenter.FirstNameInvalid", "파일 이름으로 사용할 수 있는 이름 입력", "Enter a valid recipe file name");
    public string FirstRecipeCreateBusy => T("ThreeD.RecipeCenter.FirstCreateBusy", "레시피 작업 중 · 완료 후 생성 가능", "Recipe busy. Creation available after completion.");
    public string FirstRecipeFolderRequired => T("ThreeD.RecipeCenter.FirstFolderRequired", "레시피 폴더 선택", "Select a recipe folder");
    public string FirstRecipeFolderMissing => T("ThreeD.RecipeCenter.FirstFolderMissing", "저장된 레시피 폴더 없음 · 다시 선택", "Saved recipe folder unavailable · Select again");
    public string FirstRecipeSourceRequired => T("ThreeD.RecipeCenter.FirstSourceRequired", "시작 작업용 C3D 입력 선택 또는 시작 작업 없음", "Select a C3D input for the starter or choose no starter");
    public string FirstRecipeSourceMissing => T("ThreeD.RecipeCenter.FirstSourceMissing", "저장된 C3D 입력 없음 · 다시 선택", "Saved C3D input unavailable · Select again");
    public string FirstRecipeSourceMustBeC3D => T("ThreeD.RecipeCenter.FirstSourceMustBeC3D", "C3D 입력 파일 선택", "Select a C3D input file");
    public string FirstRecipeStarterRequired => T("ThreeD.RecipeCenter.FirstStarterRequired", "시작 작업 선택", "Select a task starter");
    public string FirstRecipeAlreadyExists => T("ThreeD.RecipeCenter.FirstAlreadyExists", "같은 이름의 레시피 있음 · 다른 이름 입력", "Recipe name already exists · Enter another name");
    public string FirstRecipeTargetUnavailable => T("ThreeD.RecipeCenter.FirstTargetUnavailable", "저장 경로 미정 · 레시피 이름과 폴더 필요", "Save path requires a recipe name and folder.");
    public string FirstRecipeStarterUnavailable => T("ThreeD.RecipeCenter.FirstStarterUnavailable", "선택한 시작 작업을 현재 입력에 추가할 수 없습니다.", "The selected task starter cannot be added to the current input.");
    public string FirstRecipeThicknessStarterApplied => T("ThreeD.RecipeCenter.FirstThicknessApplied", "두께 시작 단계를 추가했습니다.", "Thickness starter added.");
    public string FirstRecipeSetupRemembered => T("ThreeD.RecipeCenter.FirstRemembered", "이 워크스페이스의 설정을 저장했습니다.", "The setup was saved for this workspace.");
    public string FirstRecipeSetupNotRemembered => T("ThreeD.RecipeCenter.FirstNotRemembered", "워크스페이스 설정을 저장하지 않았습니다.", "The workspace setup was not saved.");
    public string RecipeNameLabel => T("ThreeD.RecipeCenter.RecipeNameLabel", "\uB808\uC2DC\uD53C \uC774\uB984", "Recipe name");
    public string RecipeStatusLabel => T("ThreeD.RecipeCenter.RecipeStatusLabel", "\uC0C1\uD0DC", "Status");
    public string RecipePathLabel => T("ThreeD.RecipeCenter.RecipePathLabel", "\uC800\uC7A5 \uACBD\uB85C", "Save path");
    public string SourceLabel => T("ThreeD.RecipeCenter.SourceLabel", "3D \uC785\uB825", "3D input");
    public string StepsLabel => T("ThreeD.RecipeCenter.StepsLabel", "\uAC80\uC0AC \uB2E8\uACC4", "Inspection steps");
    public string Save => T("ThreeD.Command.Save", "\uC800\uC7A5", "Save");
    public string SaveAs => T("ThreeD.Command.SaveAs", "\uB2E4\uB978 \uC774\uB984\uC73C\uB85C \uC800\uC7A5", "Save as");
    public string RemoveFromRecent => T("ThreeD.RecipeCenter.RemoveFromRecent", "\uCD5C\uADFC \uBAA9\uB85D\uC5D0\uC11C \uC81C\uAC70", "Remove from recent");
    public string RemoveFromRecentToolTip => T("ThreeD.RecipeCenter.RemoveFromRecentToolTip", "최근 목록에서만 제거 · 파일 유지", "Remove only from the recent list; the file is not deleted.");
    public string Available => T("ThreeD.RecipeCenter.Available", "\uC5F4\uAE30 \uAC00\uB2A5", "Available");
    public string Unavailable => T("ThreeD.RecipeCenter.Unavailable", "\uD30C\uC77C \uC5C6\uC74C", "Unavailable");
    public string SourceNotSelected => T("ThreeD.RecipeCenter.SourceNotSelected", "3D \uC785\uB825 \uBBF8\uC120\uD0DD", "3D input not selected");
    public string SourceUnsupportedFormat => T("ThreeD.RecipeCenter.SourceUnsupportedFormat", "\uC9C0\uC6D0\uD558\uC9C0 \uC54A\uB294 \uD615\uC2DD", "Unsupported format");
    public string SourceMissing => T("ThreeD.RecipeCenter.SourceMissing", "\uC785\uB825 \uB370\uC774\uD130 \uD30C\uC77C \uC5C6\uC74C \u00B7 \uB2E4\uC2DC \uC5F0\uACB0 \uD544\uC694", "Source missing \u00B7 relink required");
    public string SourceIdentityMismatch => T("ThreeD.RecipeCenter.SourceIdentityMismatch", "\uC785\uB825 \uB370\uC774\uD130 \uC2DD\uBCC4 \uBD88\uC77C\uCE58 \u00B7 \uB2E4\uC2DC \uC5F0\uACB0 \uD544\uC694", "Source identity mismatch \u00B7 relink required");
    public string SourceUnreadable => T("ThreeD.RecipeCenter.SourceUnreadable", "\uC785\uB825 \uB370\uC774\uD130\uB97C \uC77D\uC744 \uC218 \uC5C6\uC74C", "Source unreadable");
    public string SourceReadyFormat => T("ThreeD.RecipeCenter.SourceReadyFormat", "\uC785\uB825 \uC900\uBE44\uB428 \u00B7 {0} x {1}", "Input ready \u00B7 {0} x {1}");
    public string NotSavedYet => T("ThreeD.RecipeCenter.NotSavedYet", "\uC544\uC9C1 \uC800\uC7A5\uD558\uC9C0 \uC54A\uC74C", "Not saved yet");
    public string Valid => T("ThreeD.RecipeCenter.Valid", "구조 확인", "Valid");
    public string ValidWarningsFormat => T("ThreeD.RecipeCenter.ValidWarningsFormat", "경고 {0}개", "{0} warning(s)");
    public string CorrectionsFormat => T("ThreeD.RecipeCenter.CorrectionsFormat", "\uC218\uC815 \uD544\uC694 {0}\uAC1C", "{0} correction(s)");
    public string ExecutionRequirementsFormat => T("ThreeD.RecipeCenter.ExecutionRequirementsFormat", "\uC2E4\uD589 \uC900\uBE44 \uD544\uC694 {0}\uAC1C", "{0} execution requirement(s)");
    public string SourceCorrectionsFormat => T("ThreeD.RecipeCenter.SourceCorrectionsFormat", "\uC785\uB825 \uB370\uC774\uD130 \uC218\uC815 \uD544\uC694 {0}\uAC1C", "Source needs {0} correction(s)");
    public string StaleSelectionsFormat => T("ThreeD.RecipeCenter.StaleSelectionsFormat", "\uC624\uB798\uB41C \uC120\uD0DD \uC601\uC5ED {0}\uAC1C", "{0} stale selection(s)");
    public string Modified => T("ThreeD.RecipeCenter.Modified", "\uC218\uC815\uB428", "Modified");
    public string Unsaved => T("ThreeD.RecipeCenter.Unsaved", "\uBBF8\uC800\uC7A5", "Unsaved");
    public string Saved => T("ThreeD.RecipeCenter.Saved", "\uC800\uC7A5\uB428", "Saved");
    public string RecipeSaveBlockedTitle => T("ThreeD.RecipeCenter.SaveBlockedTitle", "\uC800\uC7A5 \uC804\uC5D0 \uC644\uB8CC\uD560 \uC791\uC5C5", "Complete before saving");
    public string CompatibleVariantBusy => T("ThreeD.RecipeCenter.CompatibleVariantBusy", "실행 종료 후 복사", "Copy after execution finishes");
    public string CompatibleVariantPendingDraft => T("ThreeD.RecipeCenter.CompatibleVariantPendingDraft", "변경값 적용 또는 취소 후 복사", "Apply or discard edits before copying");
    public string RecipeSaveBlockedCorrections => T("ThreeD.RecipeCenter.SaveBlockedCorrections", "\uC6CC\uD06C\uBCA4\uCE58\uC5D0 \uD45C\uC2DC\uB41C \uC785\uB825·\uACBD\uB85C·\uC124\uC815\uAC12 \uBB38\uC81C \uBA3C\uC800 \uC218\uC815", "Resolve the listed input, route or parameter issues in the Workbench first");

    public string RecipeHealth => T("ThreeD.Workbench.RecipeHealth", "레시피 상태", "Recipe health");
    public string RecipeHealthSummaryFormat => T("ThreeD.Workbench.RecipeHealthSummaryFormat", "요구사항 {0}개", "{0} requirement(s)");
    public string RecipeHealthCountsPrimaryFormat => T("ThreeD.Workbench.RecipeHealthCountsPrimaryFormat", "준비 {0} · 입력 {1} · 선택 {2}", "Ready {0} · Input {1} · Selection {2}");
    public string RecipeHealthCountsSecondaryFormat => T("ThreeD.Workbench.RecipeHealthCountsSecondaryFormat", "설정값 {0} · 실행 차단 {1} · 오래된 미리보기 {2} · 적용 {3}", "Parameters {0} · Execution blocked {1} · Stale Preview {2} · Published {3}");
    public string RecipeHealthReady => T("ThreeD.Workbench.RecipeHealthReady", "준비", "Ready");
    public string RecipeHealthNeedsInput => T("ThreeD.Workbench.RecipeHealthNeedsInput", "입력 필요", "Needs input");
    public string RecipeHealthNeedsSelection => T("ThreeD.Workbench.RecipeHealthNeedsSelection", "선택 필요", "Needs selection");
    public string RecipeHealthNeedsParameters => T("ThreeD.Workbench.RecipeHealthNeedsParameters", "설정값 필요", "Needs parameters");
    public string RecipeHealthExecutionBlocked => T("ThreeD.Workbench.RecipeHealthExecutionBlocked", "실행 차단", "Execution blocked");
    public string RecipeHealthStalePreview => T("ThreeD.Workbench.RecipeHealthStalePreview", "오래된 미리보기", "Stale Preview");
    public string RecipeHealthPublished => T("ThreeD.Workbench.RecipeHealthPublished", "적용됨", "Published");
    public string RecipeHealthReadyDetail => string.Empty;
    public string RecipeHealthStalePreviewDetail => T("ThreeD.Workbench.RecipeHealthStalePreviewDetail", "입력·설정값 확인 후 미리보기 재실행", "Check inputs and parameters, then rerun Preview");
    public string RecipeHealthPublishedDetail => string.Empty;
    public string RecipeHealthNoStep => T("ThreeD.Workbench.RecipeHealthNoStep", "선택한 단계 없음", "No step selected");
    public string RecipeHealthNoStepDetail => T("ThreeD.Workbench.RecipeHealthNoStepDetail", "다음 요구사항 선택: 해당 단계 열기", "Select next requirement to open its step");
    public string RecipeHealthStepTitleFormat => T("ThreeD.Workbench.RecipeHealthStepTitleFormat", "단계 {0}: {1} · {2}", "Step {0}: {1} · {2}");
    public string RecipeHealthSelectionRequiredFormat => T("ThreeD.Workbench.RecipeHealthSelectionRequiredFormat", "이 단계에 현재 {0} 연결", "Connect current {0} to this step");
    public string RecipeHealthDualRoiRequiredFormat => T("ThreeD.Workbench.RecipeHealthDualRoiRequiredFormat", "ROI {0}/{1}개 연결 · 기준 ROI와 측정 ROI 모두 연결", "ROIs connected: {0}/{1} · Connect Reference ROI and Measurement ROI");
    public string RecipeHealthExecutionBlockedDetailFormat => T("ThreeD.Workbench.RecipeHealthExecutionBlockedDetailFormat", "실행 결과: {0} · 선택한 Tool 설정 확인 후 미리보기 재실행", "Execution result: {0} · Check tool settings, then rerun Preview");
    public string RecipeHealthReferenceSamplesBlockedFormat => T("ThreeD.Workbench.RecipeHealthReferenceSamplesBlockedFormat", "주 원인: 기준 ROI 샘플 부족 · {0}개(최소 {1}개) · 측정 ROI: {2}개(최소 {3}개) · 기준 ROI와 입력 상태 확인 후 미리보기 · 실행 결과: {4}", "Reference ROI lacks finite samples: {0} ({1} required) · Measurement ROI: {2} ({3} required) · Check Reference ROI and Source Quality, then rerun Preview · Execution result: {4}");
    public string RecipeHealthMeasurementSamplesBlockedFormat => T("ThreeD.Workbench.RecipeHealthMeasurementSamplesBlockedFormat", "주 원인: 측정 ROI 샘플 부족 · {0}개(최소 {1}개) · 기준 ROI: {2}개(최소 {3}개) · 측정 ROI와 입력 상태 확인 후 미리보기 · 실행 결과: {4}", "Measurement ROI lacks finite samples: {0} ({1} required) · Reference ROI: {2} ({3} required) · Check Measurement ROI and Source Quality, then rerun Preview · Execution result: {4}");
    public string RecipeHealthGridRectangle => T("ThreeD.Workbench.RecipeHealthGridRectangle", "Rectangle ROI", "Grid rectangle selection");
    public string RecipeHealthPointSetFormat => T("ThreeD.Workbench.RecipeHealthPointSetFormat", "점 {0}개 선택", "Point set ({0})");
    public string RecipeHealthLandmarkSet => T("ThreeD.Workbench.RecipeHealthLandmarkSet", "Landmark 대응 선택", "Landmark correspondence selection");
    public string PreviousRequirement => T("ThreeD.Workbench.PreviousRequirement", "이전", "Previous");
    public string NextRequirement => T("ThreeD.Workbench.NextRequirement", "다음", "Next");

    public string FlowMapPortState => T("ThreeD.Workbench.FlowMapPortState", "\uD3EC\uD2B8 \uC0C1\uD0DC", "Port state");
    public string Problems => T("ThreeD.Workbench.Problems", "\uBB38\uC81C", "Problems");
    public string ProblemsTitle => T("ThreeD.Workbench.ProblemsTitle", "\uACBD\uB85C \uBB38\uC81C", "Route problems");
    public string ProblemsDetail => T("ThreeD.Workbench.ProblemsDetail", "\uD3EC\uD2B8 \uC0C1\uD0DC·\uAC80\uC99D \uBA54\uC2DC\uC9C0 \uC870\uD68C \uBC0F \uD574\uB2F9 \uB2E8\uACC4 \uC774\uB3D9", "Read-only port status and validation messages · Open the related step");
    public string ProblemsSummaryFormat => T("ThreeD.Workbench.ProblemsSummaryFormat", "\uACBD\uB85C \uC810\uAC80 {0}\uAC1C | \uAC80\uC99D \uBA54\uC2DC\uC9C0 {1}\uAC1C", "{0} route checks | {1} validation messages");
    public string ProblemsRouteChecks => T("ThreeD.Workbench.ProblemsRouteChecks", "\uACBD\uB85C \uC810\uAC80", "Route checks");
    public string ProblemsValidationMessages => T("ThreeD.Workbench.ProblemsValidationMessages", "\uB808\uC2DC\uD53C \uAC80\uC99D \uBA54\uC2DC\uC9C0", "Recipe validation messages");
    public string ProblemsEmptyHint => T("ThreeD.Workbench.ProblemsEmptyHint", "\uD3EC\uD2B8 \uACBD\uB85C \uBB38\uC81C\uC640 \uAC80\uC99D \uBA54\uC2DC\uC9C0\uAC00 \uC5C6\uC2B5\uB2C8\uB2E4.", "No route problems or validation messages.");
    public string FlowPortReady => T("ThreeD.Workbench.FlowPortReady", "\uC900\uBE44\uB428", "Ready");
    public string FlowPortWaitingForUpstream => T("ThreeD.Workbench.FlowPortWaitingForUpstream", "\uC785\uB825 \uACB0\uACFC \uB300\uAE30", "Waiting for upstream");
    public string FlowPortStale => T("ThreeD.Workbench.FlowPortStale", "\uC7AC\uC2E4\uD589 \uD544\uC694", "Stale");
    public string FlowPortUnresolved => T("ThreeD.Workbench.FlowPortUnresolved", "\uC785\uB825 \uC5F0\uACB0 \uD544\uC694", "Unresolved input");
    public string FlowPortDeclared => T("ThreeD.Workbench.FlowPortDeclared", "입력값 지정", "Declared");
    public string FlowPortCurrent => T("ThreeD.Workbench.FlowPortCurrent", "\uD604\uC7AC \uACB0\uACFC", "Current output");
    public string FlowPortNoInputDetail => T("ThreeD.Workbench.FlowPortNoInputDetail", "\uC785\uB825 \uB370\uC774\uD130 ID\uB85C \uC5F0\uACB0", "Connect an input by entity ID");
    public string FlowPortUnresolvedDetailFormat => T("ThreeD.Workbench.FlowPortUnresolvedDetailFormat", "입력 '{0}' · 레시피 데이터에 없음", "Input '{0}' is not present in the recipe artifacts.");
    public string FlowPortWaitingDetailFormat => T("ThreeD.Workbench.FlowPortWaitingDetailFormat", "\uC785\uB825 Tool '{0}' \uACB0\uACFC \uC5C6\uC74C · \uD574\uB2F9 \uB2E8\uACC4 \uBBF8\uB9AC\uBCF4\uAE30 \uB610\uB294 \uC801\uC6A9", "Upstream '{0}' has no output · Preview or apply its step");
    public string FlowPortStaleDetailFormat => T("ThreeD.Workbench.FlowPortStaleDetailFormat", "\uC785\uB825 Tool '{0}' \uACB0\uACFC\uAC00 \uC785\uB825·\uC124\uC815\uACFC \uBD88\uC77C\uCE58 · \uD574\uB2F9 \uB2E8\uACC4 \uBBF8\uB9AC\uBCF4\uAE30 \uB610\uB294 \uC801\uC6A9", "Upstream '{0}' output differs from inputs or settings · Preview or apply its step again");
    public string FlowPortDeclaredDetailFormat => T("ThreeD.Workbench.FlowPortDeclaredDetailFormat", "출력 '{0}' · 미생성", "Typed output '{0}' is declared, but has no current Preview or Published evidence.");
    public string FlowPortCurrentDetailFormat => T("ThreeD.Workbench.FlowPortCurrentDetailFormat", "출력 '{0}' · 사용 가능", "Typed output '{0}' is current.");
    public string FlowPortIncompatible => T("ThreeD.Workbench.FlowPortIncompatible", "\uD638\uD658\uB418\uC9C0 \uC54A\uB294 \uC785\uB825", "Incompatible input");
    public string FlowPortIncompatibleDetailFormat => T("ThreeD.Workbench.FlowPortIncompatibleDetailFormat", "\uC785\uB825 '{0}': {1} · {2} \uB370\uC774\uD130 \uC5F0\uACB0", "Input '{0}': {1} · Connect a {2} input");
    public string FlowConnectionIdle => T("ThreeD.Workbench.FlowConnectionIdle", "출력과 호환되는 입력에 연결", "Connect an output to a compatible input");
    public string FlowConnectionEmpty => T("ThreeD.Workbench.FlowConnectionEmpty", "검사 Tool 추가", "Add an inspection tool");
    public string FlowConnectionChooseInputFormat => T("ThreeD.Workbench.FlowConnectionChooseInputFormat", "{0} → 입력 포트 선택 · Esc 취소", "{0} → select an input port · Esc cancels");
    public string FlowConnectionSaved => T("ThreeD.Workbench.FlowConnectionSaved", "입력 연결을 변경했습니다.", "Input connection changed.");
    public string FlowConnectionAlreadyConnected => T("ThreeD.Workbench.FlowConnectionAlreadyConnected", "이미 연결된 출력", "This output is already connected to the input.");
    public string FlowConnectionRejected => T("ThreeD.Workbench.FlowConnectionRejected", "호환되지 않거나 순서가 맞지 않는 출력입니다. 기존 입력 경로를 유지했습니다.", "That output is incompatible or out of order. The existing route was kept.");
    public string FlowConnectionCancelled => T("ThreeD.Workbench.FlowConnectionCancelled", "Tool 연결을 취소했습니다.", "Tool connection cancelled.");
    public string FlowConnectionCancel => T("ThreeD.Workbench.FlowConnectionCancel", "연결 취소", "Cancel connection");
    public string FlowConnectionOutputPort => T("ThreeD.Workbench.FlowConnectionOutputPort", "출력 포트", "Output port");
    public string FlowConnectionOutputPortHelp => T("ThreeD.Workbench.FlowConnectionOutputPortHelp", "호환 입력에 연결", "Connect to a compatible input");
    public string FlowConnectionInputPort => T("ThreeD.Workbench.FlowConnectionInputPort", "입력 포트", "Input port");
    public string FlowConnectionInputPortHelp => T("ThreeD.Workbench.FlowConnectionInputPortHelp", "출력 연결 · 호환성 및 순서 검사", "Target for the selected output. Compatibility and route order are validated.");

    internal string StateLabel(InspectionStepState state) => state switch
    {
        InspectionStepState.Empty => T("ThreeD.Inspection.State.Empty", "비어 있음", "Empty"),
        InspectionStepState.Incomplete => T("ThreeD.Inspection.State.Incomplete", "미완료", "Incomplete"),
        InspectionStepState.Stale => T("ThreeD.Inspection.State.Stale", "재실행 필요", "Stale"),
        InspectionStepState.Ready => T("ThreeD.Inspection.State.Ready", "준비됨", "Ready"),
        InspectionStepState.Running => T("ThreeD.Inspection.State.Running", "실행 중", "Running"),
        InspectionStepState.Pass => T("ThreeD.Inspection.State.Pass", "OK", "Pass"),
        InspectionStepState.Fail => T("ThreeD.Inspection.State.Fail", "NG", "Fail"),
        InspectionStepState.Error => T("ThreeD.Inspection.State.Error", "오류", "Error"),
        _ => state.ToString()
    };

    internal string ResultStatusLabel(ResultStatus status) => status switch
    {
        ResultStatus.NotRun => T("ThreeD.Inspection.ResultStatus.NotRun", "미실행", "Not run"),
        ResultStatus.Pass => T("ThreeD.Inspection.ResultStatus.Pass", "OK", "Pass"),
        ResultStatus.Fail => T("ThreeD.Inspection.ResultStatus.Fail", "NG", "Fail"),
        ResultStatus.Warning => T("ThreeD.Inspection.ResultStatus.Warning", "경고", "Warning"),
        ResultStatus.Error => T("ThreeD.Inspection.ResultStatus.Error", "오류", "Error"),
        _ => T("ThreeD.Inspection.ResultStatus.Unknown", "알 수 없음", "Unknown")
    };

    internal string SelectedToolOutputStateLabel(string state) => state switch
    {
        "Preview" => Preview,
        "Published" => RecipeHealthPublished,
        "Stale" => FlowPortStale,
        "Ready" => FlowPortReady,
        "Disabled" => OutputDisabled,
        "Declared" => FlowPortDeclared,
        "Current output" => FlowPortCurrent,
        "Current selection" => Resolve(
            "ThreeD.Workbench.SelectedToolCurrentSelection",
            "현재 선택",
            "Current selection"),
        "Source required" => Resolve(
            "ThreeD.Workbench.SelectedToolSourceRequired",
            "입력 데이터 필요",
            "Source required"),
        "Needs repair" => Resolve(
            "ThreeD.Workbench.SelectedToolNeedsRepair",
            "복구 필요",
            "Needs repair"),
        _ => state
    };

    internal string ToolRouteContractLabel(string contract) =>
        OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English
            ? string.Join(" + ", contract.Split('+').Select(part => part.Trim() switch
            {
                "HeightField" or "Raw C3D HeightField" or "SourceC3D / RawHeightField" => "Height data",
                "FilteredHeightField" => "Filtered height data",
                "SignedDeltaHeightField" => "Height difference data",
                "LeveledHeightField" => "Leveled height data",
                "MeasurementResult" => "Measurement result",
                _ => part.Trim()
            }))
            : ContractLabel(contract);

    internal string ContractLabel(string contract)
    {
        if (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English) return contract;
        return string.Join(" + ", contract.Split('+').Select(part => part.Trim() switch
        {
            "Raw C3D HeightField" or "Raw C3D" or "raw C3D" or "HeightField" or "SourceC3D / RawHeightField" => "높이 데이터",
            "Verified raw C3D" => "확인된 원본 높이 데이터",
            "FilteredHeightField" => "필터 높이 데이터",
            "Published FilteredHeightField" or "filtered detection HeightField" => "적용된 필터 높이 데이터",
            "SignedDeltaHeightField" => "높이차 데이터",
            "identity-bound saved background" => "확인된 배경 데이터",
            "TransformedHeightField" => "변환 높이 데이터",
            "LeveledHeightField" => "수평 보정 높이 데이터",
            "LevelingTransform" => "수평 보정 변환",
            "LevelFrame" => "수평 보정 좌표계",
            "LineFeature" => "직선",
            "Published LineFeature" => "적용된 직선",
            "Published LineFeature (FirstLine)" => "첫 번째 직선",
            "Published LineFeature (SecondLine)" => "두 번째 직선",
            "PlaneFeature" => "기준 평면",
            "Published PlaneFeature" => "적용된 기준 평면",
            "EdgePointSet" => "Edge 점 집합",
            "Published EdgePointSet" => "적용된 Edge 점 집합",
            "Published EdgePointSet (FirstEdge)" => "첫 번째 Edge 점 집합",
            "Published EdgePointSet (SecondEdge)" => "두 번째 Edge 점 집합",
            "CornerAnchor" => "교점",
            "GridRectangle" or "GridRectangles" => "사각형 ROI",
            "Reference GridRectangle" => "기준 ROI",
            "Measurement GridRectangle" => "측정 ROI",
            "First GridRectangle" => "첫 번째 ROI",
            "Second GridRectangle" => "두 번째 ROI",
            "one-row GridRectangle" => "한 줄 ROI",
            "one or more GridRectangles" => "기준 ROI",
            "Inspection GridRectangle or EditableRegionArtifact" => "검사 ROI 또는 선택 영역",
            "PointSet(2)" => "점(2)",
            "PointSet(3)" => "점(3)",
            "PointSet" => "선택 점",
            "GridPolygon selection" or "GridPolygon" => "다각형 ROI",
            "ConnectedRegionArtifact" => "Connected Components",
            "Published ConnectedRegionArtifact" => "적용된 연결 영역",
            "EditableRegionArtifact" => "선택 영역",
            "GridDomainArtifact" => "검사 영역",
            "domain (v1) or raw C3D" => "검사 영역(v1) 또는 원본 높이 데이터(v2)",
            "ConnectedRegionArtifact (v2)" => "연결 영역(v2)",
            "Correspondence selection" => "기준 좌표 대응",
            "CorrespondenceSet" => "좌표 대응 쌍",
            "Published CorrespondenceSet" => "적용된 좌표 대응 쌍",
            "AffineTransform3D" => "3D 변환 행렬",
            "Published AffineTransform3D" => "적용된 3D 변환 행렬",
            "TransformedPointCloud" => "변환한 Point Cloud",
            "Published TransformedPointCloud" => "변환 결과 · Point Cloud",
            "Published SurfaceModel" => "적용된 표면 모델",
            "Prepared Scene" => "검사 대상 표면",
            "SurfaceMatchAssessment" => "표면 매칭 결과",
            "MeasurementResult" => "측정 결과",
            "DatumPlaneDeviationResult" => "기준면 높이차 결과",
            "CompletenessGridMetrics" => "Grid 검사 결과",
            "ConnectedRegionGate" => "영역 검사 결과",
            "ReviewOverlay" => "검토 결과 표시",
            "ValidationSample / C3D" => "검증 샘플 높이 데이터",
            "LandmarkSet" => "기준점 대응",
            _ => part.Trim()
        }));
    }

    internal string OutputPolicyLabel(bool enabled) => enabled ? OutputEnabled : OutputDisabled;

    private static string T(string key, string korean, string english)
    {
        var value = OpenVisionLanguageService.T(key);
        return string.Equals(value, key, StringComparison.Ordinal)
            ? OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English ? english : korean
            : value;
    }

    internal string LocalizeStepParameterStatus(string message) => message switch
    {
        "Thickness limits must be finite and ordered." => Resolve("ThreeD.Parameter.ThicknessLimitsInvalid", "두께 한계는 유한한 값 · 최소 ≤ 최대", "Finite thickness limits required · Minimum ≤ maximum"),
        "Maximum P2V raw height must be finite and greater than zero." => Resolve("ThreeD.Parameter.MaximumP2VInvalid", "최대 원시 높이 P2V는 0보다 큰 유한한 값", message),
        "Minimum valid samples must be at least one." => Resolve("ThreeD.Parameter.MinimumValidSamplesInvalid", "최소 샘플 수: 1 이상", message),
        ViewModels.Workbench.ThicknessStepProperties.ReferenceFitFormatMessage => Resolve("ThreeD.Parameter.ReferenceFitRmsFormatInvalid", "기준면 최대 RMS: 쉼표 없는 유한한 값 또는 빈칸", message),
        ViewModels.Workbench.ThicknessStepProperties.ReferenceFitMinimumMessage => Resolve("ThreeD.Parameter.ReferenceFitRmsMinimumInvalid", "기준면 최대 RMS: 0.001 이상 또는 빈칸", message),
        "Unapplied changes discarded. Recipe parameters were not changed." => Resolve("ThreeD.Parameter.UnappliedChangesDiscarded", "미적용 변경 취소", message),
        _ => message
    };

    internal string LocalizeRecipeReadiness(string message)
    {
        if (OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.English) return message;

        var localized = Regex.Replace(message, @"Step (\d+) '([^']+)' requires (\d+) input entity ID\(s\)\.",
            match => $"{match.Groups[2].Value}({match.Groups[1].Value}단계): 입력 {match.Groups[3].Value}개 연결.", RegexOptions.CultureInvariant);
        return Regex.Replace(localized, @"Step (\d+) selection role '([^']+)' requires ([\d.]+) ([\w-]+) selection\(s\); found (\d+)\.", match =>
        {
            var kind = match.Groups[4].Value switch { "point-set" => "점 집합", "grid-rectangle" => "사각형 ROI", _ => match.Groups[4].Value };
            return $"{match.Groups[1].Value}단계 {match.Groups[2].Value}: {kind} {match.Groups[3].Value}개 필요(현재 {match.Groups[5].Value}개).";
        }, RegexOptions.CultureInvariant);
    }

    internal string Resolve(string key, string korean, string english) => T(key, korean, english);

    private void Refresh()
    {
        // WPF treats an empty property name as "all properties changed". Raising
        // 538 individual events made unfiltered presentation subscribers rebuild
        // the same ComboBox items and diagnostics hundreds of times per switch.
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
    }
}
