using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.Vision3D.FeatureExtraction;
using OpenVisionLab.ThreeD.Viewer.Hosting;
using OpenVisionLab;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

public enum ResultsWorkspaceSection
{
    RunRecord,
    OutputCompare,
    Reports,
    Section,
    Log
}

public sealed class ResultsWorkspaceViewModel : INotifyPropertyChanged, IDisposable
{
    private ResultsWorkspaceSection activeSection = ResultsWorkspaceSection.RunRecord;
    private bool showOnlySelectedTool;
    private ResultsHistorySection historySection;
    private ResultsMeasurementOption? selectedMeasurement;
    private bool refreshingMeasurementOptions;
    private IReadOnlyList<RunRecordRecentItem> history = [];
    private ResultsRunSnapshot? openedRecord;
    private string? verifiedFailurePath;
    private int failureRequest;
    private readonly HashSet<string> hiddenTeachingResultLabels = new(StringComparer.Ordinal);
    private readonly RelayCommand toggleTeachingResultLabelCommand;
    private IReadOnlyList<TeachingMeasurementResultItem> teachingResultRows = [];
    private string teachingResultContext = string.Empty;
    private bool disposed;

    public ResultsWorkspaceViewModel()
    {
        SelectSectionCommand = new RelayCommand(parameter => SelectSection(parameter));
        SelectHistorySectionCommand = new RelayCommand(SelectHistorySection);
        toggleTeachingResultLabelCommand = new RelayCommand(ToggleTeachingResultLabel, CanToggleTeachingResultLabel);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand SelectSectionCommand { get; }
    public ICommand SelectHistorySectionCommand { get; }

    public ResultsWorkspaceSection ActiveSection
    {
        get => activeSection;
        private set
        {
            if (activeSection == value)
            {
                return;
            }

            activeSection = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRunRecordSelected));
            OnPropertyChanged(nameof(IsOutputCompareSelected));
            OnPropertyChanged(nameof(IsReportsSelected));
            OnPropertyChanged(nameof(IsSectionSelected));
            OnPropertyChanged(nameof(IsLogSelected));
        }
    }

    public bool IsRunRecordSelected => ActiveSection == ResultsWorkspaceSection.RunRecord;
    public bool IsOutputCompareSelected => ActiveSection == ResultsWorkspaceSection.OutputCompare;
    public bool IsReportsSelected => ActiveSection == ResultsWorkspaceSection.Reports;
    public bool IsSectionSelected => ActiveSection == ResultsWorkspaceSection.Section;
    public bool IsLogSelected => ActiveSection == ResultsWorkspaceSection.Log;

    public bool ShowOnlySelectedTool
    {
        get => showOnlySelectedTool;
        set
        {
            if (showOnlySelectedTool == value) return;
            showOnlySelectedTool = value;
            OnPropertyChanged();
        }
    }

    public IReadOnlyList<ViewerTeachingResultLabel> TeachingResultLabels => teachingResultRows
        .Select(row => row.ResultLabel).Where(item => item.CanShow)
        .Select(item => item.Snapshot! with { IsVisible = item.IsVisible }).ToArray();
    public ICommand ToggleTeachingResultLabelCommand => toggleTeachingResultLabelCommand;

    public HeightImageViewerViewModel InputPreview { get; } =
        new(ThreeDLocalization.Shared, new SharedHeightCursorSession());
    public IReadOnlyList<ResultsMeasurementOption> Measurements { get; private set; } = [];
    public IReadOnlyList<ResultsTrendPoint> TrendPoints { get; private set; } = [];
    public IReadOnlyList<ResultsMeasurementStatistics> MeasurementStatistics { get; private set; } = [];
    public ResultsRunSnapshot? OpenedRecord => openedRecord;
    public ResultsStoredFailure? SelectedFailure { get; private set; }
    public ResultsStoredFailure? PreviousFailure { get; private set; }
    public ResultsStoredFailure? NextFailure { get; private set; }
    public C3DHeightImageDisplayFrame? FailureFrame { get; private set; }
    public bool FailureSourceUnavailable { get; private set; }
    public bool HasOpenedRecord => openedRecord is not null;
    public bool HasTrendPoints => TrendPoints.Count > 0;
    public bool HasFailures => openedRecord?.Failures.Count > 0;
    public ResultsHistorySection HistorySection => historySection;
    public bool IsTrendSelected => historySection == ResultsHistorySection.Trend;
    public bool IsFailuresSelected => historySection == ResultsHistorySection.Failures;
    public bool IsReportSelected => historySection == ResultsHistorySection.Report;
    public string HistorySummary
    {
        get
        {
            var total = MeasurementStatistics.Sum(row => row.TotalCount);
            var excluded = total - TrendPoints.Count;
            return OpenVisionLanguageService.CurrentLanguage == OpenVisionLanguage.Korean
                ? $"대상 {total} · 측정 {TrendPoints.Count} · 제외 {excluded}"
                : $"Total {total} · Measured {TrendPoints.Count} · Excluded {excluded}";
        }
    }

    public ResultsMeasurementOption? SelectedMeasurement
    {
        get => selectedMeasurement;
        set
        {
            if (refreshingMeasurementOptions || selectedMeasurement?.Key == value?.Key) return;
            selectedMeasurement = value;
            OnPropertyChanged();
            RefreshTrend();
        }
    }


    public void RefreshLocalization()
    {
        RefreshMeasurementOptions();
        OnPropertyChanged(nameof(HistorySummary));
    }

    public void SelectSection(ResultsWorkspaceSection section) => ActiveSection = section;

    private void SelectSection(object? parameter)
    {
        if (parameter is ResultsWorkspaceSection section)
        {
            SelectSection(section);
            return;
        }

        if (Enum.TryParse<ResultsWorkspaceSection>(parameter?.ToString(), true, out section))
        {
            SelectSection(section);
        }
    }



    public void RefreshHistory(IReadOnlyList<RunRecordRecentItem> records)
    {
        history = records;
        RefreshMeasurementOptions();
        RefreshTrend();
    }

    private void RefreshMeasurementOptions()
    {
        var options = history.Where(item => item.Snapshot is not null)
            .SelectMany(item => item.Snapshot!.Metrics)
            .Where(metric => metric.IsFinite)
            .DistinctBy(metric => metric.Key)
            .Select(metric => new ResultsMeasurementOption(metric.Key, $"{metric.ToolName} · {metric.DisplayName}", metric.Unit)
            {
                MetricIdentity = metric.MetricIdentity
            })
            .ToArray();
        var sameOptions = Measurements.SequenceEqual(options);
        if (sameOptions && (selectedMeasurement is not null || options.Length == 0)) return;
        var items = sameOptions ? Measurements : options;
        var selection = items.FirstOrDefault(item => item.Key == selectedMeasurement?.Key)
            ?? items.FirstOrDefault();
        // Publish new items before restoring selection; ignore their transient two-way clear.
        refreshingMeasurementOptions = true;
        try
        {
            if (!sameOptions)
            {
                Measurements = items;
                OnPropertyChanged(nameof(Measurements));
            }
            selectedMeasurement = selection;
            OnPropertyChanged(nameof(SelectedMeasurement));
        }
        finally
        {
            refreshingMeasurementOptions = false;
        }
    }

    public void SetOpenedRecord(InspectionRunRecord? record)
    {
        CloseFailure();
        verifiedFailurePath = null;
        openedRecord = record is null ? null : ResultsRunSnapshot.FromRecord(record);
        OnPropertyChanged(nameof(OpenedRecord));
        OnPropertyChanged(nameof(HasOpenedRecord));
        OnPropertyChanged(nameof(HasFailures));
    }

    public async Task ShowFailureAsync(ResultsStoredFailure failure, string? replacementPath = null)
    {
        if (disposed || openedRecord is not { } snapshot) return;
        int index = 0;
        while (index < snapshot.Failures.Count && !ReferenceEquals(snapshot.Failures[index], failure)) index++;
        if (index == snapshot.Failures.Count) return;

        PreviousFailure = index > 0 ? snapshot.Failures[index - 1] : null;
        NextFailure = index + 1 < snapshot.Failures.Count ? snapshot.Failures[index + 1] : null;
        int request = ++failureRequest;
        InputPreview.ClearSource();
        SetFailure(failure, null, false);
        if (failure.Roi is not { } roi || request != failureRequest) return;

        var path = replacementPath ?? verifiedFailurePath ?? snapshot.SourcePath;
        try
        {
            // Verify original or relocated bytes before showing any image.
            await InputPreview.EnsureSourceAsync(path, snapshot.SourceEntityId, snapshot.Unit, snapshot.FrameId,
                token => Task.Run(() => C3DHeightFieldSnapshot.LoadVerified(path, snapshot.SourceEntityId,
                    snapshot.Unit, snapshot.FrameId, 8L + 4L * roi.GridWidth * roi.GridHeight,
                    snapshot.SourceSha256, roi.GridWidth, roi.GridHeight, token), token));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // File metadata can disappear before the background reader starts.
            if (request == failureRequest) InputPreview.ClearSource();
        }

        if (request != failureRequest) return;
        if (InputPreview.DisplayFrame is { } frame)
        {
            verifiedFailurePath = path;
            SetFailure(failure, frame, false);
        }
        else SetFailure(failure, null, true);
    }

    public void CloseFailure()
    {
        ++failureRequest;
        PreviousFailure = NextFailure = null;
        InputPreview.ClearSource();
        SetFailure(null, null, false);
    }

    private void SetFailure(ResultsStoredFailure? failure, C3DHeightImageDisplayFrame? frame, bool unavailable)
    {
        var selectionChanged = !ReferenceEquals(SelectedFailure, failure);
        SelectedFailure = failure;
        FailureFrame = frame;
        FailureSourceUnavailable = unavailable;
        OnPropertyChanged(nameof(FailureFrame));
        OnPropertyChanged(nameof(FailureSourceUnavailable));
        if (!selectionChanged) return;
        OnPropertyChanged(nameof(SelectedFailure));
        OnPropertyChanged(nameof(PreviousFailure));
        OnPropertyChanged(nameof(NextFailure));
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        CloseFailure();
        teachingResultRows = [];
        hiddenTeachingResultLabels.Clear();
        toggleTeachingResultLabelCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(TeachingResultLabels));
        InputPreview.Dispose();
    }

    private void RefreshTrend()
    {
        var measurement = selectedMeasurement;
        var candidates = measurement is null ? [] : history
            .Where(item => item.Snapshot is not null)
            .OrderBy(item => item.Snapshot!.RecordedAt)
            .ThenBy(item => item.Snapshot!.RunId, StringComparer.Ordinal)
            .SelectMany(item =>
            {
                var snapshot = item.Snapshot!;
                var matching = snapshot.Metrics.Where(metric => metric.Key == measurement.Key);
                // Only a run with a different unit for this same metric breaks the selected series.
                var routed = matching.Any() ? matching : snapshot.Metrics
                    .Where(metric => metric.MetricIdentity == measurement.MetricIdentity).Take(1);
                return routed.Select(metric => new ResultsTrendPoint(item, snapshot, metric));
            })
            .DistinctBy(point => (point.Snapshot.RunId, point.ComparisonGroup))
            .Select((point, index) => point with { TrendIndex = index })
            .Where(point => point.Metric.Key == measurement.Key)
            .ToArray();
        // The plot needs a new snapshot to invalidate its hit targets. Observable sources
        // also avoid WPF's retention of inactive view tables for ordinary arrays.
        TrendPoints = new ReadOnlyObservableCollection<ResultsTrendPoint>(
            new ObservableCollection<ResultsTrendPoint>(candidates.Where(point => point.Metric.IsMeasured)));
        var groups = candidates.GroupBy(point => (point.ComparisonGroup,
            SeparateRun: point.HasComparableIdentity ? null : point.Snapshot.RunId)).ToArray();
        var settingsWithMultipleFrames = groups.GroupBy(group => group.Key.ComparisonGroup.SettingsIdentity)
            .Where(settings => settings.Select(group => group.Key.ComparisonGroup.FrameId).Distinct().Skip(1).Any())
            .Select(settings => settings.Key).ToHashSet(StringComparer.Ordinal);
        var recipesWithMultipleFrames = groups.GroupBy(group => group.First().RecipeIdentity, StringComparer.Ordinal)
            .Where(recipe => recipe.Select(group => group.Key.ComparisonGroup.FrameId).Distinct().Skip(1).Any())
            .Select(recipe => recipe.Key).ToHashSet(StringComparer.Ordinal);
        var statistics = groups
            .Select(group =>
            {
                var points = group.ToArray();
                var measured = points.Where(point => point.Metric.IsMeasured).ToArray();
                var values = measured.Select(point => point.Metric.Value).ToArray();
                var summary = values.Length == 0 ? null : new HeightDistributionStatisticsTool().Execute(values,
                    new HeightDistributionStatisticsOptions { BinCount = 1, ZeroIsMissing = false });
                var repeatability = values.Length >= 2 ? new RepeatabilityStatisticsTool().Execute(values, RepeatabilityNegativeVariancePolicy.ClampAnyNegative) : null;
                var key = group.Key.ComparisonGroup;
                var recipeName = points[0].RecipeIdentity;
                return new ResultsMeasurementStatistics(recipeName, key.SettingsIdentity, key.FrameId ?? string.Empty, key.Unit,
                    values.Length, summary?.Success == true ? summary.Mean : null, summary?.Success == true ? summary.Minimum : null,
                    summary?.Success == true ? summary.Maximum : null,
                    repeatability?.Success == true ? repeatability.SampleStandardDeviation : null,
                    measured.Count(point => point.Metric.Status == ResultStatus.Fail), points.Count(point => point.Metric.HasError))
                {
                    ExcludedCount = points.Length - measured.Length,
                    ShowFrameInGroupLabel = group.Key.SeparateRun is not null || settingsWithMultipleFrames.Contains(key.SettingsIdentity)
                        || recipesWithMultipleFrames.Contains(recipeName)
                };
            }).ToArray();
        var duplicatedLabels = statistics.GroupBy(row => row.GroupLabel, StringComparer.Ordinal)
            .Where(label => label.Skip(1).Any()).ToDictionary(label => label.Key, _ => 0, StringComparer.Ordinal);
        var usedLabels = statistics.Select(row => row.GroupLabel).ToHashSet(StringComparer.Ordinal);
        for (var index = 0; index < statistics.Length; index++)
        {
            var row = statistics[index];
            var originalLabel = row.GroupLabel;
            if (!duplicatedLabels.TryGetValue(originalLabel, out var labelNumber)) continue;
            ResultsMeasurementStatistics numberedRow;
            do
            {
                numberedRow = row with { GroupNumber = ++labelNumber };
            }
            while (!usedLabels.Add(numberedRow.GroupLabel));
            duplicatedLabels[originalLabel] = labelNumber;
            statistics[index] = numberedRow;
        }
        MeasurementStatistics = new ReadOnlyObservableCollection<ResultsMeasurementStatistics>(
            new ObservableCollection<ResultsMeasurementStatistics>(statistics));
        OnPropertyChanged(nameof(MeasurementStatistics));
        OnPropertyChanged(nameof(TrendPoints));
        OnPropertyChanged(nameof(HasTrendPoints));
        OnPropertyChanged(nameof(HistorySummary));
    }

    private void SelectHistorySection(object? value)
    {
        if (!Enum.TryParse<ResultsHistorySection>(value?.ToString(), true, out var section) || !Enum.IsDefined(section)) return;
        if (section != ResultsHistorySection.Failures) CloseFailure();
        historySection = section;
        OnPropertyChanged(nameof(HistorySection));
        OnPropertyChanged(nameof(IsTrendSelected));
        OnPropertyChanged(nameof(IsFailuresSelected));
        OnPropertyChanged(nameof(IsReportSelected));
    }

    public void RefreshTeachingResultLabels(IReadOnlyList<TeachingMeasurementResultItem> rows,
        IReadOnlyList<ToolRecipeSelection> selections, string recipeContext)
    {
        if (disposed) return;
        if (teachingResultContext != recipeContext) hiddenTeachingResultLabels.Clear();
        teachingResultContext = recipeContext;
        // 같은 도구의 보조 출력 행(예: 휨의 RMS)은 표에만 보이고 3D 형상 위 결과 라벨은 도구마다 하나다.
        teachingResultRows = rows.Where(row => !row.IsSecondaryOutput).ToArray();
        var keys = new HashSet<string>(StringComparer.Ordinal);
        var repeatedRoiTools = teachingResultRows.Where(row => row.Step.ToolId is "thickness" or "warpage")
            .GroupBy(row => row.Step.ToolId).Where(group => group.Count() > 1).Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        foreach (var row in teachingResultRows)
        {
            var id = row.Step.DualRoiRouting?.SecondRegionSelectionId
                ?? (row.Step.ToolId == "thickness" ? row.Step.InputEntityIds.ElementAtOrDefault(2) : null);
            var anchor = id is not null ? selections.FirstOrDefault(selection => selection.Id == id)
                : row.Step.FlowInputs.Select(input => input.Selection).FirstOrDefault(selection => selection?.GridRectangle is not null);
            var metric = ToolWorkbenchViewModel.SelectPrimaryMeasurementMetric(row.Step.ToolId, row.Metrics);
            var isError = row.ExecutionStatus is ResultStatus.Error || row.State is "Error" or "오류";
            ViewerTeachingResultLabel? snapshot = null;
            if (row.Step.OutputContract == "MeasurementResult" && anchor is { GridRectangle: not null }
                && (metric is not null && double.IsFinite(metric.Value) || isError))
            {
                snapshot = new(row.Step.Id, row.Step.ToolName, metric?.Name ?? row.OutputName,
                    isError ? null : metric?.Value, isError ? ThreeDLocalization.Shared.Resolve("ThreeD.Results.Error", "오류", "Error") : row.DisplayValue,
                    row.Unit, row.ExecutionStatus, row.IsCurrent, anchor)
                {
                    RegionName = repeatedRoiTools.Contains(row.Step.ToolId) ? anchor.Name : null,
                    StateText = repeatedRoiTools.Contains(row.Step.ToolId) && (row.ExecutionStatus is null || !row.IsCurrent) ? row.StatusText : null
                };
                if (!snapshot.IsValid) snapshot = null;
            }
            var key = snapshot is null ? string.Empty : TeachingResultLabelKey(snapshot);
            if (snapshot is not null) keys.Add(key);
            row.ResultLabel.Update(snapshot, hiddenTeachingResultLabels.Contains(key));
        }
        hiddenTeachingResultLabels.IntersectWith(keys);
        toggleTeachingResultLabelCommand.RaiseCanExecuteChanged();
        OnPropertyChanged(nameof(TeachingResultLabels));
    }

    private void ToggleTeachingResultLabel(object? parameter)
    {
        if (!CanToggleTeachingResultLabel(parameter) || parameter is not TeachingResultLabelItem { Snapshot: { } snapshot } item) return;
        var key = TeachingResultLabelKey(snapshot);
        if (!hiddenTeachingResultLabels.Add(key)) hiddenTeachingResultLabels.Remove(key);
        item.Update(snapshot, hiddenTeachingResultLabels.Contains(key));
        OnPropertyChanged(nameof(TeachingResultLabels));
    }

    private bool CanToggleTeachingResultLabel(object? parameter) => !disposed && parameter is TeachingResultLabelItem { CanShow: true } item
        && teachingResultRows.Any(row => ReferenceEquals(row.ResultLabel, item));
    private static string TeachingResultLabelKey(ViewerTeachingResultLabel label) => $"{label.Anchor.SourceBinding.ContentSha256}|{label.StepId}";

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}

public enum ValidationWorkspaceSection
{
    Samples,
    Results,
    Failures,
    Thresholds,
    HeldOut
}

public sealed class RecipePipelineReviewValidationViewModel : INotifyPropertyChanged
{
    private readonly ToolWorkbenchViewModel workbench;
    private ValidationWorkspaceSection section = ValidationWorkspaceSection.Samples;

    public RecipePipelineReviewValidationViewModel(ToolWorkbenchViewModel workbench)
    {
        this.workbench = workbench ?? throw new ArgumentNullException(nameof(workbench));
        SelectSectionCommand = new RelayCommand(parameter => SelectSection(parameter));
        OpenMismatchDistributionCommand = new RelayCommand(parameter =>
        {
            if (!workbench.SelectValidationMismatchDistributionCommand.CanExecute(parameter)) return;
            workbench.SelectValidationMismatchDistributionCommand.Execute(parameter);
            SelectSection(ValidationWorkspaceSection.Thresholds);
        }, parameter => workbench.SelectValidationMismatchDistributionCommand.CanExecute(parameter));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand SelectSectionCommand { get; }
    public ICommand OpenMismatchDistributionCommand { get; }
    internal void RefreshMismatchCommandStates() => ((RelayCommand)OpenMismatchDistributionCommand).RaiseCanExecuteChanged();

    public ValidationWorkspaceSection Section
    {
        get => section;
        private set
        {
            if (section == value)
            {
                return;
            }

            section = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsSamplesSelected));
            OnPropertyChanged(nameof(IsResultsSelected));
            OnPropertyChanged(nameof(IsFailuresSelected));
            OnPropertyChanged(nameof(IsThresholdsSelected));
            OnPropertyChanged(nameof(IsHeldOutSelected));
        }
    }

    public bool IsSamplesSelected => Section == ValidationWorkspaceSection.Samples;
    public bool IsResultsSelected => Section == ValidationWorkspaceSection.Results;
    public bool IsFailuresSelected => Section == ValidationWorkspaceSection.Failures;
    public bool IsThresholdsSelected => Section == ValidationWorkspaceSection.Thresholds;
    public bool IsHeldOutSelected => Section == ValidationWorkspaceSection.HeldOut;

    public void SelectSection(ValidationWorkspaceSection value)
    {
        Section = value;

        if (value == ValidationWorkspaceSection.Samples
            && workbench.ValidationSetFilter != ValidationSetStatusFilter.All)
        {
            workbench.SetValidationSetFilterCommand.Execute("All");
        }

        if (value == ValidationWorkspaceSection.Failures
            && workbench.SelectedValidationSetSample?.IsMismatch != true
            && workbench.SelectedValidationSetSample?.Status is not ("Fail" or "Error"))
        {
            workbench.SelectedValidationSetSample = workbench.ValidationSetSamples.FirstOrDefault(
                sample => sample.IsMismatch || sample.Status is "Fail" or "Error");
        }
    }

    private void SelectSection(object? parameter)
    {
        if (parameter is ValidationWorkspaceSection value)
        {
            SelectSection(value);
            return;
        }

        if (Enum.TryParse<ValidationWorkspaceSection>(parameter?.ToString(), true, out value))
        {
            SelectSection(value);
        }
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
