using System.ComponentModel;
using System.Runtime.CompilerServices;
using OpenVisionLab;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Shell;
using OpenVisionLab.ThreeD.Shell.PropertyGrid;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>
/// Read-first projection for the selected tool's Inputs, Parameters, Regions,
/// Outputs, and Help sections. Existing recipe, PropertyGrid, capture, artifact,
/// and execution owners remain authoritative.
/// </summary>
public sealed class SelectedToolWorkspaceViewModel : INotifyPropertyChanged, IDisposable
{
    private readonly Dictionary<string, HeightImageViewerViewModel> previews = new(StringComparer.Ordinal);
    private readonly Func<HeightImageViewerViewModel, string, Task>? loadPreview;
    private readonly Func<string, bool> isInputAvailable;
    private readonly Func<ToolWorkbenchFlowInputItem, string, bool> isInputCompatible;
    private readonly Dictionary<string, string> previewEntities = new(StringComparer.Ordinal);
    private readonly ResettableObservableCollection<SelectedToolInputItem> dataInputs = [];
    private OpenVisionLanguage projectedLanguage = OpenVisionLanguageService.CurrentLanguage;
    private bool disposed;
    private ToolWorkbenchPipelineStepItem? selectedStep;
    private object? parameterDraft;
    private bool isParameterEditorSupported;
    private bool hasPendingParameterChanges;
    private ThreeDLocalization localization = ThreeDLocalization.Shared;
    private string parameterStatus = ThreeDLocalization.Shared.StepParameterSelectTypedTool;
    private string help = CreateHelp(null, ThreeDLocalization.Shared);
    private string example = ThreeDLocalization.Shared.SelectedToolEmptyExample;
    private string expectedOverlay = ThreeDLocalization.Shared.SelectedToolEmptyExpectedOverlay;
    private string commonState = ThreeDLocalization.Shared.StateLabel(InspectionStepState.Empty);
    private string outputPolicy = ThreeDLocalization.Shared.OutputPolicyLabel(true);

    internal SelectedToolWorkspaceViewModel(InspectionWorkspaceSelectionSession selection,
        Func<HeightImageViewerViewModel, string, Task>? loadPreview = null, Func<string, bool>? isInputAvailable = null,
        Func<ToolWorkbenchFlowInputItem, string, bool>? isInputCompatible = null)
    {
        Selection = selection;
        this.loadPreview = loadPreview;
        this.isInputAvailable = isInputAvailable ?? (_ => false);
        this.isInputCompatible = isInputCompatible ?? ((_, _) => true);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public InspectionWorkspaceSelectionSession Selection { get; }
    public ToolWorkbenchPipelineStepItem? SelectedStep => selectedStep;
    public bool HasSelectedStep => selectedStep is not null;
    public string Title => selectedStep is null
        ? localization.NoTaughtStepSelected
        : string.Format(localization.SelectedPipelineStepTitleFormat, selectedStep.Order, selectedStep.ToolName);
    public string State => selectedStep?.State ?? localization.NoSelectedToolState;

    public ResettableObservableCollection<SelectedToolInputItem> Inputs { get; } = [];
    public IEnumerable<SelectedToolInputItem> DataInputs => dataInputs;
    public ResettableObservableCollection<SelectedToolRegionItem> Regions { get; } = [];
    public ResettableObservableCollection<SelectedToolOutputItem> Outputs { get; } = [];
    public SelectedToolOutputItem? CurrentOutput => Outputs.FirstOrDefault(item => item.IsSelected)
        ?? Outputs.FirstOrDefault();
    public SelectedToolRegionItem? ActiveRegion => Regions.FirstOrDefault(item => item.IsActive);
    public string ActiveRegionPosition => ActiveRegion is null
        ? string.Empty
        : $"{Regions.IndexOf(ActiveRegion) + 1}/{Regions.Count}";

    /// <summary>
    /// The exact existing typed PropertyGrid draft. This is intentionally not
    /// a copied parameter model.
    /// </summary>
    public object? ParameterDraft => parameterDraft;
    public bool HasAcceptanceParameters => parameterDraft is not null
        && TypeDescriptor.GetProperties(LocalizedPropertyGridObject.Create(parameterDraft, acceptanceOnly: true)).Count > 0;
    public bool IsParameterEditorSupported => isParameterEditorSupported;
    public bool HasPendingParameterChanges => hasPendingParameterChanges;
    public string ParameterStatus => parameterStatus;
    public string Help => help;
    public string Example => example;
    public string ExpectedOverlay => expectedOverlay;
    public string CommonState => commonState;
    public string OutputPolicy => outputPolicy;

    internal void Refresh(SelectedToolWorkspaceProjection projection)
    {
        if (disposed) return;
        localization = projection.Localization;
        selectedStep = projection.Step;
        parameterDraft = projection.ParameterDraft;
        isParameterEditorSupported = projection.IsParameterEditorSupported;
        hasPendingParameterChanges = projection.HasPendingParameterChanges;
        parameterStatus = projection.ParameterStatus;
        help = CreateHelp(projection.Step, projection.Localization);
        var guidance = CreateGuidance(projection);
        example = guidance.Example;
        expectedOverlay = guidance.ExpectedOverlay;
        commonState = CreateCommonState(projection.Step, projection.Localization);
        outputPolicy = projection.Step is { } policyStep
            ? projection.Localization.OutputPolicyLabel(policyStep.OutputEnabled)
            : projection.Localization.OutputPolicyLabel(true);

        // Contract labels are computed from the shared language, outside record equality.
        var languageChanged = projectedLanguage != OpenVisionLanguageService.CurrentLanguage;
        projectedLanguage = OpenVisionLanguageService.CurrentLanguage;
        if (RefreshRows(Inputs, CreateInputs(projection), languageChanged)
            && RefreshRows(dataInputs, Inputs.Where(item => !item.IsRegionInput), languageChanged))
            OnPropertyChanged(nameof(DataInputs));
        var regionsChanged = RefreshRows(Regions, CreateRegions(projection));
        var outputsChanged = RefreshRows(Outputs, CreateOutputs(projection), languageChanged);
        var retainedPreviews = Inputs.Select(item => item.Preview).Concat(Outputs.Select(item => item.Preview)).ToHashSet();
        foreach (var key in previews.Keys.Where(key => !retainedPreviews.Contains(previews[key])).ToArray())
        {
            previews[key].Dispose();
            previews.Remove(key);
            previewEntities.Remove(key);
        }
        if (outputsChanged) OnPropertyChanged(nameof(CurrentOutput));

        OnPropertyChanged(nameof(SelectedStep));
        OnPropertyChanged(nameof(HasSelectedStep));
        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(ParameterDraft));
        OnPropertyChanged(nameof(HasAcceptanceParameters));
        OnPropertyChanged(nameof(IsParameterEditorSupported));
        OnPropertyChanged(nameof(HasPendingParameterChanges));
        OnPropertyChanged(nameof(ParameterStatus));
        OnPropertyChanged(nameof(Help));
        OnPropertyChanged(nameof(Example));
        OnPropertyChanged(nameof(ExpectedOverlay));
        OnPropertyChanged(nameof(CommonState));
        OnPropertyChanged(nameof(OutputPolicy));
        if (regionsChanged)
        {
            OnPropertyChanged(nameof(ActiveRegion));
            OnPropertyChanged(nameof(ActiveRegionPosition));
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        foreach (var preview in previews.Values) preview.Dispose();
        previews.Clear();
        previewEntities.Clear();
    }

    private HeightImageViewerViewModel? GetPreview(string key, string entityId, string contract)
    {
        if (loadPreview is null || !contract.Contains("HeightField", StringComparison.OrdinalIgnoreCase)
            && !contract.Contains("C3D", StringComparison.OrdinalIgnoreCase)) return null;
        if (!previews.TryGetValue(key, out var preview))
        {
            preview = new HeightImageViewerViewModel(localization, new SharedHeightCursorSession());
            previews.Add(key, preview);
        }
        if (!previewEntities.TryGetValue(key, out var previousEntity) || previousEntity != entityId)
        {
            preview.ClearSource();
            previewEntities[key] = entityId;
        }
        preview.StartObservedLoad(() => loadPreview(preview, entityId), exception => preview.ReportSourceFailure(exception.Message));
        return preview;
    }

    private static bool RefreshRows<T>(ResettableObservableCollection<T> rows, IEnumerable<T> items, bool refreshLabels = false)
    {
        var next = ReuseUnchangedRows(rows, items, refreshLabels);
        if (ReferenceEquals(next, rows)) return false;
        rows.ReplaceAll(next);
        return true;
    }

    // Re-evaluate live dependencies on every refresh, but only allocate a new list at the first difference.
    private static IReadOnlyList<T> ReuseUnchangedRows<T>(IReadOnlyList<T> current, IEnumerable<T> items, bool refreshLabels = false)
    {
        List<T>? changed = null;
        var index = 0;
        foreach (var item in items)
        {
            if (!refreshLabels && index < current.Count && EqualityComparer<T>.Default.Equals(current[index], item))
                changed?.Add(current[index]);
            else
            {
                changed ??= current.Take(index).ToList();
                changed.Add(item);
            }
            index++;
        }
        if (changed is not null) return changed;
        return index == current.Count ? current : current.Take(index).ToArray();
    }

    private IEnumerable<SelectedToolInputItem> CreateInputs(SelectedToolWorkspaceProjection projection)
    {
        if (projection.Step is not { } step)
        {
            yield break;
        }

        var requiredContracts = step.InputContract
            .Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var ports = step.FlowInputs;
        for (var index = 0; index < ports.Count; index++)
        {
            var port = ports[index];
            var entityId = port.EntityId;
            var artifact = projection.Artifacts.FirstOrDefault(item =>
                string.Equals(item.Id, entityId, StringComparison.OrdinalIgnoreCase));
            yield return new SelectedToolInputItem(
                index + 1,
                requiredContracts.ElementAtOrDefault(index)
                    ?? string.Format(projection.Localization.SelectedToolInputFormat, index + 1),
                entityId,
                artifact?.DisplayName ?? (entityId.Length == 0
                    ? projection.Localization.SelectedToolInputNotAssigned
                    : entityId),
                entityId.Length == 0 || artifact is null
                    ? projection.Localization.RoiMissing
                    : projection.Localization.SelectedToolOutputStateLabel(artifact.State),
                artifact?.FrameId ?? string.Empty,
                artifact?.Unit ?? string.Empty,
                string.Equals(
                    entityId,
                    Selection.SelectedInputEntityId,
                    StringComparison.OrdinalIgnoreCase))
            {
                Preview = GetPreview($"input:{index}", entityId, requiredContracts.ElementAtOrDefault(index) ?? string.Empty),
                Choices = ReuseUnchangedRows(Inputs.ElementAtOrDefault(index)?.Choices ?? [], CreateInputChoices(projection, port))
            };
        }
    }

    private IEnumerable<SelectedToolInputChoice> CreateInputChoices(SelectedToolWorkspaceProjection projection, ToolWorkbenchFlowInputItem port)
    {
        var step = port.Step;
        var currentEntityId = port.EntityId;
        foreach (var artifact in projection.Artifacts)
        {
            var isCurrent = string.Equals(artifact.Id, currentEntityId, StringComparison.OrdinalIgnoreCase);
            var isMap = artifact.Contract.Contains("HeightField", StringComparison.OrdinalIgnoreCase)
                || artifact.Contract.Contains("C3D", StringComparison.OrdinalIgnoreCase);
            var isEdgeInput = port.Contract.Contains("EdgePointSet", StringComparison.Ordinal)
                && artifact.Contract == "EdgePointSet";
            var precedes = artifact.PipelineStep is null
                || int.TryParse(artifact.PipelineStep.Order, out var producerOrder) && int.TryParse(step.Order, out var consumerOrder)
                && producerOrder < consumerOrder;
            if (!isCurrent && (!(isMap || isEdgeInput) || !precedes || !isInputCompatible(port, artifact.Id))) continue;
            yield return new SelectedToolInputChoice(port, artifact.Id, artifact.DisplayName, isInputAvailable(artifact.Id));
        }
        if (!projection.Artifacts.Any(artifact => string.Equals(artifact.Id, currentEntityId, StringComparison.OrdinalIgnoreCase)))
            yield return new SelectedToolInputChoice(port, currentEntityId, string.IsNullOrEmpty(currentEntityId)
                ? projection.Localization.SelectedToolInputNotAssigned : currentEntityId, false);
    }

    private IEnumerable<SelectedToolRegionItem> CreateRegions(SelectedToolWorkspaceProjection projection)
    {
        if (projection.Step is null)
        {
            yield break;
        }

        if (projection.IsDualRegionTool)
        {
            var firstRole = projection.IsGapFlush
                ? InspectionWorkspaceRegionRole.First
                : InspectionWorkspaceRegionRole.Reference;
            var secondRole = projection.IsGapFlush
                ? InspectionWorkspaceRegionRole.Second
                : InspectionWorkspaceRegionRole.Measurement;
            yield return CreateRegion(
                firstRole,
                projection.FirstRegionLabel,
                projection.FirstRegionSelection,
                projection);
            yield return CreateRegion(
                secondRole,
                projection.SecondRegionLabel,
                projection.SecondRegionSelection,
                projection);
            yield break;
        }

        if (projection.SelectionRequirement is not null)
        {
            yield return CreateRegion(
                InspectionWorkspaceRegionRole.Selection,
                projection.Localization.TeachingSelectionPresentation(projection.SelectionRequirement).Name,
                projection.ActiveRegionSelection,
                projection);
        }
    }

    private SelectedToolRegionItem CreateRegion(
        InspectionWorkspaceRegionRole role,
        string label,
        ToolRecipeSelection? selection,
        SelectedToolWorkspaceProjection projection)
    {
        var isActive = Selection.ActiveRegionRole == role;
        var lifecycle = isActive && projection.IsCaptureActive
            ? projection.CanApplyCapture
                ? InspectionWorkspaceRegionLifecycleState.Review
                : InspectionWorkspaceRegionLifecycleState.Drawing
            : selection is null
                ? InspectionWorkspaceRegionLifecycleState.Missing
                : InspectionWorkspaceRegionLifecycleState.Applied;
        return new SelectedToolRegionItem(
            role,
            label,
            selection?.Id ?? string.Empty,
            lifecycle,
            FormatLifecycleState(lifecycle, projection.Localization),
                FormatSelection(selection, projection.Localization),
            isActive) { Rectangle = selection?.GridRectangle };
    }

    private static string FormatLifecycleState(
        InspectionWorkspaceRegionLifecycleState lifecycle,
        ThreeDLocalization localization) =>
        lifecycle switch
        {
            InspectionWorkspaceRegionLifecycleState.Missing => localization.RoiMissing,
            InspectionWorkspaceRegionLifecycleState.Drawing => localization.RoiDrawing,
            InspectionWorkspaceRegionLifecycleState.Review => localization.RoiReview,
            InspectionWorkspaceRegionLifecycleState.Applied => localization.RoiApplied,
            _ => lifecycle.ToString()
        };

    private IEnumerable<SelectedToolOutputItem> CreateOutputs(SelectedToolWorkspaceProjection projection)
    {
        if (projection.Step is not { } step)
        {
            yield break;
        }

        var artifact = projection.Artifacts.FirstOrDefault(item =>
            string.Equals(item.Id, step.OutputEntityId, StringComparison.OrdinalIgnoreCase));
        var displayedOutput = projection.DisplayedOutputs.FirstOrDefault(item =>
            string.Equals(item.Id, step.OutputEntityId, StringComparison.OrdinalIgnoreCase));
        var evidence = projection.OutputEvidence;
        var valueLabel = string.IsNullOrWhiteSpace(evidence.ValueLabel)
            ? projection.Localization.SelectedToolOutputValueLabel
            : evidence.ValueLabel;
        yield return new SelectedToolOutputItem(
            step.OutputEntityId,
            artifact?.DisplayName ?? step.ToolName,
            artifact?.Contract ?? step.OutputContract,
            artifact is null
                ? projection.Localization.FlowPortDeclared
                : projection.Localization.SelectedToolOutputStateLabel(artifact.State),
            artifact?.Detail ?? string.Format(projection.Localization.FlowPortDeclaredDetailFormat, step.OutputEntityId),
            valueLabel,
            evidence.Value,
            evidence.Unit.Length == 0 ? artifact?.Unit ?? string.Empty : evidence.Unit,
            evidence.ResultStatus,
            displayedOutput?.CanShowInViewer == true,
            displayedOutput?.CanPinToCompare == true,
            displayedOutput is { IsPinnedToCompare: true } or { CanPinToCompare: true },
            displayedOutput?.IsShownInViewer == true,
            displayedOutput?.IsPinnedToCompare == true,
            displayedOutput?.ComparePinsSummary ?? string.Empty,
            displayedOutput?.Availability ?? projection.Localization.NoCurrentDisplayableOutput,
            string.Equals(
                step.OutputEntityId,
                Selection.SelectedOutputEntityId,
                StringComparison.OrdinalIgnoreCase),
            string.Join(" → ", step.InputEntityIds.Select(id =>
                projection.Artifacts.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? id)),
            evidence.LimitSummary,
            evidence.Reason,
            evidence.HasExecutionResult)
        {
            Preview = GetPreview("output", step.OutputEntityId, artifact?.Contract ?? step.OutputContract)
        };
    }

    private static string FormatSelection(
        ToolRecipeSelection? selection,
        ThreeDLocalization localization) =>
        selection?.GridRectangle is { } rectangle
            ? string.Format(
                localization.SelectedToolGridRectangleFormat,
                rectangle.Column,
                rectangle.Row,
                rectangle.ColumnCount,
                rectangle.RowCount)
            : selection is null
                ? localization.NoRecipeOwnedRegion
                : $"{localization.SelectedToolSelectionKindLabel(selection.Kind)} | {selection.Id}";

    private static string CreateHelp(
        ToolWorkbenchPipelineStepItem? step,
        ThreeDLocalization localization) =>
        step is null
            ? localization.Resolve(
                "ThreeD.Workbench.SelectedToolHelpEmpty",
                "",
                "")
            : $"{step.Tool.DisplayDescription} "
              + localization.Resolve(
                  "ThreeD.Workbench.SelectedToolHelpInputs",
                  $"필수 입력: {step.InputContractDisplay}.",
                  $"Required inputs: {step.InputContract}.")
              + " "
              + localization.Resolve(
                  "ThreeD.Workbench.SelectedToolHelpOutput",
                  $"결과: {step.OutputContractDisplay}. 단위는 현재 입력 데이터 또는 기준 좌표계가 선언한 값을 유지합니다.",
                  $"Result: {step.OutputContract}. Units remain those declared by the current source or reference frame.");

    private static string CreateCommonState(
        ToolWorkbenchPipelineStepItem? step,
        ThreeDLocalization localization)
    {
        if (step is null)
        {
            return localization.StateLabel(InspectionStepState.Empty);
        }

        var descriptor = InspectionStepStateMatrix.Describe(step.State);
        return $"{localization.StateLabel(descriptor.State)} ({descriptor.Key})";
    }

    private static ToolGuidance CreateGuidance(SelectedToolWorkspaceProjection projection)
    {
        if (projection.Step is not { } step)
        {
            return new(
                projection.Localization.SelectedToolEmptyExample,
                projection.Localization.SelectedToolEmptyExpectedOverlay);
        }

        var localization = projection.Localization;
        if (string.Equals(step.ToolId, "thickness", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.ThicknessExample",
                    "기준·측정 ROI와 두께 한계 설정 후 선택 Tool 실행",
                    "Set reference and measurement ROIs and thickness limits. Run selected tool."),
                localization.Resolve(
                    "ThreeD.Workbench.ThicknessExpectedOverlay",
                    "기준면 대비 부호 있는 H축 두께, 사용 샘플 수와 허용값 상태",
                    "Signed H-axis thickness relative to the fitted reference surface, valid-sample count, and tolerance status"));
        }

        if (string.Equals(step.ToolId, "height-threshold-background-removal", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.HeightThresholdBackgroundRemovalExample",
                    "기준 높이와 유지 방향",
                    "Height threshold and side to keep"),
                localization.Resolve(
                    "ThreeD.Workbench.HeightThresholdBackgroundRemovalExpectedOverlay",
                    "원본과 같은 Grid 크기 · 유지 및 제외 셀",
                    "Retained and missing cells on a separate grid of the original size"));
        }

        if (string.Equals(step.ToolId, "signed-delta-background-subtraction", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.SignedDeltaBackgroundSubtractionExample",
                    "입력과 배경의 Grid·좌표계 일치 필요",
                    "Input and saved background must share the grid and frame."),
                localization.Resolve(
                    "ThreeD.Workbench.SignedDeltaBackgroundSubtractionExpectedOverlay",
                    "입력과 배경의 높이 차이 · 값 없는 셀 수 · 0을 측정값으로 유지",
                    "Input minus background and missing count. Zero is valid."));
        }

        if (string.Equals(step.ToolId, "height-difference-edge", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.HeightDifferenceEdgeExample",
                    "높이맵·검색 ROI 연결, 방향·최소 높이 차이 설정 후 선택 Tool 실행",
                    "Set processed map, search ROI, direction and minimum height difference. Run selected tool."),
                localization.Resolve(
                    "ThreeD.Workbench.HeightDifferenceEdgeExpectedOverlay",
                    "에지 점 집합 · 스캔라인별 인접 쌍의 중점, 높이값이 없는 쌍 제외 · 입력 맵 유지",
                    "EdgePointSet of adjacent pair midpoints per scanline. Missing pairs skipped. Input unchanged."));
        }

        if (string.Equals(step.ToolId, "three-d-line-fit", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.ThreeDLineFitExample",
                    "높이 차이 에지 연결, 잔차·인라이어 기준 설정 후 선택 Tool 실행",
                    "Set height edges, residual and inlier limits. Run selected tool."),
                localization.Resolve(
                    "ThreeD.Workbench.ThreeDLineFitExpectedOverlay",
                    "3D 직선과 피팅 결과 · 잔차·인라이어·스캔라인 범위 미충족 시 직선 없음",
                    "3D line and fit results require the residual, inlier and scanline span limits to be met."));
        }

        if (string.Equals(step.ToolId, "physical-edge-gap-flush", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.PhysicalEdgeGapFlushExample",
                    "직선 1·2와 각 직선의 Edge 점을 같은 순서로 연결",
                    "Match edge points to lines 1 and 2 in order."),
                localization.Resolve(
                    "ThreeD.Workbench.PhysicalEdgeGapFlushExpectedOverlay",
                    "갭·단차 · 측정 가능 여부 · 허용 범위 · 입력 일치 여부",
                    "Gap, flush, validity, limits and input identity"));
        }

        if (string.Equals(step.ToolId, "connected-region", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.ConnectedRegionExample",
                    "처리한 높이맵과 연결 방향",
                    "Processed height map and connectivity"),
                localization.Resolve(
                    "ThreeD.Workbench.ConnectedRegionExpectedOverlay",
                    "원본 격자의 연결 영역별 셀과 경계 상자 · 원본 및 이전 출력 유지",
                    "Cells and bounds by region on the source grid. Source and upstream output unchanged."));
        }

        if (string.Equals(step.ToolId, "domain-mask", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.DomainMaskExample",
                    "높이맵과 영역 · 원본과 검출 영역의 입력 일치 필요",
                    "Height map and region. Source and detection inputs must match."),
                localization.Resolve(
                    "ThreeD.Workbench.DomainMaskExpectedOverlay",
                    "선택 영역의 높이만 출력 · 원본과 검출 입력 유지",
                    "Keep domain values (v1) or the selected region’s raw values (v2). Outside cells marked missing on a separate grid. Inputs unchanged."));
        }

        if (string.Equals(step.ToolId, "connected-region-gate", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.ConnectedRegionGateExample",
                    "원본 · 검출 높이맵 · 검출 영역 · 커버리지와 높이 기준",
                    "Source, detection height map, detected region, coverage and height limits"),
                localization.Resolve(
                    "ThreeD.Workbench.ConnectedRegionGateExpectedOverlay",
                    "값이 있는 셀의 비율·평균 높이 판정 · 영역 누락 또는 원본 불일치 시 오류 또는 판정 불가",
                    "Valid cell ratio and mean height. Missing region or mismatched source prevents evaluation."));
        }

        if (string.Equals(step.ToolId, "grid-polygon-domain", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.GridPolygonDomainExample",
                    "높이맵과 다각형 ROI",
                    "Height map and polygon ROI"),
                localization.Resolve(
                    "ThreeD.Workbench.GridPolygonDomainExpectedOverlay",
                    "영역 내 셀 표시 · 입력 높이와 단위 유지",
                    "Cells inside the region. Source heights and units unchanged."));
        }

        if (string.Equals(step.ToolId, "editable-region", StringComparison.OrdinalIgnoreCase))
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.EditableRegionExample",
                    "연결 영역 실행 후 영역 번호 선택",
                    "Run Connected Region, then select the region number."),
                localization.Resolve(
                    "ThreeD.Workbench.EditableRegionExpectedOverlay",
                    "선택 영역의 원본 셀과 경계 강조 · 전체 연결 영역 유지",
                    "Selected source cells and bounds highlighted. All connected regions retained."));
        }

        var usesEditableRegion =
            string.Equals(step.ToolId, "completeness-grid", StringComparison.OrdinalIgnoreCase)
            && step.InputEntityIds.ElementAtOrDefault(2) is { } inspectionInputId
            && projection.Artifacts.Any(item =>
                string.Equals(item.Id, inspectionInputId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(item.Contract, "EditableRegionArtifact", StringComparison.OrdinalIgnoreCase));
        if (usesEditableRegion)
        {
            return new(
                localization.Resolve(
                    "ThreeD.Workbench.CompletenessEditableRegionExample",
                    "입력 2 기준 영역 · 입력 3 편집 영역",
                    "Input 2 — reference region. Input 3 — edited region."),
                localization.Resolve(
                    "ThreeD.Workbench.CompletenessEditableRegionExpectedOverlay",
                    "편집 영역 경계 기준 · 셀별 판정",
                    "Cell decisions within the edited region bounds"));
        }

        return new(
            localization.Resolve(
                "ThreeD.Workbench.GenericToolExample",
                "입력 · ROI · 적용된 설정",
                "Input, ROI and applied settings"),
            localization.Resolve(
                "ThreeD.Workbench.GenericToolExpectedOverlay",
                "입력 · 영역 · 검사 결과 · 검토 정보 · 원본 유지",
                "Inputs, regions and results for review. Source unchanged."));
    }

    private sealed record ToolGuidance(string Example, string ExpectedOverlay);

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

internal sealed record SelectedToolWorkspaceProjection(
    ToolWorkbenchPipelineStepItem? Step,
    object? ParameterDraft,
    bool IsParameterEditorSupported,
    bool HasPendingParameterChanges,
    string ParameterStatus,
    IReadOnlyList<ToolWorkbenchArtifactItem> Artifacts,
    IReadOnlyList<ToolWorkbenchDisplayedOutputItem> DisplayedOutputs,
    SelectedToolOutputEvidence OutputEvidence,
    ToolWorkbenchTeachingSelectionRequirement? SelectionRequirement,
    ToolRecipeSelection? ActiveRegionSelection,
    bool IsDualRegionTool,
    bool IsGapFlush,
    ToolRecipeSelection? FirstRegionSelection,
    ToolRecipeSelection? SecondRegionSelection,
    string FirstRegionLabel,
    string SecondRegionLabel,
    bool IsCaptureActive,
    bool CanApplyCapture,
    ThreeDLocalization Localization);

public enum InspectionWorkspaceRegionLifecycleState
{
    Missing,
    Drawing,
    Review,
    Applied
}

public sealed record SelectedToolInputItem(
    int Position,
    string RequiredContract,
    string EntityId,
    string DisplayName,
    string State,
    string FrameId,
    string Unit,
    bool IsSelected)
{
    public HeightImageViewerViewModel? Preview { get; init; }
    public IReadOnlyList<SelectedToolInputChoice> Choices { get; init; } = [];
    public bool IsRegionInput => RequiredContract.Contains("GridRectangle", StringComparison.OrdinalIgnoreCase)
        || RequiredContract.Contains("GridPolygon selection", StringComparison.OrdinalIgnoreCase);
    public bool IsMapInput => Preview is not null;
    public bool HasAssignedMapInput => IsMapInput && !string.IsNullOrWhiteSpace(EntityId);
    public string RequiredContractDisplay => ThreeDLocalization.Shared.ContractLabel(RequiredContract);
}

public sealed record SelectedToolInputChoice(ToolWorkbenchFlowInputItem Port, string EntityId, string DisplayName, bool IsAvailable);

public sealed record SelectedToolRegionItem(
    InspectionWorkspaceRegionRole Role,
    string Label,
    string SelectionId,
    InspectionWorkspaceRegionLifecycleState Lifecycle,
    string State,
    string Detail,
    bool IsActive)
{
    public ToolRecipeGridRectangle? Rectangle { get; init; }
    public bool HasRectangle => Rectangle is not null;
}

public sealed record SelectedToolOutputItem(
    string EntityId,
    string DisplayName,
    string Contract,
    string State,
    string Detail,
    string ValueLabel,
    string Value,
    string Unit,
    string ResultStatus,
    bool CanShowInViewer,
    bool CanPinToCompare,
    bool CanCompare,
    bool IsShownInViewer,
    bool IsPinnedToCompare,
    string ComparePinsSummary,
    string Availability,
    bool IsSelected,
    string InputSummary,
    string LimitSummary,
    string Reason,
    bool HasExecutionResult)
{
    public HeightImageViewerViewModel? Preview { get; init; }
    public bool IsMapOutput => Preview is not null;
    public string ContractDisplay => ThreeDLocalization.Shared.ContractLabel(Contract);
    public bool HasResultStatus => !string.IsNullOrWhiteSpace(ResultStatus);
    public bool HasEvidenceValue => !string.IsNullOrWhiteSpace(Value) && Value != "\u2014";
    public bool HasComparePins => !string.IsNullOrWhiteSpace(ComparePinsSummary);
    public bool HasInputSummary => !string.IsNullOrWhiteSpace(InputSummary);
}

internal sealed record SelectedToolOutputEvidence(
    string ValueLabel,
    string Value,
    string Unit,
    string ResultStatus,
    string LimitSummary = "\u2014",
    string Reason = "\u2014",
    bool HasExecutionResult = true)
{
    public ResultStatus? ExecutionStatus { get; init; }
    public static SelectedToolOutputEvidence Empty { get; } =
        new(string.Empty, "\u2014", string.Empty, string.Empty, HasExecutionResult: false);
}
