using System.ComponentModel;
using System.Globalization;
using System.Windows.Input;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Viewer.Hosting;

namespace OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;

/// <summary>
/// WPF binding adapter for the read-only Height Profile surface. The Viewer
/// remains the state owner. Explicit plan operations pass the public Host
/// snapshot to Reporting without changing the displayed selection.
/// </summary>
public sealed class HeightProfileViewModel : INotifyPropertyChanged, IDisposable
{
    private static readonly string[] BindingPropertyNames =
    [
        nameof(ProfileVisible),
        nameof(ProfileBodyVisible),
        nameof(ProfileHasEndpoints),
        nameof(ProfileHasInput),
        nameof(ProfileAllSamplesMissing),
        nameof(ProfileIsPicking),
        nameof(ProfileGridDistance),
        nameof(ProfileDrawerGridDistance),
        nameof(ProfileHeightDelta),
        nameof(ProfileSummary),
        nameof(ProfileEndpointSummary),
        nameof(ProfileFooterEndpointSummary),
        nameof(ProfileRange),
        nameof(ProfilePathData),
        nameof(ProfileValidSampleCount),
        nameof(ProfileMissingSampleCount),
        nameof(ProfileLinkedCursorVisible),
        nameof(ProfileLinkedCursorX),
        nameof(ProfileLinkedCursorY),
        nameof(ProfileLinkedCursorMarkerLeft),
        nameof(ProfileLinkedCursorMarkerTop),
        nameof(ProfileLinkedCursorSummary),
        nameof(ProfileDrawerLinkedCursorSummary),
        nameof(ProfileState),
        nameof(ProfileIsCollapsed)
    ];

    private IOpenVisionThreeDViewerHost? viewerHost;
    private ViewerHostState? notificationState;
    private (ViewerHostProfileState Profile, bool HasInput)? lastValidationProfile;
    private ViewerHostState? BindingState => isDisposed ? null : notificationState ?? viewerHost?.HostState;
    private bool isDisposed;
    private readonly RelayCommand profileActionCommand;
    private readonly RelayCommand traceCursorCommand;

    public HeightProfileViewModel(IOpenVisionThreeDViewerHost viewerHost)
    {
        this.viewerHost = viewerHost ?? throw new ArgumentNullException(nameof(viewerHost));
        traceCursorCommand = new RelayCommand(parameter => this.viewerHost?.TrySetHeightProfileCursor((double)parameter!),
            parameter => !isDisposed && parameter is double && Profile.HasEndpoints);
        profileActionCommand = new RelayCommand(parameter => this.viewerHost?.TryRequestHeightProfile((ViewerHeightProfileAction)parameter!),
            parameter => !isDisposed && parameter is ViewerHeightProfileAction action && CanExecute(action));
        viewerHost.HostStateChanged += OnHostStateChanged;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ICommand TraceCursorCommand => traceCursorCommand;
    public ICommand ProfileActionCommand => profileActionCommand;
    public bool ProfileVisible => Profile.Visible;
    public bool ProfileBodyVisible => Profile.Visible && !Profile.IsCollapsed;
    public bool ProfileHasEndpoints => Profile.HasEndpoints;
    public bool ProfileHasInput => BindingState?.C3DSampleVisible == true;
    public bool ProfileAllSamplesMissing => Profile.HasEndpoints && Profile.ValidSampleCount == 0;
    public bool ProfileIsPicking => Profile.IsPicking;
    public bool ProfileIsCollapsed => Profile.Visible && Profile.IsCollapsed;
    public string ProfileGridDistance => Profile.HasEndpoints ? Profile.GridDistanceCells.ToString("0.#", CultureInfo.InvariantCulture) : Profile.GridDistance;
    public string ProfileDrawerGridDistance => Profile.HasEndpoints ? Profile.GridDistanceCells.ToString("0.0", CultureInfo.InvariantCulture) : Profile.GridDistance;
    public string ProfileHeightDelta => Profile.HeightDelta;
    public ViewerHostProfileState ProfileState => Profile;

    private bool CanExecute(ViewerHeightProfileAction action) => action switch
    {
        ViewerHeightProfileAction.Begin or ViewerHeightProfileAction.Repick => BindingState?.C3DSampleVisible == true,
        ViewerHeightProfileAction.Cancel => Profile.IsPicking,
        ViewerHeightProfileAction.Clear or ViewerHeightProfileAction.ToggleCollapsed => Profile.Visible,
        _ => Profile.HasEndpoints && !Profile.IsPicking
    };

    public string ProfileSummary => Profile.Summary;

    public string ProfileEndpointSummary => Profile.EndpointSummary;

    public string ProfileFooterEndpointSummary => Profile.HasEndpoints
        ? $"A {Profile.FirstColumn}, {Profile.FirstRow}  B {Profile.SecondColumn}, {Profile.SecondRow}"
        : string.Empty;

    public string ProfileRange => Profile.Range;

    public string ProfilePathData => Profile.PathData;

    public int ProfileValidSampleCount => Profile.ValidSampleCount;

    public int ProfileMissingSampleCount => Profile.MissingSampleCount;

    public bool ProfileLinkedCursorVisible => Profile.LinkedCursorVisible;

    public double ProfileLinkedCursorX => Profile.LinkedCursorX;

    public double ProfileLinkedCursorY => Profile.LinkedCursorY;

    public double ProfileLinkedCursorMarkerLeft => Profile.LinkedCursorMarkerLeft;

    public double ProfileLinkedCursorMarkerTop => Profile.LinkedCursorMarkerTop;

    public string ProfileLinkedCursorSummary => Profile.LinkedCursorSummary;

    public string ProfileDrawerLinkedCursorSummary => Profile.LinkedCursorVisible && double.IsFinite(Profile.LinkedCursorRawHeight) && double.IsFinite(Profile.LinkedCursorDistanceCells)
        ? $"{Profile.LinkedCursorDistanceCells.ToString("0.0", CultureInfo.InvariantCulture)}{ThreeDLocalization.Shared.Resolve("ThreeD.Profile.Cells", " 셀", " cells")} · {Profile.LinkedCursorRawHeight.ToString("0.##", CultureInfo.InvariantCulture)}"
        : string.Empty;

    public string SaveLinePlan(string output, string recipePath, C3DLineProfileReport.ProfileGrid grid,
        int sampleCount, double level, bool allowPartialCoverage, C3DLineProfileReport.BandSettings? band = null)
    {
        var state = viewerHost?.HostState;
        if (state is not { C3DSampleVisible: true, IsTeachingCaptureActive: false, Profile: { HasEndpoints: true, IsPicking: false } profile }
            || profile.FirstRow is not int rowA || profile.FirstColumn is not int columnA
            || profile.SecondRow is not int rowB || profile.SecondColumn is not int columnB)
            throw new InvalidOperationException();
        return C3DLineProfileReport.SaveViewerPlan(output, recipePath, profile.SourceSha256, grid,
            new(rowA, columnA, rowB, columnB, sampleCount, level, allowPartialCoverage, band));
    }

    public C3DLineProfileReport.ViewerLine OpenLinePlan(string planPath, string recipePath,
        C3DLineProfileReport.ProfileGrid grid, string? expectedHash = null)
    {
        if (viewerHost?.HostState is not { C3DSampleVisible: true } state)
            throw new InvalidOperationException();
        return C3DLineProfileReport.OpenViewerPlan(planPath, recipePath, state.Profile.SourceSha256, grid, expectedHash);
    }

    public void Dispose()
    {
        if (isDisposed)
        {
            return;
        }

        isDisposed = true;
        lastValidationProfile = null;
        if (viewerHost is { } host)
        {
            host.HostStateChanged -= OnHostStateChanged;
        }

        viewerHost = null;
        profileActionCommand.RaiseCanExecuteChanged();
        traceCursorCommand.RaiseCanExecuteChanged();
    }

    private ViewerHostProfileState Profile =>
        BindingState?.Profile ?? ViewerHostProfileState.Empty;

    private void OnHostStateChanged(object? sender, ViewerHostStateChangedEventArgs args)
    {
        if (isDisposed) return;
        var validation = args.State.Presentation.HeightDisplayWorkspace == "validate";
        if (!validation) lastValidationProfile = null;
        if (args.PropertyName is not (nameof(ViewerHostState.Profile) or nameof(ViewerHostState.C3DSampleVisible))) return;

        if (validation)
        {
            var current = (args.State.Profile, args.State.C3DSampleVisible);
            if (lastValidationProfile == current) return;
            lastValidationProfile = current;
        }

        // Pin only for this notification. A nested update must invalidate the older snapshot.
        notificationState = args.State;
        try
        {
            profileActionCommand.RaiseCanExecuteChanged();
            traceCursorCommand.RaiseCanExecuteChanged();
            foreach (var propertyName in BindingPropertyNames)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
        finally { notificationState = null; }
    }
}
