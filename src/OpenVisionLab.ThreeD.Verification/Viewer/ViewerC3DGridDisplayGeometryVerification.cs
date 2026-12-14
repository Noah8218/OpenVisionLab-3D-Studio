using System.IO;
using System.Numerics;
using OpenVisionLab.ThreeD.Core;
using OpenVisionLab.ThreeD.Data;
using OpenVisionLab.ThreeD.Viewer.Hosting;
using OpenVisionLab.ThreeD.Viewer.Rendering;
using OpenVisionLab.ThreeD.Viewer.ViewModels;

namespace OpenVisionLab.ThreeD.Verification.Viewer;

internal static class ViewerC3DGridDisplayGeometryVerification
{
    public static bool Verify(string reportPath, out string summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reportPath);
        var lines = new List<string>
        {
            "OpenVisionLab 3D Viewer C3D display geometry verification",
            $"Generated: {DateTimeOffset.Now:O}"
        };
        var passed = 0;
        var total = 0;

        void Check(string name, bool condition, string detail)
        {
            total++;
            lines.Add($"{(condition ? "PASS" : "FAIL")} | {name} | {detail}");
            if (condition)
            {
                passed++;
            }
        }

        var center = ViewerC3DGridDisplayGeometry.CreatePosition(
            3,
            3,
            5.0f,
            C3DHeightGrid.ViewerHeightScale,
            30.0,
            1.0,
            1.0,
            30.0,
            ModelTransform.Identity);
        Check(
            "grid center at mean maps to display origin",
            center == Vector3.Zero,
            $"position={center}");

        var corner = ViewerC3DGridDisplayGeometry.CreatePosition(
            3,
            2,
            5.0f,
            C3DHeightGrid.ViewerHeightScale,
            30.0,
            0.0,
            0.0,
            10.0,
            ModelTransform.Identity);
        Check(
            "raw grid frame maps column to X and row to Z",
            Approximately(corner.X, -5.0f)
                && Approximately(corner.Y, -0.012f)
                && Approximately(corner.Z, -2.5f),
            $"position={corner}");

        var interpolated = ViewerC3DGridDisplayGeometry.CreatePosition(
            5,
            5,
            2.0f,
            0.5f,
            100.0,
            2.5,
            1.5,
            104.0,
            ModelTransform.Identity);
        Check(
            "fractional row, column, and raw-height preserve scale",
            Approximately(interpolated.X, -1.0f)
                && Approximately(interpolated.Y, 2.0f)
                && Approximately(interpolated.Z, 1.0f),
            $"position={interpolated}");

        var translated = ViewerC3DGridDisplayGeometry.CreatePosition(
            3,
            3,
            5.0f,
            C3DHeightGrid.ViewerHeightScale,
            30.0,
            1.0,
            1.0,
            30.0,
            new ModelTransform(1.0, 2.0, 3.0, 0.0, 0.0, 0.0, 1.0));
        Check(
            "model transform is applied after display-frame mapping",
            translated == new Vector3(1.0f, 2.0f, 3.0f),
            $"position={translated}");

        var rotated = ViewerC3DGridDisplayGeometry.CreatePosition(
            3,
            3,
            5.0f,
            C3DHeightGrid.ViewerHeightScale,
            30.0,
            1.0,
            2.0,
            30.0,
            new ModelTransform(0.0, 0.0, 0.0, 0.0, 0.0, 90.0, 1.0));
        Check(
            "rotation follows the shared ModelTransform order",
            Approximately(rotated.X, 0.0f)
                && Approximately(rotated.Y, 5.0f)
                && Approximately(rotated.Z, 0.0f),
            $"position={rotated}");

        var slice = (Minimum: -3.25, Maximum: 6.75);
        Check("height slice is render only",
            ViewerViewModelPropertyChangePolicy.Classify(nameof(MainWindowViewModel.C3DHeightSlice))
                == ViewerViewModelPropertyChangeEffects.Render,
            "No fit, inspection, ROI edit, camera or density reload");
        Check("raw-height picks and hover include both endpoints and reject the adjacent outside values",
            ViewerC3DGridDisplayGeometry.InHeightSlice(slice, slice.Minimum)
            && ViewerC3DGridDisplayGeometry.InHeightSlice(slice, slice.Maximum)
            && ViewerC3DGridDisplayGeometry.InHeightSlice(slice, 0)
            && !ViewerC3DGridDisplayGeometry.InHeightSlice(slice, Math.BitDecrement(slice.Minimum))
            && !ViewerC3DGridDisplayGeometry.InHeightSlice(slice, Math.BitIncrement(slice.Maximum))
            && !ViewerC3DGridDisplayGeometry.InHeightSlice(slice, double.NaN)
            && ViewerC3DGridDisplayGeometry.InHeightSlice(null, 100),
            "Signed height, zero, invalid value, return to full view");

        const double mean = 1.12345;
        float[] heights = [-5, -3.25f, 6.75f, 9];
        var grid = heights.Select((raw, index) => new HeightGridPoint(
            ViewerC3DGridDisplayGeometry.CreatePosition(2, 2, 1, C3DHeightGrid.ViewerHeightScale,
                mean, index / 2, index % 2, raw, ModelTransform.Identity),
            0, 0, raw, index / 2, index % 2)).ToArray();
        var original = grid.ToArray();
        var proxy = C3DHeightGridRenderProxy.Create(grid, 1);
        var cache = new C3DRenderPositionCache();
        var pose = new ModelTransform(4.25, -9.75, 1.5, 47, -35, 120, 2.5);
        var m = ViewerC3DGridDisplayGeometry.GetColumnMajorPose(pose);
        var matrix = new Matrix4x4(m[0], m[1], m[2], m[3], m[4], m[5], m[6], m[7],
            m[8], m[9], m[10], m[11], m[12], m[13], m[14], m[15]);
        foreach (var emphasis in new[] { 1, 7, 100 })
        {
            var unsliced = cache.GetOrCreate(proxy, pose, emphasis);
            var positions = cache.GetOrCreate(proxy, ModelTransform.Identity, emphasis);
            var vertices = C3DGpuVertexBuilder.Build(grid, positions, (_, _) => (1, 1, 1));
            var (lower, upper) = ViewerC3DGridDisplayGeometry.GetSliceBounds(slice, mean, C3DHeightGrid.ViewerHeightScale, emphasis);
            Check($"slice bounds match GPU and immediate vertices at emphasis {emphasis}",
                positions[0].Y < lower && positions[1].Y == lower && positions[2].Y == upper && positions[3].Y > upper
                && positions.Select((p, i) => p.Y == vertices[6 * i + 1]
                    && Vector3.Distance(Vector3.Transform(p, matrix), unsliced[i]) < 0.00001f).All(equal => equal),
                $"lower={lower:R}, upper={upper:R}");
            Check($"slice preserves crossing topology and removing it restores the posed geometry at emphasis {emphasis}",
                proxy.HasSurface && proxy.GridEdgeIndices.Length > 0 && grid.SequenceEqual(original)
                && unsliced.SequenceEqual(cache.GetOrCreate(proxy, pose, emphasis)),
                $"triangles={proxy.TriangleIndices.Length / 3}, edges={proxy.GridEdgeIndices.Length / 2}");
        }

        summary = $"Viewer C3D display geometry verification: {(passed == total ? "Pass" : "Fail")} ({passed}/{total} checks)";
        lines.Add(summary);
        var fullReportPath = Path.GetFullPath(reportPath);
        Directory.CreateDirectory(Path.GetDirectoryName(fullReportPath)!);
        File.WriteAllLines(fullReportPath, lines);
        return passed == total;
    }

    private static bool Approximately(float actual, float expected) =>
        Math.Abs(actual - expected) < 0.0001f;
}
