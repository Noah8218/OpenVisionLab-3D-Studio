using System.ComponentModel;
using System.IO;
using System.Windows.Controls;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Shell.ViewModels.Workbench;
using OpenVisionLab.ThreeD.Viewer;
using OpenVisionLab.ThreeD.Viewer.Hosting;
using OpenVisionLab.ThreeD.Viewer.Models;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

/// <summary>Links the native A–B trace to the review chart. The trace is only a locator for the SDK samples.</summary>
internal sealed class ProfileViewerHost(ContentControl host, ContentControl? menuHost = null) : IDisposable
{
    private OpenVisionThreeDViewerControl? viewer;
    private CancellationTokenSource? pending;
    private string? sourceHash;
    private (int? RowA, int? ColumnA, int? RowB, int? ColumnB, bool Picking) lastLine;
    private bool settingLine;
    private bool settingCursor;
    private bool disposed;

    public event Action<ViewerHostProfileState>? EndpointsChanged;
    public event Action<double>? CursorChanged;

    public HeightProfileViewModel? Profile { get; private set; }

    public async Task<bool> ShowAsync(C3DHeightFieldSnapshot source)
    {
        host.Dispatcher.VerifyAccess();
        if (disposed) return false;
        Clear();
        if (source.IsDerived || !File.Exists(source.SourcePath)) return false;

        using var request = new CancellationTokenSource();
        pending = request;
        OpenVisionThreeDViewerControl? candidate = null;
        try
        {
            candidate = new OpenVisionThreeDViewerControl(loadDefaultSamples: false) { SidePanelsVisible = false };
            if (!await candidate.LoadC3DSourceAsync(source.SourcePath, request.Token)
                || pending != request || request.IsCancellationRequested
                || !candidate.TryGetCurrentC3DSourceBinding(source.SourcePath, out var binding)
                || !string.Equals(binding.ContentSha256, source.ContentSha256, StringComparison.OrdinalIgnoreCase)
                || binding.GridWidth != source.Width || binding.GridHeight != source.Height)
                return false;

            candidate.TrySetHudDetailsVisible(false);
            candidate.UseTopView();
            candidate.SetWorkspaceHeaderHost(menuHost, compact: true);
            host.Content = candidate;
            viewer = candidate;
            candidate = null;
            sourceHash = source.ContentSha256;
            Profile = new HeightProfileViewModel(viewer);
            Profile.PropertyChanged += OnProfileChanged;
            viewer.C3DGridHoverChanged += OnHover;
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException
            or ArgumentException or InvalidOperationException or NotSupportedException or OperationCanceledException)
        {
            if (pending == request) Clear();
            return false;
        }
        finally
        {
            if (pending == request) pending = null;
            candidate?.Dispose();
        }
    }

    public bool Begin() => viewer?.TryRequestHeightProfile(ViewerHeightProfileAction.Begin) == true;

    public bool SetLine(int rowA, int columnA, int rowB, int columnB)
    {
        if (viewer is not { } control || sourceHash is not { } hash || (rowA == rowB && columnA == columnB))
            return false;

        // Suppress intermediate picks when restoring a line. Cancel restores the prior completed line.
        settingLine = true;
        try
        {
            if (!Begin()) return false;
            if (control.TryPickHeightProfileCell(new(hash, rowA, columnA))
                && control.TryPickHeightProfileCell(new(hash, rowB, columnB))
                && Profile?.ProfileState is { HasEndpoints: true, IsPicking: false })
                return true;

            control.TryRequestHeightProfile(ViewerHeightProfileAction.Cancel);
            return false;
        }
        finally
        {
            settingLine = false;
            PublishLine();
        }
    }

    public bool SetCursor(double progress)
    {
        if (viewer is null || Profile?.ProfileState is not { HasEndpoints: true, IsPicking: false }
            || !double.IsFinite(progress) || progress is < 0 or > 1) return false;

        // The Viewer publishes the same hover event for both chart and pointer input.
        settingCursor = true;
        try { return viewer.TrySetHeightProfileCursor(progress); }
        finally { settingCursor = false; }
    }

    public void FitAll() => viewer?.FitAll();

    private void OnProfileChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (!settingLine && args.PropertyName == nameof(HeightProfileViewModel.ProfileState)) PublishLine();
    }

    private void PublishLine()
    {
        if (Profile?.ProfileState is not { } state
            || !string.Equals(state.SourceSha256, sourceHash, StringComparison.OrdinalIgnoreCase)) return;
        var line = (state.FirstRow, state.FirstColumn, state.SecondRow, state.SecondColumn, state.IsPicking);
        if (line == lastLine) return;
        lastLine = line;
        viewer?.SetLinkedHeightCursor(null);
        EndpointsChanged?.Invoke(state);
    }

    private void OnHover(object? sender, C3DGridHoverChangedEventArgs args)
    {
        if (settingCursor || settingLine || viewer is null || sender != viewer
            || args.Cursor is not { IsValid: true } cursor
            || !string.Equals(cursor.SourceContentSha256, sourceHash, StringComparison.OrdinalIgnoreCase)
            || Profile?.ProfileState is not { HasEndpoints: true, IsPicking: false } state
            || !state.Trace.Any(cell => cell.Row == cursor.Row && cell.Column == cursor.Column)) return;

        viewer.SetLinkedHeightCursor(cursor);
        var linked = Profile.ProfileState;
        if (linked.LinkedCursorVisible && linked.GridDistanceCells > 0 && double.IsFinite(linked.LinkedCursorDistanceCells))
            CursorChanged?.Invoke(Math.Clamp(linked.LinkedCursorDistanceCells / linked.GridDistanceCells, 0, 1));
    }

    public void Clear()
    {
        pending?.Cancel();
        pending = null;
        if (Profile is not null)
        {
            Profile.PropertyChanged -= OnProfileChanged;
            Profile.Dispose();
            Profile = null;
        }
        if (viewer is not null) viewer.C3DGridHoverChanged -= OnHover;
        host.Content = null;
        viewer?.Dispose();
        viewer = null;
        sourceHash = null;
        lastLine = default;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Clear();
    }
}
