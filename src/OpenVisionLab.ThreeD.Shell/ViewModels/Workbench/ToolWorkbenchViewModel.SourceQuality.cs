using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Viewer;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

public sealed partial class ToolWorkbenchViewModel
{
    private readonly System.Windows.Threading.Dispatcher? sourceQualityUiDispatcher;
    private readonly object sourceQualityUiNotificationGate = new();
    private readonly object sourceQualityHeadlessLoadGate = new();
    private System.Windows.Threading.DispatcherOperation? sourceQualityUiNotificationOperation;
    private int sourceQualityUiArtifactRefreshPending;
    private int sourceQualityHeadlessLoadInProgress;
    private int sourceQualityHeadlessNotificationPending;
    private RelayCommand selectSourceQualityCommand = null!;

    public SourceQualityWorkspaceViewModel SourceQuality { get; private set; } = null!;

    public ICommand SelectSourceQualityCommand => selectSourceQualityCommand;

    public bool IsCurrentSourceQualityStatusVisible =>
        !string.IsNullOrWhiteSpace(Source.Path);

    public string CurrentSourceQualityStatusKind =>
        !IsCurrentSourceQualityStatusVisible
            ? "Unavailable"
            : SourceQuality.IsLoading
                ? "Loading"
                : SourceQuality.HasError
                    ? "Error"
                    : SourceQuality.HasGridDiagnosticError
                        ? "Error"
                    : SourceQuality.Report is { Coverage.MissingSampleCount: > 0 }
                        ? "Warning"
                        : SourceQuality.HasReport
                            ? "Pass"
                            : "Unavailable";

    public bool IsCurrentSourceHeaderStatusVisible =>
        !IsReadOnlySampleView && IsCurrentSourceQualityStatusVisible
        && !string.Equals(CurrentSourceQualityStatusKind, "Pass", StringComparison.Ordinal);

    public string CurrentSourceHeaderStatusText
    {
        get
        {
            if (!IsCurrentSourceQualityStatusVisible)
            {
                return string.Empty;
            }

            return CurrentSourceQualityStatusKind switch
            {
                "Loading" => Localization.CheckingInput,
                "Error" => Localize("입력 오류", "Input error"),
                "Warning" => Localize($"높이값 없음 {SourceQuality.Report?.Coverage.MissingSampleCount:N0}개", $"Input: {SourceQuality.Report?.Coverage.MissingSampleCount:N0} missing samples"),
                _ => Localization.InputNeedsReview
            };
        }
    }

    public string CurrentSourceHeaderStatusDetail
    {
        get
        {
            var detail = CurrentSourceQualityDetail;
            var viewOnlySuffix = $"{Environment.NewLine}{Localization.SourceQualityViewOnly}";
            return detail.EndsWith(viewOnlySuffix, StringComparison.Ordinal)
                ? detail[..^viewOnlySuffix.Length]
                : detail;
        }
    }

    public string CurrentSourceQualitySummary => SourceQuality.Report is { } report
        ? string.Concat(
            SourceQuality.GridDiagnosticsStatus,
            " · ",
            string.Format(
                CultureInfo.InvariantCulture,
                Localization.CurrentSourceQualitySummaryFormat,
                report.Coverage.ValidRatio,
                report.Coverage.MissingRatio)
                .Replace(" %", "\u00A0%", StringComparison.Ordinal))
        : $"{Localization.SourceQuality}: {SourceQuality.State}";

    public string CurrentSourceQualityDetail => SourceQuality.Report is not null
        ? string.Concat(
            string.Format(
                CultureInfo.InvariantCulture,
                Localization.CurrentSourceQualityDetailFormat,
                SourceQuality.GridValue,
                SourceQuality.ValidValue,
                SourceQuality.MissingValue),
            Environment.NewLine,
            SourceQuality.GridDiagnosticsSummary,
            Environment.NewLine,
            Localization.SourceQualityViewOnly)
        : SourceQuality.HasError
            ? $"{SourceQuality.State}: {SourceQuality.Error}"
            : SourceQuality.State;

    public bool IsSourceQualityWorkspaceVisible =>
        !HasSelectedPipelineStep
        && !string.IsNullOrWhiteSpace(Source.Path)
        && SourceQuality.IsAvailableOrLoading;

    public string SelectedWorkspaceTitle => HasSelectedPipelineStep
        ? SelectedToolWorkspace.Title
        : IsSourceQualityWorkspaceVisible
            ? Localization.SourceQuality
            : SelectedToolWorkspace.Title;

    public string SelectedWorkspaceState => HasSelectedPipelineStep
        ? SelectedToolWorkspace.State
        : IsSourceQualityWorkspaceVisible
            ? SourceQuality.State
            : SelectedToolWorkspace.State;

    private void InitializeSourceQualityWorkspace()
    {
        SourceQuality = new SourceQualityWorkspaceViewModel(
            Localization,
            ApplySourceAcquisitionProvenance);
        sourceQualityEventCoordinator = new ToolWorkbenchSourceQualityEventCoordinator(
            SourceQuality,
            OnSourceQualityPropertyChanged);
        selectSourceQualityCommand = new RelayCommand(
            _ => SelectSourceQualityWorkspace(),
            _ => !HasPendingStepParameterChanges
                 && !string.IsNullOrWhiteSpace(Source.Path)
                 && SourceQuality.IsAvailableOrLoading);
    }

    private void ApplySourceAcquisitionProvenance(
        ToolRecipeAcquisitionProvenance provenance)
    {
        ArgumentNullException.ThrowIfNull(provenance);
        var directionChanged = SourceSession.SourceAcquisitionProvenance?.AcquisitionDirection
            != provenance.AcquisitionDirection;
        var changed = SourceSession.SetSourceAcquisitionProvenance(provenance);
        if (changed)
        {
            MutateRecipe(() => { });
        }
        SourceQuality.LoadAcquisitionProvenance(SourceSession.SourceAcquisitionProvenance, Source.FrameId);
        if (directionChanged)
        {
            InvalidateSurfaceEdgeAcquisitionDirectionEvidence();
        }
        OnPropertyChanged(nameof(SourceAcquisitionProvenance));
    }

    private ToolRecipeAcquisitionProvenance CreateUnavailableSourceAcquisitionProvenance(string? frameId = null) => new(
        ToolRecipeAcquisitionProvenanceState.Unavailable,
        Localization.SourceAcquisitionDefaultEvidence,
        Localization.SourceAcquisitionDefaultLimitations,
        ToolRecipeAcquisitionDirection.CreateUnavailable(frameId ?? Source.FrameId));

    private void SelectSourceQualityWorkspace()
    {
        SelectedPipelineStep = null;
        if (SelectedPipelineStep is not null)
        {
            return;
        }

        WorkspaceSelection.ClearRecipeSelection();
        NotifySourceQualityWorkspaceState();
        SourceQualityWorkspaceRequested?.Invoke(this, EventArgs.Empty);
    }

    private void BeginSourceQualityLoad()
    {
        if (string.IsNullOrWhiteSpace(Source.Path))
        {
            SourceQuality.Clear();
            return;
        }

        if (sourceQualityUiDispatcher is null)
        {
            lock (sourceQualityHeadlessLoadGate)
            {
                System.Threading.Volatile.Write(ref sourceQualityHeadlessLoadInProgress, 1);
                try
                {
                    SourceQuality.EnsureSourceAsync(
                        Source.Path,
                        Source.Id,
                        Source.Unit,
                        Source.FrameId,
                        GetOrLoadDecodedC3DSourceAsync,
                        Source.MeasurementEvidence,
                        Source.SensorId,
                        SourceSession.SourceBinding?.ContentSha256).GetAwaiter().GetResult();
                }
                finally
                {
                    try
                    {
                        var refreshArtifacts =
                            System.Threading.Interlocked.Exchange(
                                ref sourceQualityHeadlessNotificationPending,
                                0) != 0;
                        ApplySourceQualityPropertyChanged(refreshArtifacts);
                    }
                    finally
                    {
                        System.Threading.Volatile.Write(
                            ref sourceQualityHeadlessLoadInProgress,
                            0);
                    }
                }
            }

            return;
        }

        SourceQuality.StartObservedLoad(
            () => SourceQuality.EnsureSourceAsync(
                Source.Path,
                Source.Id,
                Source.Unit,
                Source.FrameId,
                GetOrLoadDecodedC3DSourceAsync,
                Source.MeasurementEvidence,
                Source.SensorId,
                SourceSession.SourceBinding?.ContentSha256),
            ReportSourceQualityLoadFailure);
    }

    private void ReportSourceQualityLoadFailure(Exception exception)
    {
        if (!IsDisposed)
        {
            AppendLog("Source Quality", $"Source quality load failed: {exception.Message}");
        }
    }

    private Task<C3DHeightFieldSnapshot> GetOrLoadDecodedC3DSourceAsync(
        CancellationToken cancellationToken) =>
        SourceSession.GetOrLoadDecodedSourceAsync(
            Source.Path,
            Source.Id,
            Source.Unit,
            Source.FrameId,
            cancellationToken);

    internal SourceQualityDelta? CreateSourceQualityDelta(
        C3DHeightFieldSnapshot derivedOutput,
        long? detectedOutlierCount,
        string outlierEvidence)
    {
        ArgumentNullException.ThrowIfNull(derivedOutput);
        var report = SourceQuality.Report;
        var sourceBinding = SourceSession.SourceBinding;
        if (report is null
            || sourceBinding is null
            || !string.Equals(report.Source.EntityId, Source.Id, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(report.Source.ContentSha256, sourceBinding.ContentSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(report.Source.RootSourceSha256, derivedOutput.RootSourceSha256, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(report.Coordinates.Unit, derivedOutput.Unit, StringComparison.Ordinal)
            || !string.Equals(report.Coordinates.FrameId, derivedOutput.FrameId, StringComparison.Ordinal))
        {
            return null;
        }

        return new SourceQualityDelta(
            report.Source.EntityId,
            report.Source.ContentSha256,
            derivedOutput.EntityId,
            derivedOutput.ContentSha256,
            report.Source.RootSourceSha256,
            derivedOutput.RootSourceSha256,
            report.Coverage.ValidSampleCount,
            derivedOutput.ValidCount,
            report.Coverage.MissingSampleCount,
            derivedOutput.MissingCount,
            detectedOutlierCount,
            outlierEvidence);
    }

    private void OnSourceQualityPropertyChanged(PropertyChangedEventArgs args)
    {
        if (IsDisposed)
        {
            return;
        }

        if (args.PropertyName is nameof(SourceQualityWorkspaceViewModel.IsLoading)
            or nameof(SourceQualityWorkspaceViewModel.Report)
            or nameof(SourceQualityWorkspaceViewModel.HasReport)
            or nameof(SourceQualityWorkspaceViewModel.HasError)
            or nameof(SourceQualityWorkspaceViewModel.IsAvailableOrLoading)
            or nameof(SourceQualityWorkspaceViewModel.State))
        {
            if (sourceQualityUiDispatcher is null)
            {
                if (System.Threading.Volatile.Read(
                        ref sourceQualityHeadlessLoadInProgress) != 0)
                {
                    System.Threading.Interlocked.Exchange(
                        ref sourceQualityHeadlessNotificationPending,
                        1);
                    return;
                }

                ApplySourceQualityPropertyChanged(
                    args.PropertyName is nameof(SourceQualityWorkspaceViewModel.Report)
                        or nameof(SourceQualityWorkspaceViewModel.HasError));
                return;
            }

            if (sourceQualityUiDispatcher is { } dispatcher
                && !dispatcher.CheckAccess())
            {
                QueueSourceQualityUiNotification(args.PropertyName);
                return;
            }

            ApplySourceQualityPropertyChanged(
                args.PropertyName is nameof(SourceQualityWorkspaceViewModel.Report)
                    or nameof(SourceQualityWorkspaceViewModel.HasError));
        }
    }

    private void QueueSourceQualityUiNotification(string? propertyName)
    {
        if (IsDisposed)
        {
            return;
        }

        lock (sourceQualityUiNotificationGate)
        {
            if (IsDisposed)
            {
                return;
            }

            if (propertyName is nameof(SourceQualityWorkspaceViewModel.Report)
                or nameof(SourceQualityWorkspaceViewModel.HasError))
            {
                System.Threading.Interlocked.Exchange(
                    ref sourceQualityUiArtifactRefreshPending,
                    1);
            }

            if (sourceQualityUiNotificationOperation?.Status
                is System.Windows.Threading.DispatcherOperationStatus.Pending
                or System.Windows.Threading.DispatcherOperationStatus.Executing)
            {
                return;
            }

            if (sourceQualityUiDispatcher is null
                || sourceQualityUiDispatcher.HasShutdownStarted
                || sourceQualityUiDispatcher.HasShutdownFinished)
            {
                return;
            }

            try
            {
                sourceQualityUiNotificationOperation =
                    sourceQualityUiDispatcher.BeginInvoke(
                        System.Windows.Threading.DispatcherPriority.Normal,
                        new Action(ApplyQueuedSourceQualityUiNotification));
            }
            catch (InvalidOperationException)
            {
                sourceQualityUiNotificationOperation = null;
                System.Threading.Interlocked.Exchange(
                    ref sourceQualityUiArtifactRefreshPending,
                    0);
            }
        }
    }

    private void ApplyQueuedSourceQualityUiNotification()
    {
        bool refreshArtifacts;
        lock (sourceQualityUiNotificationGate)
        {
            sourceQualityUiNotificationOperation = null;
            refreshArtifacts = System.Threading.Interlocked.Exchange(
                ref sourceQualityUiArtifactRefreshPending,
                0) != 0;
        }

        if (IsDisposed)
        {
            return;
        }

        ApplySourceQualityPropertyChanged(refreshArtifacts);
    }

    private void ApplySourceQualityPropertyChanged(bool refreshArtifacts)
    {
        if (IsDisposed)
        {
            return;
        }

        if (refreshArtifacts)
        {
            RebuildArtifactRegistryAndNavigator();
        }

        NotifySourceQualityWorkspaceState();
    }

    private void CancelSourceQualityUiNotification()
    {
        System.Windows.Threading.DispatcherOperation? operation;
        lock (sourceQualityUiNotificationGate)
        {
            operation = sourceQualityUiNotificationOperation;
            sourceQualityUiNotificationOperation = null;
            System.Threading.Interlocked.Exchange(
                ref sourceQualityUiArtifactRefreshPending,
                0);
        }

        if (operation?.Status
            == System.Windows.Threading.DispatcherOperationStatus.Pending)
        {
            operation.Abort();
        }
    }

    private void NotifySourceQualityWorkspaceState()
    {
        OnPropertyChanged(nameof(IsSourceQualityWorkspaceVisible));
        OnPropertyChanged(nameof(SelectedWorkspaceTitle));
        OnPropertyChanged(nameof(SelectedWorkspaceState));
        OnPropertyChanged(nameof(IsCurrentSourceQualityStatusVisible));
        OnPropertyChanged(nameof(CurrentSourceQualityStatusKind));
        OnPropertyChanged(nameof(IsCurrentSourceHeaderStatusVisible));
        OnPropertyChanged(nameof(CurrentSourceHeaderStatusText));
        OnPropertyChanged(nameof(CurrentSourceHeaderStatusDetail));
        OnPropertyChanged(nameof(CurrentSourceQualitySummary));
        OnPropertyChanged(nameof(CurrentSourceQualityDetail));
        selectSourceQualityCommand.RaiseCanExecuteChanged();
    }
}
