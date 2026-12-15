using System.IO;
using System.Windows.Controls;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Reporting.RunRecords;
using OpenVisionLab.ThreeD.Tools;
using OpenVisionLab.ThreeD.Viewer;

namespace OpenVisionLab.ThreeD.Shell.Views.Workbench;

/// <summary>Owns an isolated, read-only projection of a verified tracking result or pad.</summary>
internal sealed class TrackingViewerHost(ContentControl host, ContentControl? menuHost = null, bool padReview = false) : IDisposable
{
    private OpenVisionThreeDViewerControl? viewer;
    private CancellationTokenSource? pending;
    private bool disposed;
    private bool legendCollapsed = true;

    public Task<bool> ShowAsync(TrackingPreviewResult result, bool reference)
    {
        var source = reference ? result.Reference : result.Moving;
        return ShowAsync(source?.SourcePath, Overlays(result, reference), false);
    }

    public Task<bool> ShowPadAsync(ObjectValidationReport.PadRow row, string path)
    {
        if (row is not { Source: { } source, X: >= 0, Y: >= 0, Width: > 0, Height: > 0 }
            || (long)row.X.Value + row.Width.Value > source.Width || (long)row.Y.Value + row.Height.Value > source.Height)
        {
            Clear();
            return Task.FromResult(false);
        }
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.Sha256, source.Width, source.Height);
        var region = new ToolRecipeGridRectangle(row.Y.Value, row.X.Value, row.Height.Value, row.Width.Value);
        var overlay = new ToolRecipeSelection("pad.measurement-roi", row.Name, ToolRecipeSelectionKinds.GridRectangle,
            source.EntityId, source.FrameId, binding, region, null, null);
        return ShowAsync(path, [overlay], true);
    }

    public Task<bool> ShowSiteAsync(PackageReviewSnapshot snapshot, PackageReviewRow site, PackageReviewRow? partner, string path)
    {
        var binding = new ToolRecipeSelectionSourceBinding("C3D", snapshot.SourceSha256, snapshot.Width, snapshot.Height);
        // Frame the recorded cells as well as the design search area. This box is for navigation only.
        ToolRecipeSelection Marker(PackageReviewRow row, string id)
        {
            var radius = Math.Max(1, snapshot.Radius);
            int Edge(double value, int last) => (int)Math.Clamp(value, 0, last);
            var left = Edge(Math.Floor(row.X - radius), snapshot.Width - 1);
            var top = Edge(Math.Floor(row.Y - radius), snapshot.Height - 1);
            var right = Edge(Math.Ceiling(row.X + radius), snapshot.Width);
            var bottom = Edge(Math.Ceiling(row.Y + radius), snapshot.Height);
            foreach (var index in row.Indices)
            {
                var x = index % snapshot.Width;
                var y = index / snapshot.Width;
                left = Math.Min(left, x);
                right = Math.Max(right, x + 1);
                top = Math.Min(top, y);
                bottom = Math.Max(bottom, y + 1);
            }
            var rectangle = new ToolRecipeGridRectangle(top, left, bottom - top, right - left);
            return new ToolRecipeSelection(id, row.DesignId ?? row.ObservationId!, ToolRecipeSelectionKinds.GridRectangle,
                snapshot.EntityId, snapshot.FrameId, binding, rectangle, null, null);
        }
        var overlays = new List<ToolRecipeSelection> { Marker(site, "package.measurement-roi") };
        if (partner is not null) overlays.Add(Marker(partner, "package.reference-roi"));
        return ShowAsync(path, overlays, true);
    }

    private async Task<bool> ShowAsync(string? path, IReadOnlyList<ToolRecipeSelection> overlays, bool focusPad)
    {
        host.Dispatcher.VerifyAccess();
        if (disposed) return false;
        if (overlays.Count == 0 || string.IsNullOrWhiteSpace(path))
        {
            Clear();
            return false;
        }
        var source = overlays[0].SourceBinding;
        bool Matches(OpenVisionThreeDViewerControl control) =>
            control.TryGetCurrentC3DSourceBinding(path, out var binding)
            && string.Equals(binding.ContentSha256, source.ContentSha256, StringComparison.OrdinalIgnoreCase)
            && binding.GridWidth == source.GridWidth && binding.GridHeight == source.GridHeight;

        // Adjacent pads on the same immutable loaded grid only change the visible selection.
        if (focusPad && viewer is not null && Matches(viewer))
        {
            viewer.SetAppliedTeachingSelections(overlays);
            viewer.SetSelectedTeachingSelection(overlays[0].Id);
            FitRoi();
            return true;
        }
        Clear();
        if (!File.Exists(path)) return false;

        // An obsolete load may finish after a switch. Never attach it or clear a newer viewer.
        using var request = new CancellationTokenSource();
        pending = request;
        OpenVisionThreeDViewerControl? candidate = null;
        try
        {
            candidate = new OpenVisionThreeDViewerControl(loadDefaultSamples: false) { SidePanelsVisible = false };
            if (!await candidate.LoadC3DSourceAsync(path, request.Token)
                || request.IsCancellationRequested || pending != request || !Matches(candidate))
                return false;

            candidate.TrySetHudDetailsVisible(false);
            if (padReview)
                candidate.TryApplyHeightDisplayOptions(candidate.HostState.Presentation.HeightDisplayOptions with { IsCollapsed = legendCollapsed });
            candidate.SetAppliedTeachingSelections(overlays);
            candidate.TrySetSelectionOverlayVisible(true);
            candidate.UseTopView();
            if (focusPad)
            {
                candidate.SetSelectedTeachingSelection(overlays[0].Id);
                candidate.SetWorkspaceHeaderHost(menuHost, compact: true);
            }
            host.Content = candidate;
            viewer = candidate;
            candidate = null;
            if (focusPad)
            {
                host.UpdateLayout();
                FitRoi();
            }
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

    internal static IReadOnlyList<ToolRecipeSelection> Overlays(TrackingPreviewResult result, bool reference)
    {
        if (!result.Accepted || result.Reference is not { } first || result.Moving is not { } second
            || first.Width != second.Width || first.Height != second.Height || first.FrameId != second.FrameId
            || first.Unit != second.Unit)
            return [];

        var source = reference ? first : second;
        var binding = new ToolRecipeSelectionSourceBinding("C3D", source.ContentSha256, source.Width, source.Height);
        var items = new List<ToolRecipeSelection>();
        if (!AddOutline("tracking.reference-roi", result.ReferencePoints)
            || !AddOutline("tracking.measurement-roi", result.MovingPoints)) return [];
        AddMark("primary", result.Primary);
        AddMark("secondary", result.Secondary);
        return items;

        bool AddOutline(string id, IReadOnlyList<TrackingPoint> points)
        {
            if (points.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y)
                || p.X < 0 || p.Y < 0 || p.X > source.Width || p.Y > source.Height)) return false;
            if (result.Radius is { } radius)
            {
                // GridCircle has integer centers. Never silently round a mapped subpixel center.
                if (points.Count != 1 || !double.IsFinite(radius) || radius <= 0
                    || !double.IsInteger(points[0].X) || !double.IsInteger(points[0].Y)) return false;
                items.Add(new(id, id, ToolRecipeSelectionKinds.GridCircle, source.EntityId, source.FrameId, binding,
                    null, null, null, GridCircle: new((int)points[0].Y, (int)points[0].X, radius)));
                return true;
            }
            if (points.Count < 3) return false;
            Polygon(id, points.Select(p => new ToolRecipeGridPolygonVertex(p.Y, p.X)).ToArray());
            return true;
        }

        void Polygon(string id, ToolRecipeGridPolygonVertex[] vertices) =>
            items.Add(new(id, id, ToolRecipeSelectionKinds.GridPolygon, source.EntityId, source.FrameId, binding,
                null, null, null, GridPolygon: new(vertices)));

        void AddMark(string id, TrackingMark? mark)
        {
            if (mark is not { Pose: { } pose } center) return;
            var x = reference ? center.X : pose.CenterX;
            var y = reference ? center.Y : pose.CenterY;
            // A display glyph only. The measured outline and the mark centers remain unchanged.
            double size = Math.Min(source.Width, source.Height) * 0.008;
            if (!double.IsFinite(x) || !double.IsFinite(y) || x < size || y < size
                || x + size > source.Width || y + size > source.Height) return;
            Polygon("tracking." + id, [new(y - size, x), new(y, x + size), new(y + size, x), new(y, x - size)]);
        }
    }

    public void FitRoi()
    {
        if (viewer is null) return;
        viewer.FitRoi();
        if (!padReview) return;

        // Keep the fitted pad clear of the projection controls in the compact viewport.
        var camera = viewer.CaptureCameraState();
        viewer.TryApplyCameraState(camera with { OrthographicHeight = camera.OrthographicHeight * 1.4 });
    }

    public void FitAll() => viewer?.FitAll();

    public void Clear()
    {
        pending?.Cancel();
        pending = null;
        if (padReview && viewer is not null)
            legendCollapsed = viewer.HostState.Presentation.HeightDisplayOptions.IsCollapsed;
        host.Content = null;
        viewer?.Dispose();
        viewer = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        Clear();
    }
}
