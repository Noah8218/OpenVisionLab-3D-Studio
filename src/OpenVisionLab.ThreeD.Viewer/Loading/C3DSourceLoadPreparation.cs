using System.Diagnostics;
using System.IO;
using System.Numerics;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Viewer.Rendering;

namespace OpenVisionLab.ThreeD.Viewer.Loading;

/// <summary>
/// Owns the WPF-neutral CPU work required before a C3D source can be applied
/// to the Viewer. OpenGL upload, ViewModel state, and UI-thread application
/// remain in the Viewer control.
/// </summary>
internal static class C3DSourceLoadPreparation
{
    public static string GetExistingPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var fullPath = Path.GetFullPath(path);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException("C3D source was not found.", fullPath);
        }

        return fullPath;
    }

    /// <summary>
    /// Loads a C3D grid for synchronous, already-admitted View paths. The
    /// method intentionally preserves the decoder's original exception and
    /// path semantics; callers decide whether path validation is required.
    /// </summary>
    public static C3DHeightGrid LoadSynchronously(string path, int maxRenderedPoints)
        => C3DSourceLoadCache.GetOrLoad(path, maxRenderedPoints);

    public static async Task<C3DSourceLoadPreparationResult> LoadAsync(
        string path,
        int maxRenderedPoints,
        CancellationToken cancellationToken,
        IProgress<double>? progress = null)
    {
        var fullPath = GetExistingPath(path);
        var gridProgress = progress is null
            ? null
            : new GridProgress(progress);
        var prepared = await Task.Run(
            () =>
            {
                var workerStart = Stopwatch.GetTimestamp();
                var grid = C3DSourceLoadCache.GetOrLoad(
                    fullPath,
                    maxRenderedPoints,
                    cancellationToken,
                    gridProgress,
                    out var verifiedHitMilliseconds);
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(84.0);
                var topologyStart = Stopwatch.GetTimestamp();
                var renderProxy = C3DSourceLoadCache.GetOrCreateRenderProxy(grid, cancellationToken);
                var topologyMilliseconds = Stopwatch.GetElapsedTime(topologyStart).TotalMilliseconds;
                cancellationToken.ThrowIfCancellationRequested();
                progress?.Report(96.0);
                var positionsStart = Stopwatch.GetTimestamp();
                var positions = C3DSourceLoadCache.GetOrCreateIdentityPositions(renderProxy);
                var positionsMilliseconds = Stopwatch.GetElapsedTime(positionsStart).TotalMilliseconds;
                return new C3DSourceLoadPreparationResult(
                    fullPath,
                    grid,
                    verifiedHitMilliseconds is { } hashMs
                        ? new C3DHeightGridLoadPerformance(0, 0, 0, hashMs, Stopwatch.GetElapsedTime(workerStart, topologyStart).TotalMilliseconds)
                        : grid.LoadPerformance,
                    verifiedHitMilliseconds.HasValue,
                    renderProxy,
                    positions,
                    topologyMilliseconds,
                    positionsMilliseconds,
                    Stopwatch.GetElapsedTime(workerStart).TotalMilliseconds);
            },
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();
        return prepared;
    }

    // One worker per load. Limit intermediate reports before Progress<T> queues UI callbacks.
    // Reading, hashing and cancellation checks still run for every block.
    internal sealed class GridProgress(IProgress<double> target) : IProgress<double>
    {
        private long? lastReport;

        public void Report(double value) => Report(value, Stopwatch.GetTimestamp());

        internal void Report(double value, long timestamp)
        {
            if (value < 100 && lastReport is { } last && Stopwatch.GetElapsedTime(last, timestamp).TotalMilliseconds < 16)
                return;

            lastReport = timestamp;
            target.Report(value * 0.82);
        }
    }
}

internal sealed record C3DSourceLoadPreparationResult(
    string FullPath,
    C3DHeightGrid Grid,
    C3DHeightGridLoadPerformance GridPerformance,
    bool ReusedGrid,
    C3DHeightGridRenderProxy RenderProxy,
    Vector3[] Positions,
    double TopologyMilliseconds,
    double PositionsMilliseconds,
    double WorkerMilliseconds);
